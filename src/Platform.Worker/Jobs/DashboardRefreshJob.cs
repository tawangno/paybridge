using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Platform.Core.Data;
using Platform.Core.Services;

namespace Platform.Worker.Jobs;

/// <summary>Refreshes the <c>daily_payment_summary</c> materialized view (default every 5 minutes) on one instance.</summary>
public sealed class DashboardRefreshJob(
    WorkClaims claims,
    IDbContextFactory<AppDbContext> contexts,
    IOptions<WorkerOptions> options,
    TimeProvider clock,
    ILogger<DashboardRefreshJob> logger) : PeriodicJob(options, clock, logger)
{
    public const long AdvisoryLockKey = 0x50_42_44_41_53_48; // "PBDASH"

    protected override TimeSpan Interval => Options.Dashboard.Interval;

    public override Task RunOnceAsync(CancellationToken cancellationToken) =>
        claims.RunExclusiveAsync(AdvisoryLockKey, async ct =>
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            // CONCURRENTLY keeps the view readable while it refreshes (needs the unique index from the migration).
            await db.Database.ExecuteSqlRawAsync("REFRESH MATERIALIZED VIEW CONCURRENTLY daily_payment_summary", ct);
        }, cancellationToken);
}
