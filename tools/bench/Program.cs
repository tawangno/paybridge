using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using Platform.Admin.Components.Config;
using Platform.Admin.Components.Pages;
using Platform.Admin.Services;
using Platform.Core;
using Platform.Core.Cache;
using Platform.Core.Data;
using StackExchange.Redis;

namespace PayBridge.Bench;

/// <summary>
/// Measures the admin/cache hot paths against the seeded benchmark database (see tools/seed).
///
///   dotnet run --project tools/bench -c Release -- --label baseline [--runs 7] [--out docs/benchmark/baseline.md]
///
/// Environment: PAYBRIDGE_BENCH_CONNECTION (database name must contain "bench") and PAYBRIDGE_BENCH_REDIS.
/// The benchmark uses Redis database 1 and deletes its <c>pb:*</c> keys between cold-cache runs.
/// </summary>
internal static class Program
{
    private static readonly ClaimsPrincipal Operator = new(new ClaimsIdentity(
        [new Claim(ClaimTypes.Name, "bench@paybridge.local"), new Claim(ClaimTypes.Role, "Operator")], "bench"));

    public static async Task<int> Main(string[] args)
    {
        var label = Arg(args, "--label") ?? "run";
        var runs = int.Parse(Arg(args, "--runs") ?? "7", CultureInfo.InvariantCulture);
        var output = Arg(args, "--out");
        var only = Arg(args, "--only");

        var connection = Environment.GetEnvironmentVariable("PAYBRIDGE_BENCH_CONNECTION")
            ?? throw new InvalidOperationException("Set PAYBRIDGE_BENCH_CONNECTION.");
        if (!connection.Contains("bench", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Refusing to run: the database name must contain 'bench' (the benchmark writes to it).");
        }

        var redis = (Environment.GetEnvironmentVariable("PAYBRIDGE_BENCH_REDIS") ?? "localhost:6379") + ",defaultDatabase=1";

        await using var services = BuildServices(connection, redis);
        if (args.Contains("--adr0002"))
        {
            var experiment = await Adr0002.RunAsync(services, runs);
            Console.WriteLine(experiment);
            if (output is not null)
            {
                await File.WriteAllTextAsync(output, experiment);
            }

            return 0;
        }

        var tenantIds = await TenantIdsAsync(services);
        var page400 = await CursorBeforeRowAsync(services, 9_976); // page 400 of 25 = rows 9,976-10,000
        var scenarios = Scenarios(services, tenantIds, page400)
            .Where(s => only is null || s.Name.StartsWith(only, StringComparison.Ordinal))
            .ToList();

        using var spans = new SpanCollector();
        var results = new List<Result>();
        foreach (var scenario in scenarios)
        {
            Console.Error.WriteLine($"{scenario.Name} ...");
            results.Add(await Runner.RunAsync(scenario, spans, runs));
        }

        var report = Report(label, runs, tenantIds.Count, results);
        Console.WriteLine(report);
        if (output is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
            await File.WriteAllTextAsync(output, report);
        }

        return 0;
    }

    private static IEnumerable<Scenario> Scenarios(ServiceProvider services, IReadOnlyList<Guid> tenants, string page400Cursor)
    {
        var editTenants = tenants.Take(100).ToList();

        yield return new Scenario(
            "editor.open",
            "Render the config editor (1,000 tenants in the list) and select one tenant",
            async run =>
            {
                await using var scope = services.CreateAsyncScope();
                await RenderAsync<TenantConfigEditor>(scope.ServiceProvider);
                _ = await scope.ServiceProvider.GetRequiredService<AdminOperations>().GetConfigAsync(Operator, tenants[run % tenants.Count]);
            });

        yield return new Scenario(
            "editor.save-100",
            "Edit and save the config of 100 tenants, one after another (as an operator would)",
            async run =>
            {
                await using var scope = services.CreateAsyncScope();
                var operations = scope.ServiceProvider.GetRequiredService<AdminOperations>();
                foreach (var tenantId in editTenants)
                {
                    var view = (await operations.GetConfigAsync(Operator, tenantId))!;
                    var edit = TenantConfigEdit.From(view, AdminOperations.ProviderNames);
                    foreach (var account in edit.Accounts)
                    {
                        // Alternate between two merchant ids so every run really changes something.
                        account.MerchantId = account.MerchantId.EndsWith('X') ? account.MerchantId[..^1] : account.MerchantId + "X";
                    }

                    await operations.SaveConfigAsync(Operator, tenantId, edit);
                }
            });

        yield return new Scenario(
            "payments.page",
            "Render the Payments page (no filter, page 1 of 1,000,000)",
            async run =>
            {
                await using var scope = services.CreateAsyncScope();
                await RenderAsync<Transactions>(scope.ServiceProvider);
            });

        foreach (var (name, filter) in new (string, TransactionFilter)[]
        {
            ("payments.filter-status", new TransactionFilter(Status: "Pending")),
            ("payments.filter-provider-7d", new TransactionFilter(Provider: "mockpay-b", From: DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-7)), To: DateOnly.FromDateTime(DateTime.UtcNow))),
            ("payments.filter-reference", new TransactionFilter(Reference: "SEED-0099")),
            ("payments.page-400", new TransactionFilter(After: page400Cursor)),
        })
        {
            yield return new Scenario(name, $"SearchTransactions {Describe(filter)}", async run =>
            {
                await using var scope = services.CreateAsyncScope();
                _ = await scope.ServiceProvider.GetRequiredService<AdminOperations>().SearchTransactionsAsync(Operator, filter);
            });
        }

        yield return new Scenario(
            "cache.cold-1000",
            "Read the config of all 1,000 tenants with an empty cache (DB load + Redis write each)",
            async run =>
            {
                var cache = services.GetRequiredService<TenantConfigCache>();
                foreach (var tenantId in tenants)
                {
                    _ = await cache.GetAsync(tenantId, CancellationToken.None);
                }
            },
            Before: () => ClearCacheAsync(services));

        yield return new Scenario(
            "cache.warm-1000",
            "Warm the cache for all 1,000 tenants at once (TenantConfigCache.WarmAsync: chunks of 500, pipelined writes)",
            async run => _ = await services.GetRequiredService<TenantConfigCache>().WarmAsync(CancellationToken.None),
            Before: () => ClearCacheAsync(services));

        yield return new Scenario(
            "cache.consistency-check",
            "consistency-check over a fully cached Redis (1,000 configs + their index keys)",
            async run => _ = await services.GetRequiredService<CacheConsistencyChecker>().CheckAsync(CancellationToken.None),
            Before: () => WarmCacheAsync(services, tenants));
    }

    private static async Task RenderAsync<TComponent>(IServiceProvider services)
        where TComponent : IComponent
    {
        var auth = services.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(CascadingValue<object>.Value)] = auth,
                [nameof(CascadingValue<object>.IsFixed)] = true,
                [nameof(CascadingValue<object>.ChildContent)] = (RenderFragment)(b =>
                {
                    b.OpenComponent<TComponent>(0);
                    b.CloseComponent();
                }),
            });
            var root = await renderer.RenderComponentAsync<CascadingValue<Task<AuthenticationState>>>(parameters);
            await root.QuiescenceTask;
            return root.ToHtmlString();
        });

        if (html.Length < 200)
        {
            throw new InvalidOperationException($"{typeof(TComponent).Name} rendered almost nothing: {html}");
        }
    }

    private static ServiceProvider BuildServices(string connection, string redis)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Postgres"] = connection,
            ["Redis:ConnectionString"] = redis,
        }).Build();

        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddPlatformCore(configuration);
        services.AddLocalization(o => o.ResourcesPath = "Resources");
        services.AddScoped<AdminOperations>();
        services.AddScoped<ITenantConfigSource, AdminTenantConfigSource>();
        services.AddSingleton<AuthenticationStateProvider>(new FixedAuthenticationStateProvider(Operator));
        services.AddSingleton<NavigationManager>(new BenchNavigationManager());
        services.AddSingleton<IJSRuntime, NoJsRuntime>();
        return services.BuildServiceProvider();
    }

    /// <summary>Cursor of the row just before <paramref name="row"/> (1-based) in the newest-first list (untimed setup).</summary>
    private static async Task<string> CursorBeforeRowAsync(IServiceProvider services, int row)
    {
        await using var db = await services.GetRequiredService<IDbContextFactory<AppReadOnlyDbContext>>().CreateDbContextAsync();
        var last = await db.Payments.OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id)
            .Skip(row - 2).Select(p => new { p.CreatedAt, p.Id }).FirstAsync();
        return TransactionCursor.Format(last.CreatedAt, last.Id);
    }

    private static async Task<IReadOnlyList<Guid>> TenantIdsAsync(IServiceProvider services)
    {
        await using var db = await services.GetRequiredService<IDbContextFactory<AppReadOnlyDbContext>>().CreateDbContextAsync();
        var ids = await db.Tenants.OrderBy(t => t.Name).Select(t => t.Id).ToListAsync();
        if (ids.Count < 100)
        {
            throw new InvalidOperationException("Seed the benchmark database first (tools/seed).");
        }

        return ids;
    }

    private static async Task ClearCacheAsync(IServiceProvider services)
    {
        var registry = services.GetRequiredService<RedisConnectionRegistry>();
        var db = (await registry.GetWriterAsync(RedisDomain.Config))!;
        foreach (var server in await registry.GetWriterServersAsync(RedisDomain.Config))
        {
            var keys = new List<RedisKey>();
            await foreach (var key in server.KeysAsync(db.Database, "pb:*", pageSize: 1000))
            {
                keys.Add(key);
            }

            foreach (var chunk in keys.Chunk(1000))
            {
                await db.KeyDeleteAsync(chunk);
            }
        }
    }

    private static async Task WarmCacheAsync(IServiceProvider services, IReadOnlyList<Guid> tenants)
    {
        var cache = services.GetRequiredService<TenantConfigCache>();
        foreach (var tenantId in tenants)
        {
            _ = await cache.GetAsync(tenantId, CancellationToken.None);
        }
    }

    private static string Report(string label, int runs, int tenants, IReadOnlyList<Result> results)
    {
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"# Benchmark: {label}");
        text.AppendLine();
        text.AppendLine(CultureInfo.InvariantCulture, $"- Date (UTC): {DateTime.UtcNow:yyyy-MM-dd HH:mm}");
        text.AppendLine(CultureInfo.InvariantCulture, $"- Machine: {Environment.ProcessorCount} logical CPUs, {Environment.OSVersion}, .NET {Environment.Version}");
        text.AppendLine(CultureInfo.InvariantCulture, $"- Dataset: {tenants:N0} tenants (tools/seed); runs per scenario: {runs} after 1 warm-up, median reported");
        text.AppendLine("- DB = time inside Npgsql command spans; Cache = time inside Redis spans; Other = total − DB − Cache (rendering / CPU / waiting)");
        text.AppendLine();
        text.AppendLine("| Scenario | Total ms | DB ms | DB cmds | Cache ms | Redis calls | Other ms | Min–max total ms |");
        text.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|");
        foreach (var r in results)
        {
            text.AppendLine(CultureInfo.InvariantCulture,
                $"| `{r.Name}` | {r.Total:F1} | {r.Db:F1} | {r.DbCommands} | {r.Cache:F1} | {r.CacheCalls} | {r.Other:F1} | {r.MinTotal:F1}–{r.MaxTotal:F1} |");
        }

        text.AppendLine();
        foreach (var r in results)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"- `{r.Name}`: {r.Description}");
        }

        return text.ToString();
    }

    private static string Describe(TransactionFilter f) =>
        string.Join(", ", new[]
        {
            f.Status is null ? null : $"status={f.Status}",
            f.Provider is null ? null : $"provider={f.Provider}",
            f.From is null ? null : "last 7 days",
            f.Reference is null ? null : $"reference starts with {f.Reference}",
            f.After is null ? null : "page 400 (rows 9,976-10,000) via keyset cursor",
        }.Where(s => s is not null));

    private static string? Arg(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }
}
