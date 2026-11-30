using Microsoft.Extensions.Options;
using Platform.Core.Entities;
using Platform.Core.Services;

namespace Platform.Worker.Jobs;

/// <summary>
/// Payments Pending for 30+ minutes: if the provider confirms it has no such reference they become Expired;
/// if the provider does know them, the provider's status is applied instead.
/// </summary>
public sealed partial class ExpiryJob(
    WorkClaims claims,
    ProviderQueries queries,
    TransactionService transactions,
    IOptions<WorkerOptions> options,
    TimeProvider clock,
    ILogger<ExpiryJob> logger) : PeriodicJob(options, clock, logger)
{
    public const string ExpiredCode = "EXPIRED_NOT_FOUND_AT_PROVIDER";

    private ExpiryOptions Settings => Options.Expiry;

    protected override TimeSpan Interval => Settings.Interval;

    public override async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        var batch = await claims.ClaimPendingPaymentsAsync(Settings.PendingAge, Settings.BatchSize, Settings.Lease, cancellationToken);
        var expired = 0;

        foreach (var payment in batch)
        {
            var result = await queries.QueryAsync(payment, cancellationToken);
            ProviderUpdate? update = ProviderQueries.IsNotFound(result)
                ? new ProviderUpdate(PaymentStatus.Expired, FailureCode: ExpiredCode)
                : ProviderQueries.ToUpdate(result);

            if (update is null)
            {
                continue; // provider unavailable: never expire on uncertainty
            }

            var applied = await transactions.ApplyAsync(MoneyKind.Payment, payment.TenantId, payment.Reference, update, cancellationToken);
            if (applied.Outcome == ApplyOutcome.Changed && update.TargetStatus == PaymentStatus.Expired)
            {
                expired++;
            }
        }

        if (expired > 0)
        {
            LogExpired(logger, expired);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Expiry job expired {Count} payments unknown to their provider")]
    private static partial void LogExpired(ILogger logger, int count);
}
