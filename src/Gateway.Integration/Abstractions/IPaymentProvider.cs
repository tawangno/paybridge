namespace Gateway.Integration.Abstractions;

/// <summary>Provider-neutral surface the platform uses to talk to one payment provider.</summary>
public interface IPaymentProvider
{
    /// <summary>Stable provider name, e.g. <c>mockpay-a</c>.</summary>
    string Name { get; }

    Task<GatewayResult<ProviderTransaction>> CreatePaymentAsync(
        ProviderCredentials credentials,
        PaymentRequest request,
        CancellationToken cancellationToken = default);

    Task<GatewayResult<ProviderTransaction>> GetPaymentAsync(
        ProviderCredentials credentials,
        string reference,
        CancellationToken cancellationToken = default);

    Task<GatewayResult<ProviderTransaction>> CreatePayoutAsync(
        ProviderCredentials credentials,
        PayoutRequest request,
        CancellationToken cancellationToken = default);

    Task<GatewayResult<ProviderTransaction>> GetPayoutAsync(
        ProviderCredentials credentials,
        string reference,
        CancellationToken cancellationToken = default);

    /// <summary>Verifies signature (constant time) and merchant, then parses the callback.</summary>
    CallbackVerification VerifyCallback(ProviderCredentials credentials, ProviderCallback callback);

    /// <summary>
    /// Reads the merchant id from an <b>unverified</b> callback so the host can look up the right
    /// credentials. Never trust anything else from the callback before <see cref="VerifyCallback"/>.
    /// </summary>
    string? ReadUnverifiedMerchantId(ProviderCallback callback);
}

/// <summary>Looks up registered providers by <see cref="IPaymentProvider.Name"/>.</summary>
public interface IPaymentProviderRegistry
{
    IReadOnlyCollection<string> Names { get; }

    bool TryGet(string name, out IPaymentProvider provider);
}
