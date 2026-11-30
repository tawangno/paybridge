using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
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
