using System.Globalization;
using System.Text.Json.Serialization;
using MockProviders.Host.Common;

namespace MockProviders.Host.MockPayA;

/// <summary>MockPay A amounts travel as integer minor units (satang, ×100).</summary>
public static class MockPayAAmount
{
    public static long ToMinorUnits(decimal amount) => decimal.ToInt64(amount * 100m);

    public static decimal FromMinorUnits(long minorUnits) => minorUnits / 100m;
}

/// <summary>Wire fields MockPay A uses in requests, responses and callbacks.</summary>
public static class MockPayAFields
{
    public const string MerchantId = "merchantId";
    public const string Reference = "reference";
    public const string Amount = "amount";
    public const string Currency = "currency";
    public const string CallbackUrl = "callbackUrl";
    public const string Simulate = "simulate";
    public const string TransactionId = "transactionId";
    public const string Status = "status";
    public const string Type = "type";
    public const string Code = "code";
    public const string Message = "message";
}

/// <summary>
/// Create payment/payout request, sent as <c>application/x-www-form-urlencoded</c>.
/// Documents the form for Swagger; the handler reads the raw form so every field is signed.
/// </summary>
public sealed class MockPayACreateForm
{
    public string MerchantId { get; set; } = string.Empty;

    public string Reference { get; set; } = string.Empty;

    /// <summary>Amount in minor units (satang), e.g. 15000 = 150.00.</summary>
    public long Amount { get; set; }

    public string Currency { get; set; } = "THB";

    public string CallbackUrl { get; set; } = string.Empty;

    /// <summary>success | timeout | malformed | accepted_incomplete | duplicate_callback</summary>
    public string? Simulate { get; set; }

    public string Sign { get; set; } = string.Empty;
}

/// <summary>Signed JSON response for create and query.</summary>
public sealed class MockPayAResponse
{
    public string Code { get; init; } = "0000";

    public string Message { get; init; } = "OK";

    public required string MerchantId { get; init; }

    public required string Reference { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TransactionId { get; init; }

    public required long Amount { get; init; }

    public required string Currency { get; init; }

    public required string Status { get; init; }

    public required string Type { get; init; }

    public string Sign { get; private set; } = string.Empty;

    public static MockPayAResponse From(MockTransaction transaction, bool includeTransactionId) => new()
    {
        MerchantId = transaction.MerchantId,
        Reference = transaction.Reference,
        TransactionId = includeTransactionId ? transaction.TransactionId : null,
        Amount = MockPayAAmount.ToMinorUnits(transaction.Amount),
        Currency = transaction.Currency,
        Status = transaction.Status,
        Type = transaction.TypeName,
    };

    public MockPayAResponse Signed(string secret)
    {
        Sign = MockPayASigner.Sign(ToFields(), secret);
        return this;
    }

    public IEnumerable<KeyValuePair<string, string?>> ToFields() =>
    [
        new(MockPayAFields.Code, Code),
        new(MockPayAFields.Message, Message),
        new(MockPayAFields.MerchantId, MerchantId),
        new(MockPayAFields.Reference, Reference),
        new(MockPayAFields.TransactionId, TransactionId),
        new(MockPayAFields.Amount, Amount.ToString(CultureInfo.InvariantCulture)),
        new(MockPayAFields.Currency, Currency),
        new(MockPayAFields.Status, Status),
        new(MockPayAFields.Type, Type),
    ];
}
