using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Platform.Core.Cache;

/// <summary>Redis is split by purpose so each can scale, fail and be tuned on its own.</summary>
public enum RedisDomain
{
    Config,
    RateLimit,
    Session,
}

/// <summary>
/// Section <c>Redis</c>. <c>ConnectionString</c> is the default for every domain; a domain can override its
/// writer and/or reader (e.g. <c>Redis:Domains:Config:Reader</c> pointing at a replica).
/// </summary>
public sealed class RedisOptions
{
    public string? ConnectionString { get; set; }

    public Dictionary<string, RedisEndpointOptions> Domains { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How long a command may wait before the caller falls back to the database.</summary>
    public TimeSpan CommandTimeout { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Fill the tenant config cache in the background when the host starts (see <c>CacheWarmupService</c>).</summary>
    public bool WarmOnStartup { get; set; }
}

public sealed class RedisEndpointOptions
{
    public string? Writer { get; set; }

    public string? Reader { get; set; }
}

/// <summary>
/// One multiplexer per distinct connection string, shared by every domain/role that uses it. Connections
/// never abort on failure and fail fast while Redis is down, so callers can fall back immediately.
/// </summary>
public sealed partial class RedisConnectionRegistry(IOptions<RedisOptions> options, ILogger<RedisConnectionRegistry> logger) : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, Lazy<Task<ConnectionMultiplexer?>>> _connections = new(StringComparer.Ordinal);

    public bool IsConfigured(RedisDomain domain) => WriterConnectionString(domain) is not null;

    public Task<IDatabase?> GetWriterAsync(RedisDomain domain) => GetAsync(WriterConnectionString(domain));

    public Task<IDatabase?> GetReaderAsync(RedisDomain domain) => GetAsync(ReaderConnectionString(domain));

    /// <summary>Servers behind the writer endpoint (used for key scans by the consistency check).</summary>
    public async Task<IServer[]> GetWriterServersAsync(RedisDomain domain)
    {
        var connection = await ConnectAsync(WriterConnectionString(domain));
        return connection?.GetServers() ?? [];
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var lazy in _connections.Values.Where(l => l.IsValueCreated))
        {
            if (await lazy.Value is { } connection)
            {
                await connection.DisposeAsync();
            }
        }
    }

    private string? WriterConnectionString(RedisDomain domain) =>
        NullIfBlank(Domain(domain)?.Writer) ?? NullIfBlank(options.Value.ConnectionString);

    private string? ReaderConnectionString(RedisDomain domain) =>
        NullIfBlank(Domain(domain)?.Reader) ?? WriterConnectionString(domain);

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private RedisEndpointOptions? Domain(RedisDomain domain) =>
        options.Value.Domains.GetValueOrDefault(domain.ToString());

    private async Task<IDatabase?> GetAsync(string? connectionString) =>
        (await ConnectAsync(connectionString))?.GetDatabase();

    private Task<ConnectionMultiplexer?> ConnectAsync(string? connectionString)
    {
        if (connectionString is null)
        {
            return Task.FromResult<ConnectionMultiplexer?>(null);
        }

        return _connections.GetOrAdd(connectionString, cs => new Lazy<Task<ConnectionMultiplexer?>>(() => CreateAsync(cs))).Value;
    }

    private async Task<ConnectionMultiplexer?> CreateAsync(string connectionString)
    {
        var configuration = ConfigurationOptions.Parse(connectionString);
        configuration.AbortOnConnectFail = false;
        configuration.BacklogPolicy = BacklogPolicy.FailFast;
        var timeout = (int)options.Value.CommandTimeout.TotalMilliseconds;
        configuration.ConnectTimeout = Math.Max(timeout, 1000);
        configuration.SyncTimeout = timeout;
        configuration.AsyncTimeout = timeout;

        try
        {
            return await ConnectionMultiplexer.ConnectAsync(configuration);
        }
        catch (RedisConnectionException ex)
        {
            LogConnectFailed(logger, ex);
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Redis connection could not be created; continuing without cache")]
    private static partial void LogConnectFailed(ILogger logger, Exception exception);
}
