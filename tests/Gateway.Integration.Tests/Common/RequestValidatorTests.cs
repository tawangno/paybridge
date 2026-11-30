using FluentAssertions;
using Gateway.Integration.Abstractions;
using Gateway.Integration.Common;

namespace Gateway.Integration.Tests.Common;

public class RequestValidatorTests
{
    private static readonly ProviderCredentials Credentials = new("M001", "secret");
    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal) { "amount", "sign" };

    private static PaymentRequest Valid(
        string reference = "REF-1",
        decimal amount = 150m,
        string currency = "THB",
        string callbackUrl = "https://merchant.example/cb",
        IReadOnlyDictionary<string, string>? options = null) =>
        new(reference, amount, currency, new Uri(callbackUrl), options);

    [Fact]
    public void Accepts_a_valid_request()
    {
        RequestValidator.ValidateCreate(Credentials, Valid(), allowInsecureCallbackUrl: false, Reserved).Should().BeNull();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-0.01)]
    public void Rejects_non_positive_amounts(decimal amount)
    {
        RequestValidator.ValidateCreate(Credentials, Valid(amount: amount), false, Reserved).Should().Contain("Amount");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("REF\n1")]
    public void Rejects_blank_or_control_character_references(string reference)
    {
        RequestValidator.ValidateCreate(Credentials, Valid(reference: reference), false, Reserved).Should().Contain("Reference");
    }

    [Fact]
    public void Enforces_maximum_reference_length()
    {
        var atLimit = new string('R', RequestValidator.MaxReferenceLength);

        RequestValidator.ValidateCreate(Credentials, Valid(reference: atLimit), false, Reserved).Should().BeNull();
        RequestValidator.ValidateCreate(Credentials, Valid(reference: atLimit + "R"), false, Reserved).Should().Contain("at most");
    }

    [Theory]
    [InlineData("thb")]
    [InlineData("TH")]
    [InlineData("THBX")]
    [InlineData("T1B")]
    public void Rejects_bad_currency(string currency)
    {
        RequestValidator.ValidateCreate(Credentials, Valid(currency: currency), false, Reserved).Should().Contain("Currency");
    }

    [Fact]
    public void Requires_https_callback_by_default()
    {
        RequestValidator.ValidateCreate(Credentials, Valid(callbackUrl: "http://merchant.example/cb"), false, Reserved)
            .Should().Be("CallbackUrl must use https.");
    }

    [Fact]
    public void Allows_http_callback_only_when_insecure_is_allowed()
    {
        RequestValidator.ValidateCreate(Credentials, Valid(callbackUrl: "http://localhost:5000/cb"), true, Reserved).Should().BeNull();
        RequestValidator.ValidateCreate(Credentials, Valid(callbackUrl: "ftp://merchant.example/cb"), true, Reserved)
            .Should().Be("CallbackUrl must use http or https.");
    }

    [Fact]
    public void Rejects_relative_callback()
    {
        var request = new PaymentRequest("REF", 1m, "THB", new Uri("/cb", UriKind.Relative));

        RequestValidator.ValidateCreate(Credentials, request, true, Reserved).Should().Contain("absolute");
    }

    [Theory]
    [InlineData("amount")]
    [InlineData("sign")]
    public void Provider_options_may_not_override_reserved_fields(string key)
    {
        var options = new Dictionary<string, string> { [key] = "x" };

        RequestValidator.ValidateCreate(Credentials, Valid(options: options), false, Reserved).Should().Contain(key);
    }

    [Fact]
    public void Provider_options_need_non_blank_keys()
    {
        var options = new Dictionary<string, string> { [" "] = "x" };

        RequestValidator.ValidateCreate(Credentials, Valid(options: options), false, Reserved).Should().Contain("ProviderOptions");
    }

    [Fact]
    public void Provider_options_with_custom_fields_are_allowed()
    {
        var options = new Dictionary<string, string> { ["simulate"] = "timeout" };

        RequestValidator.ValidateCreate(Credentials, Valid(options: options), false, Reserved).Should().BeNull();
    }

    [Fact]
    public void Rejects_missing_request_and_credentials()
    {
        RequestValidator.ValidateCreate(Credentials, null, false, Reserved).Should().Be("Request is required.");
        RequestValidator.ValidateCreate(null, Valid(), false, Reserved).Should().Be("Credentials are required.");
        RequestValidator.ValidateCreate(new ProviderCredentials(" ", "s"), Valid(), false, Reserved).Should().Be("MerchantId is required.");
        RequestValidator.ValidateCreate(new ProviderCredentials("M", ""), Valid(), false, Reserved).Should().Be("Secret is required.");
    }
}
