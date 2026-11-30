using Gateway.Integration.Abstractions;

namespace Gateway.Integration.Providers.MockPayB;

/// <summary><see cref="IPaymentProvider"/> for MockPay B.</summary>
public sealed class MockPayBProvider(MockPayBApiClient apiClient, MockPayBCallbackVerifier callbackVerifier) : IPaymentProvider
{
    public string Name => MockPayBApiClient.ProviderName;

    public Task<GatewayResult<ProviderTransaction>> CreatePaymentAsync(
        ProviderCredentials credentials, PaymentRequest request, CancellationToken cancellationToken = default) =>
        apiClient.CreatePaymentAsync(credentials, request, cancellationToken);

    public Task<GatewayResult<ProviderTransaction>> GetPaymentAsync(
        ProviderCredentials credentials, string reference, CancellationToken cancellationToken = default) =>
        apiClient.GetPaymentAsync(credentials, reference, cancellationToken);

    public Task<GatewayResult<ProviderTransaction>> CreatePayoutAsync(
        ProviderCredentials credentials, PayoutRequest request, CancellationToken cancellationToken = default) =>
        apiClient.CreatePayoutAsync(credentials, request, cancellationToken);

    public Task<GatewayResult<ProviderTransaction>> GetPayoutAsync(
        ProviderCredentials credentials, string reference, CancellationToken cancellationToken = default) =>
        apiClient.GetPayoutAsync(credentials, reference, cancellationToken);

    public CallbackVerification VerifyCallback(ProviderCredentials credentials, ProviderCallback callback) =>
        callbackVerifier.Verify(credentials, callback);

    public string? ReadUnverifiedMerchantId(ProviderCallback callback) =>
        MockPayBCallbackVerifier.ReadUnverifiedMerchantId(callback);
}
