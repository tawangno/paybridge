using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Core.Cache;
using Platform.Core.Data;
using Platform.Core.Services;

namespace Platform.Core;

public static class ServiceCollectionExtensions
{
    public const string WriteConnectionName = "Postgres";
    public const string ReadConnectionName = "PostgresReadOnly";

    /// <summary>
    /// Registers both DbContext factories (read-only falls back to the write connection when not set),
    /// Data Protection with the key ring in the database, and the core services.
    /// </summary>
    public static IServiceCollection AddPlatformCore(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var write = configuration.GetConnectionString(WriteConnectionName)
            ?? throw new InvalidOperationException($"ConnectionStrings:{WriteConnectionName} is not configured.");
        var read = configuration.GetConnectionString(ReadConnectionName) ?? write;

        // Transient connection failures (dropped pooled connections, failovers) are retried by EF.
        // Duplicate inserts on an uncertain commit are prevented by the unique indexes on reference/ledger.
        services.AddDbContextFactory<AppDbContext>(o => o.UseNpgsql(write, n => n.EnableRetryOnFailure(3)));
        services.AddDbContextFactory<AppReadOnlyDbContext>(o => o.UseNpgsql(read, n => n.EnableRetryOnFailure(3)));

        services.AddDataProtection()
            .SetApplicationName("PayBridge")
            .PersistKeysToDbContext<AppDbContext>();

        services.Configure<RedisOptions>(configuration.GetSection("Redis"));
        services.AddSingleton<RedisConnectionRegistry>();
        services.AddSingleton<TenantConfigCache>();
        services.AddSingleton<CacheConsistencyChecker>();

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<SecretProtector>();
        services.AddSingleton<IdempotencyStore>();
        services.AddSingleton<TransactionService>();
        services.AddSingleton<ProviderAccountService>();
        services.AddSingleton<TenantService>();
        services.AddSingleton<SupportKeyService>();
        services.AddSingleton<CallbackLogService>();
        services.AddSingleton<WorkClaims>();
        services.AddSingleton<AuditService>();

        return services;
    }

    /// <summary>Applies pending migrations (used at startup in Development and by tests).</summary>
    public static async Task MigrateDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        var factory = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        await db.Database.MigrateAsync(cancellationToken);
    }
}
