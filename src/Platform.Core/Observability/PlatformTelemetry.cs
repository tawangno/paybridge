using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Platform.Core.Observability;

/// <summary>
/// Activity sources and metrics (the .NET OpenTelemetry API). Database spans come from Npgsql's own
/// <c>Npgsql</c> source; <see cref="Cache"/> adds a span around every Redis round trip so cache time can
/// be told apart.
/// </summary>
public static class PlatformTelemetry
{
    public const string CacheSourceName = "PayBridge.Cache";
    public const string MeterName = "PayBridge";

    public static readonly ActivitySource Cache = new(CacheSourceName);

    public static readonly Meter Meter = new(MeterName);

    /// <summary>Transactions entering a status. Tags: kind (payment/payout), provider, status.</summary>
    public static readonly Counter<long> TransactionStatus = Meter.CreateCounter<long>(
        "paybridge.transactions.status_changes", unit: "{transaction}", description: "Transactions entering a status.");

    /// <summary>Provider HTTP call latency. Tags: provider, http.request.method, outcome (status code, timeout, error).</summary>
    public static readonly Histogram<double> ProviderRequestDuration = Meter.CreateHistogram<double>(
        "paybridge.provider.request.duration", unit: "ms", description: "Latency of HTTP calls to payment providers.");

    /// <summary>Starts a span for one Redis round trip (null when nobody listens).</summary>
    public static Activity? StartRedis(string operation, int keys = 1)
    {
        var activity = Cache.StartActivity("redis " + operation, ActivityKind.Client);
        activity?.SetTag("db.system", "redis");
        activity?.SetTag("db.operation", operation);
        activity?.SetTag("paybridge.redis.keys", keys);
        return activity;
    }

    public static void RecordStatus(string kind, string provider, string status) =>
        TransactionStatus.Add(1, new TagList { { "kind", kind }, { "provider", provider }, { "status", status } });
}
