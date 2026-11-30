using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Platform.Core.Cache;
using Platform.Core.Data;
using StackExchange.Redis;

namespace Platform.Core.Observability;

/// <summary>PostgreSQL reachable through the read-only connection.</summary>
public sealed class PostgresHealthCheck(IDbContextFactory<AppReadOnlyDbContext> contexts) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        return await db.Database.CanConnectAsync(cancellationToken)
            ? HealthCheckResult.Healthy()
            : new HealthCheckResult(context?.Registration.FailureStatus ?? HealthStatus.Unhealthy, "Cannot connect to PostgreSQL.");
    }
}

/// <summary>
/// Redis (config domain) answers a PING. Registered with failure status Degraded: requests fall back to the
/// database when Redis is down, so the instance should keep receiving traffic.
/// </summary>
public sealed class RedisHealthCheck(RedisConnectionRegistry redis) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (!redis.IsConfigured(RedisDomain.Config))
        {
            return HealthCheckResult.Healthy("Redis is not configured; the database is used directly.");
        }

        try
        {
            if (await redis.GetWriterAsync(RedisDomain.Config) is { } db)
            {
                await db.PingAsync();
                return HealthCheckResult.Healthy();
            }
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            // Not passed on: exception messages can contain endpoints.
        }

        return new HealthCheckResult(context?.Registration.FailureStatus ?? HealthStatus.Degraded, "Redis is unreachable; serving from the database.");
    }
}

public static class HealthEndpoints
{
    public const string ReadyTag = "ready";

    /// <summary>
    /// <c>/health/live</c>: the process answers (no dependencies checked). <c>/health/ready</c>: Postgres and
    /// Redis; Unhealthy (503) only when Postgres is down. Both are anonymous and return status names only.
    /// </summary>
    public static IEndpointRouteBuilder MapPlatformHealthChecks(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false, ResponseWriter = WriteAsync })
            .AllowAnonymous();
        endpoints.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = r => r.Tags.Contains(ReadyTag), ResponseWriter = WriteAsync })
            .AllowAnonymous();
        return endpoints;
    }

    private static Task WriteAsync(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json";
        return JsonSerializer.SerializeAsync(context.Response.Body, new
        {
            status = report.Status.ToString(),
            checks = report.Entries.ToDictionary(e => e.Key, e => new { status = e.Value.Status.ToString(), description = e.Value.Description }),
        });
    }
}
