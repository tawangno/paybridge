using System.Data.Common;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Platform.Api.Payments;
using Platform.Core.Cache;
using Platform.Core.Data;
using Platform.Core.Services;
using StackExchange.Redis;
using Testcontainers.Redis;

namespace Platform.Api.IntegrationTests.Api;

[Collection(ApiCollection.Name)]
public sealed class CacheTests(ApiTestEnvironment env)
{
    private static string NewReference() => "CACHE-" + Guid.NewGuid().ToString("N")[..12];

    private T Service<T>() where T : notnull => env.Api.Services.GetRequiredService<T>();

    private async Task<IDatabase> RedisAsync()
    {
        var connection = await ConnectionMultiplexer.ConnectAsync(env.RedisConnectionString);
        return connection.GetDatabase();
    }

    [Fact]
    public async Task Requests_populate_the_tenant_config_cache()
    {
        using var tenant = await env.CreateTenantAsync();

        using var response = await tenant.Http.GetAsync(new Uri("/v1/payments/none", UriKind.Relative));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var redis = await RedisAsync();
        (await redis.KeyExistsAsync(TenantConfigCache.ConfigKey(tenant.TenantId))).Should().BeTrue();
        var ttl = await redis.KeyTimeToLiveAsync(TenantConfigCache.ConfigKey(tenant.TenantId));
        ttl.Should().BeGreaterThan(TimeSpan.FromMinutes(9)).And.BeLessThanOrEqualTo(TenantConfigCache.Ttl);
        ((string?)await redis.StringGetAsync(TenantConfigCache.ConfigKey(tenant.TenantId))).Should().NotContain(TestSecretsMarker(), "secrets stay encrypted in the cache");
    }

    [Fact]
    public async Task Warm_up_caches_every_tenant_with_its_index_keys_in_batches_and_matches_the_database()
    {
        using var first = await env.CreateTenantAsync();
        using var second = await env.CreateTenantAsync();
        var cache = Service<TenantConfigCache>();
        await cache.InvalidateAsync(first.TenantId);
        await cache.InvalidateAsync(second.TenantId);

        var warmed = await cache.WarmAsync(CancellationToken.None, chunkSize: 1); // one tenant per chunk: exercises paging

        warmed.Should().BeGreaterThanOrEqualTo(2);
        var redis = await RedisAsync();
        foreach (var tenant in new[] { first, second })
        {
            (await redis.KeyExistsAsync(TenantConfigCache.ConfigKey(tenant.TenantId))).Should().BeTrue();
            (await redis.KeyExistsAsync(TenantConfigCache.MerchantIndexKey("mockpay-a", tenant.MerchantA))).Should().BeTrue();
        }

        var report = await Service<CacheConsistencyChecker>().CheckAsync(CancellationToken.None);
        report.Differences.Where(d => d.Key.Contains(first.TenantId.ToString("N"), StringComparison.Ordinal)).Should().BeEmpty();
    }

    [Fact]
    public async Task Warm_up_without_redis_does_nothing_and_does_not_throw()
    {
        var api = env.Track(new ApiFactory(env.ConnectionString, env.Mock, "localhost:1,connectTimeout=500"));

        var warmed = await api.Services.GetRequiredService<TenantConfigCache>().WarmAsync(CancellationToken.None);

        warmed.Should().Be(0);
    }

    [Fact]
    public async Task Rotated_api_key_takes_effect_immediately()
    {
        using var tenant = await env.CreateTenantAsync();
        using (var warm = await tenant.Http.GetAsync(new Uri("/v1/payments/none", UriKind.Relative)))
        {
            warm.StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        var newKey = await Service<TenantService>().RotateApiKeyAsync(tenant.TenantId, CancellationToken.None);

        using var oldKey = await tenant.Http.GetAsync(new Uri("/v1/payments/none", UriKind.Relative));
        using var fresh = env.Api.CreateClient();
        fresh.DefaultRequestHeaders.Add("X-Api-Key", newKey);
        using var newKeyResponse = await fresh.GetAsync(new Uri("/v1/payments/none", UriKind.Relative));

        oldKey.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        newKeyResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Disabling_a_provider_is_visible_on_the_next_request()
    {
        using var tenant = await env.CreateTenantAsync();
        using (var first = await tenant.CreateAsync("/v1/payments", new { reference = NewReference(), amount = 1.00m, currency = "THB", provider = "mockpay-a" }))
        {
            first.StatusCode.Should().Be(HttpStatusCode.Created);
        }

        await Service<ProviderAccountService>().SetEnabledAsync(tenant.TenantId, "mockpay-a", false, CancellationToken.None);
        using var disabled = await tenant.CreateAsync("/v1/payments", new { reference = NewReference(), amount = 1.00m, currency = "THB", provider = "mockpay-a" });

        await Service<ProviderAccountService>().SetEnabledAsync(tenant.TenantId, "mockpay-a", true, CancellationToken.None);
        using var enabled = await tenant.CreateAsync("/v1/payments", new { reference = NewReference(), amount = 1.00m, currency = "THB", provider = "mockpay-a" });

        disabled.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        enabled.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Changed_merchant_id_is_used_for_callbacks_immediately()
    {
        using var tenant = await env.CreateTenantAsync();
        var reference = NewReference();
        using (var created = await tenant.CreateAsync("/v1/payments", new { reference, amount = 1.00m, currency = "THB", provider = "mockpay-a" }))
        {
            created.StatusCode.Should().Be(HttpStatusCode.Created);
        }

        var newMerchant = "MA-NEW-" + Guid.NewGuid().ToString("N")[..6];
        await Service<ProviderAccountService>().UpsertAsync(tenant.TenantId, "mockpay-a", newMerchant, MockProviders.TestSecrets.MockPayA, CancellationToken.None);

        (await Service<ProviderAccountService>().FindByMerchantAsync("mockpay-a", tenant.MerchantA, CancellationToken.None)).Should().BeNull();
        (await Service<ProviderAccountService>().FindByMerchantAsync("mockpay-a", newMerchant, CancellationToken.None))!.TenantId.Should().Be(tenant.TenantId);
    }

    [Fact]
    public async Task Consistency_check_reports_a_cache_entry_changed_behind_the_services_back()
    {
        using var tenant = await env.CreateTenantAsync();
        using (var warm = await tenant.Http.GetAsync(new Uri("/v1/payments/none", UriKind.Relative)))
        {
            warm.StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        await env.WithDbAsync(db => db.Tenants.Where(t => t.Id == tenant.TenantId).ExecuteUpdateAsync(s => s.SetProperty(t => t.Name, "Renamed directly in SQL")));
        var report = await Service<CacheConsistencyChecker>().CheckAsync(CancellationToken.None);

        report.RedisAvailable.Should().BeTrue();
        report.Differences.Should().Contain(d => d.Key == TenantConfigCache.ConfigKey(tenant.TenantId) && d.Kind == "STALE");

        await Service<TenantConfigCache>().InvalidateAsync(tenant.TenantId);
        var after = await Service<CacheConsistencyChecker>().CheckAsync(CancellationToken.None);
        after.Differences.Should().NotContain(d => d.Key == TenantConfigCache.ConfigKey(tenant.TenantId));
    }

    [Fact]
    public async Task Api_keeps_answering_when_redis_goes_down()
    {
        var redis = new RedisBuilder("redis:7").Build();
        await redis.StartAsync();
        var api = env.Track(new ApiFactory(env.ConnectionString, env.Mock, redis.GetConnectionString()));
        var tenants = api.Services.GetRequiredService<TenantService>();
        var accounts = api.Services.GetRequiredService<ProviderAccountService>();
        var (created, apiKey) = await tenants.CreateAsync("Redis-down " + Guid.NewGuid().ToString("N")[..6], CancellationToken.None);
        await accounts.UpsertAsync(created.Id, "mockpay-b", "MB-RD-" + Guid.NewGuid().ToString("N")[..6], MockProviders.TestSecrets.MockPayB, CancellationToken.None);
        using var client = api.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", apiKey);

        using (var warm = await client.GetAsync(new Uri("/v1/payments/none", UriKind.Relative)))
        {
            warm.StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        await redis.StopAsync();
        var stopwatch = Stopwatch.StartNew();

        using var get = await client.GetAsync(new Uri("/v1/payments/none", UriKind.Relative));
        using var post = await SendAsync(client, new { reference = NewReference(), amount = 2.00m, currency = "THB", provider = "mockpay-b" });

        get.StatusCode.Should().Be(HttpStatusCode.NotFound, "auth still works from the database");
        post.StatusCode.Should().Be(HttpStatusCode.Created);
        (await post.Content.ReadFromJsonAsync<TransactionResponse>())!.Status.Should().Be("Pending");
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10));

        var report = await api.Services.GetRequiredService<CacheConsistencyChecker>().CheckAsync(CancellationToken.None);
        report.RedisAvailable.Should().BeFalse();
        await redis.DisposeAsync();
    }

    [Fact]
    public async Task Read_only_requests_never_query_the_read_write_context()
    {
        var recorder = new CommandRecorder();
        var api = env.Track(new ApiFactory(env.ConnectionString, env.Mock, env.RedisConnectionString,
            services => services.ConfigureDbContext<AppDbContext>(o => o.AddInterceptors(recorder))));
        using var tenant = await env.CreateTenantAsync();
        var reference = NewReference();
        using (var created = await tenant.CreateAsync("/v1/payments", new { reference, amount = 3.00m, currency = "THB", provider = "mockpay-a" }))
        {
            created.StatusCode.Should().Be(HttpStatusCode.Created);
        }

        using var client = api.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", tenant.ApiKey);
        _ = api.Server;
        recorder.Clear();

        using var payment = await client.GetAsync(new Uri($"/v1/payments/{reference}", UriKind.Relative));
        using var missing = await client.GetAsync(new Uri("/v1/payouts/none", UriKind.Relative));

        payment.StatusCode.Should().Be(HttpStatusCode.OK);
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
        recorder.Commands.Should().BeEmpty("GET endpoints and authentication must use AppReadOnlyDbContext");
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/v1/payments", UriKind.Relative)) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return client.SendAsync(request);
    }

    private static string TestSecretsMarker() => MockProviders.TestSecrets.MockPayA;

    private sealed class CommandRecorder : DbCommandInterceptor
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _commands = new();

        public IReadOnlyCollection<string> Commands => _commands.ToArray();

        public void Clear() => _commands.Clear();

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            _commands.Enqueue(command.CommandText);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
