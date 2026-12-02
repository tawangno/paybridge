using Microsoft.EntityFrameworkCore;
using Platform.Core.Data;
using Platform.Core.Entities;

namespace Platform.Core.Services;

/// <summary>The tenant a support key acts for, and what the key was issued for.</summary>
public sealed record SupportKeyOwner(Guid TenantId, string TenantName, SupportKeyPurpose Purpose = SupportKeyPurpose.Manual);

/// <summary>
/// Read-only support keys: one active key per tenant and purpose. Issuing a key revokes the previous key of the
/// same purpose only, so the manual key and the AI support chat's key never affect each other.
/// </summary>
public sealed class SupportKeyService(
    IDbContextFactory<AppDbContext> writeContexts,
    IDbContextFactory<AppReadOnlyDbContext> readContexts,
    TimeProvider clock)
{
    /// <summary>Issues a new manual key (returned once; only its hash is stored) and revokes the previous manual key.</summary>
    public Task<string> IssueAsync(Guid tenantId, CancellationToken cancellationToken, string? key = null) =>
        IssueAsync(tenantId, SupportKeyPurpose.Manual, cancellationToken, key);

    /// <summary>Issues a new key for <paramref name="purpose"/> (returned once) and revokes the previous one of that purpose.</summary>
    public async Task<string> IssueAsync(Guid tenantId, SupportKeyPurpose purpose, CancellationToken cancellationToken, string? key = null)
    {
        if (!Enum.IsDefined(purpose))
        {
            throw new ArgumentOutOfRangeException(nameof(purpose));
        }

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
            await db.SupportApiKeys.Where(k => k.TenantId == tenantId && k.Purpose == purpose && k.IsActive)
                .ExecuteUpdateAsync(s => s.SetProperty(k => k.IsActive, false), cancellationToken);
            db.SupportApiKeys.Add(new SupportApiKey { TenantId = tenantId, Purpose = purpose, KeyHash = hash, CreatedAt = clock.GetUtcNow() });
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        });
        return key;
    }

    /// <summary>
    /// Revokes the tenant's active key of <paramref name="purpose"/>; with <paramref name="key"/>, only if it is that
    /// exact key (so a late rollback cannot revoke a newer key). Returns whether a key was revoked. Safe to repeat.
    /// </summary>
    public async Task<bool> RevokeAsync(Guid tenantId, SupportKeyPurpose purpose, CancellationToken cancellationToken, string? key = null)
    {
        await using var db = await writeContexts.CreateDbContextAsync(cancellationToken);
        var query = db.SupportApiKeys.Where(k => k.TenantId == tenantId && k.Purpose == purpose && k.IsActive);
        if (key is not null)
        {
            var hash = ApiKeys.Hash(key);
            query = query.Where(k => k.KeyHash == hash);
        }

        return await query.ExecuteUpdateAsync(s => s.SetProperty(k => k.IsActive, false), cancellationToken) > 0;
    }

    /// <summary>Whether the tenant has an active key of <paramref name="purpose"/>.</summary>
    public async Task<bool> HasActiveAsync(Guid tenantId, SupportKeyPurpose purpose, CancellationToken cancellationToken)
    {
        await using var db = await readContexts.CreateDbContextAsync(cancellationToken);
        return await db.SupportApiKeys.AnyAsync(k => k.TenantId == tenantId && k.Purpose == purpose && k.IsActive, cancellationToken);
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
            .Join(db.Tenants.Where(t => t.IsActive), k => k.TenantId, t => t.Id, (k, t) => new SupportKeyOwner(t.Id, t.Name, k.Purpose))
            .SingleOrDefaultAsync(cancellationToken);
    }
}
