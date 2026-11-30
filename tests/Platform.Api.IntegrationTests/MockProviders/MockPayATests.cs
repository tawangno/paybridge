extern alias MockHost;

using System.Net;
using System.Text.Json;
using FluentAssertions;
using MockHost::MockProviders.Host.MockPayA;

namespace Platform.Api.IntegrationTests.MockProviders;

public sealed class MockPayATests(MockProvidersFactory factory) : IClassFixture<MockProvidersFactory>
{
    private const string MerchantId = "M001";
    private const string CallbackUrl = "https://merchant.example/callbacks/mockpay-a";

    [Theory]
    // Expected values generated independently in Python (hashlib) from the spec.
    [InlineData(
        "merchantId=M001|reference=REF-0001|amount=15000|currency=THB|callbackUrl=https://merchant.example/cb|simulate=|sign=IGNORED",
        "498802D93EF847903D562B60ABD7AB5182154ADB6F2CE3AE61965F4AD0DA5CE2")]
    [InlineData("alpha=1|Zeta=2|beta=ไทย", "709A624D970DEC3C8F026A201FA0E0A795F21BF286BA6801CDA1D16EF09372C0")]
    public void Signer_matches_independently_computed_vectors(string encodedFields, string expected)
    {
        var fields = encodedFields.Split('|')
            .Select(p => p.Split('=', 2))
            .Select(p => new KeyValuePair<string, string?>(p[0], p[1]));

        MockPayASigner.Sign(fields, TestSecrets.MockPayA).Should().Be(expected);
    }

    [Fact]
    public async Task Create_payment_returns_signed_response_and_sends_spec_signed_callback()
    {
        var reference = NewReference();
        using var client = factory.CreateClient();

        using var response = await client.PostAsync(new Uri("/mockpay-a/payments", UriKind.Relative), SignedForm(reference, "15000"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await ReadFieldsAsync(response);
        body["sign"].Should().Be(SpecSignatures.MockPayA(body, TestSecrets.MockPayA));
        body["code"].Should().Be("0000");
        body["amount"].Should().Be("15000");
        body["status"].Should().Be("PENDING");
        body.Should().ContainKey("transactionId");

        var callback = (await factory.Callbacks.WaitForAsync(c => c.BodyText.Contains(reference, StringComparison.Ordinal))).Should().ContainSingle().Subject;
        callback.ContentType.Should().Be("application/x-www-form-urlencoded");
        callback.RequestUri.Should().Be(new Uri(CallbackUrl));

        var fields = ParseForm(callback.BodyText);
        fields["sign"].Should().Be(SpecSignatures.MockPayA(fields, TestSecrets.MockPayA));
        fields.Should().Contain(new Dictionary<string, string>
        {
            ["merchantId"] = MerchantId,
            ["reference"] = reference,
            ["transactionId"] = body["transactionId"],
            ["amount"] = "15000",
            ["currency"] = "THB",
            ["status"] = "SUCCESS",
            ["type"] = "payment",
        });
    }

    [Fact]
    public async Task Create_payout_sends_payout_callback()
    {
        var reference = NewReference();
        using var client = factory.CreateClient();

        using var response = await client.PostAsync(new Uri("/mockpay-a/payouts", UriKind.Relative), SignedForm(reference, "1"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var callback = (await factory.Callbacks.WaitForAsync(c => c.BodyText.Contains(reference, StringComparison.Ordinal))).Should().ContainSingle().Subject;
        ParseForm(callback.BodyText)["type"].Should().Be("payout");
    }

    [Theory]
    [InlineData("tamper-sign")]
    [InlineData("tamper-field")]
    [InlineData("lower-case-sign")]
    [InlineData("missing-sign")]
    public async Task Rejects_requests_whose_signature_does_not_verify(string variant)
    {
        var fields = Fields(NewReference(), "15000");
        var sign = SpecSignatures.MockPayA(fields, TestSecrets.MockPayA);
        switch (variant)
        {
            case "tamper-sign":
                fields["sign"] = (sign[0] == 'A' ? "B" : "A") + sign[1..];
                break;
            case "tamper-field":
                fields["sign"] = sign;
                fields["amount"] = "15001";
                break;
            case "lower-case-sign":
                fields["sign"] = sign.ToLowerInvariant();
                break;
        }

        using var client = factory.CreateClient();
        using var response = await client.PostAsync(new Uri("/mockpay-a/payments", UriKind.Relative), new FormUrlEncodedContent(fields));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await ReadFieldsAsync(response))["code"].Should().Be("INVALID_SIGNATURE");
    }

    [Fact]
    public async Task Duplicate_reference_returns_409()
    {
        var reference = NewReference();
        using var client = factory.CreateClient();

        using var first = await client.PostAsync(new Uri("/mockpay-a/payments", UriKind.Relative), SignedForm(reference, "100"));
        using var second = await client.PostAsync(new Uri("/mockpay-a/payments", UriKind.Relative), SignedForm(reference, "100"));

        first.StatusCode.Should().Be(HttpStatusCode.OK);
        second.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-100")]
    [InlineData("150.00")]
    [InlineData("abc")]
    public async Task Rejects_non_positive_or_non_integer_amounts(string amount)
    {
        using var client = factory.CreateClient();

        using var response = await client.PostAsync(new Uri("/mockpay-a/payments", UriKind.Relative), SignedForm(NewReference(), amount));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Rejects_json_body_with_415()
    {
        using var client = factory.CreateClient();

        using var response = await client.PostAsync(
            new Uri("/mockpay-a/payments", UriKind.Relative),
            new StringContent("{}", System.Text.Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.UnsupportedMediaType);
    }

    [Fact]
    public async Task Get_payment_reports_success_after_callback_and_signs_response()
    {
        var reference = NewReference();
        using var client = factory.CreateClient();
        using var created = await client.PostAsync(new Uri("/mockpay-a/payments", UriKind.Relative), SignedForm(reference, "2500"));
        await factory.Callbacks.WaitForAsync(c => c.BodyText.Contains(reference, StringComparison.Ordinal));

        using var response = await client.GetAsync(QueryUri(reference));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await ReadFieldsAsync(response);
        body["status"].Should().Be("SUCCESS");
        body["amount"].Should().Be("2500");
        body["sign"].Should().Be(SpecSignatures.MockPayA(body, TestSecrets.MockPayA));
    }

    [Fact]
    public async Task Get_payment_with_bad_sign_is_401_and_unknown_reference_is_404()
    {
        using var client = factory.CreateClient();

        using var badSign = await client.GetAsync(new Uri($"/mockpay-a/payments/X?merchantId={MerchantId}&sign=00", UriKind.Relative));
        using var missing = await client.GetAsync(QueryUri("NO-SUCH-REF"));

        badSign.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    internal static Dictionary<string, string> Fields(string reference, string amount, string? simulate = null)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["merchantId"] = MerchantId,
            ["reference"] = reference,
            ["amount"] = amount,
            ["currency"] = "THB",
            ["callbackUrl"] = CallbackUrl,
        };
        if (simulate is not null)
        {
            fields["simulate"] = simulate;
        }

        return fields;
    }

    internal static FormUrlEncodedContent SignedForm(string reference, string amount, string? simulate = null)
    {
        var fields = Fields(reference, amount, simulate);
        fields["sign"] = SpecSignatures.MockPayA(fields, TestSecrets.MockPayA);
        return new FormUrlEncodedContent(fields);
    }

    internal static Uri QueryUri(string reference)
    {
        var sign = SpecSignatures.MockPayA(
            new Dictionary<string, string> { ["merchantId"] = MerchantId, ["reference"] = reference },
            TestSecrets.MockPayA);
        return new Uri($"/mockpay-a/payments/{Uri.EscapeDataString(reference)}?merchantId={MerchantId}&sign={sign}", UriKind.Relative);
    }

    internal static string NewReference() => "A-" + Guid.NewGuid().ToString("N")[..12];

    internal static async Task<Dictionary<string, string>> ReadFieldsAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.EnumerateObject().ToDictionary(
            p => p.Name,
            p => p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString()! : p.Value.GetRawText(),
            StringComparer.Ordinal);
    }

    internal static Dictionary<string, string> ParseForm(string body) =>
        body.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2))
            .ToDictionary(
                p => Uri.UnescapeDataString(p[0].Replace('+', ' ')),
                p => Uri.UnescapeDataString(p[1].Replace('+', ' ')),
                StringComparer.Ordinal);
}
