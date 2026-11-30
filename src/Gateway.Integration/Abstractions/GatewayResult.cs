namespace Gateway.Integration.Abstractions;

/// <summary>What happened on the wire, independent of any business meaning.</summary>
public enum GatewayStatus
{
    /// <summary>2xx, valid signature, and the provider returned a transaction id.</summary>
    Success,

    /// <summary>The request was refused: 4xx from the provider, or failed validation before sending.</summary>
    Rejected,

    /// <summary>2xx but no transaction id. The provider may have recorded it — never retry as a new create.</summary>
    AcceptedButIncomplete,

    /// <summary>The response could not be parsed, was incomplete, or its signature did not verify.</summary>
    MalformedResponse,

    /// <summary>No response within the configured timeout. Outcome unknown — query by reference.</summary>
    Timeout,

    /// <summary>Network failure or 5xx. Outcome unknown — query by reference before retrying.</summary>
    TransportError,
}

/// <summary>Outcome of a provider call.</summary>
public sealed record GatewayResult<T>
{
    public required GatewayStatus Status { get; init; }

    /// <summary>Parsed data; set for <see cref="GatewayStatus.Success"/> and <see cref="GatewayStatus.AcceptedButIncomplete"/>.</summary>
    public T? Data { get; init; }

    /// <summary>Machine-readable code (provider code or one of <see cref="GatewayErrorCodes"/>).</summary>
    public string? ErrorCode { get; init; }

    public string? ErrorMessage { get; init; }

    /// <summary>HTTP status code from the provider, when a response was received.</summary>
    public int? RawStatusCode { get; init; }

    public bool IsSuccess => Status == GatewayStatus.Success;

    public static GatewayResult<T> Success(T data, int rawStatusCode) =>
        new() { Status = GatewayStatus.Success, Data = data, RawStatusCode = rawStatusCode };

    public static GatewayResult<T> Incomplete(T data, int rawStatusCode) =>
        new()
        {
            Status = GatewayStatus.AcceptedButIncomplete,
            Data = data,
            RawStatusCode = rawStatusCode,
            ErrorCode = GatewayErrorCodes.MissingTransactionId,
            ErrorMessage = "Provider accepted the request but returned no transaction id.",
        };

    public static GatewayResult<T> Failure(GatewayStatus status, string errorCode, string errorMessage, int? rawStatusCode = null)
    {
        if (status is GatewayStatus.Success or GatewayStatus.AcceptedButIncomplete)
        {
            throw new ArgumentOutOfRangeException(nameof(status), status, "Use Success or Incomplete for non-failure results.");
        }

        return new() { Status = status, ErrorCode = errorCode, ErrorMessage = errorMessage, RawStatusCode = rawStatusCode };
    }
}

/// <summary>Error codes produced by this module (provider codes such as NOT_FOUND pass through unchanged).</summary>
public static class GatewayErrorCodes
{
    public const string ValidationFailed = "VALIDATION_FAILED";
    public const string InvalidSignature = "INVALID_SIGNATURE";
    public const string MalformedResponse = "MALFORMED_RESPONSE";
    public const string ReferenceMismatch = "REFERENCE_MISMATCH";
    public const string MissingTransactionId = "MISSING_TRANSACTION_ID";
    public const string Timeout = "TIMEOUT";
    public const string TransportError = "TRANSPORT_ERROR";
    public const string ServerError = "SERVER_ERROR";
}
