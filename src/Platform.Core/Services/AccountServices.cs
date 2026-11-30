using Microsoft.EntityFrameworkCore;
using Platform.Core.Cache;
using Platform.Core.Data;
using Platform.Core.Entities;

namespace Platform.Core.Services;

/// <summary>A provider account with its secret decrypted for the duration of one operation.</summary>
public sealed record ResolvedProviderAccount(Guid TenantId, string Provider, string MerchantId, string Secret)
{
    public override string ToString() => $"ResolvedProviderAccount {{ TenantId = {TenantId}, Provider = {Provider}, MerchantId = {MerchantId}, Secret = *** }}";
}

/// <summary>Non-secret account fields, used for audit "old values".</summary>
public sealed record ProviderAccountState(string MerchantId, bool IsEnabled);

/// <summary>One account edit; a blank <see cref="NewSecret"/> keeps the stored secret.</summary>
public sealed record ProviderAccountChange(string Provider, string MerchantId, string? NewSecret, bool IsEnabled)
{
    public override string ToString() => $"ProviderAccountChange {{ Provider = {Provider}, MerchantId = {MerchantId}, IsEnabled = {IsEnabled}, NewSecret = *** }}";
}

/// <summary>Provider accounts: reads through <see cref="TenantConfigCache"/>, writes invalidate it after commit.</summary>
public sealed class ProviderAccountService(
    IDbContextFactory<AppDbContext> writeContexts,
    TenantConfigCache cache,
    SecretProtector protector)
{
    public async Task<ResolvedProviderAccount?> FindForTenantAsync(Guid tenantId, string provider, CancellationToken cancellationToken)
    {
        var config = await cache.GetAsync(tenantId, cancellationToken);
        return config?.Route(provider) is { IsEnabled: true } route ? Resolve(tenantId, route) : null;
    }

    public async Task<ResolvedProviderAccount?> FindByMerchantAsync(string provider, string merchantId, CancellationToken cancellationToken)
    {
        var config = await cache.GetByMerchantAsync(provider, merchantId, cancellationToken);
        return config?.Route(provider) is { IsEnabled: true } route ? Resolve(config.TenantId, route) : null;
    }

    /// <summary>Creates or updates the tenant's account for a provider; the secret is encrypted before storage.</summary>
    public async Task UpsertAsync(Guid tenantId, string provider, string merchantId, string secret, CancellationToken cancellationToken)
    {
        string? previousMerchant;
        await using (var db = await writeContexts.CreateDbContextAsync(cancellationToken))
        {
            var account = await db.ProviderAccounts.SingleOrDefaultAsync(a => a.TenantId == tenantId && a.Provider == provider, cancellationToken);
            previousMerchant = account?.MerchantId;
            if (account is null)
            {
                db.ProviderAccounts.Add(new ProviderAccount
                {
                    TenantId = tenantId,
                    Provider = provider,
                    MerchantId = merchantId,
                    EncryptedSecret = protector.Protect(secret),
                });
            }
            else
            {
                account.MerchantId = merchantId;
                account.EncryptedSecret = protector.Protect(secret);
                account.IsEnabled = true;
            }

            await db.SaveChangesAsync(cancellationToken);
        }

        await cache.InvalidateAsync(tenantId, MerchantKeys(provider, merchantId, previousMerchant));
    }

    /// <summary>
    /// Admin edit of several provider accounts of one tenant in one unit of work: one read, one batched
    /// write, one cache invalidation. A blank <see cref="ProviderAccountChange.NewSecret"/> keeps the stored
    /// secret (required only for a new account). Returns the previous state of each account, in order, for
    /// auditing (null where the account was created).
    /// </summary>
    public async Task<IReadOnlyList<ProviderAccountState?>> SaveManyAsync(
        Guid tenantId, IReadOnlyList<ProviderAccountChange> changes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (changes.Count == 0)
        {
            return [];
        }

        var previous = new List<ProviderAccountState?>(changes.Count);
        await using (var db = await writeContexts.CreateDbContextAsync(cancellationToken))
        {
            var providers = changes.Select(c => c.Provider).ToList();
            var existing = await db.ProviderAccounts
                .Where(a => a.TenantId == tenantId && providers.Contains(a.Provider))
                .ToDictionaryAsync(a => a.Provider, StringComparer.Ordinal, cancellationToken);

            foreach (var change in changes)
            {
                if (!existing.TryGetValue(change.Provider, out var account))
                {
                    if (string.IsNullOrWhiteSpace(change.NewSecret))
                    {
                        throw new ArgumentException($"{change.Provider}: a secret is required for a new provider account.", nameof(changes));
                    }

                    previous.Add(null);
                    db.ProviderAccounts.Add(new ProviderAccount
                    {
                        TenantId = tenantId,
                        Provider = change.Provider,
                        MerchantId = change.MerchantId,
                        EncryptedSecret = protector.Protect(change.NewSecret),
                        IsEnabled = change.IsEnabled,
                    });
                    continue;
                }

                previous.Add(new ProviderAccountState(account.MerchantId, account.IsEnabled));
                account.MerchantId = change.MerchantId;
                account.IsEnabled = change.IsEnabled;
                if (!string.IsNullOrWhiteSpace(change.NewSecret))
                {
                    account.EncryptedSecret = protector.Protect(change.NewSecret);
                }
            }

            await db.SaveChangesAsync(cancellationToken);
        }

        var keys = changes.SelectMany((c, i) => MerchantKeys(c.Provider, c.MerchantId, previous[i]?.MerchantId)).Distinct(StringComparer.Ordinal);
        await cache.InvalidateAsync(tenantId, keys);
        return previous;
    }

    /// <summary>Feature toggle for a tenant's provider channel.</summary>
    public async Task SetEnabledAsync(Guid tenantId, string provider, bool enabled, CancellationToken cancellationToken)
    {
        await using (var db = await writeContexts.CreateDbContextAsync(cancellationToken))
        {
            await db.ProviderAccounts
                .Where(a => a.TenantId == tenantId && a.Provider == provider)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.IsEnabled, enabled), cancellationToken);
        }

        await cache.InvalidateAsync(tenantId);
    }

    private static IEnumerable<string> MerchantKeys(string provider, string merchantId, string? previous) =>
        previous is null || previous == merchantId
            ? [TenantConfigCache.MerchantIndexKey(provider, merchantId)]
            : [TenantConfigCache.MerchantIndexKey(provider, merchantId), TenantConfigCache.MerchantIndexKey(provider, previous)];

    private ResolvedProviderAccount Resolve(Guid tenantId, ProviderRoute route) =>
        new(tenantId, route.Provider, route.MerchantId, protector.Unprotect(route.EncryptedSecret));
}

public sealed class TenantService(
    IDbContextFactory<AppDbContext> writeContexts,
    IDbContextFactory<AppReadOnlyDbContext> readContexts,
    TenantConfigCache cache,
    TimeProvider clock)
{
    /// <summary>Creates a tenant. The returned API key is shown once; only its hash is stored.</summary>
    public async Task<(Tenant Tenant, string ApiKey)> CreateAsync(string name, CancellationToken cancellationToken, string? apiKey = null)
    {
        apiKey ??= ApiKeys.Generate();
        var tenant = new Tenant { Name = name, ApiKeyHash = ApiKeys.Hash(apiKey), CreatedAt = clock.GetUtcNow() };

        await using var db = await writeContexts.CreateDbContextAsync(cancellationToken);
        db.Tenants.Add(tenant);
        await db.SaveChangesAsync(cancellationToken);
        return (tenant, apiKey);
    }

    /// <summary>Active tenant for an API key, served from the cache when possible.</summary>
    public async Task<TenantConfig?> FindActiveByApiKeyAsync(string apiKey, CancellationToken cancellationToken)
    {
        var config = await cache.GetByApiKeyHashAsync(ApiKeys.Hash(apiKey), cancellationToken);
        return config is { IsActive: true } ? config : null;
    }

    public async Task<Tenant?> FindByNameAsync(string name, CancellationToken cancellationToken)
    {
        await using var db = await readContexts.CreateDbContextAsync(cancellationToken);
        return await db.Tenants.SingleOrDefaultAsync(t => t.Name == name, cancellationToken);
    }

    public async Task SetActiveAsync(Guid tenantId, bool active, CancellationToken cancellationToken)
    {
        await using (var db = await writeContexts.CreateDbContextAsync(cancellationToken))
        {
            await db.Tenants.Where(t => t.Id == tenantId).ExecuteUpdateAsync(s => s.SetProperty(t => t.IsActive, active), cancellationToken);
        }

        await cache.InvalidateAsync(tenantId);
    }

    /// <summary>Issues a new API key (shown once); the old key stops working immediately.</summary>
    public async Task<string> RotateApiKeyAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var apiKey = ApiKeys.Generate();
        string? oldHash;
        await using (var db = await writeContexts.CreateDbContextAsync(cancellationToken))
        {
            oldHash = await db.Tenants.Where(t => t.Id == tenantId).Select(t => t.ApiKeyHash).SingleOrDefaultAsync(cancellationToken);
            await db.Tenants.Where(t => t.Id == tenantId).ExecuteUpdateAsync(s => s.SetProperty(t => t.ApiKeyHash, ApiKeys.Hash(apiKey)), cancellationToken);
        }

        await cache.InvalidateAsync(tenantId, oldHash is null ? null : [TenantConfigCache.ApiKeyIndexKey(oldHash)]);
        return apiKey;
    }

    /// <summary>
    /// Sets (or clears, with a null url) the tenant's webhook endpoint. A blank secret keeps the stored one,
    /// which must then exist. The secret is encrypted.
    /// </summary>
    public async Task SetWebhookAsync(Guid tenantId, Uri? url, string? secret, SecretProtector protector, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(protector);
        if (url is not null && !url.IsAbsoluteUri)
        {
            throw new ArgumentException("The webhook URL must be absolute.", nameof(url));
        }

        await using (var db = await writeContexts.CreateDbContextAsync(cancellationToken))
        {
            var tenant = await db.Tenants.SingleAsync(t => t.Id == tenantId, cancellationToken);
            if (url is null)
            {
                tenant.WebhookUrl = null;
                tenant.EncryptedWebhookSecret = null;
            }
            else
            {
                if (string.IsNullOrEmpty(secret) && tenant.EncryptedWebhookSecret is null)
                {
                    throw new ArgumentException("A webhook URL needs a secret.", nameof(secret));
                }

                tenant.WebhookUrl = url.AbsoluteUri;
                if (!string.IsNullOrEmpty(secret))
                {
                    tenant.EncryptedWebhookSecret = protector.Protect(secret);
                }
            }

            await db.SaveChangesAsync(cancellationToken);
        }

        await cache.InvalidateAsync(tenantId);
    }
}

/// <summary>Writes callback audit rows. The body is truncated; nothing is ever logged elsewhere.</summary>
public sealed class CallbackLogService(IDbContextFactory<AppDbContext> contexts, TimeProvider clock)
{
    public async Task<long> RecordAsync(string provider, string rawBody, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        var log = new CallbackLog { Provider = provider, RawBody = CallbackLog.Truncate(rawBody), ReceivedAt = clock.GetUtcNow() };
        db.CallbackLogs.Add(log);
        await db.SaveChangesAsync(cancellationToken);
        return log.Id;
    }

    public async Task CompleteAsync(long id, bool signatureValid, string outcome, bool processed, CancellationToken cancellationToken)
    {
        var processedAt = processed ? clock.GetUtcNow() : (DateTimeOffset?)null;
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        await db.CallbackLogs.Where(l => l.Id == id).ExecuteUpdateAsync(
            s => s.SetProperty(l => l.SignatureValid, signatureValid)
                .SetProperty(l => l.Outcome, outcome)
                .SetProperty(l => l.ProcessedAt, processedAt),
            cancellationToken);
    }
}
