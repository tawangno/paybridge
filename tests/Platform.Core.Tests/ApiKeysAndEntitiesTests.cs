using FluentAssertions;
using Platform.Core.Entities;
using Platform.Core.Services;

namespace Platform.Core.Tests;

public class ApiKeysAndEntitiesTests
{
    [Fact]
    public void Generated_keys_are_unique_prefixed_and_url_safe()
    {
        var keys = Enumerable.Range(0, 100).Select(_ => ApiKeys.Generate()).ToList();

        keys.Should().OnlyHaveUniqueItems();
        keys.Should().OnlyContain(k => k.StartsWith(ApiKeys.Prefix, StringComparison.Ordinal) && k.Length == ApiKeys.Prefix.Length + 43);
        keys.Should().OnlyContain(k => k.All(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_'));
    }

    [Fact]
    public void Hash_is_deterministic_and_does_not_contain_the_key()
    {
        var key = ApiKeys.Generate();

        ApiKeys.Hash(key).Should().Be(ApiKeys.Hash(key)).And.HaveLength(64).And.NotContain(key);
        ApiKeys.Hash(key).Should().NotBe(ApiKeys.Hash(key + "x"));
    }

    [Fact]
    public void Callback_body_is_truncated()
    {
        CallbackLog.Truncate("short").Should().Be("short");
        CallbackLog.Truncate(new string('x', 5000)).Should().HaveLength(CallbackLog.MaxRawBodyLength);
    }

    [Fact]
    public void Resolved_account_never_prints_its_secret()
    {
        new ResolvedProviderAccount(Guid.Empty, "mockpay-a", "M001", "top-secret").ToString().Should().NotContain("top-secret");
    }
}
