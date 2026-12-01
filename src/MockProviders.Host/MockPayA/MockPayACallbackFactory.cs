using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using MockProviders.Host.Common;

namespace MockProviders.Host.MockPayA;

/// <summary>MockPay A callback: a flat JSON object whose <c>sign</c> field signs every other field.</summary>
public sealed class MockPayACallbackFactory(IOptions<MockProviderOptions> options) : ICallbackRequestFactory
{
    public string Provider => MockProviderHttp.MockPayA;

    public HttpRequestMessage Create(MockTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);

        var minorUnits = MockPayAAmount.ToMinorUnits(transaction.Amount);
        var body = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [MockPayAFields.MerchantId] = transaction.MerchantId,
            [MockPayAFields.Reference] = transaction.Reference,
            [MockPayAFields.TransactionId] = transaction.TransactionId,
            [MockPayAFields.Amount] = minorUnits,
            [MockPayAFields.Currency] = transaction.Currency,
            [MockPayAFields.Status] = transaction.Status,
            [MockPayAFields.Type] = transaction.TypeName,
        };
        var signed = body.Select(f => new KeyValuePair<string, string?>(
            f.Key, f.Value is long number ? number.ToString(CultureInfo.InvariantCulture) : (string?)f.Value));
        body[MockPayASigner.SignField] = MockPayASigner.Sign(signed, options.Value.MockPayA.Secret);

        return new HttpRequestMessage(HttpMethod.Post, transaction.CallbackUrl)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
    }
}
