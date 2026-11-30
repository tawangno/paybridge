using Gateway.Integration.Abstractions;

namespace Gateway.Integration.Providers.MockPayA;

/// <summary><see cref="IPaymentProvider"/> for MockPay A.</summary>
public sealed class MockPayAProvider(MockPayAApiClient apiClient, MockPayACallbackVerifier callbackVerifier) : IPaymentProvider
{
    public string Name => MockPayAApiClient.ProviderName;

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
        MockPayACallbackVerifier.ReadUnverifiedMerchantId(callback);
}
