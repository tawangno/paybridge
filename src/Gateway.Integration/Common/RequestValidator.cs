using Gateway.Integration.Abstractions;

namespace Gateway.Integration.Common;

/// <summary>Checks a request before anything leaves the process. Returns an error message or null.</summary>
public static class RequestValidator
{
    public const int MaxReferenceLength = 64;

    public static string? ValidateCredentials(ProviderCredentials? credentials)
    {
        if (credentials is null)
        {
            return "Credentials are required.";
        }

        if (string.IsNullOrWhiteSpace(credentials.MerchantId))
        {
            return "MerchantId is required.";
        }

        return string.IsNullOrEmpty(credentials.Secret) ? "Secret is required." : null;
    }

    public static string? ValidateReference(string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference))
        {
            return "Reference is required.";
        }

        if (reference.Length > MaxReferenceLength)
        {
            return $"Reference must be at most {MaxReferenceLength} characters.";
        }

        return reference.Any(char.IsControl) ? "Reference must not contain control characters." : null;
    }

    /// <param name="allowInsecureCallbackUrl">Allow plain http callback URLs (Development only).</param>
    /// <param name="reservedFields">Wire fields <see cref="ProviderTransactionRequest.ProviderOptions"/> may not override.</param>
    public static string? ValidateCreate(
        ProviderCredentials? credentials,
        ProviderTransactionRequest? request,
        bool allowInsecureCallbackUrl,
        IReadOnlySet<string> reservedFields)
    {
        ArgumentNullException.ThrowIfNull(reservedFields);

        if (request is null)
        {
            return "Request is required.";
        }

        var error = ValidateCredentials(credentials) ?? ValidateReference(request.Reference);
        if (error is not null)
        {
            return error;
        }

        if (request.Amount <= 0)
        {
            return "Amount must be greater than zero.";
        }

        if (request.Currency is not { Length: 3 } currency || !currency.All(char.IsAsciiLetterUpper))
        {
            return "Currency must be a 3-letter upper-case ISO code.";
        }

        error = ValidateCallbackUrl(request.CallbackUrl, allowInsecureCallbackUrl);
        if (error is not null)
        {
            return error;
        }

        foreach (var (key, value) in request.ProviderOptions ?? new Dictionary<string, string>())
        {
            if (string.IsNullOrWhiteSpace(key) || value is null)
            {
                return "ProviderOptions keys must be non-empty and values non-null.";
            }

            if (reservedFields.Contains(key))
            {
                return $"ProviderOptions may not set the reserved field '{key}'.";
            }
        }

        return null;
    }

    private static string? ValidateCallbackUrl(Uri? callbackUrl, bool allowInsecure)
    {
        if (callbackUrl is null || !callbackUrl.IsAbsoluteUri)
        {
            return "CallbackUrl must be an absolute URL.";
        }

        if (callbackUrl.Scheme == Uri.UriSchemeHttps)
        {
            return null;
        }

        if (callbackUrl.Scheme == Uri.UriSchemeHttp && allowInsecure)
        {
            return null;
        }

        return allowInsecure
            ? "CallbackUrl must use http or https."
            : "CallbackUrl must use https.";
    }
}
