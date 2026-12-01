using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Platform.Core.Cache;

/// <summary>
/// Fills the tenant config cache once at startup (<c>Redis:WarmOnStartup</c>). It runs in the background, so
/// the host starts serving immediately; requests that arrive first simply fall back to cache-aside. Failures
/// are logged and never stop the host.
/// </summary>
public sealed partial class CacheWarmupService(
    TenantConfigCache cache,
    IOptions<RedisOptions> options,
    ILogger<CacheWarmupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.WarmOnStartup)
        {
            return;
        }

        var started = Stopwatch.GetTimestamp();
        try
        {
            var count = await cache.WarmAsync(stoppingToken);
            LogWarmed(logger, count, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host shutting down.
        }
#pragma warning disable CA1031 // Warming is an optimisation: any failure is logged and the host keeps running.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFailed(logger, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Tenant config cache warmed: {Count} tenants in {ElapsedMs:0} ms")]
    private static partial void LogWarmed(ILogger logger, int count, double elapsedMs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Tenant config cache warm-up failed; requests fall back to cache-aside")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
