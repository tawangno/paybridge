using Microsoft.Extensions.Options;
using Platform.Core.Services;

namespace Platform.Worker.Jobs;

/// <summary>Every minute: payments Pending for 5+ minutes are queried at the provider and updated idempotently.</summary>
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
        var batch = await claims.ClaimPendingPaymentsAsync(Settings.PendingAge, Settings.BatchSize, Settings.Lease, cancellationToken);
        var changed = 0;

        foreach (var payment in batch)
        {
            var update = ProviderQueries.ToUpdate(await queries.QueryAsync(payment, cancellationToken));
            if (update is null)
            {
                continue; // unknown, not found or provider unavailable: try again after the lease
            }

            var result = await transactions.ApplyAsync(MoneyKind.Payment, payment.TenantId, payment.Reference, update, cancellationToken);
            if (result.Outcome == ApplyOutcome.Changed)
            {
                changed++;
            }
        }

        if (batch.Count > 0)
        {
            LogRun(logger, batch.Count, changed);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Poller checked {Checked} pending payments, {Changed} changed")]
    private static partial void LogRun(ILogger logger, int @checked, int changed);
}
