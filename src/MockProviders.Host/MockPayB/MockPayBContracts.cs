using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using MockProviders.Host.Common;

namespace MockProviders.Host.MockPayB;

/// <summary>MockPay B amounts travel as decimal strings with exactly two places, e.g. "150.00".</summary>
public static partial class MockPayBAmount
{
    public static string Format(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);

    public static bool TryParse(string? value, out decimal amount)
    {
        amount = 0;
        return value is not null &&
               AmountPattern().IsMatch(value) &&
               decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount);
    }

    [GeneratedRegex(@"^(0|[1-9][0-9]{0,15})\.[0-9]{2}$", RegexOptions.CultureInvariant)]
    private static partial Regex AmountPattern();
}

/// <summary>Create payment/payout request body (JSON, signed via <c>X-Signature</c>).</summary>
public sealed class MockPayBCreateRequest
{
    public string MerchantId { get; set; } = string.Empty;

    public string Reference { get; set; } = string.Empty;

    /// <summary>Decimal string with two places, e.g. "150.00".</summary>
    public string Amount { get; set; } = string.Empty;

    public string Currency { get; set; } = "THB";

    public string CallbackUrl { get; set; } = string.Empty;

    /// <summary>success | timeout | malformed | accepted_incomplete | duplicate_callback</summary>
    public string? Simulate { get; set; }
}

/// <summary>Response, query result and callback body; always sent in canonical form.</summary>
public sealed class MockPayBMessage
{
    public string Code { get; init; } = "0000";

    public string Message { get; init; } = "OK";

    public required string MerchantId { get; init; }

    public required string Reference { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TransactionId { get; init; }

    public required string Amount { get; init; }

    public required string Currency { get; init; }

    public required string Status { get; init; }

    public required string Type { get; init; }

    public static MockPayBMessage From(MockTransaction transaction, bool includeTransactionId) => new()
    {
        MerchantId = transaction.MerchantId,
        Reference = transaction.Reference,
        TransactionId = includeTransactionId ? transaction.TransactionId : null,
        Amount = MockPayBAmount.Format(transaction.Amount),
        Currency = transaction.Currency,
        Status = transaction.Status,
        Type = transaction.TypeName,
    };
}

/// <summary>Serialises MockPay B payloads to canonical JSON and signs them.</summary>
public static class MockPayBWire
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Returns the canonical UTF-8 body and its signature.</summary>
    public static (byte[] Body, string Signature) Encode<T>(T payload, string secret)
    {
        var canonical = JsonCanonicalizer.Canonicalize(JsonSerializer.SerializeToUtf8Bytes(payload, SerializerOptions));
        return (canonical, MockPayBSigner.SignCanonical(canonical, secret));
    }
}
