using System.Security.Cryptography;
using System.Text;

namespace Platform.Core.Services;

/// <summary>
/// API keys are 256-bit random values; only their SHA-256 is stored. A fast hash is appropriate because
/// the keys are high-entropy (not passwords), and it lets the hash be looked up through an index.
/// </summary>
public static class ApiKeys
{
    public const string Prefix = "pbk_";

    /// <summary>Prefix of read-only support keys, so the two kinds are told apart at a glance.</summary>
    public const string SupportPrefix = "pbs_";

    public static string Generate() => Prefix + RandomPart();

    public static string GenerateSupport() => SupportPrefix + RandomPart();

    private static string RandomPart() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string Hash(string apiKey)
    {
        ArgumentNullException.ThrowIfNull(apiKey);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(apiKey)));
    }
}
