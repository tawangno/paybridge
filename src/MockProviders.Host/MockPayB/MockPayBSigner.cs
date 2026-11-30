using System.Security.Cryptography;
using System.Text;

namespace MockProviders.Host.MockPayB;

/// <summary>MockPay B signature: Base64(HMAC-SHA256(secret, JCS(body))) carried in <c>X-Signature</c>.</summary>
public static class MockPayBSigner
{
    public const string HeaderName = "X-Signature";

    /// <summary>Signs bytes that are already in canonical (JCS) form.</summary>
    public static string SignCanonical(ReadOnlySpan<byte> canonicalJson, string secret) =>
        Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), canonicalJson));

    /// <summary>Canonicalizes then signs arbitrary JSON.</summary>
    public static string Sign(ReadOnlySpan<byte> json, string secret) =>
        SignCanonical(JsonCanonicalizer.Canonicalize(json), secret);

    public static bool VerifyCanonical(ReadOnlySpan<byte> canonicalJson, string? providedSignature, string secret)
    {
        if (string.IsNullOrEmpty(providedSignature))
        {
            return false;
        }

        var expected = Encoding.UTF8.GetBytes(SignCanonical(canonicalJson, secret));
        var provided = Encoding.UTF8.GetBytes(providedSignature);
        return CryptographicOperations.FixedTimeEquals(expected, provided);
    }
}
