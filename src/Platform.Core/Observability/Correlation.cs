using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Platform.Core.Observability;

/// <summary>
/// The correlation id of the current operation: the incoming <c>X-Correlation-Id</c> of an HTTP request
/// (or a new one), or one id per background job run. It flows to every log line (as a logging scope) and to
/// every outgoing HTTP call (provider requests, tenant webhooks).
/// </summary>
public static class CorrelationContext
{
    public const string HeaderName = "X-Correlation-Id";
    public const string LogProperty = "CorrelationId";
    public const int MaxLength = 64;

    private static readonly AsyncLocal<string?> CurrentId = new();

    public static string? Current => CurrentId.Value;

    /// <summary>A new id: the W3C trace id when tracing is active, so logs and traces line up.</summary>
    public static string NewId() => Activity.Current?.TraceId.ToHexString() ?? Guid.NewGuid().ToString("N");

    /// <summary>Accepts a caller's id only if it is short and plain, so it is safe to log and echo.</summary>
    public static bool IsValid(string? id) =>
        !string.IsNullOrEmpty(id) && id.Length <= MaxLength && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    /// <summary>Sets the id for the current async flow and opens a logging scope; dispose to end both.</summary>
    public static IDisposable Begin(ILogger logger, string id)
    {
        ArgumentNullException.ThrowIfNull(logger);
        var previous = CurrentId.Value;
        CurrentId.Value = id;
        var scope = logger.BeginScope(new Dictionary<string, object> { [LogProperty] = id });
        return new Restore(previous, scope);
    }

    private sealed class Restore(string? previous, IDisposable? scope) : IDisposable
    {
        public void Dispose()
        {
            scope?.Dispose();
            CurrentId.Value = previous;
        }
    }
}

/// <summary>Reads (or creates) the request's correlation id and echoes it on the response.</summary>
public sealed class CorrelationIdMiddleware(RequestDelegate next, ILogger<CorrelationIdMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var incoming = context.Request.Headers[CorrelationContext.HeaderName].ToString();
        var id = CorrelationContext.IsValid(incoming) ? incoming : CorrelationContext.NewId();
        context.Response.Headers[CorrelationContext.HeaderName] = id;

        using (CorrelationContext.Begin(logger, id))
        {
            await next(context);
        }
    }
}

/// <summary>Adds the current correlation id to outgoing HTTP requests.</summary>
public sealed class CorrelationIdHandler : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (CorrelationContext.Current is { } id && !request.Headers.Contains(CorrelationContext.HeaderName))
        {
            request.Headers.TryAddWithoutValidation(CorrelationContext.HeaderName, id);
        }

        return base.SendAsync(request, cancellationToken);
    }
}

/// <summary>Records <see cref="PlatformTelemetry.ProviderRequestDuration"/> for one provider's HTTP client.</summary>
public sealed class ProviderMetricsHandler(string provider) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var started = Stopwatch.GetTimestamp();
        var outcome = "error";
        try
        {
            var response = await base.SendAsync(request, cancellationToken);
            outcome = ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture);
            return response;
        }
        catch (OperationCanceledException)
        {
            outcome = "timeout";
            throw;
        }
        finally
        {
            PlatformTelemetry.ProviderRequestDuration.Record(
                Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                new TagList { { "provider", provider }, { "http.request.method", request.Method.Method }, { "outcome", outcome } });
        }
    }
}
