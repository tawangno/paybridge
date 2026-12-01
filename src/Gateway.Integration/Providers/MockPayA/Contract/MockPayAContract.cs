using System.Text.Json.Serialization;

namespace Gateway.Integration.Providers.MockPayA.Contract;

/// <summary>MockPay A wire field names (requests, responses and callbacks are flat JSON objects with a <c>sign</c> field).</summary>
public static class MockPayAFieldNames
{
    public const string MerchantId = "merchantId";
    public const string Reference = "reference";
    public const string Amount = "amount";
    public const string Currency = "currency";
    public const string CallbackUrl = "callbackUrl";
    public const string TransactionId = "transactionId";
    public const string Status = "status";
    public const string Type = "type";
    public const string Code = "code";
    public const string Message = "message";
    public const string Sign = "sign";

    /// <summary>Signing-string suffix key; never a real field.</summary>
    public const string Key = "key";
}

/// <summary>Signed JSON body of create and query responses.</summary>
public sealed class MockPayAResponse
{
    [JsonPropertyName("code")]
    public string? Code { get; init; }

    [JsonPropertyName("message")]
    public string? Message { get; init; }

    [JsonPropertyName("merchantId")]
    public string? MerchantId { get; init; }

    [JsonPropertyName("reference")]
    public string? Reference { get; init; }

    [JsonPropertyName("transactionId")]
    public string? TransactionId { get; init; }

    /// <summary>Minor units (satang).</summary>
    [JsonPropertyName("amount")]
    public long Amount { get; init; }

    [JsonPropertyName("currency")]
    public string? Currency { get; init; }

    [JsonPropertyName("status")]
    public string? Status { get; init; }

    [JsonPropertyName("type")]
    public string? Type { get; init; }

    [JsonPropertyName("sign")]
    public string? Sign { get; init; }
}

/// <summary>Unsigned error body returned with 4xx.</summary>
public sealed class MockPayAError
{
    [JsonPropertyName("code")]
    public string? Code { get; init; }

    [JsonPropertyName("message")]
    public string? Message { get; init; }
}
