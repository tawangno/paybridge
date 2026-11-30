using System.Diagnostics;
using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.JSInterop;
using Platform.Core.Observability;

namespace PayBridge.Bench;

/// <param name="Body">One run; receives the run number.</param>
/// <param name="Before">Untimed preparation before each run.</param>
internal sealed record Scenario(string Name, string Description, Func<int, Task> Body, Func<Task>? Before = null);

internal sealed record Result(
    string Name, string Description, double Total, double Db, long DbCommands, double Cache, long CacheCalls, double Other, double MinTotal, double MaxTotal);

internal sealed record Sample(double Total, double Db, long DbCommands, double Cache, long CacheCalls);

internal static class Runner
{
    public static async Task<Result> RunAsync(Scenario scenario, SpanCollector spans, int runs)
    {
        var samples = new List<Sample>();
        for (var run = 0; run <= runs; run++)
        {
            if (scenario.Before is not null)
            {
                await scenario.Before();
            }

            spans.Reset();
            var watch = Stopwatch.StartNew();
            await scenario.Body(run);
            watch.Stop();
            var (db, dbCount, cache, cacheCount) = spans.Snapshot();
            if (run > 0)
            {
                samples.Add(new Sample(watch.Elapsed.TotalMilliseconds, db, dbCount, cache, cacheCount));
            }
        }

        // Median of each column independently; command/call counts are deterministic per scenario.
        var total = Median(samples.Select(s => s.Total));
        var dbMs = Median(samples.Select(s => s.Db));
        var cacheMs = Median(samples.Select(s => s.Cache));
        return new Result(
            scenario.Name,
            scenario.Description,
            total,
            dbMs,
            (long)Median(samples.Select(s => (double)s.DbCommands)),
            cacheMs,
            (long)Median(samples.Select(s => (double)s.CacheCalls)),
            Math.Max(0, Median(samples.Select(s => s.Total - s.Db - s.Cache))),
            samples.Min(s => s.Total),
            samples.Max(s => s.Total));
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return sorted.Length % 2 == 1 ? sorted[sorted.Length / 2] : (sorted[(sorted.Length / 2) - 1] + sorted[sorted.Length / 2]) / 2;
    }
}

/// <summary>Sums the duration of Npgsql (database) and PayBridge.Cache (Redis) spans.</summary>
internal sealed class SpanCollector : IDisposable
{
    private readonly ActivityListener _listener;
    private readonly Lock _gate = new();
    private double _db;
    private long _dbCount;
    private double _cache;
    private long _cacheCount;

    public SpanCollector()
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name is "Npgsql" || s.Name == PlatformTelemetry.CacheSourceName,
            Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = Stopped,
        };
        ActivitySource.AddActivityListener(_listener);
    }

    public void Reset()
    {
        lock (_gate)
        {
            (_db, _dbCount, _cache, _cacheCount) = (0, 0, 0, 0);
        }
    }

    public (double Db, long DbCount, double Cache, long CacheCount) Snapshot()
    {
        lock (_gate)
        {
            return (_db, _dbCount, _cache, _cacheCount);
        }
    }

    public void Dispose() => _listener.Dispose();

    private void Stopped(Activity activity)
    {
        lock (_gate)
        {
            if (activity.Source.Name == "Npgsql")
            {
                // Npgsql also emits a span per physical connection open; count commands only.
                if (activity.GetTagItem("db.statement") is not null || activity.GetTagItem("db.query.text") is not null)
                {
                    _dbCount++;
                }

                _db += activity.Duration.TotalMilliseconds;
            }
            else
            {
                _cache += activity.Duration.TotalMilliseconds;
                _cacheCount++;
            }
        }
    }
}

internal sealed class FixedAuthenticationStateProvider(ClaimsPrincipal user) : AuthenticationStateProvider
{
    public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(user));
}

internal sealed class BenchNavigationManager : NavigationManager
{
    public BenchNavigationManager() => Initialize("http://localhost/", "http://localhost/payments");
}

/// <summary>Static rendering never calls JS; anything that tries is a benchmark bug.</summary>
internal sealed class NoJsRuntime : IJSRuntime
{
    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
        throw new InvalidOperationException($"JS call during static render: {identifier}");

    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
        throw new InvalidOperationException($"JS call during static render: {identifier}");
}
