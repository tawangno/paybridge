using System.Net.Http.Json;
using Gateway.Integration.Providers.MockPayA;
using Gateway.Integration.Providers.MockPayB;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Platform.Api.IntegrationTests.MockProviders;
using Platform.Core.Data;
using Platform.Core.Services;
using Testcontainers.PostgreSql;
using Testcontainers.Redis;

namespace Platform.Api.IntegrationTests.Api;

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<ApiTestEnvironment>
{
    public const string Name = "api";
}

/// <summary>
/// PostgreSQL in a container, the API in memory, and the mock providers in memory, wired so that the API's
/// provider calls reach the mock host and the mock host's callbacks reach the API. No real network.
/// </summary>
public sealed class ApiTestEnvironment : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:16").Build();
    private readonly RedisContainer _redis = new RedisBuilder("redis:7").Build();

    public string RedisConnectionString => _redis.GetConnectionString();

    public MockProvidersFactory Mock { get; } = new();

    public ApiFactory Api { get; private set; } = null!;

    public string ConnectionString => _postgres.GetConnectionString();

    /// <summary>Callbacks mentioning any of these references are recorded but never reach the API ("lost").</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<string, bool> DroppedReferences { get; } = new(StringComparer.Ordinal);

    public async Task InitializeAsync()
    {
        // simulate=timeout must outlast the API's provider timeout so the API really sees a timeout.
        Mock.Overrides["MockProviders:SimulatedTimeout"] = "00:00:30";
        await Task.WhenAll(_postgres.StartAsync(), _redis.StartAsync());
        Api = new ApiFactory(_postgres.GetConnectionString(), Mock, _redis.GetConnectionString());
        Mock.Callbacks.ForwardTo = () => Api.Server.CreateHandler();
        Mock.Callbacks.ShouldForward = c => !DroppedReferences.Keys.Any(r => c.BodyText.Contains(r, StringComparison.Ordinal));
        _ = Mock.Server;
        _ = Api.Server;
    }

    private readonly List<IAsyncDisposable> _extraFactories = [];

    /// <summary>
    /// Extra API instances live until the collection ends: disposing one mid-run can close pooled
    /// connections that EF Core shares between hosts using the same connection string.
    /// </summary>
    public T Track<T>(T factory)
        where T : IAsyncDisposable
    {
        _extraFactories.Add(factory);
        return factory;
    }

    public async Task DisposeAsync()
    {
        foreach (var extra in _extraFactories)
        {
            await extra.DisposeAsync();
        }

        await Api.DisposeAsync();
        await Mock.DisposeAsync();
        await _postgres.DisposeAsync();
        await _redis.DisposeAsync();
    }

    /// <summary>Creates a tenant with accounts for both mock providers and returns an authenticated client.</summary>
    public async Task<TenantClient> CreateTenantAsync(string? merchantSuffix = null)
    {
        merchantSuffix ??= Guid.NewGuid().ToString("N")[..8];
        var tenants = Api.Services.GetRequiredService<TenantService>();
        var accounts = Api.Services.GetRequiredService<ProviderAccountService>();
        var (tenant, apiKey) = await tenants.CreateAsync("Tenant " + merchantSuffix, CancellationToken.None);
        await accounts.UpsertAsync(tenant.Id, MockPayAApiClient.ProviderName, "MA-" + merchantSuffix, TestSecrets.MockPayA, CancellationToken.None);
        await accounts.UpsertAsync(tenant.Id, MockPayBApiClient.ProviderName, "MB-" + merchantSuffix, TestSecrets.MockPayB, CancellationToken.None);

        var client = Api.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", apiKey);
        return new TenantClient(tenant.Id, apiKey, "MA-" + merchantSuffix, "MB-" + merchantSuffix, client);
    }

    public async Task<T> WithDbAsync<T>(Func<AppDbContext, Task<T>> query)
    {
        var factory = Api.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        return await query(db);
    }
}

public sealed record TenantClient(Guid TenantId, string ApiKey, string MerchantA, string MerchantB, HttpClient Http) : IDisposable
{
    public string MerchantFor(string provider) => provider == "mockpay-a" ? MerchantA : MerchantB;

    public Task<HttpResponseMessage> CreateAsync(string path, object body, string? idempotencyKey = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative)) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", idempotencyKey ?? Guid.NewGuid().ToString());
        return Http.SendAsync(request);
    }

    public void Dispose() => Http.Dispose();
}

public sealed class ApiFactory(
    string connectionString,
    MockProvidersFactory mock,
    string? redisConnectionString,
    Action<IServiceCollection>? configureServices = null,
    IReadOnlyDictionary<string, string>? settings = null,
    string environment = "Testing") : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);

        // UseSetting (not ConfigureAppConfiguration) so Program.cs sees the values while registering services.
        foreach (var (key, value) in new Dictionary<string, string>
        {
            ["ConnectionStrings:Postgres"] = connectionString,
            ["ConnectionStrings:PostgresReadOnly"] = connectionString,
            ["Database:MigrateOnStartup"] = "true",
            ["Api:PublicBaseUrl"] = "http://localhost/",
            ["Api:AllowProviderOptions"] = "true",
            ["GatewayIntegration:AllowInsecureCallbackUrl"] = "true",
            ["GatewayIntegration:MockPayA:BaseAddress"] = "http://localhost/mockpay-a/",
            ["GatewayIntegration:MockPayB:BaseAddress"] = "http://localhost/mockpay-b/",
            ["GatewayIntegration:MockPayA:Timeout"] = "00:00:02",
            ["GatewayIntegration:MockPayB:Timeout"] = "00:00:02",
            ["Redis:ConnectionString"] = redisConnectionString ?? string.Empty,
        })
        {
            builder.UseSetting(key, value);
        }

        foreach (var (key, value) in settings ?? new Dictionary<string, string>())
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureServices(services =>
        {
            services.AddHttpClient<MockPayAApiClient>().ConfigurePrimaryHttpMessageHandler(() => mock.Server.CreateHandler());
            services.AddHttpClient<MockPayBApiClient>().ConfigurePrimaryHttpMessageHandler(() => mock.Server.CreateHandler());
            configureServices?.Invoke(services);
        });
    }
}
