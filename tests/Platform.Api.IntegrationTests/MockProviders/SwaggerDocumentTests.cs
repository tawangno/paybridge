using System.Text.Json;
using FluentAssertions;

namespace Platform.Api.IntegrationTests.MockProviders;

public sealed class SwaggerDocumentTests(MockProvidersFactory factory) : IClassFixture<MockProvidersFactory>
{
    [Theory]
    [InlineData("/mockpay-a/payments", "post")]
    [InlineData("/mockpay-a/payments/{reference}", "get")]
    [InlineData("/mockpay-a/payouts", "post")]
    [InlineData("/mockpay-a/dev/sign", "post")]
    [InlineData("/mockpay-b/payments", "post")]
    [InlineData("/mockpay-b/payments/{reference}", "get")]
    [InlineData("/mockpay-b/payouts", "post")]
    [InlineData("/mockpay-b/dev/sign", "post")]
    public async Task Every_endpoint_is_documented(string path, string method)
    {
        using var document = await GetDocumentAsync();

        document.RootElement.GetProperty("paths").TryGetProperty(path, out var item).Should().BeTrue(path);
        item.TryGetProperty(method, out _).Should().BeTrue($"{method} {path}");
    }

    [Theory]
    [InlineData("/mockpay-a/payments")]
    [InlineData("/mockpay-a/payouts")]
    public async Task MockPay_a_create_is_documented_as_json(string path)
    {
        using var document = await GetDocumentAsync();

        var content = document.RootElement.GetProperty("paths").GetProperty(path).GetProperty("post")
            .GetProperty("requestBody").GetProperty("content");
        content.TryGetProperty("application/json", out _).Should().BeTrue();
        content.TryGetProperty("application/x-www-form-urlencoded", out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("/mockpay-b/payments", "post")]
    [InlineData("/mockpay-b/payments/{reference}", "get")]
    [InlineData("/mockpay-b/payouts", "post")]
    public async Task MockPay_b_operations_expose_the_signature_header(string path, string method)
    {
        using var document = await GetDocumentAsync();

        var parameters = document.RootElement.GetProperty("paths").GetProperty(path).GetProperty(method).GetProperty("parameters");
        parameters.EnumerateArray()
            .Should().Contain(p => p.GetProperty("name").GetString() == "X-Signature" && p.GetProperty("in").GetString() == "header");
    }

    private async Task<JsonDocument> GetDocumentAsync()
    {
        using var client = factory.CreateClient();
        var json = await client.GetStringAsync(new Uri("/swagger/v1/swagger.json", UriKind.Relative));
        return JsonDocument.Parse(json);
    }
}
