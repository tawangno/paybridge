using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Platform.Core.Data;
using Platform.Core.Observability;
using StackExchange.Redis;

namespace Platform.Core.Cache;

/// <summary>Provider routing for a tenant. The secret stays Data-Protection encrypted, also inside Redis.</summary>
public sealed record ProviderRoute(string Provider, string MerchantId, bool IsEnabled, string EncryptedSecret);

/// <summary>Everything request handling needs to know about a tenant, cached as one value.</summary>
public sealed record TenantConfig(
    Guid TenantId,
    string Name,
    bool IsActive,
    string ApiKeyHash,
    string? WebhookUrl,
    IReadOnlyList<ProviderRoute> Providers)
{
    public ProviderRoute? Route(string provider) =>
        Providers.FirstOrDefault(p => string.Equals(p.Provider, provider, StringComparison.Ordinal));
}

/// <summary>
/// Cache-aside for tenant configuration and provider routing (TTL 10 minutes) in the <c>config</c> Redis
/// domain. Reads go to the reader endpoint, writes/deletes to the writer. Every Redis failure is logged
/// and answered from the read-only database instead, so Redis being down never takes requests down.
/// </summary>
public sealed partial class TenantConfigCache(
    RedisConnectionRegistry redis,
    IDbContextFactory<AppReadOnlyDbContext> readContexts,
    ILogger<TenantConfigCache> logger)
{
    public static readonly TimeSpan Ttl = TimeSpan.FromMinutes(10);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string ConfigKey(Guid tenantId) => $"pb:tenant:{tenantId:N}:config";

    public static string ApiKeyIndexKey(string apiKeyHash) => $"pb:apikey:{apiKeyHash}";

    public static string MerchantIndexKey(string provider, string merchantId) => $"pb:merchant:{provider}:{merchantId}";

    public async Task<TenantConfig?> GetAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var cached = await ReadAsync(ConfigKey(tenantId));
        if (cached is not null)
        {
            return JsonSerializer.Deserialize<TenantConfig>(cached, Json);
        }

        var config = await LoadFromDatabaseAsync(tenantId, cancellationToken);
        if (config is not null)
        {
            await StoreAsync(config);
        }

        return config;
    }

    public async Task<TenantConfig?> GetByApiKeyHashAsync(string apiKeyHash, CancellationToken cancellationToken)
    {
        var tenantId = await ReadAsync(ApiKeyIndexKey(apiKeyHash)) is { } id ? Guid.Parse(id) : await FindTenantIdAsync(t => t.ApiKeyHash == apiKeyHash, cancellationToken);
        if (tenantId is not { } found)
        {
            return null;
        }

        var config = await GetAsync(found, cancellationToken);
        return config?.ApiKeyHash == apiKeyHash ? config : null; // guards against a stale index entry
    }

    public async Task<TenantConfig?> GetByMerchantAsync(string provider, string merchantId, CancellationToken cancellationToken)
    {
        Guid? tenantId;
        if (await ReadAsync(MerchantIndexKey(provider, merchantId)) is { } id)
        {
            tenantId = Guid.Parse(id);
        }
        else
        {
            await using var db = await readContexts.CreateDbContextAsync(cancellationToken);
            tenantId = await db.ProviderAccounts
                .Where(a => a.Provider == provider && a.MerchantId == merchantId)
                .Select(a => (Guid?)a.TenantId)
                .SingleOrDefaultAsync(cancellationToken);
        }

        if (tenantId is not { } found)
        {
            return null;
        }

        var config = await GetAsync(found, cancellationToken);
        return config?.Route(provider)?.MerchantId == merchantId ? config : null;
    }

    /// <summary>Removes cached entries. Call after the database transaction has committed.</summary>
    public async Task InvalidateAsync(Guid tenantId, IEnumerable<string>? extraKeys = null)
    {
        var keys = new List<RedisKey> { ConfigKey(tenantId) };
        keys.AddRange((extraKeys ?? []).Select(k => (RedisKey)k));

        try
        {
            if (await redis.GetWriterAsync(RedisDomain.Config) is { } db)
            {
                using var span = PlatformTelemetry.StartRedis("DEL", keys.Count);
                await db.KeyDeleteAsync([.. keys]);
            }
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            // TTL bounds the staleness if an invalidation is lost.
            LogInvalidateFailed(logger, ex, tenantId);
        }
    }

    internal async Task<TenantConfig?> LoadFromDatabaseAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        // One round trip: the tenant's columns and its accounts in a single query (LEFT JOIN), instead of a
        // query for the tenant followed by one for its accounts.
        await using var db = await readContexts.CreateDbContextAsync(cancellationToken);
        var row = await db.Tenants
            .Where(t => t.Id == tenantId)
            .Select(t => new
            {
                t.Id,
                t.Name,
                t.IsActive,
                t.ApiKeyHash,
                t.WebhookUrl,
                Routes = db.ProviderAccounts
                    .Where(a => a.TenantId == t.Id)
                    .OrderBy(a => a.Provider)
                    .Select(a => new ProviderRoute(a.Provider, a.MerchantId, a.IsEnabled, a.EncryptedSecret))
                    .ToList(),
            })
            .SingleOrDefaultAsync(cancellationToken);

        return row is null ? null : new TenantConfig(row.Id, row.Name, row.IsActive, row.ApiKeyHash, row.WebhookUrl, row.Routes);
    }

    /// <summary>Loads many tenant configs with two queries (tenants, then all their accounts).</summary>
    internal async Task<Dictionary<Guid, TenantConfig>> LoadManyFromDatabaseAsync(IReadOnlyCollection<Guid> tenantIds, CancellationToken cancellationToken)
    {
        if (tenantIds.Count == 0)
        {
            return [];
        }

        await using var db = await readContexts.CreateDbContextAsync(cancellationToken);
        var tenants = await db.Tenants.Where(t => tenantIds.Contains(t.Id)).ToListAsync(cancellationToken);
        var routes = (await db.ProviderAccounts
                .Where(a => tenantIds.Contains(a.TenantId))
                .OrderBy(a => a.Provider)
                .Select(a => new { a.TenantId, Route = new ProviderRoute(a.Provider, a.MerchantId, a.IsEnabled, a.EncryptedSecret) })
                .ToListAsync(cancellationToken))
            .ToLookup(r => r.TenantId, r => r.Route);

        return tenants.ToDictionary(
            t => t.Id,
            t => new TenantConfig(t.Id, t.Name, t.IsActive, t.ApiKeyHash, t.WebhookUrl, routes[t.Id].ToList()));
    }

    internal static string Serialize(TenantConfig config) => JsonSerializer.Serialize(config, Json);

    private async Task<Guid?> FindTenantIdAsync(System.Linq.Expressions.Expression<Func<Entities.Tenant, bool>> predicate, CancellationToken cancellationToken)
    {
        await using var db = await readContexts.CreateDbContextAsync(cancellationToken);
        return await db.Tenants.Where(predicate).Select(t => (Guid?)t.Id).SingleOrDefaultAsync(cancellationToken);
    }

    private async Task<string?> ReadAsync(string key)
    {
        try
        {
            if (await redis.GetReaderAsync(RedisDomain.Config) is not { } db)
            {
                return null;
            }

            using var span = PlatformTelemetry.StartRedis("GET");
            return await db.StringGetAsync(key);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            LogReadFailed(logger, ex);
            return null;
        }
    }

    /// <summary>
    /// Loads every tenant's config from the database in chunks (two queries per chunk) and writes each chunk
    /// to Redis in one pipelined batch, so startup does not pay one database and Redis round trip per tenant
    /// on the first requests. Returns how many tenants were cached; stops early if Redis is unavailable.
    /// </summary>
    public async Task<int> WarmAsync(CancellationToken cancellationToken, int chunkSize = 500)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(chunkSize, 1);
        if (!redis.IsConfigured(RedisDomain.Config))
        {
            return 0;
        }

        var warmed = 0;
        Guid? after = null;
        while (true)
        {
            List<Guid> ids;
            await using (var db = await readContexts.CreateDbContextAsync(cancellationToken))
            {
                ids = await db.Tenants
                    .Where(t => after == null || t.Id.CompareTo(after.Value) > 0)
                    .OrderBy(t => t.Id)
                    .Select(t => t.Id)
                    .Take(chunkSize)
                    .ToListAsync(cancellationToken);
            }

            if (ids.Count == 0)
            {
                return warmed;
            }

            var configs = await LoadManyFromDatabaseAsync(ids, cancellationToken);
            if (!await StoreManyAsync(configs.Values))
            {
                return warmed;
            }

            warmed += configs.Count;
            after = ids[^1];
        }
    }

    private Task StoreAsync(TenantConfig config) => StoreManyAsync([config]);

    /// <summary>Writes configs and their index keys in one pipelined batch; false if Redis failed.</summary>
    private async Task<bool> StoreManyAsync(IReadOnlyCollection<TenantConfig> configs)
    {
        try
        {
            if (await redis.GetWriterAsync(RedisDomain.Config) is not { } db)
            {
                return false;
            }

            using var span = PlatformTelemetry.StartRedis("SET", configs.Sum(c => 2 + c.Providers.Count));
            var batch = db.CreateBatch();
            var writes = new List<Task>();
            foreach (var config in configs)
            {
                writes.Add(batch.StringSetAsync(ConfigKey(config.TenantId), Serialize(config), Ttl));
                writes.Add(batch.StringSetAsync(ApiKeyIndexKey(config.ApiKeyHash), config.TenantId.ToString("N"), Ttl));
                writes.AddRange(config.Providers.Select(p =>
                    (Task)batch.StringSetAsync(MerchantIndexKey(p.Provider, p.MerchantId), config.TenantId.ToString("N"), Ttl)));
            }

            batch.Execute();
            await Task.WhenAll(writes);
            return true;
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            LogWriteFailed(logger, ex);
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Redis read failed; serving tenant config from the database")]
    private static partial void LogReadFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Redis write failed; tenant config not cached")]
    private static partial void LogWriteFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Redis invalidation failed for tenant {TenantId}; entry expires with its TTL")]
    private static partial void LogInvalidateFailed(ILogger logger, Exception exception, Guid tenantId);
}
