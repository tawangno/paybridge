using System.Net;
using System.Text.Json;
using FluentAssertions;
using Gateway.Integration.Abstractions;
using Gateway.Integration.Providers.MockPayA;
using Gateway.Integration.Tests.TestSupport;

namespace Gateway.Integration.Tests.Providers.MockPayA;

public class MockPayAApiClientTests
{
    private readonly RecordingGatewayLoggerFactory _logs = new();

    /// <summary>A signed response like MockPay A sends; individual fields can be overridden or removed (null).</summary>
    internal static string SignedResponse(Action<Dictionary<string, object?>>? change = null, string secret = TestData.Secret)
    {
        var body = new Dictionary<string, object?>
        {
            ["code"] = "0000",
            ["message"] = "OK",
            ["merchantId"] = "M001",
            ["reference"] = "REF-0001",
            ["transactionId"] = "ATXN0001",
            ["amount"] = 15000L,
            ["currency"] = "THB",
            ["status"] = "PENDING",
            ["type"] = "payment",
        };
        change?.Invoke(body);
        foreach (var key in body.Where(kv => kv.Value is null).Select(kv => kv.Key).ToList())
        {
            body.Remove(key);
        }

        var fields = body.ToDictionary(kv => kv.Key, kv => (string?)Convert.ToString(kv.Value, System.Globalization.CultureInfo.InvariantCulture));
        body["sign"] = MockPayASigner.Sign(fields, secret);
        return JsonSerializer.Serialize(body);
    }

    private MockPayAApiClient Client(StubHttpMessageHandler handler, TimeSpan? timeout = null) =>
        new(TestData.Client(handler, "mockpay-a"), TestData.Options(timeout), _logs);

    [Fact]
    public async Task Create_payment_sends_spec_signed_json_and_maps_success()
    {
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, SignedResponse());

        var result = await Client(handler).CreatePaymentAsync(TestData.Credentials, TestData.Payment());

        result.Status.Should().Be(GatewayStatus.Success);
        result.RawStatusCode.Should().Be(200);
        result.Data.Should().Be(new ProviderTransaction(
            "M001", "REF-0001", "ATXN0001", 150.00m, "THB", TransactionKind.Payment, ProviderTransactionStatus.Pending, "PENDING"));

        var request = handler.Requests.Should().ContainSingle().Subject;
        request.Method.Should().Be(HttpMethod.Post);
        request.Uri.Should().Be(new Uri("https://mock.test/mockpay-a/payments"));
        request.ContentType.Should().Be("application/json");
        request.Body.Should().Contain("\"amount\":15000", "the amount is a JSON number in minor units");
        var form = ParseJson(request.Body);
        form.Should().Contain(new Dictionary<string, string>
        {
            ["merchantId"] = "M001",
            ["reference"] = "REF-0001",
            ["amount"] = "15000",
            ["currency"] = "THB",
            ["callbackUrl"] = "https://merchant.example/callbacks",
        });
        form["sign"].Should().Be(MockPayASigner.Sign(form.Where(f => f.Key != "sign").Select(f => new KeyValuePair<string, string?>(f.Key, f.Value)), TestData.Secret));
    }

    [Fact]
    public async Task Provider_options_are_sent_and_signed()
    {
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, SignedResponse());
        var options = new Dictionary<string, string> { ["simulate"] = "timeout" };

        await Client(handler).CreatePaymentAsync(TestData.Credentials, TestData.Payment(options: options));

        var form = ParseJson(handler.Requests.Single().Body);
        form["simulate"].Should().Be("timeout");
        MockPayASigner.Verify(form.Select(f => new KeyValuePair<string, string?>(f.Key, f.Value)), form["sign"], TestData.Secret).Should().BeTrue();
    }

    [Fact]
    public async Task Create_payout_posts_to_payouts()
    {
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, SignedResponse(b => { b["reference"] = "PO-0001"; b["type"] = "payout"; }));

        var result = await Client(handler).CreatePayoutAsync(TestData.Credentials, TestData.Payout());

        result.Status.Should().Be(GatewayStatus.Success);
        result.Data!.Kind.Should().Be(TransactionKind.Payout);
        handler.Requests.Single().Uri.AbsolutePath.Should().Be("/mockpay-a/payouts");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task Missing_transaction_id_is_accepted_but_incomplete(string? transactionId)
    {
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, SignedResponse(b => b["transactionId"] = transactionId));

        var result = await Client(handler).CreatePaymentAsync(TestData.Credentials, TestData.Payment());

        result.Status.Should().Be(GatewayStatus.AcceptedButIncomplete);
        result.Data!.TransactionId.Should().BeNull();
        result.Data.Reference.Should().Be("REF-0001");
    }

    [Theory]
    [InlineData("""{"code":"0000","transactionId":""")]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("""{"nested":{"a":1}}""")]
    public async Task Unparseable_body_is_malformed(string body)
    {
        var result = await Client(StubHttpMessageHandler.Returning(HttpStatusCode.OK, body)).CreatePaymentAsync(TestData.Credentials, TestData.Payment());

        result.Status.Should().Be(GatewayStatus.MalformedResponse);
        result.ErrorCode.Should().Be(GatewayErrorCodes.MalformedResponse);
        result.RawStatusCode.Should().Be(200);
    }

    [Fact]
    public async Task Response_with_bad_signature_is_malformed_invalid_signature()
    {
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, SignedResponse(secret: "someone-else"));

        var result = await Client(handler).CreatePaymentAsync(TestData.Credentials, TestData.Payment());

        result.Status.Should().Be(GatewayStatus.MalformedResponse);
        result.ErrorCode.Should().Be(GatewayErrorCodes.InvalidSignature);
    }

    [Fact]
    public async Task Tampered_response_field_fails_signature()
    {
        var body = SignedResponse().Replace("\"PENDING\"", "\"SUCCESS\"", StringComparison.Ordinal);

        var result = await Client(StubHttpMessageHandler.Returning(HttpStatusCode.OK, body)).CreatePaymentAsync(TestData.Credentials, TestData.Payment());

        result.ErrorCode.Should().Be(GatewayErrorCodes.InvalidSignature);
    }

    [Theory]
    [InlineData("reference", "REF-OTHER")]
    [InlineData("merchantId", "M999")]
    [InlineData("type", "payout")]
    public async Task Response_for_a_different_transaction_is_malformed(string field, string value)
    {
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, SignedResponse(b => b[field] = value));

        var result = await Client(handler).CreatePaymentAsync(TestData.Credentials, TestData.Payment());

        result.Status.Should().Be(GatewayStatus.MalformedResponse);
        result.ErrorCode.Should().Be(GatewayErrorCodes.ReferenceMismatch);
    }

    [Theory]
    [InlineData("currency", "th")]
    [InlineData("type", "refund")]
    [InlineData("status", null)]
    [InlineData("reference", null)]
    [InlineData("amount", 0L)]
    [InlineData("amount", "abc")]
    public async Task Response_missing_or_invalid_fields_is_malformed(string field, object? value)
    {
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, SignedResponse(b => b[field] = value));

        var result = await Client(handler).CreatePaymentAsync(TestData.Credentials, TestData.Payment());

        result.Status.Should().Be(GatewayStatus.MalformedResponse);
    }

    [Fact]
    public async Task Signed_2xx_with_non_success_code_is_rejected()
    {
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, SignedResponse(b => { b["code"] = "9001"; b["message"] = "Declined"; }));

        var result = await Client(handler).CreatePaymentAsync(TestData.Credentials, TestData.Payment());

        result.Status.Should().Be(GatewayStatus.Rejected);
        result.ErrorCode.Should().Be("9001");
        result.ErrorMessage.Should().Be("Declined");
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, """{"code":"DUPLICATE_REFERENCE","message":"dup"}""", "DUPLICATE_REFERENCE")]
    [InlineData(HttpStatusCode.Unauthorized, """{"code":"INVALID_SIGNATURE","message":"bad"}""", "INVALID_SIGNATURE")]
    [InlineData(HttpStatusCode.BadRequest, "plain text", "HTTP_400")]
    [InlineData(HttpStatusCode.NotFound, """{"code":"NOT_FOUND"}""", "NOT_FOUND")]
    public async Task Client_errors_are_rejected_with_provider_code(HttpStatusCode status, string body, string expectedCode)
    {
        var result = await Client(StubHttpMessageHandler.Returning(status, body)).CreatePaymentAsync(TestData.Credentials, TestData.Payment());

        result.Status.Should().Be(GatewayStatus.Rejected);
        result.ErrorCode.Should().Be(expectedCode);
        result.RawStatusCode.Should().Be((int)status);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.Redirect)]
    public async Task Server_errors_are_transport_errors(HttpStatusCode status)
    {
        var result = await Client(StubHttpMessageHandler.Returning(status, "oops")).CreatePaymentAsync(TestData.Credentials, TestData.Payment());

        result.Status.Should().Be(GatewayStatus.TransportError);
        result.ErrorCode.Should().Be(GatewayErrorCodes.ServerError);
        result.RawStatusCode.Should().Be((int)status);
    }

    [Fact]
    public async Task Network_failure_is_transport_error()
    {
        var handler = StubHttpMessageHandler.Throwing(new HttpRequestException("connection refused", null, HttpStatusCode.ServiceUnavailable));

        var result = await Client(handler).CreatePaymentAsync(TestData.Credentials, TestData.Payment());

        result.Status.Should().Be(GatewayStatus.TransportError);
        result.ErrorCode.Should().Be(GatewayErrorCodes.TransportError);
        result.RawStatusCode.Should().BeNull();
    }

    [Fact]
    public async Task Slow_provider_is_a_timeout()
    {
        var result = await Client(StubHttpMessageHandler.Hanging(), TimeSpan.FromMilliseconds(100))
            .CreatePaymentAsync(TestData.Credentials, TestData.Payment());

        result.Status.Should().Be(GatewayStatus.Timeout);
        result.ErrorCode.Should().Be(GatewayErrorCodes.Timeout);
    }

    [Fact]
    public async Task Task_canceled_from_http_client_timeout_is_a_timeout()
    {
        var handler = StubHttpMessageHandler.Throwing(new TaskCanceledException("HttpClient.Timeout", new TimeoutException()));

        var result = await Client(handler).CreatePaymentAsync(TestData.Credentials, TestData.Payment());

        result.Status.Should().Be(GatewayStatus.Timeout);
    }

    [Fact]
    public async Task Caller_cancellation_is_not_swallowed()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        var act = () => Client(StubHttpMessageHandler.Hanging(), TimeSpan.FromSeconds(30))
            .CreatePaymentAsync(TestData.Credentials, TestData.Payment(), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Theory]
    [InlineData("1.005")]
    [InlineData("0")]
    public async Task Invalid_amount_is_rejected_without_calling_the_provider(string amount)
    {
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, SignedResponse());

        var result = await Client(handler).CreatePaymentAsync(
            TestData.Credentials,
            TestData.Payment(amount: decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)));

        result.Status.Should().Be(GatewayStatus.Rejected);
        result.ErrorCode.Should().Be(GatewayErrorCodes.ValidationFailed);
        handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Reserved_provider_option_is_rejected_without_calling_the_provider()
    {
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, SignedResponse());

        var result = await Client(handler).CreatePaymentAsync(
            TestData.Credentials, TestData.Payment(options: new Dictionary<string, string> { ["amount"] = "1" }));

        result.ErrorCode.Should().Be(GatewayErrorCodes.ValidationFailed);
        handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Get_payment_signs_merchant_and_reference_in_query()
    {
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, SignedResponse(b => b["status"] = "SUCCESS"));

        var result = await Client(handler).GetPaymentAsync(TestData.Credentials, "REF-0001");

        result.Status.Should().Be(GatewayStatus.Success);
        result.Data!.Status.Should().Be(ProviderTransactionStatus.Succeeded);
        var request = handler.Requests.Single();
        request.Method.Should().Be(HttpMethod.Get);
        request.Uri.AbsolutePath.Should().Be("/mockpay-a/payments/REF-0001");
        var query = ParseQuery(request.Uri.Query.TrimStart('?'));
        query["merchantId"].Should().Be("M001");
        query["sign"].Should().Be(MockPayASigner.Sign(
            [new("merchantId", "M001"), new("reference", "REF-0001")], TestData.Secret));
    }

    [Fact]
    public async Task Get_payout_queries_the_payouts_path_with_the_same_signature()
    {
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, SignedResponse(b =>
        {
            b["status"] = "SUCCESS";
            b["type"] = "payout";
        }));

        var result = await Client(handler).GetPayoutAsync(TestData.Credentials, "REF-0001");

        result.Status.Should().Be(GatewayStatus.Success);
        var request = handler.Requests.Single();
        request.Method.Should().Be(HttpMethod.Get);
        request.Uri.AbsolutePath.Should().Be("/mockpay-a/payouts/REF-0001");
        ParseQuery(request.Uri.Query.TrimStart('?'))["sign"].Should().Be(MockPayASigner.Sign(
            [new("merchantId", "M001"), new("reference", "REF-0001")], TestData.Secret));
    }

    [Fact]
    public async Task Get_payment_not_found_is_rejected_with_not_found()
    {
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.NotFound, """{"code":"NOT_FOUND","message":"x"}""");

        var result = await Client(handler).GetPaymentAsync(TestData.Credentials, "REF-0001");

        result.Status.Should().Be(GatewayStatus.Rejected);
        result.ErrorCode.Should().Be("NOT_FOUND");
    }

    [Fact]
    public async Task Get_payment_validates_reference_before_calling()
    {
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, SignedResponse());

        var result = await Client(handler).GetPaymentAsync(TestData.Credentials, " ");

        result.ErrorCode.Should().Be(GatewayErrorCodes.ValidationFailed);
        handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Logs_outcomes_without_secret_or_signature()
    {
        var handler = StubHttpMessageHandler.Returning(HttpStatusCode.OK, SignedResponse());
        var client = Client(handler);

        await client.CreatePaymentAsync(TestData.Credentials, TestData.Payment());
        await client.GetPaymentAsync(TestData.Credentials, "REF-0001");
        await client.CreatePaymentAsync(TestData.Credentials, TestData.Payment(amount: 1.001m));

        _logs.Entries.Should().HaveCount(3);
        _logs.Entries.Should().Contain(e => e.Level == "Info" && (string?)e.Properties["Reference"] == "REF-0001");
        var sentSign = ParseJson(handler.Requests[0].Body)["sign"];
        _logs.AllText.Should().NotContain(TestData.Secret).And.NotContain(sentSign).And.NotContain("ATXN0001");
    }

    /// <summary>Flat JSON body to text fields (numbers as written), the same view the signature covers.</summary>
    internal static Dictionary<string, string> ParseJson(string body)
    {
        using var document = System.Text.Json.JsonDocument.Parse(body);
        return document.RootElement.EnumerateObject().ToDictionary(
            p => p.Name,
            p => p.Value.ValueKind == System.Text.Json.JsonValueKind.String ? p.Value.GetString()! : p.Value.GetRawText(),
            StringComparer.Ordinal);
    }

    /// <summary>Query string (used by GET requests).</summary>
    internal static Dictionary<string, string> ParseQuery(string body) =>
        body.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2))
            .ToDictionary(p => Uri.UnescapeDataString(p[0].Replace('+', ' ')), p => Uri.UnescapeDataString(p[1].Replace('+', ' ')), StringComparer.Ordinal);
}
