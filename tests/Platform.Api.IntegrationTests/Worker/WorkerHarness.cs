extern alias WorkerHost;

using System.Collections.Concurrent;
using System.Net;
using Gateway.Integration.Providers.MockPayA;
using Gateway.Integration.Providers.MockPayB;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Platform.Api.IntegrationTests.Api;
using WorkerHost::Platform.Worker;
using WorkerHost::Platform.Worker.Jobs;

namespace Platform.Api.IntegrationTests.Worker;

/// <summary>Counts provider calls per request path (shared by every worker instance in a test).</summary>
public sealed class ProviderCallCounter
{
    private readonly ConcurrentDictionary<string, int> _calls = new(StringComparer.Ordinal);

    public int For(string pathContains) => _calls.Where(c => c.Key.Contains(pathContains, StringComparison.Ordinal)).Sum(c => c.Value);

    public void Record(Uri uri) => _calls.AddOrUpdate(uri.AbsolutePath, 1, (_, n) => n + 1);
}

/// <summary>Receives tenant webhooks; the response status can be scripted.</summary>
public sealed class WebhookReceiver : HttpMessageHandler
{
    private readonly ConcurrentQueue<(HttpRequestMessage Request, string Body)> _received = new();

    public HttpStatusCode Respond { get; set; } = HttpStatusCode.OK;

    public IReadOnlyList<(HttpRequestMessage Request, string Body)> Received => _received.ToArray();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = await request.Content!.ReadAsStringAsync(cancellationToken);
        _received.Enqueue((request, body));
        return new HttpResponseMessage(Respond);
    }

    protected override void Dispose(bool disposing)
    {
    }
}

/// <summary>
/// One worker instance (its own service provider, connections and HttpClients) wired to the shared
/// PostgreSQL container and the in-memory mock providers. Several can run side by side.
/// </summary>
public sealed class WorkerHarness : IAsyncDisposable
{
    private readonly ServiceProvider _services;

    public WorkerHarness(ApiTestEnvironment env, ProviderCallCounter counter, WebhookReceiver webhooks, IDictionary<string, string?>? overrides = null)
    {
        ArgumentNullException.ThrowIfNull(env);

        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["ConnectionStrings:Postgres"] = env.ConnectionString,
            ["Redis:ConnectionString"] = env.RedisConnectionString,
            ["GatewayIntegration:MockPayA:BaseAddress"] = "http://localhost/mockpay-a/",
            ["GatewayIntegration:MockPayB:BaseAddress"] = "http://localhost/mockpay-b/",
            ["Worker:RunLoops"] = "false",
            ["Worker:Poller:PendingAge"] = "00:00:00",
            ["Worker:Expiry:PendingAge"] = "00:00:00",
            ["Worker:Reconciliation:SettleTime"] = "00:00:00",
            ["Worker:Outbox:BaseDelay"] = "00:00:00.001",
        };
        foreach (var (key, value) in overrides ?? new Dictionary<string, string?>())
        {
            settings[key] = value;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPlatformWorker(configuration);
        services.AddHttpClient<MockPayAApiClient>().ConfigurePrimaryHttpMessageHandler(() => new CountingHandler(env.Mock.Server.CreateHandler(), counter));
        services.AddHttpClient<MockPayBApiClient>().ConfigurePrimaryHttpMessageHandler(() => new CountingHandler(env.Mock.Server.CreateHandler(), counter));
        services.AddHttpClient(OutboxDispatcher.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => webhooks);
        _services = services.BuildServiceProvider();
    }

    public PendingStatusPoller Poller => _services.GetRequiredService<PendingStatusPoller>();

    public ExpiryJob Expiry => _services.GetRequiredService<ExpiryJob>();

    public ReconciliationJob Reconciliation => _services.GetRequiredService<ReconciliationJob>();

    public OutboxDispatcher Outbox => _services.GetRequiredService<OutboxDispatcher>();

    public DashboardRefreshJob Dashboard => _services.GetRequiredService<DashboardRefreshJob>();

    public ValueTask DisposeAsync() => _services.DisposeAsync();

    private sealed class CountingHandler(HttpMessageHandler inner, ProviderCallCounter counter) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            counter.Record(request.RequestUri!);
            return base.SendAsync(request, cancellationToken);
        }
    }
}
