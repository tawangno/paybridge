using Platform.Core.Entities;

namespace Platform.Core.Services;

/// <summary>Thrown for a transition the state machine does not allow.</summary>
public sealed class InvalidStateTransitionException(PaymentStatus from, PaymentStatus to)
    : InvalidOperationException($"Cannot move from {from} to {to}.")
{
    public PaymentStatus From { get; } = from;

    public PaymentStatus To { get; } = to;
}

public enum TransitionResult
{
    /// <summary>The status changed.</summary>
    Changed,

    /// <summary>Already in the requested final status: nothing to do (idempotent replay).</summary>
    AlreadyApplied,
}

/// <summary>
/// <c>Created → Pending → Succeeded | Failed | Expired</c>. Final statuses never change again; asking for
/// the same final status is a no-op so duplicate callbacks are harmless. Everything else throws.
/// </summary>
public static class PaymentStateMachine
{
    public static bool IsFinal(PaymentStatus status) =>
        status is PaymentStatus.Succeeded or PaymentStatus.Failed or PaymentStatus.Expired;

    public static bool CanTransition(PaymentStatus from, PaymentStatus to) => (from, to) switch
    {
        (PaymentStatus.Created, PaymentStatus.Pending) => true,
        (PaymentStatus.Pending, PaymentStatus.Succeeded or PaymentStatus.Failed or PaymentStatus.Expired) => true,
        _ => false,
    };

    /// <summary>Applies <paramref name="to"/>; updates <see cref="MoneyTransaction.UpdatedAt"/> on change.</summary>
    public static TransitionResult Transition(MoneyTransaction transaction, PaymentStatus to, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(transaction);

        if (transaction.Status == to && IsFinal(to))
        {
            return TransitionResult.AlreadyApplied;
        }

        if (!CanTransition(transaction.Status, to))
        {
            throw new InvalidStateTransitionException(transaction.Status, to);
        }

        transaction.Status = to;
        transaction.UpdatedAt = now;
        return TransitionResult.Changed;
    }
}
