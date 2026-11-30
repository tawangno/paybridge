using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platform.Core.Data;
using Platform.Core.Entities;

namespace Platform.Core.Services;

/// <summary>A leased payment or payout (<see cref="Kind"/>) to check at its provider.</summary>
public sealed record ClaimedPayment(
    Guid Id, Guid TenantId, string Reference, string Provider, decimal Amount, string Currency, DateTimeOffset CreatedAt,
    MoneyKind Kind = MoneyKind.Payment);

/// <summary>
/// Hands out work to competing workers. Rows are selected with <c>FOR UPDATE SKIP LOCKED</c> and leased by
/// moving a timestamp forward inside the same short transaction, so the slow provider/webhook call happens
/// without holding a lock and no two workers process the same row at the same time.
/// </summary>
public sealed class WorkClaims(IDbContextFactory<AppDbContext> contexts, TimeProvider clock)
{
    public Task<IReadOnlyList<ClaimedPayment>> ClaimPendingPaymentsAsync(
        TimeSpan minimumAge, int batchSize, TimeSpan lease, CancellationToken cancellationToken) =>
        ClaimPendingAsync(MoneyKind.Payment, minimumAge, batchSize, lease, cancellationToken);

    /// <summary>Leases payments or payouts that have been Pending for at least <paramref name="minimumAge"/>.</summary>
    public async Task<IReadOnlyList<ClaimedPayment>> ClaimPendingAsync(
        MoneyKind kind, TimeSpan minimumAge, int batchSize, TimeSpan lease, CancellationToken cancellationToken)
    {
        // Same query for both tables; table names cannot be parameters, hence two literal statements.
        List<MoneyTransaction> rows = kind == MoneyKind.Payment
            ? [.. await ClaimAsync(
                (db, now) => db.Payments.FromSql($"""
                    SELECT *, xmin FROM payments
                    WHERE "Status" = 'Pending'
                      AND "CreatedAt" <= {now - minimumAge}
                      AND ("NextCheckAt" IS NULL OR "NextCheckAt" <= {now})
                    ORDER BY "CreatedAt"
                    LIMIT {batchSize}
                    FOR UPDATE SKIP LOCKED
                    """),
                (row, now) => row.NextCheckAt = now + lease,
                cancellationToken)]
            : [.. await ClaimAsync(
                (db, now) => db.Payouts.FromSql($"""
                    SELECT *, xmin FROM payouts
                    WHERE "Status" = 'Pending'
                      AND "CreatedAt" <= {now - minimumAge}
                      AND ("NextCheckAt" IS NULL OR "NextCheckAt" <= {now})
                    ORDER BY "CreatedAt"
                    LIMIT {batchSize}
                    FOR UPDATE SKIP LOCKED
                    """),
                (row, now) => row.NextCheckAt = now + lease,
                cancellationToken)];

        return rows.Select(p => new ClaimedPayment(p.Id, p.TenantId, p.Reference, p.Provider, p.Amount, p.Currency, p.CreatedAt, kind)).ToList();
    }

    public Task<List<OutboxMessage>> ClaimOutboxAsync(int batchSize, TimeSpan lease, CancellationToken cancellationToken) =>
        ClaimAsync(
            (db, now) => db.OutboxMessages.FromSql($"""
                SELECT * FROM outbox_messages
                WHERE "Status" = 'Pending' AND "NextAttemptAt" <= {now}
                ORDER BY "NextAttemptAt"
                LIMIT {batchSize}
                FOR UPDATE SKIP LOCKED
                """),
            (row, now) => row.NextAttemptAt = now + lease,
            cancellationToken);

    public async Task MarkSentAsync(Guid messageId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        await db.OutboxMessages.Where(m => m.Id == messageId).ExecuteUpdateAsync(
            s => s.SetProperty(m => m.Status, OutboxStatus.Sent)
                .SetProperty(m => m.SentAt, now)
                .SetProperty(m => m.Attempts, m => m.Attempts + 1)
                .SetProperty(m => m.LastError, (string?)null),
            cancellationToken);
    }

    /// <summary>Records a failed attempt; after <see cref="OutboxMessage.MaxAttempts"/> the message is Dead.</summary>
    public async Task<OutboxStatus> MarkFailedAsync(Guid messageId, int attemptsSoFar, string error, TimeSpan baseDelay, CancellationToken cancellationToken)
    {
        var attempts = attemptsSoFar + 1;
        var status = attempts >= OutboxMessage.MaxAttempts ? OutboxStatus.Dead : OutboxStatus.Pending;
        var next = clock.GetUtcNow() + Webhooks.Backoff(baseDelay, attempts);
        var truncated = error.Length <= 500 ? error : error[..500];

        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        await db.OutboxMessages.Where(m => m.Id == messageId).ExecuteUpdateAsync(
            s => s.SetProperty(m => m.Status, status)
                .SetProperty(m => m.Attempts, attempts)
                .SetProperty(m => m.NextAttemptAt, next)
                .SetProperty(m => m.LastError, truncated),
            cancellationToken);
        return status;
    }

    /// <summary>
    /// Runs <paramref name="work"/> only if this process obtains the PostgreSQL session advisory lock
    /// <paramref name="lockKey"/>; returns false when another instance holds it.
    /// </summary>
    public async Task<bool> RunExclusiveAsync(long lockKey, Func<CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);

        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await connection.OpenAsync(cancellationToken);

        await using (var acquire = new NpgsqlCommand("SELECT pg_try_advisory_lock(@key)", connection))
        {
            acquire.Parameters.AddWithValue("key", lockKey);
            if (await acquire.ExecuteScalarAsync(cancellationToken) is not true)
            {
                return false;
            }
        }

        try
        {
            await work(cancellationToken);
            return true;
        }
        finally
        {
            await using var release = new NpgsqlCommand("SELECT pg_advisory_unlock(@key)", connection);
            release.Parameters.AddWithValue("key", lockKey);
            await release.ExecuteScalarAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// Select-with-lock, lease, commit — run as one retriable unit through the execution strategy
    /// (required for user transactions when retry-on-failure is enabled).
    /// </summary>
    private async Task<List<T>> ClaimAsync<T>(
        Func<AppDbContext, DateTimeOffset, IQueryable<T>> select,
        Action<T, DateTimeOffset> lease,
        CancellationToken cancellationToken)
        where T : class
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        var strategy = db.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async ct =>
        {
            db.ChangeTracker.Clear();
            var now = clock.GetUtcNow();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var rows = await select(db, now).ToListAsync(ct);
            foreach (var row in rows)
            {
                lease(row, now);
            }

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return rows;
        }, cancellationToken);
    }
}
