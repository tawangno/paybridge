using System.Net;
using Gateway.Integration.Abstractions;

namespace Gateway.Integration.Common;

/// <summary>What came back from one HTTP exchange, or why nothing did.</summary>
internal sealed record HttpExchange(
    int? StatusCode,
    byte[] Body,
    IReadOnlyDictionary<string, string> Headers,
    GatewayStatus? FailureStatus,
    string? ErrorCode,
    string? ErrorMessage)
{
    public string? GetHeader(string name) =>
        Headers.FirstOrDefault(h => string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase)).Value;
}

internal static class GatewayHttp
{
    /// <summary>
    /// Sends the request with its own timeout. A timeout becomes <see cref="GatewayStatus.Timeout"/>;
    /// cancellation requested by the caller is rethrown unchanged.
    /// </summary>
    public static async Task<HttpExchange> SendAsync(
        HttpClient client,
        HttpRequestMessage request,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);

        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeoutSource.Token);
            var body = await response.Content.ReadAsByteArrayAsync(timeoutSource.Token);
            var headers = response.Headers
                .Concat(response.Content.Headers)
                .ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);

            return new HttpExchange((int)response.StatusCode, body, headers, null, null, null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Our timeout (or HttpClient.Timeout) fired: TaskCanceledException is an OperationCanceledException.
            return Failed(GatewayStatus.Timeout, GatewayErrorCodes.Timeout, $"No response within {timeout.TotalSeconds:0.###}s.");
        }
        catch (HttpRequestException ex)
        {
            return Failed(GatewayStatus.TransportError, GatewayErrorCodes.TransportError, $"HTTP request failed ({ex.HttpRequestError}).");
        }
    }

    /// <summary>
    /// Maps anything that is not a 2xx response. Returns null for 2xx, which the provider parses itself.
    /// </summary>
    public static GatewayResult<T>? ClassifyNonSuccess<T>(HttpExchange exchange, Func<byte[], (string? Code, string? Message)> readError)
    {
        ArgumentNullException.ThrowIfNull(exchange);
        ArgumentNullException.ThrowIfNull(readError);

        if (exchange.FailureStatus is { } failure)
        {
            return GatewayResult<T>.Failure(failure, exchange.ErrorCode!, exchange.ErrorMessage!);
        }

        var status = exchange.StatusCode!.Value;
        if (status is >= 200 and < 300)
        {
            return null;
        }

        if (status is >= 400 and < 500)
        {
            var (code, message) = readError(exchange.Body);
            return GatewayResult<T>.Failure(
                GatewayStatus.Rejected,
                code ?? $"HTTP_{status}",
                message ?? $"Provider rejected the request ({(HttpStatusCode)status}).",
                status);
        }

        return GatewayResult<T>.Failure(
            GatewayStatus.TransportError,
            GatewayErrorCodes.ServerError,
            $"Provider answered HTTP {status}.",
            status);
    }

    private static HttpExchange Failed(GatewayStatus status, string errorCode, string message) =>
        new(null, [], new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), status, errorCode, message);

    public static GatewayResult<T> Malformed<T>(string errorCode, string message, int? statusCode) =>
        GatewayResult<T>.Failure(GatewayStatus.MalformedResponse, errorCode, message, statusCode);
}
