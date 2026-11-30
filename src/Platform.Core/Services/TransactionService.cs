using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platform.Core.Data;
using Platform.Core.Entities;
using Platform.Core.Observability;

namespace Platform.Core.Services;

public enum MoneyKind
{
    Payment,
    Payout,
}

/// <summary>What the provider told us, already translated into platform terms.</summary>
/// <param name="TargetStatus">Desired status, or null/Pending when the outcome is not final yet.</param>
/// <param name="Amount">Amount the provider reports; checked against ours when present.</param>
public sealed record ProviderUpdate(
    PaymentStatus? TargetStatus,
    string? ProviderTxnId = null,
    decimal? Amount = null,
    string? Currency = null,
    string? FailureCode = null);

public enum ApplyOutcome
{
    NotFound,

    /// <summary>The status moved (and a ledger entry was written for Succeeded).</summary>
    Changed,

    /// <summary>Already in that final status: duplicate, nothing written.</summary>
    AlreadyApplied,

    /// <summary>Not final yet; at most the provider transaction id was recorded.</summary>
    NoChange,

    /// <summary>Amount, currency or provider transaction id disagree with ours: refused.</summary>
    Mismatch,

    /// <summary>Already final with a different status: refused, never overwritten.</summary>
    ConflictingFinalStatus,
}

public sealed record ApplyResult(ApplyOutcome Outcome, MoneyTransaction? Transaction);

public sealed class DuplicateReferenceException(string reference)
    : InvalidOperationException($"Reference '{reference}' already exists for this tenant.")
{
    public string Reference { get; } = reference;
}

/// <summary>Creates payments/payouts and applies provider results idempotently with optimistic concurrency.</summary>
public sealed class TransactionService(IDbContextFactory<AppDbContext> contexts, TimeProvider clock)
{
    private const int MaxAttempts = 5;

    /// <summary>
    /// Inserts the transaction (Created) and moves it to Pending before anything is sent, so a crash
    /// during the provider call leaves a Pending row the poller can recover.
    /// </summary>
    public async Task<MoneyTransaction> CreateAsync(
        MoneyKind kind, Guid tenantId, string reference, decimal amount, string currency, string provider, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        MoneyTransaction entity = kind == MoneyKind.Payment
            ? new Payment { Reference = reference, Currency = currency, Provider = provider }
            : new Payout { Reference = reference, Currency = currency, Provider = provider };
        entity.TenantId = tenantId;
        entity.Amount = amount;
        entity.CreatedAt = now;
        entity.UpdatedAt = now;

        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        db.Add(entity);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new DuplicateReferenceException(reference);
        }

        PaymentStateMachine.Transition(entity, PaymentStatus.Pending, clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        PlatformTelemetry.RecordStatus(KindTag(kind), provider, nameof(PaymentStatus.Pending));
        return entity;
    }

    /// <summary>
    /// Applies a provider result. Status change and ledger entry are saved in one transaction; concurrent
    /// writers are detected through xmin and the loser retries against fresh data.
    /// </summary>
    public async Task<ApplyResult> ApplyAsync(
        MoneyKind kind, Guid tenantId, string reference, ProviderUpdate update, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);

        for (var attempt = 1; ; attempt++)
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken);
            var entity = await Query(db, kind).SingleOrDefaultAsync(t => t.TenantId == tenantId && t.Reference == reference, cancellationToken);
            if (entity is null)
            {
                return new ApplyResult(ApplyOutcome.NotFound, null);
            }

            var webhooksEnabled = await db.Tenants.AnyAsync(t => t.Id == tenantId && t.WebhookUrl != null, cancellationToken);
            var outcome = Decide(db, kind, entity, update, webhooksEnabled);
            if (outcome is ApplyOutcome.Mismatch or ApplyOutcome.ConflictingFinalStatus or ApplyOutcome.AlreadyApplied ||
                (outcome == ApplyOutcome.NoChange && !db.ChangeTracker.HasChanges()))
            {
                return new ApplyResult(outcome, entity);
            }

            try
            {
                await db.SaveChangesAsync(cancellationToken);
                if (outcome == ApplyOutcome.Changed)
                {
                    PlatformTelemetry.RecordStatus(KindTag(kind), entity.Provider, entity.Status.ToString());
                }

                return new ApplyResult(outcome, entity);
            }
            catch (Exception ex) when (attempt < MaxAttempts && IsRetryable(ex))
            {
                // Someone else updated the row (or wrote the ledger entry) first: re-read and decide again.
            }
        }
    }

    private static string KindTag(MoneyKind kind) => kind == MoneyKind.Payment ? "payment" : "payout";

    private ApplyOutcome Decide(AppDbContext db, MoneyKind kind, MoneyTransaction entity, ProviderUpdate update, bool webhooksEnabled)
    {
        if ((update.Amount is { } amount && amount != entity.Amount) ||
            (update.Currency is { } currency && currency != entity.Currency) ||
            (update.ProviderTxnId is { } txn && entity.ProviderTxnId is not null && txn != entity.ProviderTxnId))
        {
            return ApplyOutcome.Mismatch;
        }

        var now = clock.GetUtcNow();
        if (update.ProviderTxnId is not null && entity.ProviderTxnId is null)
        {
            entity.ProviderTxnId = update.ProviderTxnId;
            entity.UpdatedAt = now;
        }

        if (update.TargetStatus is null or PaymentStatus.Pending or PaymentStatus.Created)
        {
            return ApplyOutcome.NoChange;
        }

        var target = update.TargetStatus.Value;
        if (PaymentStateMachine.IsFinal(entity.Status))
        {
            return entity.Status == target ? ApplyOutcome.AlreadyApplied : ApplyOutcome.ConflictingFinalStatus;
        }

        if (entity.Status == PaymentStatus.Created)
        {
            PaymentStateMachine.Transition(entity, PaymentStatus.Pending, now);
        }

        PaymentStateMachine.Transition(entity, target, now);

        if (target is PaymentStatus.Failed or PaymentStatus.Expired)
        {
            entity.FailureCode = update.FailureCode;
        }

        if (target == PaymentStatus.Succeeded)
        {
            db.LedgerEntries.Add(new LedgerEntry
            {
                TenantId = entity.TenantId,
                PaymentId = kind == MoneyKind.Payment ? entity.Id : null,
                PayoutId = kind == MoneyKind.Payout ? entity.Id : null,
                Amount = entity.Amount,
                Direction = kind == MoneyKind.Payment ? LedgerDirection.Credit : LedgerDirection.Debit,
                CreatedAt = now,
            });
        }

        // Outbox row joins the same SaveChanges (one transaction) as the status change it announces.
        if (webhooksEnabled)
        {
            db.OutboxMessages.Add(Webhooks.CreateMessage(kind, entity, now));
        }

        return ApplyOutcome.Changed;
    }

    private static IQueryable<MoneyTransaction> Query(AppDbContext db, MoneyKind kind) =>
        kind == MoneyKind.Payment ? db.Payments : db.Payouts;

    private static bool IsRetryable(Exception ex) =>
        ex is DbUpdateConcurrencyException ||
        (ex is DbUpdateException { InnerException: PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } });
}
