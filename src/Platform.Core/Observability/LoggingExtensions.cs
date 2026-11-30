using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using Serilog.Formatting.Compact;

namespace Platform.Core.Observability;

public static class LoggingExtensions
{
    private const string DevelopmentTemplate =
        "[{Timestamp:HH:mm:ss} {Level:u3}] {CorrelationId} {SourceContext}: {Message:lj}{NewLine}{Exception}";

    /// <summary>
    /// Serilog for every <c>ILogger</c>: levels from the <c>Serilog</c> configuration section, properties from
    /// logging scopes (the correlation id), readable text in Development and one JSON object per line
    /// elsewhere. Log messages never contain secrets or payloads: callers log identifiers and outcomes only.
    /// </summary>
    public static IServiceCollection AddPlatformLogging(this IServiceCollection services, IConfiguration configuration, string serviceName, bool development)
    {
        services.AddSerilog((provider, logger) =>
        {
            logger.ReadFrom.Configuration(configuration)
                .Enrich.FromLogContext()
                .Enrich.WithProperty("Service", serviceName);
            if (development)
            {
                logger.WriteTo.Console(outputTemplate: DevelopmentTemplate, formatProvider: System.Globalization.CultureInfo.InvariantCulture);
            }
            else
            {
                logger.WriteTo.Console(new RenderedCompactJsonFormatter());
            }
        });
        return services;
    }
}

/// <summary>Level for Serilog request logging: errors as Error, health probes hidden, the rest Information.</summary>
public static class RequestLogLevel
{
    public static Serilog.Events.LogEventLevel For(Microsoft.AspNetCore.Http.HttpContext context, double elapsedMs, Exception? exception)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (exception is not null || context.Response.StatusCode >= 500)
        {
            return Serilog.Events.LogEventLevel.Error;
        }

        return context.Request.Path.StartsWithSegments("/health", StringComparison.Ordinal)
            ? Serilog.Events.LogEventLevel.Verbose
            : Serilog.Events.LogEventLevel.Information;
    }
}
