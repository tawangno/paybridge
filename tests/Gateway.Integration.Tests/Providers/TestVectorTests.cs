using System.Text;
using FluentAssertions;
using Gateway.Integration.Providers.MockPayA;
using Gateway.Integration.Providers.MockPayB;
using Gateway.Integration.Tests.TestSupport;

namespace Gateway.Integration.Tests.Providers;

/// <summary>Byte-for-byte comparison with signatures generated independently in Python.</summary>
public class TestVectorTests
{
    [Fact]
    public void Vector_file_has_cases_for_both_providers()
    {
        TestVectors.CaseNamesA.Count.Should().BeGreaterThanOrEqualTo(5);
        TestVectors.CaseNamesB.Count.Should().BeGreaterThanOrEqualTo(5);
    }

    [Theory]
    [MemberData(nameof(TestVectors.CaseNamesA), MemberType = typeof(TestVectors))]
    public void MockPayA_signer_matches_python_vector(string name)
    {
        var vector = TestVectors.CaseA(name);
        var fields = vector.GetProperty("fields").EnumerateObject()
            .Select(p => new KeyValuePair<string, string?>(p.Name, p.Value.GetString()))
            .ToList();

        MockPayASigner.BuildSigningString(fields, TestVectors.SecretA)
            .Should().Be(vector.GetProperty("signing_string").GetString());
        Encoding.ASCII.GetBytes(MockPayASigner.Sign(fields, TestVectors.SecretA))
            .Should().Equal(Encoding.ASCII.GetBytes(vector.GetProperty("sign").GetString()!));
    }

    [Theory]
    [MemberData(nameof(TestVectors.CaseNamesB), MemberType = typeof(TestVectors))]
    public void MockPayB_canonicalizer_and_signer_match_python_vector(string name)
    {
        var vector = TestVectors.CaseB(name);
        var input = Encoding.UTF8.GetBytes(vector.GetProperty("input").GetString()!);
        var expectedCanonical = Encoding.UTF8.GetBytes(vector.GetProperty("canonical").GetString()!);

        JsonCanonicalizer.Canonicalize(input).Should().Equal(expectedCanonical);
        Encoding.ASCII.GetBytes(MockPayBSigner.Sign(input, TestVectors.SecretB))
            .Should().Equal(Encoding.ASCII.GetBytes(vector.GetProperty("signature").GetString()!));
    }
}
