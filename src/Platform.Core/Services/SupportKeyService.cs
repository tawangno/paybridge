using Microsoft.EntityFrameworkCore;
using Platform.Core.Data;
using Platform.Core.Entities;

namespace Platform.Core.Services;

/// <summary>The tenant a support key acts for.</summary>
public sealed record SupportKeyOwner(Guid TenantId, string TenantName);

/// <summary>Read-only support keys: one active key per tenant; issuing a new one revokes the old.</summary>
public sealed class SupportKeyService(
    IDbContextFactory<AppDbContext> writeContexts,
    IDbContextFactory<AppReadOnlyDbContext> readContexts,
    TimeProvider clock)
{
    /// <summary>Issues a new key (returned once; only its hash is stored) and revokes the previous ones.</summary>
    public async Task<string> IssueAsync(Guid tenantId, CancellationToken cancellationToken, string? key = null)
    {
        key ??= ApiKeys.GenerateSupport();
        if (!key.StartsWith(ApiKeys.SupportPrefix, StringComparison.Ordinal))
        {
            throw new ArgumentException($"Support keys start with {ApiKeys.SupportPrefix}.", nameof(key));
        }

        var hash = ApiKeys.Hash(key);
        await using var db = await writeContexts.CreateDbContextAsync(cancellationToken);
        if (!await db.Tenants.AnyAsync(t => t.Id == tenantId, cancellationToken))
        {
            throw new ArgumentException("Unknown tenant.", nameof(tenantId));
        }

        // Revoke and insert atomically; the execution strategy retries the whole unit on transient failures.
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            await db.SupportApiKeys.Where(k => k.TenantId == tenantId && k.IsActive)
                .ExecuteUpdateAsync(s => s.SetProperty(k => k.IsActive, false), cancellationToken);
            db.SupportApiKeys.Add(new SupportApiKey { TenantId = tenantId, KeyHash = hash, CreatedAt = clock.GetUtcNow() });
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        });
        return key;
    }

    /// <summary>The owner of an active support key of an active tenant, or null.</summary>
    public async Task<SupportKeyOwner?> FindActiveAsync(string key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!key.StartsWith(ApiKeys.SupportPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        var hash = ApiKeys.Hash(key);
        await using var db = await readContexts.CreateDbContextAsync(cancellationToken);
        return await db.SupportApiKeys
            .Where(k => k.KeyHash == hash && k.IsActive)
            .Join(db.Tenants.Where(t => t.IsActive), k => k.TenantId, t => t.Id, (k, t) => new SupportKeyOwner(t.Id, t.Name))
            .SingleOrDefaultAsync(cancellationToken);
    }
}
