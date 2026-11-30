namespace MockProviders.Host.Common;

/// <summary>Field rules shared by both simulated providers.</summary>
public static class RequestRules
{
    public const int MaxReferenceLength = 64;
    public const int MaxMerchantIdLength = 32;

    /// <summary>Validates the common fields; returns an error message or null when valid.</summary>
    public static string? Validate(string? merchantId, string? reference, string? currency, string? callbackUrl, out Uri? callbackUri)
    {
        callbackUri = null;

        if (string.IsNullOrWhiteSpace(merchantId) || merchantId.Length > MaxMerchantIdLength)
        {
            return $"merchantId is required (max {MaxMerchantIdLength} chars).";
        }

        var referenceError = ValidateReference(reference);
        if (referenceError is not null)
        {
            return referenceError;
        }

        if (currency is null || currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper))
        {
            return "currency must be a 3-letter upper-case ISO code.";
        }

        if (!Uri.TryCreate(callbackUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return "callbackUrl must be an absolute http(s) URL.";
        }

        callbackUri = uri;
        return null;
    }

    public static string? ValidateReference(string? reference) =>
        string.IsNullOrWhiteSpace(reference) || reference.Length > MaxReferenceLength
            ? $"reference is required (max {MaxReferenceLength} chars)."
            : null;

    public static string NewTransactionId(string prefix) =>
        prefix + Guid.NewGuid().ToString("N")[..24].ToUpperInvariant();
}
