using Gateway.Integration;
using Gateway.Integration.Providers.MockPayA;
using Gateway.Integration.Providers.MockPayB;
using Platform.Core;
using Platform.Core.Observability;
using Platform.Worker.Jobs;

namespace Platform.Worker;

public static class ServiceCollectionExtensions
{
    /// <summary>Core, the integration module and all worker jobs (each job is also resolvable directly).</summary>
    public static IServiceCollection AddPlatformWorker(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddPlatformCore(configuration);
        services.AddPlatformObservability(configuration, "paybridge-worker");
        services.AddGatewayIntegration(o => configuration.GetSection("GatewayIntegration").Bind(o));
        services.AddProviderMetrics<MockPayAApiClient>(MockPayAApiClient.ProviderName);
        services.AddProviderMetrics<MockPayBApiClient>(MockPayBApiClient.ProviderName);
        services.Configure<WorkerOptions>(configuration.GetSection("Worker"));
        services.AddHttpClient(OutboxDispatcher.HttpClientName, c => c.Timeout = Timeout.InfiniteTimeSpan);

        services.AddSingleton<ProviderQueries>();
        AddJob<PendingStatusPoller>(services);
        AddJob<ExpiryJob>(services);
        AddJob<ReconciliationJob>(services);
        AddJob<OutboxDispatcher>(services);
        AddJob<DashboardRefreshJob>(services);

        return services;
    }

    private static void AddJob<TJob>(IServiceCollection services)
        where TJob : PeriodicJob
    {
        services.AddSingleton<TJob>();
        services.AddHostedService(sp => sp.GetRequiredService<TJob>());
    }
}
