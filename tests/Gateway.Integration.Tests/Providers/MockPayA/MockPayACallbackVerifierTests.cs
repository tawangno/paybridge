using System.Text;
using System.Text.Json;
using FluentAssertions;
using Gateway.Integration.Abstractions;
using Gateway.Integration.Providers.MockPayA;
using Gateway.Integration.Tests.TestSupport;

namespace Gateway.Integration.Tests.Providers.MockPayA;

public class MockPayACallbackVerifierTests
{
    private readonly RecordingGatewayLoggerFactory _logs = new();

    private MockPayACallbackVerifier Verifier => new(_logs);

    internal static string SignedCallbackBody(Action<Dictionary<string, string>>? change = null, string secret = TestData.Secret)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["merchantId"] = "M001",
            ["reference"] = "REF-0001",
            ["transactionId"] = "ATXN0001",
            ["amount"] = "15000",
            ["currency"] = "THB",
            ["status"] = "SUCCESS",
            ["type"] = "payment",
        };
        change?.Invoke(fields);
        fields["sign"] = MockPayASigner.Sign(fields.Select(f => new KeyValuePair<string, string?>(f.Key, f.Value)), secret);
        return Json(fields);
    }

    /// <summary>Flat JSON as MockPay A writes it: amount as a JSON number (its text is what gets signed).</summary>
    internal static string Json(IReadOnlyDictionary<string, string> fields) =>
        "{" + string.Join(',', fields.Select(f =>
            JsonSerializer.Serialize(f.Key) + ":" +
            (f.Key == "amount" && decimal.TryParse(f.Value, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out _)
                ? f.Value
                : JsonSerializer.Serialize(f.Value)))) + "}";

    private static ProviderCallback Callback(string body, string contentType = "application/json") =>
        new(contentType, new Dictionary<string, string>(), Encoding.UTF8.GetBytes(body));

    [Fact]
    public void Valid_callback_is_parsed()
    {
        var result = Verifier.Verify(TestData.Credentials, Callback(SignedCallbackBody()));

        result.IsValid.Should().BeTrue();
        result.Transaction.Should().Be(new ProviderTransaction(
            "M001", "REF-0001", "ATXN0001", 150.00m, "THB", TransactionKind.Payment, ProviderTransactionStatus.Succeeded, "SUCCESS"));
    }

    [Fact]
    public void Changing_any_single_character_of_the_body_fails_verification()
    {
        var body = SignedCallbackBody();
        var signStart = body.IndexOf("\"sign\"", StringComparison.Ordinal);

        for (var i = 0; i < signStart; i++)
        {
            if (body[i] is '{' or '}' or '"' or ':' or ',')
            {
                continue;
            }

            var tampered = body[..i] + (body[i] == 'X' ? 'Y' : 'X') + body[(i + 1)..];
            Verifier.Verify(TestData.Credentials, Callback(tampered)).IsValid.Should().BeFalse($"position {i} was changed");
        }
    }

    [Fact]
    public void Changing_one_character_of_the_sign_fails_verification()
    {
        var body = SignedCallbackBody();
        var tampered = body[..^3] + (body[^3] == 'A' ? 'B' : 'A') + body[^2..]; // last hex digit of sign, before "}

        var result = Verifier.Verify(TestData.Credentials, Callback(tampered));

        result.IsValid.Should().BeFalse();
        result.FailureReason.Should().Be(CallbackFailureReasons.InvalidSignature);
    }

    [Theory]
    [InlineData("application/x-www-form-urlencoded", CallbackFailureReasons.UnsupportedContentType)]
    [InlineData(null, CallbackFailureReasons.UnsupportedContentType)]
    public void Wrong_content_type_is_rejected(string? contentType, string reason)
    {
        var callback = new ProviderCallback(contentType, new Dictionary<string, string>(), Encoding.UTF8.GetBytes(SignedCallbackBody()));

        Verifier.Verify(TestData.Credentials, callback).FailureReason.Should().Be(reason);
    }

    [Fact]
    public void Missing_sign_is_rejected()
    {
        Verifier.Verify(TestData.Credentials, Callback("""{"merchantId":"M001","reference":"R"}""")).FailureReason
            .Should().Be(CallbackFailureReasons.MissingSignature);
    }

    [Theory]
    [InlineData("""{"a":"1","a":"2"}""")]
    [InlineData("""{"merchantId":{"nested":"M001"}}""")]
    [InlineData("[1,2]")]
    [InlineData("merchantId=M001&sign=X")]
    public void Malformed_or_non_flat_json_is_rejected(string body)
    {
        Verifier.Verify(TestData.Credentials, Callback(body)).FailureReason.Should().Be(CallbackFailureReasons.MalformedBody);
    }

    [Fact]
    public void Invalid_utf8_is_rejected()
    {
        var callback = new ProviderCallback("application/json", new Dictionary<string, string>(), [0xC3, 0x28]);

        Verifier.Verify(TestData.Credentials, callback).FailureReason.Should().Be(CallbackFailureReasons.MalformedBody);
    }

    [Fact]
    public void Callback_for_another_merchant_is_rejected_even_if_signed_with_our_secret()
    {
        var body = SignedCallbackBody(f => f["merchantId"] = "M999");

        Verifier.Verify(TestData.Credentials, Callback(body)).FailureReason.Should().Be(CallbackFailureReasons.MerchantMismatch);
    }

    [Theory]
    [InlineData("amount", "0")]
    [InlineData("amount", "1.50")]
    [InlineData("currency", "thb")]
    [InlineData("type", "refund")]
    [InlineData("transactionId", "")]
    [InlineData("status", "")]
    [InlineData("reference", "")]
    public void Signed_but_invalid_fields_are_rejected(string field, string value)
    {
        var body = SignedCallbackBody(f => f[field] = value);

        Verifier.Verify(TestData.Credentials, Callback(body)).FailureReason.Should().Be(CallbackFailureReasons.InvalidField);
    }

    [Fact]
    public void Unknown_status_is_kept_raw()
    {
        var result = Verifier.Verify(TestData.Credentials, Callback(SignedCallbackBody(f => f["status"] = "REVERSED")));

        result.Transaction!.Status.Should().Be(ProviderTransactionStatus.Unknown);
        result.Transaction.RawStatus.Should().Be("REVERSED");
    }

    [Fact]
    public void Rejections_are_logged_without_secret_or_payload()
    {
        var body = SignedCallbackBody();
        Verifier.Verify(TestData.Credentials, Callback(body[..^3] + (body[^3] == '0' ? '1' : '0') + body[^2..]));

        _logs.Entries.Should().ContainSingle().Which.Properties["Reason"].Should().Be(CallbackFailureReasons.InvalidSignature);
        _logs.AllText.Should().NotContain(TestData.Secret).And.NotContain("ATXN0001").And.NotContain(body[^10..]);
    }

    [Fact]
    public void Invalid_credentials_are_a_programming_error()
    {
        var act = () => Verifier.Verify(new ProviderCredentials("M001", string.Empty), Callback(SignedCallbackBody()));

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Reads_unverified_merchant_id()
    {
        MockPayACallbackVerifier.ReadUnverifiedMerchantId(Callback(SignedCallbackBody())).Should().Be("M001");
        MockPayACallbackVerifier.ReadUnverifiedMerchantId(Callback("""{"a":"1","a":"2"}""")).Should().BeNull();
    }

    [Fact]
    public void Provider_delegates_to_client_and_verifier()
    {
        var provider = new MockPayAProvider(
            new MockPayAApiClient(new HttpClient(), TestData.Options(), _logs),
            Verifier);

        provider.Name.Should().Be("mockpay-a");
        provider.VerifyCallback(TestData.Credentials, Callback(SignedCallbackBody())).IsValid.Should().BeTrue();
        provider.ReadUnverifiedMerchantId(Callback(SignedCallbackBody())).Should().Be("M001");
    }
}
