using FluentAssertions;
using Platform.Core.Entities;
using Platform.Core.Services;

namespace Platform.Core.Tests;

public class IdempotencyEvaluatorTests
{
    private static readonly string Hash = IdempotencyEvaluator.HashRequest("payments", """{"reference":"R1"}""");

    private static IdempotencyRecord Record(string hash, string? response) =>
        new() { Key = "k", RequestHash = hash, ResponseJson = response, ResponseStatusCode = response is null ? null : 201 };

    [Fact]
    public void New_key_is_processed()
    {
        IdempotencyEvaluator.Evaluate(null, Hash).Should().Be(IdempotencyDecision.New);
    }

    [Fact]
    public void Same_key_same_body_completed_is_replayed()
    {
        IdempotencyEvaluator.Evaluate(Record(Hash, "{}"), Hash).Should().Be(IdempotencyDecision.Replay);
    }

    [Fact]
    public void Same_key_different_body_is_a_mismatch()
    {
        var other = IdempotencyEvaluator.HashRequest("payments", """{"reference":"R2"}""");

        IdempotencyEvaluator.Evaluate(Record(Hash, "{}"), other).Should().Be(IdempotencyDecision.Mismatch);
    }

    [Fact]
    public void Same_key_different_body_is_a_mismatch_even_while_in_progress()
    {
        var other = IdempotencyEvaluator.HashRequest("payments", """{"reference":"R2"}""");

        IdempotencyEvaluator.Evaluate(Record(Hash, null), other).Should().Be(IdempotencyDecision.Mismatch);
    }

    [Fact]
    public void Same_key_same_body_still_running_is_in_progress()
    {
        IdempotencyEvaluator.Evaluate(Record(Hash, null), Hash).Should().Be(IdempotencyDecision.InProgress);
    }

    [Fact]
    public void Same_body_on_another_operation_hashes_differently()
    {
        var body = """{"reference":"R1"}""";

        IdempotencyEvaluator.HashRequest("payments", body).Should().NotBe(IdempotencyEvaluator.HashRequest("payouts", body));
        IdempotencyEvaluator.Evaluate(Record(Hash, "{}"), IdempotencyEvaluator.HashRequest("payouts", body))
            .Should().Be(IdempotencyDecision.Mismatch);
    }

    [Fact]
    public void Hash_is_stable_lowercase_sha256_hex()
    {
        IdempotencyEvaluator.HashRequest("payments", "{}").Should().Be(IdempotencyEvaluator.HashRequest("payments", "{}"))
            .And.HaveLength(64).And.MatchRegex("^[0-9a-f]{64}$");
    }

    [Theory]
    [InlineData("order-1001", true)]
    [InlineData("8b7c1d0e-1f2a-4b3c-9d8e-7f6a5b4c3d2e", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("has space", false)]
    [InlineData("ไทย", false)]
    public void Validates_keys(string key, bool valid)
    {
        IdempotencyEvaluator.IsValidKey(key).Should().Be(valid);
    }

    [Fact]
    public void Rejects_keys_longer_than_the_limit()
    {
        IdempotencyEvaluator.IsValidKey(new string('k', IdempotencyEvaluator.MaxKeyLength)).Should().BeTrue();
        IdempotencyEvaluator.IsValidKey(new string('k', IdempotencyEvaluator.MaxKeyLength + 1)).Should().BeFalse();
        IdempotencyEvaluator.IsValidKey(null).Should().BeFalse();
    }
}
