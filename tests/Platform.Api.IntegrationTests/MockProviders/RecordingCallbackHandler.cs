using System.Collections.Concurrent;
using System.Net;

namespace Platform.Api.IntegrationTests.MockProviders;

/// <summary>A callback the mock host tried to deliver, captured instead of hitting the network.</summary>
public sealed record RecordedCallback(
    Uri RequestUri,
    string? ContentType,
    IReadOnlyDictionary<string, string> Headers,
    byte[] Body)
{
    public string BodyText => System.Text.Encoding.UTF8.GetString(Body);
}

/// <summary>Primary handler for the mock host's callback client: records every request and answers 200.</summary>
public sealed class RecordingCallbackHandler : HttpMessageHandler
{
    private readonly ConcurrentQueue<RecordedCallback> _calls = new();

    public IReadOnlyCollection<RecordedCallback> Calls => _calls.ToArray();

    /// <summary>When set, each callback is also delivered to this handler (e.g. the API test server).</summary>
    public Func<HttpMessageHandler>? ForwardTo { get; set; }

    /// <summary>Return false to record a callback but drop it (simulates a lost callback).</summary>
    public Func<RecordedCallback, bool> ShouldForward { get; set; } = _ => true;

    /// <summary>Waits until at least <paramref name="count"/> callbacks match, or the timeout passes.</summary>
    public async Task<IReadOnlyList<RecordedCallback>> WaitForAsync(
        Func<RecordedCallback, bool> predicate,
        int count = 1,
        TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (true)
        {
            var matches = _calls.Where(predicate).ToList();
            if (matches.Count >= count || DateTime.UtcNow >= deadline)
            {
                return matches;
            }

            await Task.Delay(20);
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null
            ? []
            : await request.Content.ReadAsByteArrayAsync(cancellationToken);

        var headers = request.Headers
            .Concat(request.Content?.Headers ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>())
            .ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);

        var recorded = new RecordedCallback(
            request.RequestUri!,
            request.Content?.Headers.ContentType?.MediaType,
            headers,
            body);
        _calls.Enqueue(recorded);

        if (ForwardTo is null || !ShouldForward(recorded))
        {
            return new HttpResponseMessage(HttpStatusCode.OK);
        }

        using var forward = new HttpRequestMessage(request.Method, request.RequestUri) { Content = new ByteArrayContent(body) };
        foreach (var header in request.Headers)
        {
            forward.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        foreach (var header in request.Content?.Headers ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>())
        {
            forward.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        using var invoker = new HttpMessageInvoker(ForwardTo(), disposeHandler: true);
        return await invoker.SendAsync(forward, cancellationToken);
    }

    // The handler is shared across HttpClient instances for the lifetime of the test factory.
    protected override void Dispose(bool disposing)
    {
    }
}
