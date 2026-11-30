using System.Security.Cryptography;
using System.Text;
using Gateway.Integration.Providers.MockPayA.Contract;

namespace Gateway.Integration.Providers.MockPayA;

/// <summary>
/// MockPay A signature (pure, no I/O): every field except <c>sign</c> with a non-empty value, keys sorted
/// ordinally, joined as <c>k1=v1&amp;k2=v2</c>, then <c>&amp;key=&lt;secret&gt;</c>, SHA-256, upper-case hex.
/// </summary>
public static class MockPayASigner
{
    public static string Sign(IEnumerable<KeyValuePair<string, string?>> fields, string secret)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(secret);

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(BuildSigningString(fields, secret))));
    }

    /// <summary>Constant-time comparison of <paramref name="providedSign"/> with the expected signature.</summary>
    public static bool Verify(IEnumerable<KeyValuePair<string, string?>> fields, string? providedSign, string secret)
    {
        if (string.IsNullOrEmpty(providedSign))
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(Sign(fields, secret)),
            Encoding.UTF8.GetBytes(providedSign));
    }

    /// <summary>The exact string that is hashed. Contains the secret — never log it.</summary>
    internal static string BuildSigningString(IEnumerable<KeyValuePair<string, string?>> fields, string secret)
    {
        var builder = new StringBuilder();
        foreach (var (key, value) in fields
                     .Where(f => f.Key != MockPayAFieldNames.Sign && !string.IsNullOrEmpty(f.Value))
                     .OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            builder.Append(key).Append('=').Append(value).Append('&');
        }

        return builder.Append(MockPayAFieldNames.Key).Append('=').Append(secret).ToString();
    }
}
