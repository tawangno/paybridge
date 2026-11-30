using Gateway.Integration.Abstractions;

namespace Gateway.Integration.Common;

/// <summary>
/// The only place provider calls are logged. Properties are an explicit allow-list:
/// provider, operation, reference, status, error code, HTTP status and duration — never secrets,
/// signatures, credentials or payloads.
/// </summary>
internal static class GatewayLogging
{
    public static void LogOutcome<T>(
        IGatewayLogger logger,
        string provider,
        string operation,
        string? reference,
        GatewayResult<T> result,
        TimeSpan elapsed)
    {
        var properties = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["Provider"] = provider,
            ["Operation"] = operation,
            ["Reference"] = reference,
            ["GatewayStatus"] = result.Status.ToString(),
            ["ErrorCode"] = result.ErrorCode,
            ["HttpStatus"] = result.RawStatusCode,
            ["ElapsedMs"] = (long)elapsed.TotalMilliseconds,
        };

        if (result.Status == GatewayStatus.Success)
        {
            logger.Info("Provider call succeeded", properties);
        }
        else
        {
            logger.Warn("Provider call did not succeed", properties);
        }
    }

    public static void LogCallbackRejected(IGatewayLogger logger, string provider, string reason) =>
        logger.Warn("Provider callback rejected", new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["Provider"] = provider,
            ["Reason"] = reason,
        });
}
