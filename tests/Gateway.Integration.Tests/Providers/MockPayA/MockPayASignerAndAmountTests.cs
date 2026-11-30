using FluentAssertions;
using Gateway.Integration.Providers.MockPayA;

namespace Gateway.Integration.Tests.Providers.MockPayA;

public class MockPayASignerAndAmountTests
{
    [Fact]
    public void Signing_string_excludes_sign_and_empty_values_and_sorts_ordinally()
    {
        var fields = new Dictionary<string, string?>
        {
            ["sign"] = "IGNORED",
            ["beta"] = "2",
            ["Zeta"] = "3",
            ["alpha"] = "1",
            ["empty"] = string.Empty,
            ["nothing"] = null,
        };

        MockPayASigner.BuildSigningString(fields, "s").Should().Be("Zeta=3&alpha=1&beta=2&key=s");
    }

    [Fact]
    public void Verify_is_false_for_missing_or_wrong_case_sign()
    {
        var fields = new Dictionary<string, string?> { ["a"] = "1" };
        var sign = MockPayASigner.Sign(fields, "s");

        MockPayASigner.Verify(fields, sign, "s").Should().BeTrue();
        MockPayASigner.Verify(fields, null, "s").Should().BeFalse();
        MockPayASigner.Verify(fields, sign.ToLowerInvariant(), "s").Should().BeFalse();
        MockPayASigner.Verify(fields, sign, "other").Should().BeFalse();
    }

    [Theory]
    [InlineData("0.01", 1)]
    [InlineData("150.00", 15000)]
    [InlineData("150", 15000)]
    [InlineData("150.000", 15000)]
    [InlineData("999999.99", 99999999)]
    public void Converts_major_units_to_minor_units(string amount, long expected)
    {
        MockPayAAmountConverter.ToWire(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)).Should().Be(expected);
    }

    [Theory]
    [InlineData("1.005")]
    [InlineData("0.001")]
    [InlineData("150.125")]
    public void Rejects_more_than_two_decimal_places_instead_of_truncating(string amount)
    {
        var value = decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture);

        MockPayAAmountConverter.TryToWire(value, out var minor, out var error).Should().BeFalse();
        minor.Should().Be(0);
        error.Should().Contain("two decimal places");
        var act = () => MockPayAAmountConverter.ToWire(value);
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1.00")]
    public void Rejects_non_positive_amounts(string amount)
    {
        MockPayAAmountConverter.TryToWire(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture), out _, out var error)
            .Should().BeFalse();
        error.Should().Contain("greater than zero");
    }

    [Fact]
    public void Rejects_amounts_that_overflow_minor_units()
    {
        MockPayAAmountConverter.TryToWire(decimal.MaxValue / 10, out _, out var error).Should().BeFalse();
        error.Should().Contain("too large");
    }

    [Theory]
    [InlineData(1, "0.01")]
    [InlineData(15000, "150.00")]
    [InlineData(99999999, "999999.99")]
    public void Converts_minor_units_back_exactly(long minor, string expected)
    {
        MockPayAAmountConverter.FromWire(minor).Should().Be(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture));
    }
}
