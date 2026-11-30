using Platform.Core.Services;

namespace Platform.Api.Dev;

/// <summary>Seed values for local development, read from user-secrets or environment (never appsettings).</summary>
public sealed class DevSeedOptions
{
    public bool Enabled { get; set; }

    public string TenantName { get; set; } = "Demo Tenant";

    public string? ApiKey { get; set; }

    public string MockPayAMerchantId { get; set; } = "M001";

    public string? MockPayASecret { get; set; }

    public string MockPayBMerchantId { get; set; } = "M001";

    /// <summary>Optional read-only support key (pbs_...) for the demo tenant.</summary>
    public string? SupportApiKey { get; set; }

    public string? MockPayBSecret { get; set; }
}

/// <summary>Development only: ensures a demo tenant with accounts for both mock providers.</summary>
public static partial class DevSeeder
{
    public static async Task SeedAsync(IServiceProvider services, DevSeedOptions options, ILogger logger, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (!options.Enabled)
        {
            return;
        }

        if (string.IsNullOrEmpty(options.ApiKey) || string.IsNullOrEmpty(options.MockPayASecret) || string.IsNullOrEmpty(options.MockPayBSecret))
        {
            LogSkipped(logger);
            return;
        }

        var tenants = services.GetRequiredService<TenantService>();
        var accounts = services.GetRequiredService<ProviderAccountService>();

        var tenant = await tenants.FindByNameAsync(options.TenantName, ct)
            ?? (await tenants.CreateAsync(options.TenantName, ct, options.ApiKey)).Tenant;

        await accounts.UpsertAsync(tenant.Id, "mockpay-a", options.MockPayAMerchantId, options.MockPayASecret, ct);
        await accounts.UpsertAsync(tenant.Id, "mockpay-b", options.MockPayBMerchantId, options.MockPayBSecret, ct);
        if (!string.IsNullOrEmpty(options.SupportApiKey))
        {
            var supportKeys = services.GetRequiredService<SupportKeyService>();
            if (await supportKeys.FindActiveAsync(options.SupportApiKey, ct) is null)
            {
                await supportKeys.IssueAsync(tenant.Id, ct, options.SupportApiKey);
            }
        }

        LogSeeded(logger, options.TenantName);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dev seed enabled but ApiKey or mock secrets are missing; skipped.")]
    private static partial void LogSkipped(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Dev seed ensured tenant {TenantName} with mockpay-a and mockpay-b accounts.")]
    private static partial void LogSeeded(ILogger logger, string tenantName);
}
