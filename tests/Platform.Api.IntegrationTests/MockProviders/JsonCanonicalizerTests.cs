extern alias MockHost;

using System.Text;
using System.Text.Json;
using FluentAssertions;
using MockHost::MockProviders.Host.MockPayB;

namespace Platform.Api.IntegrationTests.MockProviders;

public class JsonCanonicalizerTests
{
    [Fact]
    public void Matches_rfc8785_section_3_2_4_example()
    {
        const string input = """
            {
              "numbers": [333333333.33333329, 1E30, 4.50, 2e-3, 0.000000000000000000000000001],
              "string": "\u20ac$\u000F\u000aA'\u0042\u0022\u005c\\\"\/",
              "literals": [null, true, false]
            }
            """;
        const string expected = """{"literals":[null,true,false],"numbers":[333333333.3333333,1e+30,4.5,0.002,1e-27],"string":"€$\u000f\nA'B\"\\\\\"/"}""";

        JsonCanonicalizer.CanonicalizeToString(input).Should().Be(expected);
    }

    [Fact]
    public void Sorts_members_by_utf16_code_units_per_rfc8785_section_3_2_3()
    {
        const string input = """{"\u20ac":"Euro","\r":"CR","\ufb33":"Hebrew","1":"One","\ud83d\ude00":"Smiley","\u0080":"Control","\u00f6":"Latin"}""";
        const string expected = "{\"\\r\":\"CR\",\"1\":\"One\",\"\u0080\":\"Control\",\"\u00f6\":\"Latin\",\"\u20ac\":\"Euro\",\"\ud83d\ude00\":\"Smiley\",\"\ufb33\":\"Hebrew\"}";

        JsonCanonicalizer.CanonicalizeToString(input).Should().Be(expected);
    }

    [Theory]
    [InlineData("0", "0")]
    [InlineData("-0", "0")]
    [InlineData("1", "1")]
    [InlineData("-1.5", "-1.5")]
    [InlineData("4.50", "4.5")]
    [InlineData("0.1", "0.1")]
    [InlineData("2e-3", "0.002")]
    [InlineData("1e-6", "0.000001")]
    [InlineData("1e-7", "1e-7")]
    [InlineData("1e20", "100000000000000000000")]
    [InlineData("1e21", "1e+21")]
    [InlineData("1.5e300", "1.5e+300")]
    [InlineData("5e-324", "5e-324")]
    [InlineData("1.7976931348623157e308", "1.7976931348623157e+308")]
    [InlineData("9007199254740993", "9007199254740992")]
    [InlineData("333333333.33333329", "333333333.3333333")]
    public void Serialises_numbers_like_ecmascript(string input, string expected)
    {
        JsonCanonicalizer.CanonicalizeToString($"[{input}]").Should().Be($"[{expected}]");
    }

    [Fact]
    public void Removes_whitespace_and_keeps_non_ascii_literal()
    {
        JsonCanonicalizer.CanonicalizeToString("{ \"b\" : [ 1 , \"ไทย\" ] ,\n \"a\" : { } }")
            .Should().Be("{\"a\":{},\"b\":[1,\"ไทย\"]}");
    }

    [Theory]
    [InlineData("""{"a":1,"a":2}""")]
    [InlineData("""{"a":1} {"b":2}""")]
    [InlineData("""{"a":1,}""")]
    [InlineData("")]
    public void Rejects_invalid_or_ambiguous_json(string input)
    {
        var act = () => JsonCanonicalizer.Canonicalize(Encoding.UTF8.GetBytes(input));

        act.Should().Throw<JsonException>();
    }

    [Fact]
    public void Signer_matches_independently_computed_vector()
    {
        // Canonical form and signature generated independently in Python (json + hmac) from the spec.
        const string input = """
            { "reference": "REF-0001", "merchantId": "M001", "amount": "150.00", "currency": "THB",
              "callbackUrl": "https://merchant.example/cb", "note": "ไทย \"q\" \\ \u000F\/" }
            """;
        const string expectedCanonical = """{"amount":"150.00","callbackUrl":"https://merchant.example/cb","currency":"THB","merchantId":"M001","note":"ไทย \"q\" \\ \u000f/","reference":"REF-0001"}""";

        JsonCanonicalizer.CanonicalizeToString(input).Should().Be(expectedCanonical);
        MockPayBSigner.Sign(Encoding.UTF8.GetBytes(input), TestSecrets.MockPayB)
            .Should().Be("ci0Ll9du+jgQjrAhjgXjga2IAevy8wAdPwPcPyP+xFs=");
    }
}
