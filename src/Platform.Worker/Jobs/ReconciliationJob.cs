using Gateway.Integration.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Platform.Core.Data;
using Platform.Core.Entities;
using Platform.Core.Services;

namespace Platform.Worker.Jobs;

/// <summary>
/// Daily: compares each recent payment with the provider and stores every difference in
/// <c>reconciliation_results</c>. It reports only — it never changes payments. A PostgreSQL advisory lock
/// makes sure only one worker instance runs it at a time.
/// </summary>
public sealed partial class ReconciliationJob(
    WorkClaims claims,
    ProviderQueries queries,
    IDbContextFactory<AppReadOnlyDbContext> readContexts,
    IDbContextFactory<AppDbContext> writeContexts,
    IOptions<WorkerOptions> options,
    TimeProvider clock,
    ILogger<ReconciliationJob> logger) : PeriodicJob(options, clock, logger)
{
    public const long AdvisoryLockKey = 0x50_42_52_45_43_4F_4E; // "PBRECON"

    private ReconciliationOptions Settings => Options.Reconciliation;

    protected override TimeSpan Interval => Settings.Interval;

    /// <summary>Id of the last completed run, or null if another instance held the lock.</summary>
    public Guid? LastRunId { get; private set; }

    public override async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        LastRunId = null;
        await claims.RunExclusiveAsync(AdvisoryLockKey, RunAsync, cancellationToken);
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        var runId = Guid.CreateVersion7();
        var now = Clock.GetUtcNow();
        var from = now - Settings.Lookback;
        var to = now - Settings.SettleTime;

        List<Payment> payments;
        await using (var read = await readContexts.CreateDbContextAsync(cancellationToken))
        {
            payments = await read.Payments
                .Where(p => p.CreatedAt >= from && p.CreatedAt <= to)
                .OrderBy(p => p.CreatedAt)
                .ToListAsync(cancellationToken);
        }

        var results = new List<ReconciliationResult>();
        foreach (var payment in payments)
        {
            var claimed = new ClaimedPayment(payment.Id, payment.TenantId, payment.Reference, payment.Provider, payment.Amount, payment.Currency, payment.CreatedAt);
            var remote = await queries.QueryAsync(claimed, cancellationToken);
            if (Compare(payment, remote) is { } difference)
            {
                difference.RunId = runId;
                difference.RunAt = now;
                results.Add(difference);
            }
        }

        if (results.Count > 0)
        {
            await using var write = await writeContexts.CreateDbContextAsync(cancellationToken);
            write.ReconciliationResults.AddRange(results);
            await write.SaveChangesAsync(cancellationToken);
        }

        LastRunId = runId;
        LogRun(logger, runId, payments.Count, results.Count);
    }

    /// <summary>Returns a discrepancy row, or null when local and provider agree.</summary>
    internal static ReconciliationResult? Compare(Payment local, GatewayResult<ProviderTransaction>? remote)
    {
        ArgumentNullException.ThrowIfNull(local);

        ReconciliationResult Row(string discrepancy, string? providerStatus = null, decimal? providerAmount = null, string? detail = null) => new()
        {
            TenantId = local.TenantId,
            PaymentId = local.Id,
            Reference = local.Reference,
            Provider = local.Provider,
            Discrepancy = discrepancy,
            LocalStatus = local.Status.ToString(),
            LocalAmount = local.Amount,
            ProviderStatus = providerStatus,
            ProviderAmount = providerAmount,
            Detail = detail,
        };

        if (ProviderQueries.IsNotFound(remote))
        {
            // Failed/Expired locally and unknown remotely is consistent (the provider never accepted it).
            return local.Status is PaymentStatus.Failed or PaymentStatus.Expired ? null : Row("MISSING_AT_PROVIDER");
        }

        if (remote?.Data is not { } data || remote.Status is not (GatewayStatus.Success or GatewayStatus.AcceptedButIncomplete))
        {
            return Row("QUERY_FAILED", detail: remote is null ? "No provider or account configured." : $"{remote.Status} {remote.ErrorCode}");
        }

        if (data.Amount != local.Amount || data.Currency != local.Currency)
        {
            return Row("AMOUNT_MISMATCH", data.RawStatus, data.Amount);
        }

        var expected = data.Status switch
        {
            ProviderTransactionStatus.Succeeded => PaymentStatus.Succeeded,
            ProviderTransactionStatus.Failed => PaymentStatus.Failed,
            ProviderTransactionStatus.Pending => PaymentStatus.Pending,
            _ => (PaymentStatus?)null,
        };

        return expected == local.Status ? null : Row("STATUS_MISMATCH", data.RawStatus, data.Amount);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Reconciliation run {RunId}: {Checked} payments checked, {Differences} differences")]
    private static partial void LogRun(ILogger logger, Guid runId, int @checked, int differences);
}
