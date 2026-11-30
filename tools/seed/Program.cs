using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NpgsqlTypes;
using Platform.Core;
using Platform.Core.Services;

// Bulk-loads a benchmark dataset with binary COPY.
//
//   dotnet run --project tools/seed -c Release -- [--tenants 1000] [--payments 1000000] [--payouts 200000] [--audit 100000]
//
// The connection string comes from PAYBRIDGE_BENCH_CONNECTION. The database name must contain "bench":
// the tool creates it if needed, applies the migrations and TRUNCATES every table before loading.
var connection = Environment.GetEnvironmentVariable("PAYBRIDGE_BENCH_CONNECTION")
    ?? throw new InvalidOperationException("Set PAYBRIDGE_BENCH_CONNECTION (database name must contain 'bench').");
var tenantCount = IntArg("--tenants", 1000);
var paymentCount = IntArg("--payments", 1_000_000);
var payoutCount = IntArg("--payouts", 200_000);
var auditCount = IntArg("--audit", 100_000);

var target = new NpgsqlConnectionStringBuilder(connection);
if (target.Database is null || !target.Database.Contains("bench", StringComparison.OrdinalIgnoreCase))
{
    throw new InvalidOperationException("Refusing to seed: the database name must contain 'bench' (every table is truncated).");
}

var total = Stopwatch.StartNew();
await EnsureDatabaseAsync(target);

var services = new ServiceCollection()
    .AddLogging()
    .AddPlatformCore(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["ConnectionStrings:Postgres"] = connection,
    }).Build())
    .BuildServiceProvider();
await services.MigrateDatabaseAsync();

// One encrypted (fake) secret reused by every row: encrypting 3,000 values adds nothing to the benchmark.
var protector = services.GetRequiredService<SecretProtector>();
var encryptedSecret = protector.Protect("seed-only-not-a-real-secret");

await using var db = await new NpgsqlDataSourceBuilder(connection).Build().OpenConnectionAsync();
await ExecuteAsync(db, """
    TRUNCATE ledger_entries, payments, payouts, provider_accounts, outbox_messages, idempotency_records,
             reconciliation_results, callback_logs, audit_logs, tenants CASCADE;
    """);

var random = new Random(20261130); // fixed seed: the dataset is the same on every run
var now = DateTimeOffset.UtcNow;
var tenants = new Guid[tenantCount];

Step("tenants", () =>
{
    using var writer = db.BeginBinaryImport("""COPY tenants ("Id","Name","ApiKeyHash","IsActive","WebhookUrl","EncryptedWebhookSecret","CreatedAt") FROM STDIN (FORMAT BINARY)""");
    for (var i = 0; i < tenantCount; i++)
    {
        var created = now.AddDays(-400).AddMinutes(i);
        tenants[i] = Guid.CreateVersion7(created);
        var hasWebhook = i % 2 == 0;
        writer.StartRow();
        writer.Write(tenants[i], NpgsqlDbType.Uuid);
        writer.Write($"Tenant {i + 1:D4}", NpgsqlDbType.Varchar);
        writer.Write(ApiKeys.Hash($"pbk_seed_{i + 1:D4}"), NpgsqlDbType.Varchar);
        writer.Write(i % 20 != 19, NpgsqlDbType.Boolean); // 5% disabled
        WriteNullable(writer, hasWebhook ? $"https://tenant-{i + 1:D4}.example/hooks" : null, NpgsqlDbType.Varchar);
        WriteNullable(writer, hasWebhook ? encryptedSecret : null, NpgsqlDbType.Varchar);
        writer.Write(created, NpgsqlDbType.TimestampTz);
    }

    writer.Complete();
    return tenantCount;
});

string[] providers = ["mockpay-a", "mockpay-b"];
Step("provider_accounts", () =>
{
    using var writer = db.BeginBinaryImport("""COPY provider_accounts ("Id","TenantId","Provider","MerchantId","EncryptedSecret","IsEnabled") FROM STDIN (FORMAT BINARY)""");
    var rows = 0;
    for (var i = 0; i < tenantCount; i++)
    {
        foreach (var provider in providers)
        {
            writer.StartRow();
            writer.Write(Guid.CreateVersion7(), NpgsqlDbType.Uuid);
            writer.Write(tenants[i], NpgsqlDbType.Uuid);
            writer.Write(provider, NpgsqlDbType.Varchar);
            writer.Write($"SEED-{provider[^1]}-{i + 1:D4}".ToUpperInvariant(), NpgsqlDbType.Varchar);
            writer.Write(encryptedSecret, NpgsqlDbType.Varchar);
            writer.Write(random.Next(10) != 0, NpgsqlDbType.Boolean); // ~10% of channels switched off
            rows++;
        }
    }

    writer.Complete();
    return rows;
});

Step("payments", () =>
{
    using var writer = db.BeginBinaryImport("""
        COPY payments ("Id","TenantId","Reference","Amount","Currency","Provider","ProviderTxnId","Status","FailureCode","CreatedAt","UpdatedAt","NextCheckAt")
        FROM STDIN (FORMAT BINARY)
        """);
    var window = TimeSpan.FromDays(180).TotalSeconds;
    for (var n = 0; n < paymentCount; n++)
    {
        // Skewed tenant distribution: a few busy tenants, a long tail of quiet ones.
        var tenant = tenants[(int)(Math.Pow(random.NextDouble(), 2) * tenantCount)];
        var created = now.AddSeconds(-random.NextDouble() * window);
        var roll = random.Next(100);
        var (status, failure) = roll switch
        {
            < 85 => ("Succeeded", (string?)null),
            < 92 => ("Failed", "DECLINED"),
            < 95 => ("Expired", "EXPIRED"),
            _ => ("Pending", null),
        };

        writer.StartRow();
        writer.Write(Guid.CreateVersion7(created), NpgsqlDbType.Uuid);
        writer.Write(tenant, NpgsqlDbType.Uuid);
        writer.Write($"SEED-{n + 1:D8}", NpgsqlDbType.Varchar);
        writer.Write(random.Next(1_000, 5_000_000) / 100m, NpgsqlDbType.Numeric);
        writer.Write("THB", NpgsqlDbType.Char);
        writer.Write(providers[n % 2], NpgsqlDbType.Varchar);
        WriteNullable(writer, status is "Succeeded" or "Failed" ? $"TXN{n + 1:D10}" : null, NpgsqlDbType.Varchar);
        writer.Write(status, NpgsqlDbType.Varchar);
        WriteNullable(writer, failure, NpgsqlDbType.Varchar);
        writer.Write(created, NpgsqlDbType.TimestampTz);
        writer.Write(created.AddSeconds(random.Next(1, 30)), NpgsqlDbType.TimestampTz);
        writer.WriteNull();
    }

    writer.Complete();
    return paymentCount;
});

// Loaded after payments so the payment rows stay identical whatever these counts are.
Step("payouts", () =>
{
    using var writer = db.BeginBinaryImport("""
        COPY payouts ("Id","TenantId","Reference","Amount","Currency","Provider","ProviderTxnId","Status","FailureCode","CreatedAt","UpdatedAt","NextCheckAt")
        FROM STDIN (FORMAT BINARY)
        """);
    var window = TimeSpan.FromDays(180).TotalSeconds;
    for (var n = 0; n < payoutCount; n++)
    {
        var tenant = tenants[(int)(Math.Pow(random.NextDouble(), 2) * tenantCount)];
        var created = now.AddSeconds(-random.NextDouble() * window);
        var failed = random.Next(100) < 5;
        writer.StartRow();
        writer.Write(Guid.CreateVersion7(created), NpgsqlDbType.Uuid);
        writer.Write(tenant, NpgsqlDbType.Uuid);
        writer.Write($"SEEDPO-{n + 1:D8}", NpgsqlDbType.Varchar);
        writer.Write(random.Next(10_000, 10_000_000) / 100m, NpgsqlDbType.Numeric);
        writer.Write("THB", NpgsqlDbType.Char);
        writer.Write(providers[n % 2], NpgsqlDbType.Varchar);
        writer.Write($"PO{n + 1:D10}", NpgsqlDbType.Varchar);
        writer.Write(failed ? "Failed" : "Succeeded", NpgsqlDbType.Varchar);
        WriteNullable(writer, failed ? "DECLINED" : null, NpgsqlDbType.Varchar);
        writer.Write(created, NpgsqlDbType.TimestampTz);
        writer.Write(created.AddSeconds(random.Next(1, 30)), NpgsqlDbType.TimestampTz);
        writer.WriteNull();
    }

    writer.Complete();
    return payoutCount;
});

Step("audit_logs", () =>
{
    // Admin edits of provider accounts, in the same JSON shape AdminOperations writes.
    using var writer = db.BeginBinaryImport("""COPY audit_logs ("At","UserName","Action","EntityType","EntityId","OldValues","NewValues") FROM STDIN (FORMAT BINARY)""");
    var window = TimeSpan.FromDays(180).TotalSeconds;
    for (var n = 0; n < auditCount; n++)
    {
        var i = random.Next(tenantCount);
        var provider = providers[random.Next(2)];
        var merchant = $"SEED-{provider[^1]}-{i + 1:D4}".ToUpperInvariant();
        var enabled = random.Next(4) != 0;
        writer.StartRow();
        writer.Write(now.AddSeconds(-random.NextDouble() * window), NpgsqlDbType.TimestampTz);
        writer.Write("seed@paybridge.local", NpgsqlDbType.Varchar);
        writer.Write("ProviderAccount.Update", NpgsqlDbType.Varchar);
        writer.Write("ProviderAccount", NpgsqlDbType.Varchar);
        writer.Write($"{tenants[i]}/{provider}", NpgsqlDbType.Varchar);
        writer.Write($$"""{"MerchantId":"{{merchant}}","IsEnabled":{{(!enabled).ToString().ToLowerInvariant()}}}""", NpgsqlDbType.Text);
        writer.Write($$"""{"MerchantId":"{{merchant}}","IsEnabled":{{enabled.ToString().ToLowerInvariant()}},"Secret":null}""", NpgsqlDbType.Text);
    }

    writer.Complete();
    return auditCount;
});

var sw = Stopwatch.StartNew();
await ExecuteAsync(db, "ANALYZE; REFRESH MATERIALIZED VIEW daily_payment_summary;");
Console.WriteLine($"analyze + refresh view   {sw.Elapsed.TotalSeconds,8:F1} s");
Console.WriteLine($"total                    {total.Elapsed.TotalSeconds,8:F1} s");

void Step(string table, Func<int> load)
{
    var watch = Stopwatch.StartNew();
    var rows = load();
    Console.WriteLine($"{table,-24} {watch.Elapsed.TotalSeconds,8:F1} s  {rows.ToString("N0", CultureInfo.InvariantCulture),10} rows");
}

static void WriteNullable(NpgsqlBinaryImporter writer, string? value, NpgsqlDbType type)
{
    if (value is null)
    {
        writer.WriteNull();
    }
    else
    {
        writer.Write(value, type);
    }
}

static async Task ExecuteAsync(NpgsqlConnection db, string sql)
{
    await using var command = new NpgsqlCommand(sql, db) { CommandTimeout = 600 };
    await command.ExecuteNonQueryAsync();
}

static async Task EnsureDatabaseAsync(NpgsqlConnectionStringBuilder target)
{
    var admin = new NpgsqlConnectionStringBuilder(target.ConnectionString) { Database = "postgres", Pooling = false };
    await using var db = new NpgsqlConnection(admin.ConnectionString);
    await db.OpenAsync();
    await using var exists = new NpgsqlCommand("SELECT 1 FROM pg_database WHERE datname = @name", db);
    exists.Parameters.AddWithValue("name", target.Database!);
    if (await exists.ExecuteScalarAsync() is null)
    {
        // The name was checked above and is quoted; CREATE DATABASE cannot take a parameter.
        await using var create = new NpgsqlCommand($"CREATE DATABASE \"{target.Database!.Replace("\"", "\"\"", StringComparison.Ordinal)}\"", db);
        await create.ExecuteNonQueryAsync();
    }
}

int IntArg(string name, int fallback)
{
    var index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length ? int.Parse(args[index + 1], CultureInfo.InvariantCulture) : fallback;
}
