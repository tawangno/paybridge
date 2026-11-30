using System.Globalization;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Gateway.Integration.Providers.MockPayB;

namespace Gateway.Integration.Tests.Providers.MockPayB;

public class MockPayBCanonicalizerAndAmountTests
{
    [Fact]
    public void Matches_rfc8785_example()
    {
        const string input = """
            {
              "numbers": [333333333.33333329, 1E30, 4.50, 2e-3, 0.000000000000000000000000001],
              "string": "\u20ac$\u000F\u000aA'\u0042\u0022\u005c\\\"\/",
              "literals": [null, true, false]
            }
            """;

        JsonCanonicalizer.Canonicalize(input).Should().Be(
            """{"literals":[null,true,false],"numbers":[333333333.3333333,1e+30,4.5,0.002,1e-27],"string":"€$\u000f\nA'B\"\\\\\"/"}""");
    }

    [Fact]
    public void Sorts_by_utf16_code_units()
    {
        const string input = """{"\ufb33":1,"\ud83d\ude00":2,"\u20ac":3,"a":4,"B":5,"\r":6}""";

        JsonCanonicalizer.Canonicalize(input).Should().Be("{\"\\r\":6,\"B\":5,\"a\":4,\"\u20ac\":3,\"\ud83d\ude00\":2,\"\ufb33\":1}");
    }

    [Theory]
    [InlineData("-0", "0")]
    [InlineData("1e21", "1e+21")]
    [InlineData("1e20", "100000000000000000000")]
    [InlineData("1e-7", "1e-7")]
    [InlineData("0.000001", "0.000001")]
    [InlineData("-1.25e-10", "-1.25e-10")]
    [InlineData("123.456", "123.456")]
    [InlineData("5e-324", "5e-324")]
    public void Formats_numbers_like_ecmascript(string input, string expected)
    {
        JsonCanonicalizer.Canonicalize($"[{input}]").Should().Be($"[{expected}]");
    }

    [Fact]
    public void Escapes_control_characters_minimally()
    {
        JsonCanonicalizer.Canonicalize("[\"\\b\\f\\n\\r\\t\\u0001\\u001f\\u007f/\"]").Should().Be("[\"\\b\\f\\n\\r\\t\\u0001\\u001f\u007f/\"]");
    }

    [Theory]
    [InlineData("""{"a":1,"a":2}""")]
    [InlineData("""{"a":1}x""")]
    [InlineData("{")]
    public void Rejects_invalid_json(string input)
    {
        var act = () => JsonCanonicalizer.Canonicalize(input);

        act.Should().Throw<JsonException>();
    }

    [Fact]
    public void Non_finite_numbers_are_refused()
    {
        var act = () => JsonCanonicalizer.FormatNumber(double.NaN);

        act.Should().Throw<JsonException>();
    }

    [Fact]
    public void Signer_signs_canonical_form_regardless_of_input_layout()
    {
        var a = MockPayBSigner.Sign(Encoding.UTF8.GetBytes("""{ "b": "2", "a": "1" }"""), "s");
        var b = MockPayBSigner.Sign(Encoding.UTF8.GetBytes("""{"a":"1","b":"2"}"""), "s");

        a.Should().Be(b);
        MockPayBSigner.VerifyCanonical(Encoding.UTF8.GetBytes("""{"a":"1","b":"2"}"""), a, "s").Should().BeTrue();
        MockPayBSigner.VerifyCanonical(Encoding.UTF8.GetBytes("""{"a":"1","b":"2"}"""), null, "s").Should().BeFalse();
        MockPayBSigner.VerifyCanonical(Encoding.UTF8.GetBytes("""{"a":"1","b":"3"}"""), a, "s").Should().BeFalse();
    }

    [Theory]
    [InlineData("0.01", "0.01")]
    [InlineData("150", "150.00")]
    [InlineData("150.00", "150.00")]
    [InlineData("150.000", "150.00")]
    [InlineData("999999.99", "999999.99")]
    public void Converts_to_two_decimal_strings(string amount, string expected)
    {
        MockPayBAmountConverter.ToWire(decimal.Parse(amount, CultureInfo.InvariantCulture)).Should().Be(expected);
    }

    [Theory]
    [InlineData("1.005", "two decimal places")]
    [InlineData("0.001", "two decimal places")]
    [InlineData("0", "greater than zero")]
    [InlineData("-5.00", "greater than zero")]
    [InlineData("10000000000000000.00", "too large")]
    public void Rejects_invalid_amounts_instead_of_rounding_them_away(string amount, string error)
    {
        MockPayBAmountConverter.TryToWire(decimal.Parse(amount, CultureInfo.InvariantCulture), out var wire, out var message).Should().BeFalse();
        wire.Should().BeEmpty();
        message.Should().Contain(error);
        var act = () => MockPayBAmountConverter.ToWire(decimal.Parse(amount, CultureInfo.InvariantCulture));
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData("0.01", true)]
    [InlineData("150.00", true)]
    [InlineData("999999.99", true)]
    [InlineData("150", false)]
    [InlineData("150.0", false)]
    [InlineData("150.000", false)]
    [InlineData("-1.00", false)]
    [InlineData("01.00", false)]
    [InlineData("1e2", false)]
    [InlineData(" 1.00", false)]
    [InlineData(null, false)]
    public void Parses_wire_amounts_strictly(string? wire, bool ok)
    {
        MockPayBAmountConverter.TryFromWire(wire, out var amount).Should().Be(ok);
        if (ok)
        {
            amount.Should().Be(decimal.Parse(wire!, CultureInfo.InvariantCulture));
        }
    }
}
