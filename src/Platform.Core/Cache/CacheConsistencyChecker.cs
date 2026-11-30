using Microsoft.EntityFrameworkCore;
using Platform.Core.Data;
using Platform.Core.Observability;
using StackExchange.Redis;

namespace Platform.Core.Cache;

public sealed record CacheDifference(string Key, string Kind, string Detail);

public sealed record ConsistencyReport(bool RedisAvailable, int TenantsChecked, int CachedEntries, IReadOnlyList<CacheDifference> Differences)
{
    public bool IsConsistent => RedisAvailable && Differences.Count == 0;
}

/// <summary>
/// Compares every cached tenant config (and index entry) with the database. Only cached entries can be
/// wrong: an entry that is not cached is simply loaded on the next read.
/// Kinds: STALE (cached value differs), ORPHAN (cached tenant no longer exists), BAD_INDEX (index points elsewhere).
/// </summary>
public sealed class CacheConsistencyChecker(
    RedisConnectionRegistry redis,
    TenantConfigCache cache,
    IDbContextFactory<AppReadOnlyDbContext> readContexts)
{
    public async Task<ConsistencyReport> CheckAsync(CancellationToken cancellationToken)
    {
        IDatabase? db;
        IServer[] servers;
        try
        {
            db = await redis.GetReaderAsync(RedisDomain.Config);
            servers = await redis.GetWriterServersAsync(RedisDomain.Config);
            if (db is null || servers.Length == 0 || !servers.Any(s => s.IsConnected))
            {
                return new ConsistencyReport(false, 0, 0, []);
            }
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            return new ConsistencyReport(false, 0, 0, []);
        }

        // 1. Collect the cached keys and their values (Redis).
        var keys = new List<RedisKey>();
        foreach (var server in servers.Where(s => s.IsConnected && !s.IsReplica))
        {
            await foreach (var key in server.KeysAsync(db.Database, "pb:*", pageSize: ReadBatchSize))
            {
                keys.Add(key);
            }
        }

        // Values are fetched with MGET in batches: one round trip per batch instead of one per key.
        var entries = new List<(string Key, string Value)>(keys.Count);
        foreach (var batch in keys.Chunk(ReadBatchSize))
        {
            RedisValue[] values;
            using (PlatformTelemetry.StartRedis("MGET", batch.Length))
            {
                values = await db.StringGetAsync(batch);
            }

            for (var i = 0; i < batch.Length; i++)
            {
                if (!values[i].IsNull) // null: expired between scan and read
                {
                    entries.Add((batch[i].ToString(), values[i].ToString()));
                }
            }
        }

        var cached = keys.Count;

        // 2. Load the matching database state in bulk (a few queries instead of one or two per key).
        var configIds = entries.Select(e => ConfigTenantId(e.Key)).OfType<Guid>().ToHashSet();
        var apiKeyHashes = entries.Where(e => e.Key.StartsWith(ApiKeyPrefix, StringComparison.Ordinal)).Select(e => e.Key[ApiKeyPrefix.Length..]).ToList();
        var merchants = entries.Where(e => e.Key.StartsWith(MerchantPrefix, StringComparison.Ordinal))
            .Select(e => e.Key[MerchantPrefix.Length..].Split(':', 2))
            .Where(p => p.Length == 2)
            .ToLookup(p => p[0], p => p[1]);

        await using var read = await readContexts.CreateDbContextAsync(cancellationToken);
        var tenants = await read.Tenants.CountAsync(cancellationToken);
        var configs = await cache.LoadManyFromDatabaseAsync(configIds, cancellationToken);
        var tenantByApiKey = await read.Tenants.Where(t => apiKeyHashes.Contains(t.ApiKeyHash))
            .ToDictionaryAsync(t => t.ApiKeyHash, t => t.Id, StringComparer.Ordinal, cancellationToken);
        var tenantByMerchant = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var provider in merchants)
        {
            var ids = provider.ToList();
            foreach (var account in await read.ProviderAccounts.Where(a => a.Provider == provider.Key && ids.Contains(a.MerchantId))
                         .Select(a => new { a.MerchantId, a.TenantId }).ToListAsync(cancellationToken))
            {
                tenantByMerchant[provider.Key + ":" + account.MerchantId] = account.TenantId;
            }
        }

        // 3. Compare.
        var differences = new List<CacheDifference>();
        foreach (var (name, value) in entries)
        {
            if (ConfigTenantId(name) is { } tenantId)
            {
                if (!configs.TryGetValue(tenantId, out var fresh))
                {
                    differences.Add(new CacheDifference(name, "ORPHAN", "Tenant no longer exists."));
                }
                else if (TenantConfigCache.Serialize(fresh) != value)
                {
                    differences.Add(new CacheDifference(name, "STALE", "Cached config differs from the database."));
                }
            }
            else if (name.StartsWith(ApiKeyPrefix, StringComparison.Ordinal))
            {
                var actual = tenantByApiKey.TryGetValue(name[ApiKeyPrefix.Length..], out var id) ? id.ToString("N") : null;
                if (actual != value)
                {
                    differences.Add(new CacheDifference(name, "BAD_INDEX", "API key index does not match the database."));
                }
            }
            else if (name.StartsWith(MerchantPrefix, StringComparison.Ordinal))
            {
                var actual = tenantByMerchant.TryGetValue(name[MerchantPrefix.Length..], out var id) ? id.ToString("N") : null;
                if (actual != value)
                {
                    differences.Add(new CacheDifference(name, "BAD_INDEX", "Merchant index does not match the database."));
                }
            }
        }

        return new ConsistencyReport(true, tenants, cached, differences);
    }

    private const int ReadBatchSize = 500;
    private const string ConfigPrefix = "pb:tenant:";
    private const string ConfigSuffix = ":config";
    private const string ApiKeyPrefix = "pb:apikey:";
    private const string MerchantPrefix = "pb:merchant:";

    private static Guid? ConfigTenantId(string key) =>
        key.StartsWith(ConfigPrefix, StringComparison.Ordinal) && key.EndsWith(ConfigSuffix, StringComparison.Ordinal)
        && Guid.TryParseExact(key[ConfigPrefix.Length..^ConfigSuffix.Length], "N", out var id)
            ? id
            : null;
}
