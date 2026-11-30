using System.Globalization;
using Microsoft.Extensions.Options;
using MockProviders.Host.Common;

namespace MockProviders.Host.MockPayA;

/// <summary>MockPay A callback: form-urlencoded fields plus <c>sign</c>.</summary>
public sealed class MockPayACallbackFactory(IOptions<MockProviderOptions> options) : ICallbackRequestFactory
{
    public string Provider => MockProviderHttp.MockPayA;

    public HttpRequestMessage Create(MockTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);

        var fields = new List<KeyValuePair<string, string?>>
        {
            new(MockPayAFields.MerchantId, transaction.MerchantId),
            new(MockPayAFields.Reference, transaction.Reference),
            new(MockPayAFields.TransactionId, transaction.TransactionId),
            new(MockPayAFields.Amount, MockPayAAmount.ToMinorUnits(transaction.Amount).ToString(CultureInfo.InvariantCulture)),
            new(MockPayAFields.Currency, transaction.Currency),
            new(MockPayAFields.Status, transaction.Status),
            new(MockPayAFields.Type, transaction.TypeName),
        };
        fields.Add(new(MockPayASigner.SignField, MockPayASigner.Sign(fields, options.Value.MockPayA.Secret)));

        return new HttpRequestMessage(HttpMethod.Post, transaction.CallbackUrl)
        {
            Content = new FormUrlEncodedContent(fields),
        };
    }
}
