using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Platform.Core.Entities;

namespace Platform.Core.Services;

/// <summary>Webhook payloads and signatures sent to tenants.</summary>
public static class Webhooks
{
    public const string SignatureHeader = "X-PayBridge-Signature";
    public const string EventIdHeader = "X-PayBridge-Event-Id";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string EventType(MoneyKind kind, PaymentStatus status) =>
        $"{(kind == MoneyKind.Payment ? "payment" : "payout")}.{status.ToString().ToLowerInvariant()}";

    public static OutboxMessage CreateMessage(MoneyKind kind, MoneyTransaction transaction, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(transaction);

        var message = new OutboxMessage
        {
            TenantId = transaction.TenantId,
            EventType = EventType(kind, transaction.Status),
            PayloadJson = string.Empty,
            CreatedAt = now,
            NextAttemptAt = now,
        };

        message.PayloadJson = JsonSerializer.Serialize(
            new
            {
                id = message.Id,
                type = message.EventType,
                createdAt = now,
                data = new
                {
                    reference = transaction.Reference,
                    amount = transaction.Amount,
                    currency = transaction.Currency,
                    provider = transaction.Provider,
                    status = transaction.Status.ToString(),
                    providerTransactionId = transaction.ProviderTxnId,
                    failureCode = transaction.FailureCode,
                },
            },
            Json);
        return message;
    }

    /// <summary><c>t=&lt;unix seconds&gt;,v1=&lt;hex HMAC-SHA256(secret, "t.body")&gt;</c>.</summary>
    public static string Sign(string secret, string body, DateTimeOffset timestamp)
    {
        ArgumentNullException.ThrowIfNull(secret);
        var t = timestamp.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{t}.{body}"));
        return $"t={t},v1={Convert.ToHexStringLower(mac)}";
    }

    /// <summary>Exponential backoff: base × 2^(attempt-1).</summary>
    public static TimeSpan Backoff(TimeSpan baseDelay, int attempt) =>
        TimeSpan.FromTicks(baseDelay.Ticks * (1L << Math.Clamp(attempt - 1, 0, 30)));
}
