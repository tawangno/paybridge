namespace Platform.Core.Entities;

public sealed class Tenant
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public required string Name { get; set; }

    /// <summary>Hex SHA-256 of the API key. The key itself is never stored.</summary>
    public required string ApiKeyHash { get; set; }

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
