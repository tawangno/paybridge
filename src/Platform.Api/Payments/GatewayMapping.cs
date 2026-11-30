using Gateway.Integration.Abstractions;
using Platform.Core.Entities;
using Platform.Core.Services;

namespace Platform.Api.Payments;

/// <summary>Translates wire-level gateway results into platform updates.</summary>
public static class GatewayMapping
{
    /// <summary>Provider code meaning "you already sent this reference" — the provider has it, so it is not a failure.</summary>
    public const string DuplicateReferenceCode = "DUPLICATE_REFERENCE";

    public static ProviderUpdate ToUpdate(GatewayResult<ProviderTransaction> result)
    {
        ArgumentNullException.ThrowIfNull(result);

        return result.Status switch
        {
            GatewayStatus.Success => FromTransaction(result.Data!),

            // Provider may have recorded it: stay Pending and never re-create; the poller queries by reference.
            GatewayStatus.AcceptedButIncomplete => new ProviderUpdate(PaymentStatus.Pending),
            GatewayStatus.Timeout or GatewayStatus.TransportError or GatewayStatus.MalformedResponse => new ProviderUpdate(PaymentStatus.Pending),

            GatewayStatus.Rejected when result.ErrorCode == DuplicateReferenceCode => new ProviderUpdate(PaymentStatus.Pending),
            GatewayStatus.Rejected => new ProviderUpdate(PaymentStatus.Failed, FailureCode: result.ErrorCode),

            _ => throw new ArgumentOutOfRangeException(nameof(result), result.Status, "Unknown gateway status."),
        };
    }

    public static ProviderUpdate FromTransaction(ProviderTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);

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

    public static MoneyKind ToMoneyKind(TransactionKind kind) =>
        kind == TransactionKind.Payment ? MoneyKind.Payment : MoneyKind.Payout;
}
