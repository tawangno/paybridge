using System.Net;
using System.Net.Http.Json;
using System.Text;
using FluentAssertions;
using Gateway.Integration.Providers.MockPayA;
using Microsoft.EntityFrameworkCore;
using Platform.Api.IntegrationTests.MockProviders;
using Platform.Api.Payments;
using Platform.Core.Entities;

namespace Platform.Api.IntegrationTests.Api;

[Collection(ApiCollection.Name)]
public sealed class PaymentFlowTests(ApiTestEnvironment env)
{
    public static TheoryData<string> Providers => new() { "mockpay-a", "mockpay-b" };

    private static string NewReference() => "ORD-" + Guid.NewGuid().ToString("N")[..12];

    private static object Body(string reference, string provider, decimal amount = 150.00m, string? simulate = null) =>
        new
        {
            reference,
            amount,
            currency = "THB",
            provider,
            providerOptions = simulate is null ? null : new Dictionary<string, string> { ["simulate"] = simulate },
        };

    private async Task<TransactionResponse> WaitForStatusAsync(TenantClient tenant, string path, string status)
    {
        TransactionResponse? last = null;
        for (var i = 0; i < 100; i++)
        {
            last = await tenant.Http.GetFromJsonAsync<TransactionResponse>(new Uri(path, UriKind.Relative));
            if (last!.Status == status)
            {
                return last;
            }

            await Task.Delay(50);
        }

        last!.Status.Should().Be(status);
        return last;
    }

    private Task<int> LedgerCountAsync(Guid tenantId, string reference, bool payout = false) =>
        env.WithDbAsync(db => payout
            ? db.LedgerEntries.CountAsync(l => db.Payouts.Any(p => p.Id == l.PayoutId && p.TenantId == tenantId && p.Reference == reference))
            : db.LedgerEntries.CountAsync(l => db.Payments.Any(p => p.Id == l.PaymentId && p.TenantId == tenantId && p.Reference == reference)));

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task Payment_succeeds_via_callback_with_exactly_one_ledger_entry(string provider)
    {
        using var tenant = await env.CreateTenantAsync();
        var reference = NewReference();

        using var created = await tenant.CreateAsync("/v1/payments", Body(reference, provider));

        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var body = await created.Content.ReadFromJsonAsync<TransactionResponse>();
        body!.Status.Should().Be("Pending");
        body.ProviderTransactionId.Should().NotBeNullOrEmpty();
        body.Amount.Should().Be(150.00m);

        var final = await WaitForStatusAsync(tenant, $"/v1/payments/{reference}", "Succeeded");
        final.ProviderTransactionId.Should().Be(body.ProviderTransactionId);
        (await LedgerCountAsync(tenant.TenantId, reference)).Should().Be(1);

        var ledger = await env.WithDbAsync(db => db.LedgerEntries.SingleAsync(l => db.Payments.Any(p => p.Id == l.PaymentId && p.Reference == reference)));
        ledger.Amount.Should().Be(150.00m);
        ledger.Direction.Should().Be(LedgerDirection.Credit);
        ledger.TenantId.Should().Be(tenant.TenantId);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task Duplicate_callback_does_not_add_a_second_ledger_entry(string provider)
    {
        using var tenant = await env.CreateTenantAsync();
        var reference = NewReference();

        using var created = await tenant.CreateAsync("/v1/payments", Body(reference, provider, simulate: "duplicate_callback"));
        created.StatusCode.Should().Be(HttpStatusCode.Created);

        await env.Mock.Callbacks.WaitForAsync(c => c.BodyText.Contains(reference, StringComparison.Ordinal), count: 2);
        await WaitForStatusAsync(tenant, $"/v1/payments/{reference}", "Succeeded");
        await Task.Delay(200);

        (await LedgerCountAsync(tenant.TenantId, reference)).Should().Be(1);
        var logs = await env.WithDbAsync(db => db.CallbackLogs.Where(l => l.RawBody.Contains(reference)).ToListAsync());
        logs.Should().HaveCount(2).And.OnlyContain(l => l.SignatureValid);
        logs.Select(l => l.Outcome).Should().BeEquivalentTo("Changed", "AlreadyApplied");
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task Payout_succeeds_with_a_debit_entry(string provider)
    {
        using var tenant = await env.CreateTenantAsync();
        var reference = NewReference();

        using var created = await tenant.CreateAsync("/v1/payouts", Body(reference, provider, 20.50m));

        created.StatusCode.Should().Be(HttpStatusCode.Created);
        await WaitForStatusAsync(tenant, $"/v1/payouts/{reference}", "Succeeded");
        (await LedgerCountAsync(tenant.TenantId, reference, payout: true)).Should().Be(1);
        var entry = await env.WithDbAsync(db => db.LedgerEntries.SingleAsync(l => db.Payouts.Any(p => p.Id == l.PayoutId && p.Reference == reference)));
        entry.Direction.Should().Be(LedgerDirection.Debit);
    }

    [Fact]
    public async Task Forged_callback_is_rejected_logged_and_changes_nothing()
    {
        using var tenant = await env.CreateTenantAsync();
        var reference = NewReference();
        using var created = await tenant.CreateAsync("/v1/payments", Body(reference, "mockpay-a", simulate: "timeout"));
        var before = await tenant.Http.GetFromJsonAsync<TransactionResponse>(new Uri($"/v1/payments/{reference}", UriKind.Relative));

        var fields = new Dictionary<string, string>
        {
            ["merchantId"] = tenant.MerchantA,
            ["reference"] = reference,
            ["transactionId"] = "FORGED",
            ["amount"] = "15000",
            ["currency"] = "THB",
            ["status"] = "SUCCESS",
            ["type"] = "payment",
        };
        fields["sign"] = MockPayASigner.Sign(fields.Select(f => new KeyValuePair<string, string?>(f.Key, f.Value)), "attacker-guess-0123456789");
        using var anonymous = env.Api.CreateClient();

        using var response = await anonymous.PostAsync(new Uri("/callbacks/mockpay-a", UriKind.Relative), MockProviders.MockPayATests.Json(fields));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var after = await tenant.Http.GetFromJsonAsync<TransactionResponse>(new Uri($"/v1/payments/{reference}", UriKind.Relative));
        after!.Status.Should().Be(before!.Status).And.NotBe("Succeeded");
        (await LedgerCountAsync(tenant.TenantId, reference)).Should().Be(0);
        var log = await env.WithDbAsync(db => db.CallbackLogs.Where(l => l.RawBody.Contains("FORGED") && l.RawBody.Contains(reference)).SingleAsync());
        log.SignatureValid.Should().BeFalse();
        log.Outcome.Should().Be("INVALID_SIGNATURE");
        log.ProcessedAt.Should().BeNull();
    }

    [Fact]
    public async Task Correctly_signed_callback_with_wrong_amount_is_refused()
    {
        using var tenant = await env.CreateTenantAsync();
        var reference = NewReference();
        using var created = await tenant.CreateAsync("/v1/payments", Body(reference, "mockpay-a", simulate: "timeout"));

        var fields = new Dictionary<string, string>
        {
            ["merchantId"] = tenant.MerchantA,
            ["reference"] = reference,
            ["transactionId"] = "TXN-X",
            ["amount"] = "99999",
            ["currency"] = "THB",
            ["status"] = "SUCCESS",
            ["type"] = "payment",
        };
        fields["sign"] = MockPayASigner.Sign(fields.Select(f => new KeyValuePair<string, string?>(f.Key, f.Value)), TestSecrets.MockPayA);
        using var anonymous = env.Api.CreateClient();

        using var response = await anonymous.PostAsync(new Uri("/callbacks/mockpay-a", UriKind.Relative), MockProviders.MockPayATests.Json(fields));

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await LedgerCountAsync(tenant.TenantId, reference)).Should().Be(0);
    }

    [Fact]
    public async Task Concurrent_duplicate_callbacks_produce_one_ledger_entry()
    {
        using var tenant = await env.CreateTenantAsync();
        var reference = NewReference();
        using var created = await tenant.CreateAsync("/v1/payments", Body(reference, "mockpay-a", simulate: "timeout"));
        var txn = (await created.Content.ReadFromJsonAsync<TransactionResponse>())!.ProviderTransactionId;

        var fields = new Dictionary<string, string>
        {
            ["merchantId"] = tenant.MerchantA,
            ["reference"] = reference,
            ["transactionId"] = txn ?? "TXN-RACE",
            ["amount"] = "15000",
            ["currency"] = "THB",
            ["status"] = "SUCCESS",
            ["type"] = "payment",
        };
        fields["sign"] = MockPayASigner.Sign(fields.Select(f => new KeyValuePair<string, string?>(f.Key, f.Value)), TestSecrets.MockPayA);

        var responses = await Task.WhenAll(Enumerable.Range(0, 12).Select(async _ =>
        {
            using var client = env.Api.CreateClient();
            using var response = await client.PostAsync(new Uri("/callbacks/mockpay-a", UriKind.Relative), MockProviders.MockPayATests.Json(fields));
            return response.StatusCode;
        }));

        responses.Should().OnlyContain(s => s == HttpStatusCode.OK);
        (await LedgerCountAsync(tenant.TenantId, reference)).Should().Be(1);
        (await WaitForStatusAsync(tenant, $"/v1/payments/{reference}", "Succeeded")).Status.Should().Be("Succeeded");
    }

    [Fact]
    public async Task Callback_for_unknown_provider_or_merchant_is_rejected()
    {
        using var client = env.Api.CreateClient();

        using var unknownProvider = await client.PostAsync(new Uri("/callbacks/nope", UriKind.Relative), new StringContent("{}", Encoding.UTF8, "application/json"));
        using var unknownMerchant = await client.PostAsync(
            new Uri("/callbacks/mockpay-a", UriKind.Relative),
            MockProviders.MockPayATests.Json(new Dictionary<string, string> { ["merchantId"] = "NOBODY", ["sign"] = "X" }));

        unknownProvider.StatusCode.Should().Be(HttpStatusCode.NotFound);
        unknownMerchant.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task Timeout_and_incomplete_responses_leave_the_payment_pending(string provider)
    {
        using var tenant = await env.CreateTenantAsync();
        var incomplete = NewReference();

        using var response = await tenant.CreateAsync("/v1/payments", Body(incomplete, provider, simulate: "malformed"));

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var body = await response.Content.ReadFromJsonAsync<TransactionResponse>();
        body!.Status.Should().Be("Pending");
        body.ProviderTransactionId.Should().BeNull();
    }

    [Fact]
    public async Task Provider_rejection_marks_the_payment_failed()
    {
        using var tenant = await env.CreateTenantAsync();
        await env.WithDbAsync(async db =>
        {
            var account = await db.ProviderAccounts.SingleAsync(a => a.TenantId == tenant.TenantId && a.Provider == "mockpay-b");
            db.Remove(account);
            return await db.SaveChangesAsync();
        });
        var accounts = env.Api.Services.GetService(typeof(Platform.Core.Services.ProviderAccountService)) as Platform.Core.Services.ProviderAccountService;
        await accounts!.UpsertAsync(tenant.TenantId, "mockpay-b", tenant.MerchantB, "wrong-secret-for-provider-0123", CancellationToken.None);
        var reference = NewReference();

        using var response = await tenant.CreateAsync("/v1/payments", Body(reference, "mockpay-b"));

        var body = await response.Content.ReadFromJsonAsync<TransactionResponse>();
        body!.Status.Should().Be("Failed");
        body.FailureCode.Should().Be("INVALID_SIGNATURE");
    }
}
