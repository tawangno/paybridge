using Platform.Core.Entities;

namespace Platform.Api.Payments;

/// <summary>Body of <c>POST /v1/payments</c> and <c>POST /v1/payouts</c>. There is deliberately no tenant id.</summary>
/// <param name="Provider">Provider name, e.g. <c>mockpay-a</c>; the tenant must have an enabled account for it.</param>
/// <param name="ProviderOptions">Provider-specific fields (e.g. <c>simulate</c>); accepted only when enabled in configuration.</param>
public sealed record CreateTransactionRequest(
    string? Reference,
    decimal? Amount,
    string? Currency,
    string? Provider,
    Dictionary<string, string>? ProviderOptions = null);

public sealed record TransactionResponse(
    string Reference,
    decimal Amount,
    string Currency,
    string Provider,
    string Status,
    string? ProviderTransactionId,
    string? FailureCode,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public static TransactionResponse From(MoneyTransaction t) =>
        new(t.Reference, t.Amount, t.Currency, t.Provider, t.Status.ToString(), t.ProviderTxnId, t.FailureCode, t.CreatedAt, t.UpdatedAt);
}

public sealed class ApiOptions
{
    /// <summary>Public base URL providers use to reach <c>/callbacks/{provider}</c>.</summary>
    public Uri? PublicBaseUrl { get; set; }

    /// <summary>Allow <see cref="CreateTransactionRequest.ProviderOptions"/> (mock simulation). Off in production.</summary>
    public bool AllowProviderOptions { get; set; }
}
