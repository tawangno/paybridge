using Microsoft.EntityFrameworkCore;
using Platform.Core.Data;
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

        var differences = new List<CacheDifference>();
        var cached = 0;
        await using var read = await readContexts.CreateDbContextAsync(cancellationToken);
        var tenants = await read.Tenants.CountAsync(cancellationToken);

        foreach (var server in servers.Where(s => s.IsConnected && !s.IsReplica))
        {
            await foreach (var key in server.KeysAsync(pattern: "pb:*"))
            {
                cached++;
                var name = key.ToString();
                string? value;
                using (PlatformTelemetry.StartRedis("GET"))
                {
                    value = await db.StringGetAsync(key);
                }

                if (value is null)
                {
                    continue; // expired between scan and read
                }

                if (name.StartsWith("pb:tenant:", StringComparison.Ordinal) && name.EndsWith(":config", StringComparison.Ordinal))
                {
                    var tenantId = Guid.ParseExact(name["pb:tenant:".Length..^":config".Length], "N");
                    var fresh = await cache.LoadFromDatabaseAsync(tenantId, cancellationToken);
                    if (fresh is null)
                    {
                        differences.Add(new CacheDifference(name, "ORPHAN", "Tenant no longer exists."));
                    }
                    else if (TenantConfigCache.Serialize(fresh) != value)
                    {
                        differences.Add(new CacheDifference(name, "STALE", "Cached config differs from the database."));
                    }
                }
                else if (name.StartsWith("pb:apikey:", StringComparison.Ordinal))
                {
                    var hash = name["pb:apikey:".Length..];
                    var actual = await read.Tenants.Where(t => t.ApiKeyHash == hash).Select(t => (Guid?)t.Id).SingleOrDefaultAsync(cancellationToken);
                    if (actual?.ToString("N") != value)
                    {
                        differences.Add(new CacheDifference(name, "BAD_INDEX", "API key index does not match the database."));
                    }
                }
                else if (name.StartsWith("pb:merchant:", StringComparison.Ordinal))
                {
                    var parts = name["pb:merchant:".Length..].Split(':', 2);
                    var actual = await read.ProviderAccounts.Where(a => a.Provider == parts[0] && a.MerchantId == parts[1])
                        .Select(a => (Guid?)a.TenantId).SingleOrDefaultAsync(cancellationToken);
                    if (actual?.ToString("N") != value)
                    {
                        differences.Add(new CacheDifference(name, "BAD_INDEX", "Merchant index does not match the database."));
                    }
                }
            }
        }

        return new ConsistencyReport(true, tenants, cached, differences);
    }
}
