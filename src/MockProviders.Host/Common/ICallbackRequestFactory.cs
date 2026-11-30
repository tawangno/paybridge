namespace MockProviders.Host.Common;

/// <summary>Builds a signed callback request in a provider's wire format.</summary>
public interface ICallbackRequestFactory
{
    /// <summary>Provider route name, e.g. <c>mockpay-a</c>.</summary>
    string Provider { get; }

    HttpRequestMessage Create(MockTransaction transaction);
}
