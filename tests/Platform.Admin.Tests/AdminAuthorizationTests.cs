using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Platform.Admin.Security;
using Platform.Admin.Services;
using Platform.Core.Cache;
using Platform.Core.Data;
using Platform.Core.Services;

namespace Platform.Admin.Tests;

/// <summary>
/// Role checks happen in the service before any data access: the database factories here throw if touched,
/// so "UnauthorizedAccessException" proves the guard ran first and "DB touched" proves the role was allowed.
/// </summary>
public class AdminAuthorizationTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    private static AdminOperations Operations()
    {
        var write = new ThrowingFactory<AppDbContext>();
        var read = new ThrowingFactory<AppReadOnlyDbContext>();
        var cache = new TenantConfigCache(
            new RedisConnectionRegistry(Options.Create(new RedisOptions()), NullLogger<RedisConnectionRegistry>.Instance),
            read,
            NullLogger<TenantConfigCache>.Instance);
        var protector = new SecretProtector(new EphemeralDataProtectionProvider());
        return new AdminOperations(
            new TenantService(write, read, cache, TimeProvider.System),
            new SupportKeyService(write, read, TimeProvider.System),
            new ProviderAccountService(write, cache, protector),
            new AuditService(write, TimeProvider.System),
            protector,
            read);
    }

    private static ClaimsPrincipal User(string? role) =>
        role is null
            ? new ClaimsPrincipal(new ClaimsIdentity())
            : new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, role + "@test"), new Claim(ClaimTypes.Role, role)], "test"));

    private static TenantConfigEdit Edit() => new()
    {
        Accounts = [new ProviderAccountEdit { Provider = "mockpay-a", MerchantId = "M1", NewSecret = "s", IsEnabled = true }],
    };

    public static TheoryData<string, Func<AdminOperations, ClaimsPrincipal, Task>> Mutations => new()
    {
        { "CreateTenant", (o, u) => o.CreateTenantAsync(u, "New tenant") },
        { "DisableTenant", (o, u) => o.SetTenantActiveAsync(u, Tenant, false) },
        { "RotateApiKey", (o, u) => o.RotateApiKeyAsync(u, Tenant) },
        { "IssueSupportKey", (o, u) => o.IssueSupportKeyAsync(u, Tenant) },
        { "SaveConfig", (o, u) => o.SaveConfigAsync(u, Tenant, Edit()) },
        { "ToggleProvider", (o, u) => o.SetProviderEnabledAsync(u, Tenant, "mockpay-a", false) },
    };

    public static TheoryData<string, Func<AdminOperations, ClaimsPrincipal, Task>> Reads => new()
    {
        { "ListTenants", (o, u) => o.ListTenantsAsync(u) },
        { "GetConfig", (o, u) => o.GetConfigAsync(u, Tenant) },
        { "SearchTransactions", (o, u) => o.SearchTransactionsAsync(u, new TransactionFilter()) },
        { "CallbackLogs", (o, u) => o.CallbackLogsAsync(u, "mockpay-a", "R") },
        { "DailyTotals", (o, u) => o.DailyTotalsAsync(u, 7) },
        { "Audit", (o, u) => o.AuditAsync(u, 10) },
    };

    [Theory]
    [MemberData(nameof(Mutations))]
    public async Task Viewer_cannot_change_anything(string name, Func<AdminOperations, ClaimsPrincipal, Task> mutation)
    {
        var act = () => mutation(Operations(), User(AdminRoles.Viewer));

        await act.Should().ThrowAsync<UnauthorizedAccessException>(name);
    }

    [Theory]
    [MemberData(nameof(Mutations))]
    public async Task Anonymous_users_cannot_change_anything(string name, Func<AdminOperations, ClaimsPrincipal, Task> mutation)
    {
        var act = () => mutation(Operations(), User(null));

        await act.Should().ThrowAsync<UnauthorizedAccessException>(name);
    }

    [Theory]
    [MemberData(nameof(Reads))]
    public async Task Viewer_can_read(string name, Func<AdminOperations, ClaimsPrincipal, Task> read)
    {
        var act = () => read(Operations(), User(AdminRoles.Viewer));

        (await act.Should().ThrowAsync<InvalidOperationException>(name)).WithMessage("DB touched");
    }

    [Theory]
    [MemberData(nameof(Reads))]
    public async Task Anonymous_users_cannot_read(string name, Func<AdminOperations, ClaimsPrincipal, Task> read)
    {
        var act = () => read(Operations(), User(null));

        await act.Should().ThrowAsync<UnauthorizedAccessException>(name);
    }

    [Theory]
    [InlineData("CreateTenant")]
    [InlineData("DisableTenant")]
    [InlineData("RotateApiKey")]
    [InlineData("IssueSupportKey")]
    public async Task Operator_cannot_manage_tenants(string name)
    {
        var mutation = (Func<AdminOperations, ClaimsPrincipal, Task>)Mutations.Single(m => (string)m[0] == name)[1];

        var act = () => mutation(Operations(), User(AdminRoles.Operator));

        await act.Should().ThrowAsync<UnauthorizedAccessException>();
    }

    [Theory]
    [InlineData(AdminRoles.Operator, "SaveConfig")]
    [InlineData(AdminRoles.Operator, "ToggleProvider")]
    [InlineData(AdminRoles.Admin, "CreateTenant")]
    [InlineData(AdminRoles.Admin, "RotateApiKey")]
    [InlineData(AdminRoles.Admin, "SaveConfig")]
    public async Task Allowed_roles_pass_the_guard(string role, string name)
    {
        var mutation = (Func<AdminOperations, ClaimsPrincipal, Task>)Mutations.Single(m => (string)m[0] == name)[1];

        var act = () => mutation(Operations(), User(role));

        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("DB touched");
    }

    [Fact]
    public void Role_helpers_match_the_policy()
    {
        User(AdminRoles.Viewer).MayView().Should().BeTrue();
        User(AdminRoles.Viewer).MayOperate().Should().BeFalse();
        User(AdminRoles.Operator).MayOperate().Should().BeTrue();
        User(AdminRoles.Operator).MayAdminister().Should().BeFalse();
        User(AdminRoles.Admin).MayAdminister().Should().BeTrue();
        User(null).MayView().Should().BeFalse();
    }

    [Fact]
    public void Audit_masks_secret_like_fields()
    {
        var masked = AuditService.Mask(new Dictionary<string, object?>
        {
            ["MerchantId"] = "M1",
            ["Secret"] = "s3cr3t",
            ["WebhookSecret"] = "w",
            ["ApiKey"] = "pbk_x",
            ["password"] = "p",
            ["Empty_Secret"] = null,
        });

        masked["MerchantId"].Should().Be("M1");
        masked["Secret"].Should().Be(AuditService.Masked);
        masked["WebhookSecret"].Should().Be(AuditService.Masked);
        masked["ApiKey"].Should().Be(AuditService.Masked);
        masked["password"].Should().Be(AuditService.Masked);
        masked["Empty_Secret"].Should().BeNull();
    }

    [Fact]
    public void Config_edit_fingerprint_tracks_changes_and_ignores_untyped_secrets()
    {
        var view = new TenantConfigView(Tenant, "T", "https://t.example/hook", true, [new ProviderAccountView("mockpay-a", "M1", true, true)]);
        var edit = TenantConfigEdit.From(view, AdminOperations.ProviderNames);
        var original = edit.Fingerprint();

        edit.Accounts.Single(a => a.Provider == "mockpay-b").IsUnused.Should().BeTrue();
        edit.Accounts[0].NewSecret = string.Empty;
        edit.Fingerprint().Should().Be(original);
        edit.Accounts[0].NewSecret = "new";
        edit.Fingerprint().Should().NotBe(original);
    }

    private sealed class ThrowingFactory<T> : IDbContextFactory<T>
        where T : DbContext
    {
        public T CreateDbContext() => throw new InvalidOperationException("DB touched");

        public Task<T> CreateDbContextAsync(CancellationToken cancellationToken = default) => throw new InvalidOperationException("DB touched");
    }
}
