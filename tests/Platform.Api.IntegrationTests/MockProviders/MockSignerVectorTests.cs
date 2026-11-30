extern alias MockHost;

using System.Text;
using System.Text.Json;
using FluentAssertions;
using MockA = MockHost::MockProviders.Host.MockPayA;
using MockB = MockHost::MockProviders.Host.MockPayB;

namespace Platform.Api.IntegrationTests.MockProviders;

/// <summary>The mock host's own signers checked against the Python vectors used for Gateway.Integration.</summary>
public class MockSignerVectorTests
{
    private static readonly JsonDocument Vectors =
        JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestVectors", "vectors.json")));

    public static TheoryData<string> CasesA => Names("mockpay_a");

    public static TheoryData<string> CasesB => Names("mockpay_b");

    [Theory]
    [MemberData(nameof(CasesA))]
    public void MockPayA_host_signer_matches_vector(string name)
    {
        var vector = Case("mockpay_a", name);
        var fields = vector.GetProperty("fields").EnumerateObject().Select(p => new KeyValuePair<string, string?>(p.Name, p.Value.GetString()));

        MockA.MockPayASigner.Sign(fields, Secret("mockpay_a")).Should().Be(vector.GetProperty("sign").GetString());
    }

    [Theory]
    [MemberData(nameof(CasesB))]
    public void MockPayB_host_canonicalizer_and_signer_match_vector(string name)
    {
        var vector = Case("mockpay_b", name);
        var input = Encoding.UTF8.GetBytes(vector.GetProperty("input").GetString()!);

        MockB.JsonCanonicalizer.Canonicalize(input).Should().Equal(Encoding.UTF8.GetBytes(vector.GetProperty("canonical").GetString()!));
        MockB.MockPayBSigner.Sign(input, Secret("mockpay_b")).Should().Be(vector.GetProperty("signature").GetString());
    }

    private static string Secret(string provider) => Vectors.RootElement.GetProperty(provider).GetProperty("secret").GetString()!;

    private static JsonElement Case(string provider, string name) =>
        Vectors.RootElement.GetProperty(provider).GetProperty("cases").EnumerateArray().Single(c => c.GetProperty("name").GetString() == name);

    private static TheoryData<string> Names(string provider)
    {
        var data = new TheoryData<string>();
        foreach (var c in Vectors.RootElement.GetProperty(provider).GetProperty("cases").EnumerateArray())
        {
            data.Add(c.GetProperty("name").GetString()!);
        }

        return data;
    }
}
