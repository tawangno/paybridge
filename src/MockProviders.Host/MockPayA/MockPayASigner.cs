using System.Security.Cryptography;
using System.Text;

namespace MockProviders.Host.MockPayA;

/// <summary>
/// MockPay A signature: every field except <c>sign</c> whose value is non-empty, keys sorted ordinally,
/// joined as <c>k1=v1&amp;k2=v2</c>, then <c>&amp;key=&lt;secret&gt;</c> appended, SHA-256, upper-case hex.
/// </summary>
public static class MockPayASigner
{
    public const string SignField = "sign";

    public static string Sign(IEnumerable<KeyValuePair<string, string?>> fields, string secret)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(BuildSigningString(fields, secret)));
        return Convert.ToHexString(hash);
    }

    public static bool Verify(IEnumerable<KeyValuePair<string, string?>> fields, string? providedSign, string secret)
    {
        if (string.IsNullOrEmpty(providedSign))
        {
            return false;
        }

        var expected = Encoding.UTF8.GetBytes(Sign(fields, secret));
        var provided = Encoding.UTF8.GetBytes(providedSign);
        return CryptographicOperations.FixedTimeEquals(expected, provided);
    }

    internal static string BuildSigningString(IEnumerable<KeyValuePair<string, string?>> fields, string secret)
    {
        var pairs = fields
            .Where(f => !string.Equals(f.Key, SignField, StringComparison.Ordinal) && !string.IsNullOrEmpty(f.Value))
            .OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => $"{f.Key}={f.Value}");

        return string.Join('&', pairs) + "&key=" + secret;
    }
}
