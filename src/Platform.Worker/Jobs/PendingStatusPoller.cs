using Microsoft.Extensions.Options;
using Platform.Core.Services;

namespace Platform.Worker.Jobs;

/// <summary>Every minute: payments and payouts Pending for 5+ minutes are queried at the provider and updated idempotently.</summary>
public sealed partial class PendingStatusPoller(
    WorkClaims claims,
    ProviderQueries queries,
    TransactionService transactions,
    IOptions<WorkerOptions> options,
    TimeProvider clock,
    ILogger<PendingStatusPoller> logger) : PeriodicJob(options, clock, logger)
{
    private PollerOptions Settings => Options.Poller;

    protected override TimeSpan Interval => Settings.Interval;

    public override async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        foreach (var kind in (MoneyKind[])[MoneyKind.Payment, MoneyKind.Payout])
        {
            var batch = await claims.ClaimPendingAsync(kind, Settings.PendingAge, Settings.BatchSize, Settings.Lease, cancellationToken);
            var changed = 0;

            foreach (var item in batch)
            {
                var update = ProviderQueries.ToUpdate(await queries.QueryAsync(item, cancellationToken));
                if (update is null)
                {
                    continue; // unknown, not found or provider unavailable: try again after the lease
                }

                var result = await transactions.ApplyAsync(kind, item.TenantId, item.Reference, update, cancellationToken);
                if (result.Outcome == ApplyOutcome.Changed)
                {
                    changed++;
                }
            }

            if (batch.Count > 0)
            {
                LogRun(logger, batch.Count, kind, changed);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Poller checked {Checked} pending {Kind} rows, {Changed} changed")]
    private static partial void LogRun(ILogger logger, int @checked, MoneyKind kind, int changed);
}
