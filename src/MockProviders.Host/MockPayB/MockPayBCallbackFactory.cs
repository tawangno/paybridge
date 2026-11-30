using Microsoft.Extensions.Options;
using MockProviders.Host.Common;

namespace MockProviders.Host.MockPayB;

/// <summary>MockPay B callback: canonical JSON body with <c>X-Signature</c>.</summary>
public sealed class MockPayBCallbackFactory(IOptions<MockProviderOptions> options) : ICallbackRequestFactory
{
    public string Provider => MockProviderHttp.MockPayB;

    public HttpRequestMessage Create(MockTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);

        var (body, signature) = MockPayBWire.Encode(
            MockPayBMessage.From(transaction, includeTransactionId: true),
            options.Value.MockPayB.Secret);

        var content = new ByteArrayContent(body);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");

        var request = new HttpRequestMessage(HttpMethod.Post, transaction.CallbackUrl) { Content = content };
        request.Headers.Add(MockPayBSigner.HeaderName, signature);
        return request;
    }
}
