namespace Platform.Worker;

/// <summary>Section <c>Worker</c>. Defaults follow the spec.</summary>
public sealed class WorkerOptions
{
    /// <summary>When false, jobs are registered but their loops do not run (tests call RunOnceAsync directly).</summary>
    public bool RunLoops { get; set; } = true;

    public PollerOptions Poller { get; set; } = new();

    public ExpiryOptions Expiry { get; set; } = new();

    public ReconciliationOptions Reconciliation { get; set; } = new();

    public OutboxOptions Outbox { get; set; } = new();

    public DashboardOptions Dashboard { get; set; } = new();
}

public sealed class DashboardOptions
{
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(5);
}

public sealed class PollerOptions
{
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>Only payments Pending for at least this long are polled.</summary>
    public TimeSpan PendingAge { get; set; } = TimeSpan.FromMinutes(5);

    public int BatchSize { get; set; } = 50;

    /// <summary>How long a claimed row is hidden from other workers.</summary>
    public TimeSpan Lease { get; set; } = TimeSpan.FromMinutes(1);
}

public sealed class ExpiryOptions
{
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>Pending for at least this long and unknown to the provider → Expired.</summary>
    public TimeSpan PendingAge { get; set; } = TimeSpan.FromMinutes(30);

    public int BatchSize { get; set; } = 50;

    public TimeSpan Lease { get; set; } = TimeSpan.FromMinutes(1);
}

public sealed class ReconciliationOptions
{
    public TimeSpan Interval { get; set; } = TimeSpan.FromDays(1);

    /// <summary>Payments created within this window before the run are compared.</summary>
    public TimeSpan Lookback { get; set; } = TimeSpan.FromDays(1);

    /// <summary>Payments younger than this are skipped (callbacks may still be in flight).</summary>
    public TimeSpan SettleTime { get; set; } = TimeSpan.FromMinutes(5);
}

public sealed class OutboxOptions
{
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(5);

    public int BatchSize { get; set; } = 50;

    public TimeSpan Lease { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>Backoff base: attempt n waits BaseDelay × 2^(n-1).</summary>
    public TimeSpan BaseDelay { get; set; } = TimeSpan.FromSeconds(30);

    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(10);
}
