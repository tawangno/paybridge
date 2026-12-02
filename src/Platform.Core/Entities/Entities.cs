namespace Platform.Core.Entities;

public sealed class Tenant
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public required string Name { get; set; }

    /// <summary>Hex SHA-256 of the API key. The key itself is never stored.</summary>
    public required string ApiKeyHash { get; set; }

    public bool IsActive { get; set; } = true;

    /// <summary>Where status-change webhooks are delivered; null disables webhooks.</summary>
    public string? WebhookUrl { get; set; }

    /// <summary>HMAC key for webhook signatures, protected with Data Protection.</summary>
    public string? EncryptedWebhookSecret { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// A read-only key for the support assistant (an AI chat agent): it can look up the tenant's payments
/// through <c>/support/v1</c> and nothing else. Only the SHA-256 of the key is stored.
/// </summary>
/// <summary>What a read-only support key is for. A tenant has at most one active key per purpose.</summary>
public enum SupportKeyPurpose
{
    /// <summary>Issued on the Tenants page for manual use.</summary>
    Manual,

    /// <summary>Issued when the AI support chat is enabled for the tenant, and revoked when it is disabled.</summary>
    AiSupportChat,
}

public sealed class SupportApiKey
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid TenantId { get; set; }

    public SupportKeyPurpose Purpose { get; set; } = SupportKeyPurpose.Manual;

    public required string KeyHash { get; set; }

    public bool IsActive { get; set; } = true;

    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ProviderAccount
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid TenantId { get; set; }

    /// <summary>Provider name as registered in the integration layer, e.g. <c>mockpay-a</c>.</summary>
    public required string Provider { get; set; }

    public required string MerchantId { get; set; }

    /// <summary>Merchant secret protected with ASP.NET Data Protection.</summary>
    public required string EncryptedSecret { get; set; }

    public bool IsEnabled { get; set; } = true;
}

/// <summary>Lifecycle shared by payments and payouts. See <see cref="Services.PaymentStateMachine"/>.</summary>
public enum PaymentStatus
{
    Created,
    Pending,
    Succeeded,
    Failed,
    Expired,
}

/// <summary>Common shape of <see cref="Payment"/> and <see cref="Payout"/>.</summary>
public abstract class MoneyTransaction
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid TenantId { get; set; }

    public required string Reference { get; set; }

    /// <summary>Major units, stored as numeric(18,2).</summary>
    public decimal Amount { get; set; }

    public required string Currency { get; set; }

    public required string Provider { get; set; }

    public string? ProviderTxnId { get; set; }

    public PaymentStatus Status { get; set; } = PaymentStatus.Created;

    /// <summary>Why the transaction failed, when known (gateway or provider code).</summary>
    public string? FailureCode { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>
    /// Worker lease: a worker that claims this row (with <c>FOR UPDATE SKIP LOCKED</c>) pushes this into the
    /// future so no other worker checks it with the provider until the lease expires.
    /// </summary>
    public DateTimeOffset? NextCheckAt { get; set; }

    /// <summary>Optimistic concurrency token mapped to PostgreSQL <c>xmin</c>.</summary>
    public uint RowVersion { get; set; }
}

public sealed class Payment : MoneyTransaction;

public sealed class Payout : MoneyTransaction;

public enum LedgerDirection
{
    Credit,
    Debit,
}

/// <summary>Append-only. At most one entry per payment and per payout (enforced by unique indexes).</summary>
public sealed class LedgerEntry
{
    public long Id { get; set; }

    public Guid TenantId { get; set; }

    public Guid? PaymentId { get; set; }

    public Guid? PayoutId { get; set; }

    public decimal Amount { get; set; }

    public LedgerDirection Direction { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class CallbackLog
{
    public const int MaxRawBodyLength = 2000;

    public long Id { get; set; }

    public required string Provider { get; set; }

    /// <summary>Body truncated to <see cref="MaxRawBodyLength"/> characters.</summary>
    public required string RawBody { get; set; }

    public bool SignatureValid { get; set; }

    /// <summary>Why the callback was not applied (e.g. INVALID_SIGNATURE, UNKNOWN_MERCHANT).</summary>
    public string? Outcome { get; set; }

    public DateTimeOffset ReceivedAt { get; set; }

    public DateTimeOffset? ProcessedAt { get; set; }

    public static string Truncate(string body) =>
        body.Length <= MaxRawBodyLength ? body : body[..MaxRawBodyLength];
}

public enum OutboxStatus
{
    Pending,
    Sent,
    Dead,
}

/// <summary>
/// Webhook to deliver to a tenant, written in the same transaction as the status change it announces.
/// </summary>
public sealed class OutboxMessage
{
    public const int MaxAttempts = 8;

    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid TenantId { get; set; }

    /// <summary>e.g. <c>payment.succeeded</c>, <c>payout.failed</c>.</summary>
    public required string EventType { get; set; }

    public required string PayloadJson { get; set; }

    public OutboxStatus Status { get; set; } = OutboxStatus.Pending;

    public int Attempts { get; set; }

    /// <summary>Earliest time of the next attempt; also used as the dispatcher's lease.</summary>
    public DateTimeOffset NextAttemptAt { get; set; }

    public string? LastError { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? SentAt { get; set; }
}

/// <summary>One discrepancy found by the reconciliation job (only differences are stored).</summary>
public sealed class ReconciliationResult
{
    public long Id { get; set; }

    public Guid RunId { get; set; }

    public DateTimeOffset RunAt { get; set; }

    public Guid TenantId { get; set; }

    /// <summary><see cref="KindPayment"/> or <see cref="KindPayout"/>: which table <see cref="TransactionId"/> points into.</summary>
    public string Kind { get; set; } = KindPayment;

    /// <summary>Id of the payment or payout (see <see cref="Kind"/>).</summary>
    public Guid TransactionId { get; set; }

    public required string Reference { get; set; }

    public required string Provider { get; set; }

    public const string KindPayment = "payment";
    public const string KindPayout = "payout";

    /// <summary>STATUS_MISMATCH, AMOUNT_MISMATCH, MISSING_AT_PROVIDER or QUERY_FAILED.</summary>
    public required string Discrepancy { get; set; }

    public required string LocalStatus { get; set; }

    public string? ProviderStatus { get; set; }

    public decimal LocalAmount { get; set; }

    public decimal? ProviderAmount { get; set; }

    public string? Detail { get; set; }
}

/// <summary>Who changed what in the admin console. Secret values are masked before storage.</summary>
public sealed class AuditLog
{
    public long Id { get; set; }

    public DateTimeOffset At { get; set; }

    public required string UserName { get; set; }

    /// <summary>e.g. <c>Tenant.Create</c>, <c>ProviderAccount.Update</c>.</summary>
    public required string Action { get; set; }

    public required string EntityType { get; set; }

    public required string EntityId { get; set; }

    public string? OldValues { get; set; }

    public string? NewValues { get; set; }
}

/// <summary>Row of the <c>daily_payment_summary</c> materialized view (refreshed by the worker).</summary>
public sealed class DailyPaymentSummary
{
    public DateOnly Day { get; set; }

    public Guid TenantId { get; set; }

    public required string Provider { get; set; }

    public required string Status { get; set; }

    public long PaymentCount { get; set; }

    public decimal TotalAmount { get; set; }
}

public sealed class IdempotencyRecord
{
    public Guid TenantId { get; set; }

    public required string Key { get; set; }

    /// <summary>Hex SHA-256 of operation + normalised request body.</summary>
    public required string RequestHash { get; set; }

    /// <summary>Null while the first request is still being processed.</summary>
    public string? ResponseJson { get; set; }

    public int? ResponseStatusCode { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
