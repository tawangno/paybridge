namespace MockProviders.Host.Common;

public enum TransactionKind
{
    Payment,
    Payout,
}

public static class TransactionStatus
{
    public const string Pending = "PENDING";
    public const string Success = "SUCCESS";
}

/// <summary>A payment or payout as the simulated provider sees it.</summary>
public sealed class MockTransaction
{
    private string _status = TransactionStatus.Pending;

    public required string Provider { get; init; }

    public required TransactionKind Kind { get; init; }

    public required string MerchantId { get; init; }

    public required string Reference { get; init; }

    public required string TransactionId { get; init; }

    public required decimal Amount { get; init; }

    public required string Currency { get; init; }

    public required Uri CallbackUrl { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public string Status
    {
        get => Volatile.Read(ref _status);
        set => Volatile.Write(ref _status, value);
    }

    /// <summary>Wire value for the <c>type</c> field.</summary>
    public string TypeName => Kind == TransactionKind.Payment ? "payment" : "payout";
}
