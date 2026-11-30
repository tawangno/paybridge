using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platform.Core.Data;
using Platform.Core.Entities;

namespace Platform.Core.Services;

public enum IdempotencyDecision
{
    /// <summary>First time this key is seen: process the request.</summary>
    New,

    /// <summary>Same key, same body, finished: return the stored response.</summary>
    Replay,

    /// <summary>Same key, different body: 422.</summary>
    Mismatch,

    /// <summary>Same key, same body, first request still running: 409, retry later.</summary>
    InProgress,
}

/// <summary>Pure decision logic, separated from storage so every case is unit-testable.</summary>
public static class IdempotencyEvaluator
{
    public const int MaxKeyLength = 128;

    public static IdempotencyDecision Evaluate(IdempotencyRecord? existing, string requestHash)
    {
        if (existing is null)
        {
            return IdempotencyDecision.New;
        }

        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(existing.RequestHash), Encoding.ASCII.GetBytes(requestHash)))
        {
            return IdempotencyDecision.Mismatch;
        }

        return existing.ResponseJson is null ? IdempotencyDecision.InProgress : IdempotencyDecision.Replay;
    }

    public static bool IsValidKey(string? key) =>
        !string.IsNullOrWhiteSpace(key) && key.Length <= MaxKeyLength && key.All(c => c is > ' ' and < '\u007f');

    /// <summary>Hash of the operation plus the normalised request, so a key cannot be replayed on another endpoint.</summary>
    public static string HashRequest(string operation, string normalizedBody) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(operation + "\n" + normalizedBody)));
}

public sealed record IdempotencyBegin(IdempotencyDecision Decision, IdempotencyRecord? Record);

/// <summary>Database side of idempotency. The (TenantId, Key) primary key makes the first writer win.</summary>
public sealed class IdempotencyStore(IDbContextFactory<AppDbContext> contexts, TimeProvider clock)
{
    public async Task<IdempotencyBegin> BeginAsync(Guid tenantId, string key, string requestHash, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        var existing = await db.IdempotencyRecords.AsNoTracking()
            .SingleOrDefaultAsync(r => r.TenantId == tenantId && r.Key == key, cancellationToken);

        var decision = IdempotencyEvaluator.Evaluate(existing, requestHash);
        if (decision != IdempotencyDecision.New)
        {
            return new IdempotencyBegin(decision, existing);
        }

        db.IdempotencyRecords.Add(new IdempotencyRecord
        {
            TenantId = tenantId,
            Key = key,
            RequestHash = requestHash,
            CreatedAt = clock.GetUtcNow(),
        });

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return new IdempotencyBegin(IdempotencyDecision.New, null);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Lost the race to a concurrent request with the same key: evaluate against the winner.
            await using var again = await contexts.CreateDbContextAsync(cancellationToken);
            var winner = await again.IdempotencyRecords.AsNoTracking()
                .SingleAsync(r => r.TenantId == tenantId && r.Key == key, cancellationToken);
            return new IdempotencyBegin(IdempotencyEvaluator.Evaluate(winner, requestHash), winner);
        }
    }

    public async Task CompleteAsync(Guid tenantId, string key, int statusCode, string responseJson, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        await db.IdempotencyRecords
            .Where(r => r.TenantId == tenantId && r.Key == key)
            .ExecuteUpdateAsync(
                s => s.SetProperty(r => r.ResponseJson, responseJson).SetProperty(r => r.ResponseStatusCode, statusCode),
                cancellationToken);
    }

    /// <summary>Releases a key whose request failed before producing a storable response.</summary>
    public async Task AbandonAsync(Guid tenantId, string key, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        await db.IdempotencyRecords
            .Where(r => r.TenantId == tenantId && r.Key == key && r.ResponseJson == null)
            .ExecuteDeleteAsync(cancellationToken);
    }
}
