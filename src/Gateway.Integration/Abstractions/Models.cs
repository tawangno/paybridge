using System.Text;

namespace Gateway.Integration.Abstractions;

/// <summary>
/// Merchant credentials for one call. Supplied per call by the host (per tenant account);
/// this module never stores them. <see cref="ToString"/> never prints the secret.
/// </summary>
public sealed record ProviderCredentials(string MerchantId, string Secret)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("MerchantId = ").Append(MerchantId).Append(", Secret = ***");
        return true;
    }
}

public enum TransactionKind
{
    Payment,
    Payout,
}

/// <summary>Common shape of a create request.</summary>
/// <param name="Reference">Merchant reference, unique per merchant and kind.</param>
/// <param name="Amount">Major units (e.g. 150.00). At most two decimal places.</param>
/// <param name="Currency">ISO 4217 code, e.g. THB.</param>
/// <param name="CallbackUrl">Where the provider sends the result. Must be https unless explicitly allowed.</param>
/// <param name="ProviderOptions">
/// Optional provider-specific fields sent and signed as-is (e.g. <c>simulate</c> for the mock providers).
/// Keys may not collide with the provider's own fields.
/// </param>
public abstract record ProviderTransactionRequest(
    string Reference,
    decimal Amount,
    string Currency,
    Uri CallbackUrl,
    IReadOnlyDictionary<string, string>? ProviderOptions = null);

public sealed record PaymentRequest(
    string Reference,
    decimal Amount,
    string Currency,
    Uri CallbackUrl,
    IReadOnlyDictionary<string, string>? ProviderOptions = null)
    : ProviderTransactionRequest(Reference, Amount, Currency, CallbackUrl, ProviderOptions);

public sealed record PayoutRequest(
    string Reference,
    decimal Amount,
    string Currency,
    Uri CallbackUrl,
    IReadOnlyDictionary<string, string>? ProviderOptions = null)
    : ProviderTransactionRequest(Reference, Amount, Currency, CallbackUrl, ProviderOptions);

public enum ProviderTransactionStatus
{
    Pending,
    Succeeded,
    Failed,
    Unknown,
}

/// <summary>A transaction as reported by the provider (response, query result or callback).</summary>
public sealed record ProviderTransaction(
    string MerchantId,
    string Reference,
    string? TransactionId,
    decimal Amount,
    string Currency,
    TransactionKind Kind,
    ProviderTransactionStatus Status,
    string RawStatus);

/// <summary>An inbound callback exactly as received.</summary>
/// <param name="Headers">Request headers; lookups are case-insensitive.</param>
public sealed record ProviderCallback(string? ContentType, IReadOnlyDictionary<string, string> Headers, byte[] Body)
{
    public string? GetHeader(string name) =>
        Headers.FirstOrDefault(h => string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase)).Value;
}

/// <summary>Result of verifying a callback. <see cref="Transaction"/> is set only when <see cref="IsValid"/>.</summary>
public sealed record CallbackVerification(bool IsValid, ProviderTransaction? Transaction, string? FailureReason)
{
    public static CallbackVerification Valid(ProviderTransaction transaction) => new(true, transaction, null);

    public static CallbackVerification Invalid(string reason) => new(false, null, reason);
}

/// <summary>Reasons a callback is rejected.</summary>
public static class CallbackFailureReasons
{
    public const string UnsupportedContentType = "UNSUPPORTED_CONTENT_TYPE";
    public const string MalformedBody = "MALFORMED_BODY";
    public const string MissingSignature = "MISSING_SIGNATURE";
    public const string InvalidSignature = "INVALID_SIGNATURE";
    public const string MerchantMismatch = "MERCHANT_MISMATCH";
    public const string InvalidField = "INVALID_FIELD";
}
