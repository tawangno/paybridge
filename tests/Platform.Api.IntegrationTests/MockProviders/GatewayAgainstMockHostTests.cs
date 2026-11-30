using System.Text;
using FluentAssertions;
using Gateway.Integration;
using Gateway.Integration.Abstractions;
using Gateway.Integration.Providers.MockPayA;
using Gateway.Integration.Providers.MockPayB;
using Microsoft.Extensions.Options;

namespace Platform.Api.IntegrationTests.MockProviders;

/// <summary>
/// End-to-end compatibility: the real Gateway.Integration clients against the real mock host (in memory).
/// </summary>
public sealed class GatewayAgainstMockHostTests(MockProvidersFactory factory) : IClassFixture<MockProvidersFactory>
{
    public static TheoryData<string> Providers => new() { "mockpay-a", "mockpay-b" };

    private static readonly Uri CallbackUrl = new("https://merchant.example/gateway-e2e");

    private IPaymentProvider Provider(string name, TimeSpan? timeout = null)
    {
        var options = Options.Create(new GatewayIntegrationOptions
        {
            MockPayA = new ProviderEndpointOptions { BaseAddress = new Uri("http://localhost/mockpay-a/"), Timeout = timeout ?? TimeSpan.FromSeconds(5) },
            MockPayB = new ProviderEndpointOptions { BaseAddress = new Uri("http://localhost/mockpay-b/"), Timeout = timeout ?? TimeSpan.FromSeconds(5) },
        });
        var http = new HttpClient(factory.Server.CreateHandler()) { BaseAddress = new Uri($"http://localhost/{name}/") };
        var logs = NullGatewayLoggerFactory.Instance;

        return name == "mockpay-a"
            ? new MockPayAProvider(new MockPayAApiClient(http, options, logs), new MockPayACallbackVerifier(logs))
            : new MockPayBProvider(new MockPayBApiClient(http, options, logs), new MockPayBCallbackVerifier(logs));
    }

    private static ProviderCredentials Credentials(string provider) =>
        new("M001", provider == "mockpay-a" ? TestSecrets.MockPayA : TestSecrets.MockPayB);

    private static PaymentRequest Payment(string reference, string? simulate = null) =>
        new(reference, 150.00m, "THB", CallbackUrl, simulate is null ? null : new Dictionary<string, string> { ["simulate"] = simulate });

    private static string NewReference() => "E2E-" + Guid.NewGuid().ToString("N")[..12];

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task Create_verify_callback_and_query(string name)
    {
        var provider = Provider(name);
        var credentials = Credentials(name);
        var reference = NewReference();

        var created = await provider.CreatePaymentAsync(credentials, Payment(reference));

        created.Status.Should().Be(GatewayStatus.Success);
        created.Data!.Amount.Should().Be(150.00m);
        created.Data.Status.Should().Be(ProviderTransactionStatus.Pending);

        var recorded = (await factory.Callbacks.WaitForAsync(c => c.BodyText.Contains(reference, StringComparison.Ordinal))).Single();
        var callback = new ProviderCallback(recorded.ContentType, recorded.Headers, recorded.Body);
        provider.ReadUnverifiedMerchantId(callback).Should().Be("M001");

        var verified = provider.VerifyCallback(credentials, callback);
        verified.IsValid.Should().BeTrue(verified.FailureReason);
        verified.Transaction!.Status.Should().Be(ProviderTransactionStatus.Succeeded);
        verified.Transaction.TransactionId.Should().Be(created.Data.TransactionId);
        verified.Transaction.Amount.Should().Be(150.00m);

        var queried = await provider.GetPaymentAsync(credentials, reference);
        queried.Status.Should().Be(GatewayStatus.Success);
        queried.Data!.Status.Should().Be(ProviderTransactionStatus.Succeeded);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task Payout_round_trip(string name)
    {
        var result = await Provider(name).CreatePayoutAsync(Credentials(name), new PayoutRequest(NewReference(), 0.01m, "THB", CallbackUrl));

        result.Status.Should().Be(GatewayStatus.Success);
        result.Data!.Kind.Should().Be(TransactionKind.Payout);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task Simulated_failures_map_to_gateway_statuses(string name)
    {
        var provider = Provider(name);
        var credentials = Credentials(name);

        (await provider.CreatePaymentAsync(credentials, Payment(NewReference(), "malformed"))).Status.Should().Be(GatewayStatus.MalformedResponse);
        (await provider.CreatePaymentAsync(credentials, Payment(NewReference(), "accepted_incomplete"))).Status.Should().Be(GatewayStatus.AcceptedButIncomplete);

        var duplicate = NewReference();
        await provider.CreatePaymentAsync(credentials, Payment(duplicate));
        var second = await provider.CreatePaymentAsync(credentials, Payment(duplicate));
        second.Status.Should().Be(GatewayStatus.Rejected);
        second.ErrorCode.Should().Be("DUPLICATE_REFERENCE");
        second.RawStatusCode.Should().Be(409);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task Timeout_then_recover_by_query(string name)
    {
        var credentials = Credentials(name);
        var reference = NewReference();

        var created = await Provider(name, TimeSpan.FromMilliseconds(100)).CreatePaymentAsync(credentials, Payment(reference, "timeout"));
        created.Status.Should().Be(GatewayStatus.Timeout);

        GatewayResult<ProviderTransaction>? queried = null;
        for (var i = 0; i < 50 && queried?.Data?.Status != ProviderTransactionStatus.Succeeded; i++)
        {
            await Task.Delay(50);
            queried = await Provider(name).GetPaymentAsync(credentials, reference);
        }

        queried!.Data!.Status.Should().Be(ProviderTransactionStatus.Succeeded);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task Wrong_secret_is_rejected_by_the_provider(string name)
    {
        var result = await Provider(name).CreatePaymentAsync(new ProviderCredentials("M001", "wrong-secret-0123456789"), Payment(NewReference()));

        result.Status.Should().Be(GatewayStatus.Rejected);
        result.ErrorCode.Should().Be("INVALID_SIGNATURE");
        result.RawStatusCode.Should().Be(401);
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task Payouts_are_queried_separately_from_payments(string name)
    {
        var provider = Provider(name);
        var credentials = Credentials(name);
        var reference = NewReference();

        var created = await provider.CreatePayoutAsync(credentials, new PayoutRequest(reference, 20.50m, "THB", CallbackUrl));
        created.Status.Should().Be(GatewayStatus.Success);
        await factory.Callbacks.WaitForAsync(c => c.BodyText.Contains(reference, StringComparison.Ordinal));

        var payout = await provider.GetPayoutAsync(credentials, reference);
        var asPayment = await provider.GetPaymentAsync(credentials, reference);

        payout.Status.Should().Be(GatewayStatus.Success);
        payout.Data!.Status.Should().Be(ProviderTransactionStatus.Succeeded);
        payout.Data.Amount.Should().Be(20.50m);
        asPayment.ErrorCode.Should().Be("NOT_FOUND", "a payout reference is not a payment");
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task Unknown_reference_is_rejected_not_found(string name)
    {
        var result = await Provider(name).GetPaymentAsync(Credentials(name), "NO-SUCH-" + Guid.NewGuid().ToString("N")[..8]);

        result.Status.Should().Be(GatewayStatus.Rejected);
        result.ErrorCode.Should().Be("NOT_FOUND");
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task Forged_callback_fails_verification(string name)
    {
        var reference = NewReference();
        var provider = Provider(name);
        await provider.CreatePaymentAsync(Credentials(name), Payment(reference));
        var recorded = (await factory.Callbacks.WaitForAsync(c => c.BodyText.Contains(reference, StringComparison.Ordinal))).Single();

        var forgedBody = Encoding.UTF8.GetBytes(recorded.BodyText.Replace("15000", "99900", StringComparison.Ordinal).Replace("150.00", "999.00", StringComparison.Ordinal));
        var verified = provider.VerifyCallback(Credentials(name), new ProviderCallback(recorded.ContentType, recorded.Headers, forgedBody));

        verified.IsValid.Should().BeFalse();
        verified.FailureReason.Should().Be(CallbackFailureReasons.InvalidSignature);
    }
}
