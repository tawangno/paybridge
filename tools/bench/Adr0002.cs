using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Core.Data;

namespace PayBridge.Bench;

/// <summary>One row of the tenant activity feed.</summary>
internal sealed class ActivityRow
{
    public DateTimeOffset At { get; init; }

    public string Kind { get; init; } = string.Empty;

    public string Reference { get; init; } = string.Empty;

    public decimal? Amount { get; init; }

    public string? Detail { get; init; }
}

/// <summary>
/// Experiment for docs/adr/0002: the same "tenant activity" query (UNION of payments, payouts and audit
/// entries filtered on a JSON field) written as LINQ and as a SQL function. The function is created in a
/// <c>bench</c> schema of the benchmark database only; it is not part of the product migrations.
/// </summary>
internal static class Adr0002
{
    private const int Limit = 50;

    private const string CreateFunction = """
        CREATE SCHEMA IF NOT EXISTS bench;
        CREATE OR REPLACE FUNCTION bench.tenant_activity(p_tenant uuid, p_since timestamptz, p_limit int)
        RETURNS TABLE ("At" timestamptz, "Kind" text, "Reference" text, "Amount" numeric, "Detail" text)
        LANGUAGE sql STABLE AS $$
            SELECT e.* FROM (
                SELECT p."CreatedAt", 'payment', p."Reference"::text, p."Amount", p."Status"::text
                FROM payments p WHERE p."TenantId" = p_tenant AND p."CreatedAt" >= p_since
                UNION ALL
                SELECT o."CreatedAt", 'payout', o."Reference"::text, o."Amount", o."Status"::text
                FROM payouts o WHERE o."TenantId" = p_tenant AND o."CreatedAt" >= p_since
                UNION ALL
                SELECT a."At", 'channel-off', split_part(a."EntityId", '/', 2), NULL::numeric, a."NewValues"::jsonb ->> 'MerchantId'
                FROM audit_logs a
                WHERE a."EntityId" LIKE p_tenant::text || '/%'
                  AND a."At" >= p_since
                  AND (a."NewValues"::jsonb ->> 'IsEnabled') = 'false'
            ) e
            ORDER BY 1 DESC
            LIMIT p_limit
        $$;
        -- Same body in PL/pgSQL: the planner cannot inline it, so callers only see a Function Scan.
        CREATE OR REPLACE FUNCTION bench.tenant_activity_plpgsql(p_tenant uuid, p_since timestamptz, p_limit int)
        RETURNS TABLE ("At" timestamptz, "Kind" text, "Reference" text, "Amount" numeric, "Detail" text)
        LANGUAGE plpgsql STABLE AS $$
        BEGIN
            RETURN QUERY SELECT * FROM bench.tenant_activity(p_tenant, p_since, p_limit);
        END
        $$;
        """;

    public static async Task<string> RunAsync(IServiceProvider services, int runs)
    {
        var contexts = services.GetRequiredService<IDbContextFactory<AppReadOnlyDbContext>>();
        await using (var setup = await services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync())
        {
            await setup.Database.ExecuteSqlRawAsync(CreateFunction);
        }

        await using var db = await contexts.CreateDbContextAsync();
        // The busiest tenant (the seed skews traffic towards the first tenants).
        var tenant = await db.Payments.GroupBy(p => p.TenantId).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstAsync();
        var since = DateTimeOffset.UtcNow.AddDays(-30);

        var linq = Linq(db, tenant, since);
        var function = db.Database.SqlQuery<ActivityRow>(
            $"""SELECT "At", "Kind", "Reference", "Amount", "Detail" FROM bench.tenant_activity({tenant}, {since}, {Limit})""");

        var plpgsql = db.Database.SqlQuery<ActivityRow>(
            $"""SELECT "At", "Kind", "Reference", "Amount", "Detail" FROM bench.tenant_activity_plpgsql({tenant}, {since}, {Limit})""");

        var linqRows = await linq.ToListAsync();
        var functionRows = await function.ToListAsync();
        var same = linqRows.Count == functionRows.Count
            && linqRows.Zip(functionRows).All(p => p.First.At == p.Second.At && p.First.Reference == p.Second.Reference);

        var text = new StringBuilder();
        text.AppendLine("# ADR 0002 experiment: LINQ vs SQL function");
        text.AppendLine();
        text.AppendLine(CultureInfo.InvariantCulture, $"- Date (UTC): {DateTime.UtcNow:yyyy-MM-dd HH:mm}; {Environment.ProcessorCount} logical CPUs; .NET {Environment.Version}");
        text.AppendLine(CultureInfo.InvariantCulture, $"- Query: latest {Limit} events of the busiest tenant in the last 30 days = payments ∪ payouts ∪ audit entries whose JSON says a channel was switched off");
        text.AppendLine(CultureInfo.InvariantCulture, $"- Rows: LINQ {linqRows.Count}, function {functionRows.Count}; same rows in the same order: {(same ? "yes" : "NO")}");
        text.AppendLine(CultureInfo.InvariantCulture, $"- Wall time incl. materialisation, median of {runs} after 1 warm-up: LINQ {await TimeAsync(() => linq.ToListAsync(), runs):F2} ms, SQL function {await TimeAsync(() => function.ToListAsync(), runs):F2} ms, PL/pgSQL function {await TimeAsync(() => plpgsql.ToListAsync(), runs):F2} ms");
        text.AppendLine();
        text.AppendLine("## LINQ (EF Core generated SQL)");
        text.AppendLine();
        text.AppendLine("```sql");
        text.AppendLine(linq.ToQueryString());
        text.AppendLine("```");
        text.AppendLine();
        text.AppendLine("```text");
        text.AppendLine(await ExplainAsync(linq));
        text.AppendLine("```");
        text.AppendLine();
        text.AppendLine("## SQL function `bench.tenant_activity`");
        text.AppendLine();
        text.AppendLine("```text");
        text.AppendLine(await ExplainAsync(function));
        text.AppendLine("```");
        text.AppendLine();
        text.AppendLine("## PL/pgSQL function `bench.tenant_activity_plpgsql` (not inlinable)");
        text.AppendLine();
        text.AppendLine("```text");
        text.AppendLine(await ExplainAsync(plpgsql));
        text.AppendLine("```");
        return text.ToString();
    }

    private static IQueryable<ActivityRow> Linq(AppReadOnlyDbContext db, Guid tenant, DateTimeOffset since)
    {
        var prefix = tenant + "/";
        var payments = db.Payments.Where(p => p.TenantId == tenant && p.CreatedAt >= since)
            .Select(p => new ActivityRow { At = p.CreatedAt, Kind = "payment", Reference = p.Reference, Amount = p.Amount, Detail = p.Status.ToString() });
        var payouts = db.Payouts.Where(p => p.TenantId == tenant && p.CreatedAt >= since)
            .Select(p => new ActivityRow { At = p.CreatedAt, Kind = "payout", Reference = p.Reference, Amount = p.Amount, Detail = p.Status.ToString() });

        // NewValues is text: LINQ cannot reach into it as JSON, so the filter is a string match on the
        // exact serialised form (and the merchant id cannot be extracted server side).
        var switchedOff = db.AuditLogs
            .Where(a => a.EntityId.StartsWith(prefix) && a.At >= since && a.NewValues!.Contains("\"IsEnabled\":false"))
            .Select(a => new ActivityRow { At = a.At, Kind = "channel-off", Reference = a.EntityId.Substring(37), Amount = null, Detail = a.NewValues });

        return payments.Concat(payouts).Concat(switchedOff).OrderByDescending(r => r.At).Take(Limit);
    }

    private static async Task<string> ExplainAsync(IQueryable<ActivityRow> query)
    {
        await using var command = query.CreateDbCommand();
        command.CommandText = "EXPLAIN (ANALYZE, BUFFERS, COSTS OFF) " + command.CommandText;
        if (command.Connection!.State != System.Data.ConnectionState.Open)
        {
            await command.Connection.OpenAsync();
        }

        var plan = new StringBuilder();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            plan.AppendLine(reader.GetString(0));
        }

        return plan.ToString().TrimEnd();
    }

    private static async Task<double> TimeAsync(Func<Task> body, int runs)
    {
        await body();
        var samples = new List<double>();
        for (var i = 0; i < runs; i++)
        {
            var watch = Stopwatch.StartNew();
            await body();
            samples.Add(watch.Elapsed.TotalMilliseconds);
        }

        samples.Sort();
        return samples[samples.Count / 2];
    }
}
