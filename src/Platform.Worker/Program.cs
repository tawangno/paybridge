using Platform.Core;
using Platform.Core.Cache;
using Platform.Core.Observability;
using Platform.Worker;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddPlatformLogging(builder.Configuration, "paybridge-worker", builder.Environment.IsDevelopment());
builder.Services.AddPlatformWorker(builder.Configuration);

var host = builder.Build();

if (builder.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    // Safe next to the API and Admin doing the same: EF Core takes a database lock while migrating.
    await host.Services.MigrateDatabaseAsync();
}

if (args.Contains("consistency-check", StringComparer.OrdinalIgnoreCase))
{
    // One-off command: compare the Redis tenant-config cache with the database and exit.
    // Exit codes: 0 consistent, 2 differences found, 1 Redis unavailable.
    var report = await host.Services.GetRequiredService<CacheConsistencyChecker>().CheckAsync(CancellationToken.None);
    Console.WriteLine(ConsistencyCheckOutput.Format(report));
    return report.RedisAvailable ? (report.IsConsistent ? 0 : 2) : 1;
}

await host.RunAsync();
return 0;
