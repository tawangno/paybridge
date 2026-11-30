using Microsoft.EntityFrameworkCore;
using Platform.Core.Data;
using Platform.Core.Entities;

namespace Platform.Core.Services;

/// <summary>A provider account with its secret decrypted for the duration of one operation.</summary>
public sealed record ResolvedProviderAccount(Guid TenantId, string Provider, string MerchantId, string Secret)
{
    public override string ToString() => $"ResolvedProviderAccount {{ TenantId = {TenantId}, Provider = {Provider}, MerchantId = {MerchantId}, Secret = *** }}";
}

public sealed class ProviderAccountService(
    IDbContextFactory<AppDbContext> writeContexts,
    IDbContextFactory<AppReadOnlyDbContext> readContexts,
    SecretProtector protector)
{
    public async Task<ResolvedProviderAccount?> FindForTenantAsync(Guid tenantId, string provider, CancellationToken cancellationToken)
    {
        await using var db = await readContexts.CreateDbContextAsync(cancellationToken);
        var account = await db.ProviderAccounts
            .SingleOrDefaultAsync(a => a.TenantId == tenantId && a.Provider == provider && a.IsEnabled, cancellationToken);
        return account is null ? null : Resolve(account);
    }

    public async Task<ResolvedProviderAccount?> FindByMerchantAsync(string provider, string merchantId, CancellationToken cancellationToken)
    {
        await using var db = await readContexts.CreateDbContextAsync(cancellationToken);
        var account = await db.ProviderAccounts
            .SingleOrDefaultAsync(a => a.Provider == provider && a.MerchantId == merchantId && a.IsEnabled, cancellationToken);
        return account is null ? null : Resolve(account);
    }

    /// <summary>Creates or updates the tenant's account for a provider; the secret is encrypted before storage.</summary>
    public async Task UpsertAsync(Guid tenantId, string provider, string merchantId, string secret, CancellationToken cancellationToken)
    {
        await using var db = await writeContexts.CreateDbContextAsync(cancellationToken);
        var account = await db.ProviderAccounts.SingleOrDefaultAsync(a => a.TenantId == tenantId && a.Provider == provider, cancellationToken);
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

    private ResolvedProviderAccount Resolve(ProviderAccount account) =>
        new(account.TenantId, account.Provider, account.MerchantId, protector.Unprotect(account.EncryptedSecret));
}

public sealed class TenantService(
    IDbContextFactory<AppDbContext> writeContexts,
    IDbContextFactory<AppReadOnlyDbContext> readContexts,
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

    public async Task<Tenant?> FindActiveByApiKeyAsync(string apiKey, CancellationToken cancellationToken)
    {
        var hash = ApiKeys.Hash(apiKey);
        await using var db = await readContexts.CreateDbContextAsync(cancellationToken);
        return await db.Tenants.SingleOrDefaultAsync(t => t.ApiKeyHash == hash && t.IsActive, cancellationToken);
    }

    /// <summary>Sets (or clears, with nulls) the tenant's webhook endpoint; the secret is encrypted.</summary>
    public async Task SetWebhookAsync(Guid tenantId, Uri? url, string? secret, SecretProtector protector, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(protector);
        if (url is not null && (string.IsNullOrEmpty(secret) || !url.IsAbsoluteUri))
        {
            throw new ArgumentException("An absolute webhook URL needs a secret.", nameof(secret));
        }

        await using var db = await writeContexts.CreateDbContextAsync(cancellationToken);
        await db.Tenants.Where(t => t.Id == tenantId).ExecuteUpdateAsync(
            s => s.SetProperty(t => t.WebhookUrl, url == null ? null : url.AbsoluteUri)
                .SetProperty(t => t.EncryptedWebhookSecret, secret == null ? null : protector.Protect(secret)),
            cancellationToken);
    }

    public async Task<Tenant?> FindByNameAsync(string name, CancellationToken cancellationToken)
    {
        await using var db = await readContexts.CreateDbContextAsync(cancellationToken);
        return await db.Tenants.SingleOrDefaultAsync(t => t.Name == name, cancellationToken);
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
