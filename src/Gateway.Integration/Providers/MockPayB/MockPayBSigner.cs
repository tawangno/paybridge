using System.Security.Cryptography;
using System.Text;

namespace Gateway.Integration.Providers.MockPayB;

/// <summary>MockPay B signature (pure): Base64(HMAC-SHA256(secret, JCS(body))).</summary>
public static class MockPayBSigner
{
    /// <summary>Signs bytes that are already canonical.</summary>
    public static string SignCanonical(ReadOnlySpan<byte> canonicalJson, string secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        return Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), canonicalJson));
    }

    /// <summary>Canonicalizes, then signs. Throws <see cref="System.Text.Json.JsonException"/> for invalid JSON.</summary>
    public static string Sign(ReadOnlySpan<byte> json, string secret) =>
        SignCanonical(JsonCanonicalizer.Canonicalize(json), secret);

    /// <summary>Constant-time verification over already-canonical bytes.</summary>
    public static bool VerifyCanonical(ReadOnlySpan<byte> canonicalJson, string? providedSignature, string secret)
    {
        if (string.IsNullOrEmpty(providedSignature))
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(SignCanonical(canonicalJson, secret)),
            Encoding.UTF8.GetBytes(providedSignature));
    }
}
