using System.Text;
using System.Text.Json;
using FluentAssertions;
using Gateway.Integration.Abstractions;
using Gateway.Integration.Providers.MockPayB;
using Gateway.Integration.Tests.TestSupport;

namespace Gateway.Integration.Tests.Providers.MockPayB;

public class MockPayBCallbackVerifierTests
{
    private readonly RecordingGatewayLoggerFactory _logs = new();

    private MockPayBCallbackVerifier Verifier => new(_logs);

    private static (string Body, string Signature) Signed(Action<Dictionary<string, object?>>? change = null, string secret = TestData.Secret)
    {
        var body = JsonCanonicalizer.Canonicalize(JsonSerializer.Serialize(MockPayBApiClientTests.Message(b =>
        {
            b["status"] = "SUCCESS";
            change?.Invoke(b);
        })));
        return (body, MockPayBSigner.SignCanonical(Encoding.UTF8.GetBytes(body), secret));
    }

    private static ProviderCallback Callback(string body, string? signature, string contentType = "application/json")
    {
        var headers = new Dictionary<string, string>();
        if (signature is not null)
        {
            headers["x-signature"] = signature;
        }

        return new ProviderCallback(contentType, headers, Encoding.UTF8.GetBytes(body));
    }

    [Fact]
    public void Valid_callback_is_parsed()
    {
        var (body, signature) = Signed();

        var result = Verifier.Verify(TestData.Credentials, Callback(body, signature));

        result.IsValid.Should().BeTrue();
        result.Transaction.Should().Be(new ProviderTransaction(
            "M001", "REF-0001", "BTXN0001", 150.00m, "THB", TransactionKind.Payment, ProviderTransactionStatus.Succeeded, "SUCCESS"));
    }

    [Fact]
    public void Changing_any_single_value_character_fails_verification()
    {
        var (body, signature) = Signed();

        for (var i = 0; i < body.Length; i++)
        {
            if (!char.IsLetterOrDigit(body[i]))
            {
                continue; // keep it valid JSON so the signature check is what fails
            }

            var tampered = body[..i] + (body[i] == '1' ? '2' : '1') + body[(i + 1)..];
            Verifier.Verify(TestData.Credentials, Callback(tampered, signature)).IsValid.Should().BeFalse($"position {i} was changed");
        }
    }

    [Fact]
    public void Changing_one_character_of_the_signature_fails_verification()
    {
        var (body, signature) = Signed();
        var tampered = (signature[0] == 'A' ? 'B' : 'A') + signature[1..];

        Verifier.Verify(TestData.Credentials, Callback(body, tampered)).FailureReason.Should().Be(CallbackFailureReasons.InvalidSignature);
    }

    [Fact]
    public void Reformatted_body_with_same_content_still_verifies()
    {
        var (body, signature) = Signed();
        var pretty = JsonSerializer.Serialize(JsonDocument.Parse(body).RootElement, new JsonSerializerOptions { WriteIndented = true });

        Verifier.Verify(TestData.Credentials, Callback(pretty, signature)).IsValid.Should().BeTrue();
    }

    [Fact]
    public void Rejection_reasons()
    {
        var (body, signature) = Signed();

        Verifier.Verify(TestData.Credentials, Callback(body, signature, "text/plain")).FailureReason.Should().Be(CallbackFailureReasons.UnsupportedContentType);
        Verifier.Verify(TestData.Credentials, Callback(body, null)).FailureReason.Should().Be(CallbackFailureReasons.MissingSignature);
        Verifier.Verify(TestData.Credentials, Callback("{", signature)).FailureReason.Should().Be(CallbackFailureReasons.MalformedBody);

        var (otherMerchant, otherSignature) = Signed(b => b["merchantId"] = "M999");
        Verifier.Verify(TestData.Credentials, Callback(otherMerchant, otherSignature)).FailureReason.Should().Be(CallbackFailureReasons.MerchantMismatch);

        var (noTxn, noTxnSignature) = Signed(b => b["transactionId"] = null);
        Verifier.Verify(TestData.Credentials, Callback(noTxn, noTxnSignature)).FailureReason.Should().Be(CallbackFailureReasons.InvalidField);
    }

    [Fact]
    public void Rejections_are_logged_without_secret_or_payload()
    {
        var (body, signature) = Signed();
        Verifier.Verify(TestData.Credentials, Callback(body, "AAAA" + signature[4..]));

        _logs.Entries.Should().ContainSingle();
        _logs.AllText.Should().NotContain(TestData.Secret).And.NotContain(signature[4..]).And.NotContain("BTXN0001");
    }

    [Fact]
    public void Invalid_credentials_are_a_programming_error()
    {
        var (body, signature) = Signed();
        var act = () => Verifier.Verify(new ProviderCredentials(" ", "s"), Callback(body, signature));

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Provider_exposes_name_verification_and_merchant_lookup()
    {
        var (body, signature) = Signed();
        var provider = new MockPayBProvider(new MockPayBApiClient(new HttpClient(), TestData.Options(), _logs), Verifier);

        provider.Name.Should().Be("mockpay-b");
        provider.VerifyCallback(TestData.Credentials, Callback(body, signature)).IsValid.Should().BeTrue();
        provider.ReadUnverifiedMerchantId(Callback(body, null)).Should().Be("M001");
        provider.ReadUnverifiedMerchantId(Callback("nope", null)).Should().BeNull();
    }
}
