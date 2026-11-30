using System.Text.Json;
using System.Text.Json.Serialization;

namespace Gateway.Integration.Providers.MockPayB.Contract;

public static class MockPayBFieldNames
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

    /// <summary>Header carrying Base64(HMAC-SHA256(secret, JCS(body))).</summary>
    public const string SignatureHeader = "X-Signature";
}

/// <summary>Create payment/payout body. <see cref="Extra"/> carries signed provider options.</summary>
public sealed class MockPayBCreateRequest
{
    [JsonPropertyName("merchantId")]
    public required string MerchantId { get; init; }

    [JsonPropertyName("reference")]
    public required string Reference { get; init; }

    /// <summary>Two-decimal string, e.g. "150.00".</summary>
    [JsonPropertyName("amount")]
    public required string Amount { get; init; }

    [JsonPropertyName("currency")]
    public required string Currency { get; init; }

    [JsonPropertyName("callbackUrl")]
    public required string CallbackUrl { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; init; }
}

/// <summary>Signature input for a query: canonical JSON of merchantId and reference.</summary>
public sealed class MockPayBQuerySignature
{
    [JsonPropertyName("merchantId")]
    public required string MerchantId { get; init; }

    [JsonPropertyName("reference")]
    public required string Reference { get; init; }
}

/// <summary>Body of responses, query results and callbacks.</summary>
public sealed class MockPayBMessage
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

    [JsonPropertyName("amount")]
    public string? Amount { get; init; }

    [JsonPropertyName("currency")]
    public string? Currency { get; init; }

    [JsonPropertyName("status")]
    public string? Status { get; init; }

    [JsonPropertyName("type")]
    public string? Type { get; init; }
}
