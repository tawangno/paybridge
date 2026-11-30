using System.Net;
using System.Text;

namespace Gateway.Integration.Tests.TestSupport;

/// <summary>A request the stub received, with its body captured before disposal.</summary>
public sealed record CapturedRequest(HttpMethod Method, Uri Uri, string? ContentType, IReadOnlyDictionary<string, string> Headers, string Body);

/// <summary>Answers every request with a scripted response; no network access.</summary>
public sealed class StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    private readonly List<CapturedRequest> _requests = [];

    public IReadOnlyList<CapturedRequest> Requests => _requests;

    public static StubHttpMessageHandler Returning(HttpStatusCode status, string body, string contentType = "application/json", IDictionary<string, string>? headers = null) =>
        new((_, _) =>
        {
            var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, contentType) };
            foreach (var (key, value) in headers ?? new Dictionary<string, string>())
            {
                response.Headers.TryAddWithoutValidation(key, value);
            }

            return Task.FromResult(response);
        });

    public static StubHttpMessageHandler Throwing(Exception exception) => new((_, _) => throw exception);

    public static StubHttpMessageHandler Hanging() =>
        new(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("unreachable");
        });

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        var headers = request.Headers
            .Concat(request.Content?.Headers ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>())
            .ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
        _requests.Add(new CapturedRequest(request.Method, request.RequestUri!, request.Content?.Headers.ContentType?.MediaType, headers, body));
        return await respond(request, cancellationToken);
    }
}
