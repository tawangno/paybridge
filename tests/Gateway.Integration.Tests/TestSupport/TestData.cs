using Gateway.Integration.Abstractions;
using Microsoft.Extensions.Options;

namespace Gateway.Integration.Tests.TestSupport;

public static class TestData
{
    /// <summary>Fake secret used only in tests. Long and distinctive so leak checks are meaningful.</summary>
    public const string Secret = "unit-test-secret-7f3a9c2e5b1d";

    public static readonly ProviderCredentials Credentials = new("M001", Secret);

    public static readonly Uri CallbackUrl = new("https://merchant.example/callbacks");

    public static PaymentRequest Payment(string reference = "REF-0001", decimal amount = 150.00m, IReadOnlyDictionary<string, string>? options = null) =>
        new(reference, amount, "THB", CallbackUrl, options);

    public static PayoutRequest Payout(string reference = "PO-0001", decimal amount = 150.00m) =>
        new(reference, amount, "THB", CallbackUrl);

    public static IOptions<GatewayIntegrationOptions> Options(TimeSpan? timeout = null, bool allowInsecure = false) =>
        Microsoft.Extensions.Options.Options.Create(new GatewayIntegrationOptions
        {
            AllowInsecureCallbackUrl = allowInsecure,
            MockPayA = new ProviderEndpointOptions { BaseAddress = new Uri("https://mock.test/mockpay-a/"), Timeout = timeout ?? TimeSpan.FromSeconds(5) },
            MockPayB = new ProviderEndpointOptions { BaseAddress = new Uri("https://mock.test/mockpay-b/"), Timeout = timeout ?? TimeSpan.FromSeconds(5) },
        });

    public static HttpClient Client(HttpMessageHandler handler, string provider) =>
        new(handler) { BaseAddress = new Uri($"https://mock.test/{provider}/") };
}
