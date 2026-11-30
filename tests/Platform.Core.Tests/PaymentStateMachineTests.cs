using FluentAssertions;
using Platform.Core.Entities;
using Platform.Core.Services;

namespace Platform.Core.Tests;

public class PaymentStateMachineTests
{
    private static readonly DateTimeOffset Before = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = Before.AddMinutes(5);

    private static readonly (PaymentStatus From, PaymentStatus To)[] Allowed =
    [
        (PaymentStatus.Created, PaymentStatus.Pending),
        (PaymentStatus.Pending, PaymentStatus.Succeeded),
        (PaymentStatus.Pending, PaymentStatus.Failed),
        (PaymentStatus.Pending, PaymentStatus.Expired),
    ];

    /// <summary>Every ordered pair of statuses (25 cases).</summary>
    public static TheoryData<PaymentStatus, PaymentStatus> AllPairs()
    {
        var data = new TheoryData<PaymentStatus, PaymentStatus>();
        foreach (var from in Enum.GetValues<PaymentStatus>())
        {
            foreach (var to in Enum.GetValues<PaymentStatus>())
            {
                data.Add(from, to);
            }
        }

        return data;
    }

    private static Payment At(PaymentStatus status) =>
        new() { Reference = "R", Currency = "THB", Provider = "mockpay-a", Status = status, UpdatedAt = Before };

    [Theory]
    [MemberData(nameof(AllPairs))]
    public void Every_transition_is_either_allowed_idempotent_or_rejected(PaymentStatus from, PaymentStatus to)
    {
        var payment = At(from);
        var act = () => PaymentStateMachine.Transition(payment, to, Now);

        if (Allowed.Contains((from, to)))
        {
            act().Should().Be(TransitionResult.Changed);
            payment.Status.Should().Be(to);
            payment.UpdatedAt.Should().Be(Now);
        }
        else if (from == to && PaymentStateMachine.IsFinal(from))
        {
            act().Should().Be(TransitionResult.AlreadyApplied);
            payment.Status.Should().Be(from);
            payment.UpdatedAt.Should().Be(Before);
        }
        else
        {
            act.Should().Throw<InvalidStateTransitionException>()
                .Which.Should().Match<InvalidStateTransitionException>(e => e.From == from && e.To == to);
            payment.Status.Should().Be(from);
            payment.UpdatedAt.Should().Be(Before);
        }
    }

    [Theory]
    [MemberData(nameof(AllPairs))]
    public void CanTransition_matches_the_allowed_table(PaymentStatus from, PaymentStatus to)
    {
        PaymentStateMachine.CanTransition(from, to).Should().Be(Allowed.Contains((from, to)));
    }

    [Theory]
    [InlineData(PaymentStatus.Created, false)]
    [InlineData(PaymentStatus.Pending, false)]
    [InlineData(PaymentStatus.Succeeded, true)]
    [InlineData(PaymentStatus.Failed, true)]
    [InlineData(PaymentStatus.Expired, true)]
    public void Final_statuses(PaymentStatus status, bool final)
    {
        PaymentStateMachine.IsFinal(status).Should().Be(final);
    }

    [Fact]
    public void Works_for_payouts_too()
    {
        var payout = new Payout { Reference = "P", Currency = "THB", Provider = "mockpay-b", Status = PaymentStatus.Pending };

        PaymentStateMachine.Transition(payout, PaymentStatus.Succeeded, Now).Should().Be(TransitionResult.Changed);
        var act = () => PaymentStateMachine.Transition(payout, PaymentStatus.Failed, Now);
        act.Should().Throw<InvalidStateTransitionException>();
    }
}
