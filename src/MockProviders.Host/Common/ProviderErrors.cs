namespace MockProviders.Host.Common;

/// <summary>Error body both simulated providers return (deliberately provider-style, not ProblemDetails).</summary>
public sealed record ProviderError(string Code, string Message);

public static class ProviderErrors
{
    public const string InvalidSignature = "INVALID_SIGNATURE";
    public const string InvalidRequest = "INVALID_REQUEST";
    public const string DuplicateReference = "DUPLICATE_REFERENCE";
    public const string NotFound = "NOT_FOUND";
    public const string UnsupportedMediaType = "UNSUPPORTED_MEDIA_TYPE";

    public static IResult BadSignature() =>
        Error(StatusCodes.Status401Unauthorized, InvalidSignature, "Signature verification failed.");

    public static IResult Invalid(string message) =>
        Error(StatusCodes.Status400BadRequest, InvalidRequest, message);

    public static IResult Duplicate(string reference) =>
        Error(StatusCodes.Status409Conflict, DuplicateReference, $"Reference '{reference}' already exists.");

    public static IResult Missing(string reference) =>
        Error(StatusCodes.Status404NotFound, NotFound, $"Reference '{reference}' not found.");

    public static IResult WrongMediaType(string expected) =>
        Error(StatusCodes.Status415UnsupportedMediaType, UnsupportedMediaType, $"Content-Type must be {expected}.");

    private static IResult Error(int status, string code, string message) =>
        Results.Json(new ProviderError(code, message), statusCode: status);
}
