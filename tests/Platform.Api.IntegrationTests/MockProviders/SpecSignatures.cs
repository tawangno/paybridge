using System.Security.Cryptography;
using System.Text;

namespace Platform.Api.IntegrationTests.MockProviders;

/// <summary>
/// Signatures written straight from the spec in CLAUDE.md, independent of the host's signer code,
/// so tests catch a host that drifts from the spec rather than agreeing with itself.
/// </summary>
public static class SpecSignatures
{
    /// <summary>
    /// MockPay A: fields except "sign" with non-empty values, ordinal key sort, "k=v" joined by "&amp;",
    /// append "&amp;key=secret", SHA-256, upper-case hex.
    /// </summary>
    public static string MockPayA(IReadOnlyDictionary<string, string> fields, string secret)
    {
        var builder = new StringBuilder();
        foreach (var key in fields.Keys.Where(k => k != "sign" && fields[k].Length > 0).Order(StringComparer.Ordinal))
        {
            builder.Append(key).Append('=').Append(fields[key]).Append('&');
        }

        builder.Append("key=").Append(secret);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
    }

    /// <summary>MockPay B: Base64(HMAC-SHA256(secret, canonical JSON bytes)).</summary>
    public static string MockPayB(string canonicalJson, string secret) =>
        Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(canonicalJson)));
}
