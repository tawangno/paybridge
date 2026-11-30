using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Platform.Core.Observability;

public static class ObservabilityExtensions
{
    /// <summary>
    /// OpenTelemetry metrics and traces (PayBridge, Npgsql, ASP.NET Core, HttpClient), exported over OTLP only
    /// when <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> is set; the correlation-id header on every outgoing HTTP call;
    /// and the Postgres/Redis readiness checks.
    /// </summary>
    public static IServiceCollection AddPlatformObservability(this IServiceCollection services, IConfiguration configuration, string serviceName)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var telemetry = services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService(serviceName))
            .WithMetrics(m => m
                .AddMeter(PlatformTelemetry.MeterName)
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation())
            .WithTracing(t => t
                .AddSource(PlatformTelemetry.CacheSourceName, "Npgsql")
                .AddAspNetCoreInstrumentation(o => o.Filter = http => !http.Request.Path.StartsWithSegments("/health", StringComparison.Ordinal))
                .AddHttpClientInstrumentation());
        if (!string.IsNullOrWhiteSpace(configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
        {
            telemetry.UseOtlpExporter();
        }

        services.AddTransient<CorrelationIdHandler>();
        services.ConfigureHttpClientDefaults(b => b.AddHttpMessageHandler<CorrelationIdHandler>());

        services.AddHealthChecks()
            .AddCheck<PostgresHealthCheck>("postgres", HealthStatus.Unhealthy, [HealthEndpoints.ReadyTag], TimeSpan.FromSeconds(5))
            .AddCheck<RedisHealthCheck>("redis", HealthStatus.Degraded, [HealthEndpoints.ReadyTag], TimeSpan.FromSeconds(2));
        return services;
    }

    /// <summary>Records provider latency for a typed provider client (by its HttpClient name).</summary>
    public static IServiceCollection AddProviderMetrics<TClient>(this IServiceCollection services, string provider)
    {
        services.AddHttpClient(typeof(TClient).Name).AddHttpMessageHandler(() => new ProviderMetricsHandler(provider));
        return services;
    }

    /// <summary>Correlation id for every request; put it first so all later logs carry it.</summary>
    public static IApplicationBuilder UseCorrelationId(this IApplicationBuilder app) => app.UseMiddleware<CorrelationIdMiddleware>();
}
