using System.Diagnostics;

namespace Platform.Core;

/// <summary>
/// Activity sources (the .NET OpenTelemetry tracing API). Database spans come from Npgsql's own
/// <c>Npgsql</c> source; this adds spans around every Redis round trip so cache time can be told apart.
/// </summary>
public static class PlatformTelemetry
{
    public const string CacheSourceName = "PayBridge.Cache";

    public static readonly ActivitySource Cache = new(CacheSourceName);

    /// <summary>Starts a span for one Redis round trip (null when nobody listens).</summary>
    public static Activity? StartRedis(string operation, int keys = 1)
    {
        var activity = Cache.StartActivity("redis " + operation, ActivityKind.Client);
        activity?.SetTag("db.system", "redis");
        activity?.SetTag("db.operation", operation);
        activity?.SetTag("paybridge.redis.keys", keys);
        return activity;
    }
}
