using System.Text.Json;
using Gateway.Integration.Abstractions;
using Gateway.Integration.Common;
using Gateway.Integration.Providers.MockPayB.Contract;

namespace Gateway.Integration.Providers.MockPayB;

/// <summary>Verifies MockPay B callbacks: JSON body, <c>X-Signature</c> over its canonical form.</summary>
public sealed class MockPayBCallbackVerifier(IGatewayLoggerFactory loggerFactory)
{
    private const string JsonMediaType = "application/json";

    private readonly IGatewayLogger _logger =
        (loggerFactory ?? throw new ArgumentNullException(nameof(loggerFactory))).CreateLogger(typeof(MockPayBCallbackVerifier).FullName!);

    public CallbackVerification Verify(ProviderCredentials credentials, ProviderCallback callback)
    {
        var credentialError = RequestValidator.ValidateCredentials(credentials);
        if (credentialError is not null)
        {
            throw new ArgumentException(credentialError, nameof(credentials));
        }

        ArgumentNullException.ThrowIfNull(callback);

        var result = VerifyCore(credentials, callback);
        if (!result.IsValid)
        {
            GatewayLogging.LogCallbackRejected(_logger, MockPayBApiClient.ProviderName, result.FailureReason!);
        }

        return result;
    }

    public static string? ReadUnverifiedMerchantId(ProviderCallback callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        return WireParsing.TryReadFlatJson(callback.Body, out var fields) ? fields.GetValueOrDefault(MockPayBFieldNames.MerchantId) : null;
    }

    private static CallbackVerification VerifyCore(ProviderCredentials credentials, ProviderCallback callback)
    {
        if (callback.ContentType is null || !callback.ContentType.StartsWith(JsonMediaType, StringComparison.OrdinalIgnoreCase))
        {
            return CallbackVerification.Invalid(CallbackFailureReasons.UnsupportedContentType);
        }

        var signature = callback.GetHeader(MockPayBFieldNames.SignatureHeader);
        if (string.IsNullOrEmpty(signature))
        {
            return CallbackVerification.Invalid(CallbackFailureReasons.MissingSignature);
        }

        byte[] canonical;
        MockPayBMessage? message;
        try
        {
            canonical = JsonCanonicalizer.Canonicalize(callback.Body);
            message = JsonSerializer.Deserialize<MockPayBMessage>(canonical);
        }
        catch (JsonException)
        {
            return CallbackVerification.Invalid(CallbackFailureReasons.MalformedBody);
        }

        if (!MockPayBSigner.VerifyCanonical(canonical, signature, credentials.Secret))
        {
            return CallbackVerification.Invalid(CallbackFailureReasons.InvalidSignature);
        }

        if (message?.MerchantId != credentials.MerchantId)
        {
            return CallbackVerification.Invalid(CallbackFailureReasons.MerchantMismatch);
        }

        if (!MockPayBApiClient.TryParse(message, out var transaction) || transaction!.TransactionId is null)
        {
            return CallbackVerification.Invalid(CallbackFailureReasons.InvalidField);
        }

        return CallbackVerification.Valid(transaction);
    }
}
