using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Gateway.Integration.Abstractions;
using Gateway.Integration.Providers.MockPayB;
using Gateway.Integration.Tests.TestSupport;

namespace Gateway.Integration.Tests.Providers.MockPayB;

public class MockPayBApiClientTests
{
    private readonly RecordingGatewayLoggerFactory _logs = new();

    internal static Dictionary<string, object?> Message(Action<Dictionary<string, object?>>? change = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["code"] = "0000",
            ["message"] = "OK",
            ["merchantId"] = "M001",
            ["reference"] = "REF-0001",
            ["transactionId"] = "BTXN0001",
            ["amount"] = "150.00",
            ["currency"] = "THB",
            ["status"] = "PENDING",
            ["type"] = "payment",
        };
        change?.Invoke(body);
        foreach (var key in body.Where(kv => kv.Value is null).Select(kv => kv.Key).ToList())
        {
            body.Remove(key);
        }

        return body;
    }

    /// <summary>Stub answering with a canonical body and its signature, like MockPay B.</summary>
    private static StubHttpMessageHandler SignedStub(Dictionary<string, object?> body, string secret = TestData.Secret, HttpStatusCode status = HttpStatusCode.OK)
    {
        var json = JsonCanonicalizer.Canonicalize(JsonSerializer.Serialize(body));
        var signature = MockPayBSigner.SignCanonical(Encoding.UTF8.GetBytes(json), secret);
        return StubHttpMessageHandler.Returning(status, json, headers: new Dictionary<string, string> { ["X-Signature"] = signature });
    }

    private MockPayBApiClient Client(StubHttpMessageHandler handler, TimeSpan? timeout = null) =>
        new(TestData.Client(handler, "mockpay-b"), TestData.Options(timeout), _logs);

    [Fact]
    public async Task Create_payment_sends_canonical_signed_json_and_maps_success()
    {
        var handler = SignedStub(Message());

        var result = await Client(handler).CreatePaymentAsync(
            TestData.Credentials, TestData.Payment(options: new Dictionary<string, string> { ["simulate"] = "success" }));

        result.Status.Should().Be(GatewayStatus.Success);
        result.Data.Should().Be(new ProviderTransaction(
            "M001", "REF-0001", "BTXN0001", 150.00m, "THB", TransactionKind.Payment, ProviderTransactionStatus.Pending, "PENDING"));

        var request = handler.Requests.Single();
        request.Uri.Should().Be(new Uri("https://mock.test/mockpay-b/payments"));
        request.ContentType.Should().Be("application/json");
        request.Body.Should().Be(
            """{"amount":"150.00","callbackUrl":"https://merchant.example/callbacks","currency":"THB","merchantId":"M001","reference":"REF-0001","simulate":"success"}""");
        request.Headers["X-Signature"].Should().Be(MockPayBSigner.SignCanonical(Encoding.UTF8.GetBytes(request.Body), TestData.Secret));
    }

    [Fact]
    public async Task Create_payout_posts_to_payouts()
    {
        var handler = SignedStub(Message(b => { b["reference"] = "PO-0001"; b["type"] = "payout"; }));

        var result = await Client(handler).CreatePayoutAsync(TestData.Credentials, TestData.Payout());

        result.Status.Should().Be(GatewayStatus.Success);
        handler.Requests.Single().Uri.AbsolutePath.Should().Be("/mockpay-b/payouts");
    }

    [Fact]
    public async Task Missing_transaction_id_is_accepted_but_incomplete()
    {
        var result = await Client(SignedStub(Message(b => b["transactionId"] = null))).CreatePaymentAsync(TestData.Credentials, TestData.Payment());

        result.Status.Should().Be(GatewayStatus.AcceptedButIncomplete);
        result.Data!.TransactionId.Should().BeNull();
    }

    [Fact]
    public async Task Truncated_json_is_malformed()
    {
        var result = await Client(StubHttpMessageHandler.Returning(HttpStatusCode.OK, """{"code":"0000","transactionId":"""))
            .CreatePaymentAsync(TestData.Credentials, TestData.Payment());

        result.Status.Should().Be(GatewayStatus.MalformedResponse);
        result.ErrorCode.Should().Be(GatewayErrorCodes.MalformedResponse);
    }

    [Fact]
    public async Task Wrong_or_missing_signature_header_is_invalid_signature()
    {
        var wrongSecret = await Client(SignedStub(Message(), secret: "someone-else")).CreatePaymentAsync(TestData.Credentials, TestData.Payment());
        var unsigned = await Client(StubHttpMessageHandler.Returning(HttpStatusCode.OK, JsonSerializer.Serialize(Message())))
            .CreatePaymentAsync(TestData.Credentials, TestData.Payment());

        wrongSecret.ErrorCode.Should().Be(GatewayErrorCodes.InvalidSignature);
        unsigned.ErrorCode.Should().Be(GatewayErrorCodes.InvalidSignature);
    }

    [Fact]
    public async Task Pretty_printed_response_still_verifies_after_canonicalization()
    {
        var body = Message();
        var canonical = JsonCanonicalizer.Canonicalize(JsonSerializer.Serialize(body));
        var signature = MockPayBSigner.SignCanonical(Encoding.UTF8.GetBytes(canonical), TestData.Secret);
        var pretty = JsonSerializer.Serialize(body, new JsonSerializerOptions { WriteIndented = true });
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, pretty, headers: new Dictionary<string, string> { ["X-Signature"] = signature });

        var result = await Client(handler).CreatePaymentAsync(TestData.Credentials, TestData.Payment());

        result.Status.Should().Be(GatewayStatus.Success);
    }

    [Theory]
    [InlineData("amount", "150")]
    [InlineData("amount", "150.001")]
    [InlineData("currency", "TH")]
    [InlineData("type", "x")]
    [InlineData("status", null)]
    [InlineData("merchantId", null)]
    public async Task Invalid_fields_are_malformed(string field, string? value)
    {
        var result = await Client(SignedStub(Message(b => b[field] = value))).CreatePaymentAsync(TestData.Credentials, TestData.Payment());

        result.Status.Should().Be(GatewayStatus.MalformedResponse);
    }

    [Fact]
    public async Task Numeric_amount_is_malformed()
    {
        var result = await Client(SignedStub(Message(b => b["amount"] = 150.0))).CreatePaymentAsync(TestData.Credentials, TestData.Payment());

        result.Status.Should().Be(GatewayStatus.MalformedResponse);
    }

    [Fact]
    public async Task Response_for_another_reference_is_malformed()
    {
        var result = await Client(SignedStub(Message(b => b["reference"] = "REF-X"))).CreatePaymentAsync(TestData.Credentials, TestData.Payment());

        result.ErrorCode.Should().Be(GatewayErrorCodes.ReferenceMismatch);
    }

    [Fact]
    public async Task Signed_non_success_code_is_rejected()
    {
        var result = await Client(SignedStub(Message(b => b["code"] = "9002"))).CreatePaymentAsync(TestData.Credentials, TestData.Payment());

        result.Status.Should().Be(GatewayStatus.Rejected);
        result.ErrorCode.Should().Be("9002");
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, "DUPLICATE_REFERENCE", GatewayStatus.Rejected)]
    [InlineData(HttpStatusCode.Unauthorized, "INVALID_SIGNATURE", GatewayStatus.Rejected)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "SERVER_ERROR", GatewayStatus.TransportError)]
    public async Task Non_2xx_responses_are_mapped(HttpStatusCode status, string code, GatewayStatus expected)
    {
        var handler = StubHttpMessageHandler.Returning(status, $$"""{"code":"{{code}}","message":"m"}""");

        var result = await Client(handler).CreatePaymentAsync(TestData.Credentials, TestData.Payment());

        result.Status.Should().Be(expected);
        result.ErrorCode.Should().Be(code);
    }

    [Fact]
    public async Task Timeout_and_transport_errors_are_mapped()
    {
        var timeout = await Client(StubHttpMessageHandler.Hanging(), TimeSpan.FromMilliseconds(100)).CreatePaymentAsync(TestData.Credentials, TestData.Payment());
        var transport = await Client(StubHttpMessageHandler.Throwing(new HttpRequestException("down"))).CreatePaymentAsync(TestData.Credentials, TestData.Payment());

        timeout.Status.Should().Be(GatewayStatus.Timeout);
        transport.Status.Should().Be(GatewayStatus.TransportError);
    }

    [Fact]
    public async Task Validation_failures_do_not_call_the_provider()
    {
        var handler = SignedStub(Message());
        var client = Client(handler);

        var badAmount = await client.CreatePaymentAsync(TestData.Credentials, TestData.Payment(amount: 0.001m));
        var reserved = await client.CreatePaymentAsync(TestData.Credentials, TestData.Payment(options: new Dictionary<string, string> { ["merchantId"] = "M2" }));
        var badReference = await client.GetPaymentAsync(TestData.Credentials, new string('R', 65));

        new[] { badAmount, reserved, badReference }.Should().OnlyContain(r => r.ErrorCode == GatewayErrorCodes.ValidationFailed);
        handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Get_payment_signs_canonical_merchant_and_reference()
    {
        var handler = SignedStub(Message(b => b["status"] = "SUCCESS"));

        var result = await Client(handler).GetPaymentAsync(TestData.Credentials, "REF-0001");

        result.Data!.Status.Should().Be(ProviderTransactionStatus.Succeeded);
        var request = handler.Requests.Single();
        request.Method.Should().Be(HttpMethod.Get);
        request.Uri.PathAndQuery.Should().Be("/mockpay-b/payments/REF-0001?merchantId=M001");
        request.Headers["X-Signature"].Should().Be(
            MockPayBSigner.SignCanonical(Encoding.UTF8.GetBytes("""{"merchantId":"M001","reference":"REF-0001"}"""), TestData.Secret));
    }

    [Fact]
    public async Task Get_payout_queries_the_payouts_path_with_the_same_signature()
    {
        var handler = SignedStub(Message(b =>
        {
            b["status"] = "SUCCESS";
            b["type"] = "payout";
        }));

        var result = await Client(handler).GetPayoutAsync(TestData.Credentials, "REF-0001");

        result.Data!.Status.Should().Be(ProviderTransactionStatus.Succeeded);
        var request = handler.Requests.Single();
        request.Uri.PathAndQuery.Should().Be("/mockpay-b/payouts/REF-0001?merchantId=M001");
        request.Headers["X-Signature"].Should().Be(
            MockPayBSigner.SignCanonical(Encoding.UTF8.GetBytes("""{"merchantId":"M001","reference":"REF-0001"}"""), TestData.Secret));
    }

    [Fact]
    public async Task Logs_never_contain_secret_signature_or_body()
    {
        var handler = SignedStub(Message());

        await Client(handler).CreatePaymentAsync(TestData.Credentials, TestData.Payment());

        var sent = handler.Requests.Single();
        _logs.Entries.Should().ContainSingle();
        _logs.AllText.Should().NotContain(TestData.Secret)
            .And.NotContain(sent.Headers["X-Signature"])
            .And.NotContain("callbackUrl")
            .And.NotContain("BTXN0001");
    }
}
