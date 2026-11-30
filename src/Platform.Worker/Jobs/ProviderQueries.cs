using Gateway.Integration.Abstractions;
using Platform.Core.Entities;
using Platform.Core.Services;

namespace Platform.Worker.Jobs;

/// <summary>
/// Asks the provider about an existing payment or payout — by reference only. The worker never creates anything at a
/// provider: AcceptedButIncomplete and Timeout outcomes are always resolved by querying the original reference.
/// </summary>
public sealed class ProviderQueries(IPaymentProviderRegistry providers, ProviderAccountService accounts)
{
    public const string NotFoundCode = "NOT_FOUND";

    public async Task<GatewayResult<ProviderTransaction>?> QueryAsync(ClaimedPayment payment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payment);

        if (!providers.TryGet(payment.Provider, out var provider))
        {
            return null;
        }

        var account = await accounts.FindForTenantAsync(payment.TenantId, payment.Provider, cancellationToken);
        if (account is null)
        {
            return null;
        }

        var credentials = new ProviderCredentials(account.MerchantId, account.Secret);
        return payment.Kind == MoneyKind.Payout
            ? await provider.GetPayoutAsync(credentials, payment.Reference, cancellationToken)
            : await provider.GetPaymentAsync(credentials, payment.Reference, cancellationToken);
    }

    public static bool IsNotFound(GatewayResult<ProviderTransaction>? result) =>
        result is { Status: GatewayStatus.Rejected, ErrorCode: NotFoundCode };

    /// <summary>Provider data to a platform update (same rules as the API's callback handling).</summary>
    public static ProviderUpdate? ToUpdate(GatewayResult<ProviderTransaction>? result)
    {
        if (result?.Data is not { } transaction || result.Status is not (GatewayStatus.Success or GatewayStatus.AcceptedButIncomplete))
        {
            return null;
        }

        PaymentStatus? target = transaction.Status switch
        {
            ProviderTransactionStatus.Succeeded => PaymentStatus.Succeeded,
            ProviderTransactionStatus.Failed => PaymentStatus.Failed,
            ProviderTransactionStatus.Pending => PaymentStatus.Pending,
            _ => null,
        };

        return new ProviderUpdate(
            target,
            transaction.TransactionId,
            transaction.Amount,
            transaction.Currency,
            target == PaymentStatus.Failed ? "PROVIDER_" + transaction.RawStatus : null);
    }
}
