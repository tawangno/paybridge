extern alias AdminHost;

using System.Net;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Core.Data;
using Platform.Core.Services;
using Admin = AdminHost::Platform.Admin.Services;

namespace Platform.Api.IntegrationTests.Api;

/// <summary>AdminOperations against the real database (queries must translate; audit must mask secrets).</summary>
[Collection(ApiCollection.Name)]
public sealed class AdminOperationsTests(ApiTestEnvironment env)
{
    private static readonly ClaimsPrincipal Operator = new(new ClaimsIdentity(
        [new Claim(ClaimTypes.Name, "operator@test"), new Claim(ClaimTypes.Role, "Operator")], "test"));

    private Admin.AdminOperations Operations() => new(
        env.Api.Services.GetRequiredService<TenantService>(),
        env.Api.Services.GetRequiredService<SupportKeyService>(),
        env.Api.Services.GetRequiredService<ProviderAccountService>(),
        env.Api.Services.GetRequiredService<AuditService>(),
        env.Api.Services.GetRequiredService<SecretProtector>(),
        env.Api.Services.GetRequiredService<IDbContextFactory<AppReadOnlyDbContext>>());

    [Fact]
    public async Task Read_queries_translate_and_return_data()
    {
        using var tenant = await env.CreateTenantAsync();
        var reference = "ADM-" + Guid.NewGuid().ToString("N")[..10];
        using (var created = await tenant.CreateAsync("/v1/payments", new { reference, amount = 12.34m, currency = "THB", provider = "mockpay-a" }))
        {
            created.StatusCode.Should().Be(HttpStatusCode.Created);
        }

        await env.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("REFRESH MATERIALIZED VIEW daily_payment_summary"));
        var operations = Operations();

        (await operations.ListTenantsAsync(Operator)).Should().Contain(t => t.Id == tenant.TenantId && t.EnabledProviders == 2 && t.IsConfigured);
        (await operations.DailyTotalsAsync(Operator, 7)).Should().NotBeEmpty();
        var page = await operations.SearchTransactionsAsync(Operator, new Admin.TransactionFilter(Reference: reference, Provider: "mockpay-a"));
        page.TotalCount.Should().Be(1);
        page.Items.Single().TenantName.Should().StartWith("Tenant ");
        (await operations.SearchTransactionsAsync(Operator, new Admin.TransactionFilter(Kind: "payouts", Status: "Succeeded", From: DateOnly.FromDateTime(DateTime.UtcNow), To: DateOnly.FromDateTime(DateTime.UtcNow)))).Should().NotBeNull();
        await env.Mock.Callbacks.WaitForAsync(c => c.BodyText.Contains(reference, StringComparison.Ordinal));
        await Task.Delay(300);
        (await operations.CallbackLogsAsync(Operator, "mockpay-a", reference)).Should().NotBeEmpty();
    }

    [Fact]
    public async Task Keyset_pages_cover_every_row_once_newest_first()
    {
        using var tenant = await env.CreateTenantAsync();
        var prefix = "KEY-" + Guid.NewGuid().ToString("N")[..8] + "-";
        for (var i = 0; i < 7; i++)
        {
            using var created = await tenant.CreateAsync("/v1/payments", new { reference = prefix + i, amount = 1m + i, currency = "THB", provider = "mockpay-b" });
            created.StatusCode.Should().Be(HttpStatusCode.Created);
        }

        var operations = Operations();
        var first = await operations.SearchTransactionsAsync(Operator, new Admin.TransactionFilter(Reference: prefix, PageSize: 5));
        var second = await operations.SearchTransactionsAsync(Operator, new Admin.TransactionFilter(Reference: prefix, PageSize: 5, After: first.NextCursor));

        first.TotalCount.Should().Be(7);
        first.Items.Should().HaveCount(5);
        first.NextCursor.Should().NotBeNull();
        second.Items.Should().HaveCount(2);
        second.NextCursor.Should().BeNull("the second page is the last");
        var all = first.Items.Concat(second.Items).ToList();
        all.Select(r => r.Reference).Should().OnlyHaveUniqueItems().And.HaveCount(7);
        all.Select(r => r.CreatedAt).Should().BeInDescendingOrder();
        (await operations.SearchTransactionsAsync(Operator, new Admin.TransactionFilter(Reference: prefix, PageSize: 5, After: "garbage")))
            .Items.Should().HaveCount(5, "an unreadable cursor starts from the newest page");
    }

    [Fact]
    public async Task Saving_config_keeps_blank_secrets_never_exposes_them_and_masks_the_audit()
    {
        using var tenant = await env.CreateTenantAsync();
        var operations = Operations();
        var view = (await operations.GetConfigAsync(Operator, tenant.TenantId))!;
        view.Accounts.Should().OnlyContain(a => a.HasSecret);

        var edit = Admin.TenantConfigEdit.From(view, Admin.AdminOperations.ProviderNames);
        edit.Accounts.Single(a => a.Provider == "mockpay-b").IsEnabled = false;
        edit.Accounts.Single(a => a.Provider == "mockpay-a").MerchantId = tenant.MerchantA + "X";
        edit.WebhookUrl = "https://tenant.example/hooks";
        edit.NewWebhookSecret = "webhook-secret-value-123";
        await operations.SaveConfigAsync(Operator, tenant.TenantId, edit);

        var accounts = env.Api.Services.GetRequiredService<ProviderAccountService>();
        var a = await accounts.FindForTenantAsync(tenant.TenantId, "mockpay-a", CancellationToken.None);
        a!.MerchantId.Should().Be(tenant.MerchantA + "X");
        a.Secret.Should().Be(MockProviders.TestSecrets.MockPayA, "a blank secret keeps the stored one");
        (await accounts.FindForTenantAsync(tenant.TenantId, "mockpay-b", CancellationToken.None)).Should().BeNull("the channel was switched off");

        var audit = await env.WithDbAsync(db => db.AuditLogs.Where(l => l.EntityId.StartsWith(tenant.TenantId.ToString())).ToListAsync());
        audit.Should().Contain(l => l.Action == "ProviderAccount.Update" && l.UserName == "operator@test");
        audit.Should().Contain(l => l.Action == "Tenant.Webhook");
        string.Join("\n", audit.Select(l => l.OldValues + l.NewValues)).Should()
            .NotContain("webhook-secret-value-123").And.NotContain(MockProviders.TestSecrets.MockPayA);
    }
}
