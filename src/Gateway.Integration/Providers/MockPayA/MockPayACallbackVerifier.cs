using System.Globalization;
using Gateway.Integration.Abstractions;
using Gateway.Integration.Common;
using Gateway.Integration.Providers.MockPayA.Contract;

namespace Gateway.Integration.Providers.MockPayA;

/// <summary>Verifies MockPay A callbacks: form-urlencoded fields signed with <c>sign</c>.</summary>
public sealed class MockPayACallbackVerifier(IGatewayLoggerFactory loggerFactory)
{
    private const string FormContentType = "application/x-www-form-urlencoded";

    private readonly IGatewayLogger _logger =
        (loggerFactory ?? throw new ArgumentNullException(nameof(loggerFactory))).CreateLogger(typeof(MockPayACallbackVerifier).FullName!);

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
            GatewayLogging.LogCallbackRejected(_logger, MockPayAApiClient.ProviderName, result.FailureReason!);
        }

        return result;
    }

    public static string? ReadUnverifiedMerchantId(ProviderCallback callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        return WireParsing.TryReadForm(callback.Body, out var fields) ? fields.GetValueOrDefault(MockPayAFieldNames.MerchantId) : null;
    }

    private static CallbackVerification VerifyCore(ProviderCredentials credentials, ProviderCallback callback)
    {
        if (callback.ContentType is null || !callback.ContentType.StartsWith(FormContentType, StringComparison.OrdinalIgnoreCase))
        {
            return CallbackVerification.Invalid(CallbackFailureReasons.UnsupportedContentType);
        }

        if (!WireParsing.TryReadForm(callback.Body, out var form))
        {
            return CallbackVerification.Invalid(CallbackFailureReasons.MalformedBody);
        }

        var fields = form.ToDictionary(f => f.Key, f => (string?)f.Value, StringComparer.Ordinal);
        var sign = fields.GetValueOrDefault(MockPayAFieldNames.Sign);
        if (string.IsNullOrEmpty(sign))
        {
            return CallbackVerification.Invalid(CallbackFailureReasons.MissingSignature);
        }

        if (!MockPayASigner.Verify(fields, sign, credentials.Secret))
        {
            return CallbackVerification.Invalid(CallbackFailureReasons.InvalidSignature);
        }

        if (fields.GetValueOrDefault(MockPayAFieldNames.MerchantId) != credentials.MerchantId)
        {
            return CallbackVerification.Invalid(CallbackFailureReasons.MerchantMismatch);
        }

        var reference = fields.GetValueOrDefault(MockPayAFieldNames.Reference);
        var transactionId = fields.GetValueOrDefault(MockPayAFieldNames.TransactionId);
        var currency = fields.GetValueOrDefault(MockPayAFieldNames.Currency);
        var rawStatus = fields.GetValueOrDefault(MockPayAFieldNames.Status);

        if (RequestValidator.ValidateReference(reference) is not null ||
            string.IsNullOrEmpty(transactionId) ||
            !long.TryParse(fields.GetValueOrDefault(MockPayAFieldNames.Amount), NumberStyles.None, CultureInfo.InvariantCulture, out var minorUnits) ||
            minorUnits <= 0 ||
            !WireParsing.IsCurrency(currency) ||
            string.IsNullOrEmpty(rawStatus) ||
            !WireParsing.TryMapKind(fields.GetValueOrDefault(MockPayAFieldNames.Type), out var kind))
        {
            return CallbackVerification.Invalid(CallbackFailureReasons.InvalidField);
        }

        return CallbackVerification.Valid(new ProviderTransaction(
            credentials.MerchantId,
            reference!,
            transactionId,
            MockPayAAmountConverter.FromWire(minorUnits),
            currency!,
            kind,
            WireParsing.MapStatus(rawStatus),
            rawStatus));
    }
}
