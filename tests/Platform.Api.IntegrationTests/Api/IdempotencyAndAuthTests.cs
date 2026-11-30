using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Platform.Api.Payments;

namespace Platform.Api.IntegrationTests.Api;

[Collection(ApiCollection.Name)]
public sealed class IdempotencyAndAuthTests(ApiTestEnvironment env)
{
    private static string NewReference() => "IDEM-" + Guid.NewGuid().ToString("N")[..12];

    private static object Body(string reference, decimal amount = 10.00m, string provider = "mockpay-a") =>
        new { reference, amount, currency = "THB", provider };

    [Fact]
    public async Task Same_key_and_body_returns_the_stored_response_without_calling_the_provider_again()
    {
        using var tenant = await env.CreateTenantAsync();
        var reference = NewReference();
        var key = Guid.NewGuid().ToString();

        using var first = await tenant.CreateAsync("/v1/payments", Body(reference), key);
        var firstBody = await first.Content.ReadAsStringAsync();
        var providerCalls = env.Mock.Callbacks.Calls.Count(c => c.BodyText.Contains(reference, StringComparison.Ordinal));
        using var second = await tenant.CreateAsync("/v1/payments", Body(reference), key);

        first.StatusCode.Should().Be(HttpStatusCode.Created);
        second.StatusCode.Should().Be(HttpStatusCode.Created);
        (await second.Content.ReadAsStringAsync()).Should().Be(firstBody);
        (await env.WithDbAsync(db => db.Payments.CountAsync(p => p.Reference == reference))).Should().Be(1);
        await Task.Delay(300);
        env.Mock.Callbacks.Calls.Count(c => c.BodyText.Contains(reference, StringComparison.Ordinal)).Should().BeLessThanOrEqualTo(Math.Max(providerCalls, 1));
    }

    [Fact]
    public async Task Same_key_different_body_is_422()
    {
        using var tenant = await env.CreateTenantAsync();
        var key = Guid.NewGuid().ToString();

        using var first = await tenant.CreateAsync("/v1/payments", Body(NewReference()), key);
        using var second = await tenant.CreateAsync("/v1/payments", Body(NewReference()), key);

        first.StatusCode.Should().Be(HttpStatusCode.Created);
        second.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        second.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
    }

    [Fact]
    public async Task Same_key_reused_on_another_endpoint_is_422()
    {
        using var tenant = await env.CreateTenantAsync();
        var key = Guid.NewGuid().ToString();
        var reference = NewReference();

        using var payment = await tenant.CreateAsync("/v1/payments", Body(reference), key);
        using var payout = await tenant.CreateAsync("/v1/payouts", Body(reference), key);

        payout.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Concurrent_requests_with_one_key_create_one_payment()
    {
        using var tenant = await env.CreateTenantAsync();
        var key = Guid.NewGuid().ToString();
        var reference = NewReference();

        var statuses = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            using var response = await tenant.CreateAsync("/v1/payments", Body(reference), key);
            return response.StatusCode;
        }));

        statuses.Should().OnlyContain(s => s == HttpStatusCode.Created || s == HttpStatusCode.Conflict);
        statuses.Should().Contain(HttpStatusCode.Created);
        (await env.WithDbAsync(db => db.Payments.CountAsync(p => p.Reference == reference))).Should().Be(1);
    }

    [Fact]
    public async Task Idempotency_key_is_required()
    {
        using var tenant = await env.CreateTenantAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/v1/payments", UriKind.Relative)) { Content = JsonContent.Create(Body(NewReference())) };

        using var response = await tenant.Http.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("Idempotency-Key");
    }

    [Fact]
    public async Task Duplicate_reference_with_a_new_key_is_409_and_replayable()
    {
        using var tenant = await env.CreateTenantAsync();
        var reference = NewReference();
        var key = Guid.NewGuid().ToString();

        using var first = await tenant.CreateAsync("/v1/payments", Body(reference));
        using var duplicate = await tenant.CreateAsync("/v1/payments", Body(reference), key);
        using var replay = await tenant.CreateAsync("/v1/payments", Body(reference), key);

        duplicate.StatusCode.Should().Be(HttpStatusCode.Conflict);
        replay.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await replay.Content.ReadAsStringAsync()).Should().Be(await duplicate.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(null, 10.00, "THB", "mockpay-a", "reference")]
    [InlineData("R", 0, "THB", "mockpay-a", "amount")]
    [InlineData("R", 10.001, "THB", "mockpay-a", "amount")]
    [InlineData("R", 10.00, "thb", "mockpay-a", "currency")]
    [InlineData("R", 10.00, "THB", null, "provider")]
    public async Task Invalid_bodies_are_validation_problems(string? reference, double amount, string currency, string? provider, string field)
    {
        using var tenant = await env.CreateTenantAsync();

        using var response = await tenant.CreateAsync("/v1/payments", new { reference, amount = (decimal)amount, currency, provider });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain(field);
    }

    [Fact]
    public async Task Unknown_or_unconfigured_provider_is_422()
    {
        using var tenant = await env.CreateTenantAsync();

        using var response = await tenant.CreateAsync("/v1/payments", Body(NewReference(), provider: "mockpay-z"));

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Requests_without_or_with_a_bad_api_key_are_401()
    {
        using var anonymous = env.Api.CreateClient();
        using var bad = env.Api.CreateClient();
        bad.DefaultRequestHeaders.Add("X-Api-Key", "pbk_not-a-real-key");

        using var noKey = await anonymous.GetAsync(new Uri("/v1/payments/X", UriKind.Relative));
        using var badKey = await bad.GetAsync(new Uri("/v1/payments/X", UriKind.Relative));

        noKey.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        badKey.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        noKey.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
    }

    [Fact]
    public async Task Deactivated_tenant_is_rejected()
    {
        using var tenant = await env.CreateTenantAsync();
        using (var warm = await tenant.Http.GetAsync(new Uri("/v1/payments/X", UriKind.Relative)))
        {
            warm.StatusCode.Should().Be(HttpStatusCode.NotFound, "the key works and its config is now cached");
        }

        await ((Platform.Core.Services.TenantService)env.Api.Services.GetService(typeof(Platform.Core.Services.TenantService))!)
            .SetActiveAsync(tenant.TenantId, false, CancellationToken.None);

        using var response = await tenant.Http.GetAsync(new Uri("/v1/payments/X", UriKind.Relative));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Tenants_cannot_see_each_others_payments()
    {
        using var owner = await env.CreateTenantAsync();
        using var other = await env.CreateTenantAsync();
        var reference = NewReference();
        using var created = await owner.CreateAsync("/v1/payments", Body(reference));

        using var mine = await owner.Http.GetAsync(new Uri($"/v1/payments/{reference}", UriKind.Relative));
        using var theirs = await other.Http.GetAsync(new Uri($"/v1/payments/{reference}", UriKind.Relative));

        mine.StatusCode.Should().Be(HttpStatusCode.OK);
        theirs.StatusCode.Should().Be(HttpStatusCode.NotFound);
        theirs.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
    }

    [Fact]
    public async Task Tenant_id_in_the_body_is_ignored()
    {
        using var owner = await env.CreateTenantAsync();
        using var attacker = await env.CreateTenantAsync();
        var reference = NewReference();

        using var response = await attacker.CreateAsync("/v1/payments", new { reference, amount = 1.00m, currency = "THB", provider = "mockpay-a", tenantId = owner.TenantId });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var stored = await env.WithDbAsync(db => db.Payments.SingleAsync(p => p.Reference == reference));
        stored.TenantId.Should().Be(attacker.TenantId);
    }

    [Fact]
    public async Task Same_reference_is_allowed_for_different_tenants()
    {
        using var a = await env.CreateTenantAsync();
        using var b = await env.CreateTenantAsync();
        var reference = NewReference();

        using var first = await a.CreateAsync("/v1/payments", Body(reference));
        using var second = await b.CreateAsync("/v1/payments", Body(reference, provider: "mockpay-b"));

        first.StatusCode.Should().Be(HttpStatusCode.Created);
        second.StatusCode.Should().Be(HttpStatusCode.Created);
        (await second.Content.ReadFromJsonAsync<TransactionResponse>())!.Provider.Should().Be("mockpay-b");
    }
}
