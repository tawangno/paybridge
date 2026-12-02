using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Platform.Core.Entities;
using Platform.Core.Services;

namespace Platform.Api.IntegrationTests.Api;

/// <summary><c>GET /support/v1/payments/{reference}</c> for the AI chat agent (Phase 9).</summary>
[Collection(ApiCollection.Name)]
public sealed class SupportEndpointTests(ApiTestEnvironment env)
{
    [Fact]
    public async Task A_support_key_reads_its_tenants_payment_with_safe_fields_only()
    {
        using var tenant = await env.CreateTenantAsync();
        var reference = await CreatePaymentAsync(tenant);
        using var support = SupportClient(await IssueAsync(tenant.TenantId));

        using var response = await support.GetAsync(new Uri($"/support/v1/payments/{reference}", UriKind.Relative));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
            ["reference", "status", "amount", "currency", "provider", "failureCode", "createdAt", "updatedAt"],
            "internal ids, the provider's transaction id and merchant data are never exposed");
        body.RootElement.GetProperty("reference").GetString().Should().Be(reference);
        body.RootElement.GetProperty("amount").GetDecimal().Should().Be(42.50m);
    }

    [Fact]
    public async Task Keys_do_not_cross_over_between_the_v1_api_and_support()
    {
        using var tenant = await env.CreateTenantAsync();
        var reference = await CreatePaymentAsync(tenant);
        var supportKey = await IssueAsync(tenant.TenantId);
        using var support = SupportClient(supportKey);
        using var tenantKeyOnSupport = SupportClient(tenant.ApiKey);

        using var supportOnV1 = await support.GetAsync(new Uri($"/v1/payments/{reference}", UriKind.Relative));
        using var supportCreates = await support.PostAsync(new Uri("/v1/payments", UriKind.Relative), System.Net.Http.Json.JsonContent.Create(new { reference = "X", amount = 1m, currency = "THB", provider = "mockpay-a" }));
        using var tenantOnSupport = await tenantKeyOnSupport.GetAsync(new Uri($"/support/v1/payments/{reference}", UriKind.Relative));

        supportOnV1.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        supportCreates.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "a support key can never create anything");
        tenantOnSupport.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_support_key_cannot_see_another_tenants_payment()
    {
        using var owner = await env.CreateTenantAsync();
        using var other = await env.CreateTenantAsync();
        var reference = await CreatePaymentAsync(owner);
        using var support = SupportClient(await IssueAsync(other.TenantId));

        using var response = await support.GetAsync(new Uri($"/support/v1/payments/{reference}", UriKind.Relative));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Issuing_a_new_support_key_revokes_the_old_one_and_unknown_keys_are_rejected()
    {
        using var tenant = await env.CreateTenantAsync();
        var reference = await CreatePaymentAsync(tenant);
        using var old = SupportClient(await IssueAsync(tenant.TenantId));
        using var current = SupportClient(await IssueAsync(tenant.TenantId));
        using var unknown = SupportClient(ApiKeys.GenerateSupport());

        using var oldResponse = await old.GetAsync(new Uri($"/support/v1/payments/{reference}", UriKind.Relative));
        using var currentResponse = await current.GetAsync(new Uri($"/support/v1/payments/{reference}", UriKind.Relative));
        using var unknownResponse = await unknown.GetAsync(new Uri($"/support/v1/payments/{reference}", UriKind.Relative));

        oldResponse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        currentResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        unknownResponse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_support_key_stops_working_when_its_tenant_is_disabled()
    {
        using var tenant = await env.CreateTenantAsync();
        var reference = await CreatePaymentAsync(tenant);
        using var support = SupportClient(await IssueAsync(tenant.TenantId));

        await env.Api.Services.GetRequiredService<TenantService>().SetActiveAsync(tenant.TenantId, false, CancellationToken.None);
        using var response = await support.GetAsync(new Uri($"/support/v1/payments/{reference}", UriKind.Relative));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_support_key_reads_its_tenants_payout_with_safe_fields_only()
    {
        using var tenant = await env.CreateTenantAsync();
        using var other = await env.CreateTenantAsync();
        var reference = "SPO-" + Guid.NewGuid().ToString("N")[..10];
        using (var created = await tenant.CreateAsync("/v1/payouts", new { reference, amount = 20.50m, currency = "THB", provider = "mockpay-b" }))
        {
            created.StatusCode.Should().Be(HttpStatusCode.Created);
        }

        using var support = SupportClient(await IssueAsync(tenant.TenantId, SupportKeyPurpose.AiSupportChat));
        using var otherSupport = SupportClient(await IssueAsync(other.TenantId, SupportKeyPurpose.AiSupportChat));
        using var tenantKey = SupportClient(tenant.ApiKey);

        using var response = await support.GetAsync(new Uri($"/support/v1/payouts/{reference}", UriKind.Relative));
        using var asPayment = await support.GetAsync(new Uri($"/support/v1/payments/{reference}", UriKind.Relative));
        using var crossTenant = await otherSupport.GetAsync(new Uri($"/support/v1/payouts/{reference}", UriKind.Relative));
        using var withTenantKey = await tenantKey.GetAsync(new Uri($"/support/v1/payouts/{reference}", UriKind.Relative));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
            ["reference", "status", "amount", "currency", "provider", "failureCode", "createdAt", "updatedAt"]);
        body.RootElement.GetProperty("amount").GetDecimal().Should().Be(20.50m);
        body.RootElement.GetProperty("provider").GetString().Should().Be("mockpay-b");
        asPayment.StatusCode.Should().Be(HttpStatusCode.NotFound, "payouts and payments are looked up separately");
        crossTenant.StatusCode.Should().Be(HttpStatusCode.NotFound);
        withTenantKey.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "only support keys are accepted");
    }

    [Fact]
    public async Task Keys_of_different_purposes_do_not_revoke_each_other()
    {
        using var tenant = await env.CreateTenantAsync();
        var reference = await CreatePaymentAsync(tenant);
        var keys = env.Api.Services.GetRequiredService<SupportKeyService>();
        var manual = await IssueAsync(tenant.TenantId);
        var chat = await IssueAsync(tenant.TenantId, SupportKeyPurpose.AiSupportChat);
        var chat2 = await IssueAsync(tenant.TenantId, SupportKeyPurpose.AiSupportChat);
        var manual2 = await IssueAsync(tenant.TenantId);

        (await keys.FindActiveAsync(manual, CancellationToken.None)).Should().BeNull("a new manual key revokes the old manual key");
        (await keys.FindActiveAsync(chat, CancellationToken.None)).Should().BeNull("a new chat key revokes the old chat key");
        (await keys.FindActiveAsync(chat2, CancellationToken.None))!.Purpose.Should().Be(SupportKeyPurpose.AiSupportChat, "issuing a manual key leaves the chat key alone");
        (await keys.FindActiveAsync(manual2, CancellationToken.None))!.Purpose.Should().Be(SupportKeyPurpose.Manual);

        using var response = await SupportClient(chat2).GetAsync(new Uri($"/support/v1/payments/{reference}", UriKind.Relative));
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        (await keys.RevokeAsync(tenant.TenantId, SupportKeyPurpose.AiSupportChat, CancellationToken.None, chat)).Should().BeFalse("only that exact key is revoked");
        (await keys.RevokeAsync(tenant.TenantId, SupportKeyPurpose.AiSupportChat, CancellationToken.None)).Should().BeTrue();
        (await keys.RevokeAsync(tenant.TenantId, SupportKeyPurpose.AiSupportChat, CancellationToken.None)).Should().BeFalse("revoking twice is harmless");
        (await keys.FindActiveAsync(chat2, CancellationToken.None)).Should().BeNull();
        (await keys.FindActiveAsync(manual2, CancellationToken.None)).Should().NotBeNull("revoking the chat key leaves the manual key alone");
        (await keys.HasActiveAsync(tenant.TenantId, SupportKeyPurpose.AiSupportChat, CancellationToken.None)).Should().BeFalse();
        (await keys.HasActiveAsync(tenant.TenantId, SupportKeyPurpose.Manual, CancellationToken.None)).Should().BeTrue();
    }

    private Task<string> IssueAsync(Guid tenantId, SupportKeyPurpose purpose) =>
        env.Api.Services.GetRequiredService<SupportKeyService>().IssueAsync(tenantId, purpose, CancellationToken.None);

    private Task<string> IssueAsync(Guid tenantId) =>
        env.Api.Services.GetRequiredService<SupportKeyService>().IssueAsync(tenantId, CancellationToken.None);

    private HttpClient SupportClient(string key)
    {
        var client = env.Api.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", key);
        return client;
    }

    private static async Task<string> CreatePaymentAsync(TenantClient tenant)
    {
        var reference = "SUP-" + Guid.NewGuid().ToString("N")[..10];
        using var created = await tenant.CreateAsync("/v1/payments", new { reference, amount = 42.50m, currency = "THB", provider = "mockpay-a" });
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        return reference;
    }
}
