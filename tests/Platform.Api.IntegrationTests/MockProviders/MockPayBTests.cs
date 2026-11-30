using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;

namespace Platform.Api.IntegrationTests.MockProviders;

public sealed class MockPayBTests(MockProvidersFactory factory) : IClassFixture<MockProvidersFactory>
{
    private const string MerchantId = "M001";
    private const string CallbackUrl = "https://merchant.example/callbacks/mockpay-b";

    [Fact]
    public async Task Create_payment_returns_signed_canonical_response_and_sends_spec_signed_callback()
    {
        var reference = NewReference();
        using var client = factory.CreateClient();

        using var response = await client.SendAsync(SignedRequest("/mockpay-b/payments", reference, "150.00"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var responseBody = await response.Content.ReadAsStringAsync();
        response.Headers.GetValues("X-Signature").Single()
            .Should().Be(SpecSignatures.MockPayB(responseBody, TestSecrets.MockPayB));
        var fields = ReadFields(responseBody);
        fields["amount"].Should().Be("150.00");
        fields["status"].Should().Be("PENDING");
        var transactionId = fields["transactionId"];

        var callback = (await factory.Callbacks.WaitForAsync(c => c.BodyText.Contains(reference, StringComparison.Ordinal))).Should().ContainSingle().Subject;
        callback.ContentType.Should().Be("application/json");
        callback.RequestUri.Should().Be(new Uri(CallbackUrl));

        // Hand-written canonical form: members sorted, no whitespace, two-decimal amount string.
        var expectedBody =
            $$"""{"amount":"150.00","code":"0000","currency":"THB","merchantId":"M001","message":"OK","reference":"{{reference}}","status":"SUCCESS","transactionId":"{{transactionId}}","type":"payment"}""";
        callback.BodyText.Should().Be(expectedBody);
        callback.Headers["X-Signature"].Should().Be(SpecSignatures.MockPayB(expectedBody, TestSecrets.MockPayB));
    }

    [Fact]
    public async Task Accepts_non_canonical_body_when_signature_covers_its_canonical_form()
    {
        var reference = NewReference();
        var canonical = CanonicalRequest(reference, "10.50");
        var pretty = $$"""
            {
              "reference" : "{{reference}}",
              "callbackUrl" : "{{CallbackUrl}}",
              "merchantId" : "{{MerchantId}}",
              "currency" : "THB",
              "amount" : "10.50"
            }
            """;
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/mockpay-b/payments", UriKind.Relative))
        {
            Content = new StringContent(pretty, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-Signature", SpecSignatures.MockPayB(canonical, TestSecrets.MockPayB));
        using var client = factory.CreateClient();

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Create_payout_sends_payout_callback()
    {
        var reference = NewReference();
        using var client = factory.CreateClient();

        using var response = await client.SendAsync(SignedRequest("/mockpay-b/payouts", reference, "0.01"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var callback = (await factory.Callbacks.WaitForAsync(c => c.BodyText.Contains(reference, StringComparison.Ordinal))).Should().ContainSingle().Subject;
        ReadFields(callback.BodyText)["type"].Should().Be("payout");
    }

    [Theory]
    [InlineData("tamper-body")]
    [InlineData("tamper-signature")]
    [InlineData("missing-signature")]
    public async Task Rejects_requests_whose_signature_does_not_verify(string variant)
    {
        var reference = NewReference();
        var body = CanonicalRequest(reference, "150.00");
        var signature = SpecSignatures.MockPayB(body, TestSecrets.MockPayB);
        if (variant == "tamper-body")
        {
            body = body.Replace("150.00", "150.01", StringComparison.Ordinal);
        }

        if (variant == "tamper-signature")
        {
            signature = (signature[0] == 'A' ? "B" : "A") + signature[1..];
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/mockpay-b/payments", UriKind.Relative))
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        if (variant != "missing-signature")
        {
            request.Headers.Add("X-Signature", signature);
        }

        using var client = factory.CreateClient();
        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        ReadFields(await response.Content.ReadAsStringAsync())["code"].Should().Be("INVALID_SIGNATURE");
    }

    [Fact]
    public async Task Duplicate_reference_returns_409()
    {
        var reference = NewReference();
        using var client = factory.CreateClient();

        using var first = await client.SendAsync(SignedRequest("/mockpay-b/payments", reference, "1.00"));
        using var second = await client.SendAsync(SignedRequest("/mockpay-b/payments", reference, "1.00"));

        first.StatusCode.Should().Be(HttpStatusCode.OK);
        second.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Theory]
    [InlineData("0.00")]
    [InlineData("150")]
    [InlineData("150.0")]
    [InlineData("150.000")]
    [InlineData("-1.00")]
    [InlineData("01.00")]
    public async Task Rejects_amounts_that_are_not_positive_two_decimal_strings(string amount)
    {
        using var client = factory.CreateClient();

        using var response = await client.SendAsync(SignedRequest("/mockpay-b/payments", NewReference(), amount));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Get_payment_reports_success_after_callback_and_signs_response()
    {
        var reference = NewReference();
        using var client = factory.CreateClient();
        using var created = await client.SendAsync(SignedRequest("/mockpay-b/payments", reference, "99.99"));
        await factory.Callbacks.WaitForAsync(c => c.BodyText.Contains(reference, StringComparison.Ordinal));

        using var response = await client.SendAsync(QueryRequest(reference));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync();
        response.Headers.GetValues("X-Signature").Single().Should().Be(SpecSignatures.MockPayB(body, TestSecrets.MockPayB));
        ReadFields(body)["status"].Should().Be("SUCCESS");
        ReadFields(body)["amount"].Should().Be("99.99");
    }

    [Fact]
    public async Task Get_payment_with_bad_signature_is_401_and_unknown_reference_is_404()
    {
        using var client = factory.CreateClient();
        using var badSignature = new HttpRequestMessage(HttpMethod.Get, new Uri($"/mockpay-b/payments/X?merchantId={MerchantId}", UriKind.Relative));
        badSignature.Headers.Add("X-Signature", "AAAA");

        using var unauthorized = await client.SendAsync(badSignature);
        using var missing = await client.SendAsync(QueryRequest("NO-SUCH-REF"));

        unauthorized.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    /// <summary>Canonical request body written by hand: members in sorted order, compact.</summary>
    internal static string CanonicalRequest(string reference, string amount, string? simulate = null) =>
        simulate is null
            ? $$"""{"amount":"{{amount}}","callbackUrl":"{{CallbackUrl}}","currency":"THB","merchantId":"{{MerchantId}}","reference":"{{reference}}"}"""
            : $$"""{"amount":"{{amount}}","callbackUrl":"{{CallbackUrl}}","currency":"THB","merchantId":"{{MerchantId}}","reference":"{{reference}}","simulate":"{{simulate}}"}""";

    internal static HttpRequestMessage SignedRequest(string path, string reference, string amount, string? simulate = null)
    {
        var body = CanonicalRequest(reference, amount, simulate);
        var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative))
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-Signature", SpecSignatures.MockPayB(body, TestSecrets.MockPayB));
        return request;
    }

    internal static HttpRequestMessage QueryRequest(string reference)
    {
        var request = new HttpRequestMessage(
            HttpMethod.Get,
            new Uri($"/mockpay-b/payments/{Uri.EscapeDataString(reference)}?merchantId={MerchantId}", UriKind.Relative));
        request.Headers.Add(
            "X-Signature",
            SpecSignatures.MockPayB($$"""{"merchantId":"{{MerchantId}}","reference":"{{reference}}"}""", TestSecrets.MockPayB));
        return request;
    }

    internal static string NewReference() => "B-" + Guid.NewGuid().ToString("N")[..12];

    internal static Dictionary<string, string> ReadFields(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.EnumerateObject().ToDictionary(
            p => p.Name,
            p => p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString()! : p.Value.GetRawText(),
            StringComparer.Ordinal);
    }
}
