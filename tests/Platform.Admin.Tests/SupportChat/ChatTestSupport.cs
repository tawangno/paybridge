using System.Net;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Admin.SupportChat;

namespace Platform.Admin.Tests.SupportChat;

/// <summary>Scripted AiSupportChat: records each request (with its body) and answers from <see cref="Respond"/>.</summary>
public sealed class StubAiSupportChat : HttpMessageHandler
{
    public sealed record Call(HttpMethod Method, string PathAndQuery, string? Authorization, string? Body);

    public List<Call> Calls { get; } = [];

    public Func<Call, HttpResponseMessage> Respond { get; set; } = _ => Json(HttpStatusCode.OK, "{}");

    public static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, status >= HttpStatusCode.BadRequest ? "application/problem+json" : "application/json") };

    public static HttpResponseMessage Sse(params (string Name, string Data)[] events) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(string.Concat(events.Select(e => $"event: {e.Name}\ndata: {e.Data}\n\n")), Encoding.UTF8, "text/event-stream"),
        };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var call = new Call(
            request.Method,
            request.RequestUri!.PathAndQuery,
            request.Headers.Authorization?.ToString(),
            request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken));
        lock (Calls)
        {
            Calls.Add(call);
        }

        return Respond(call);
    }
}

public static class ChatTest
{
    public const string Secret = "staff-token-secret-for-admin-tests-0123456789";

    public static AiSupportChatOptions Options(bool configured = true) =>
        configured ? new AiSupportChatOptions { BaseUrl = new Uri("http://aisupportchat.test/"), StaffTokenSecret = Secret } : new AiSupportChatOptions();

    public static AiSupportChatClient Client(StubAiSupportChat stub, AiSupportChatOptions? options = null)
    {
        options ??= Options();
        return new AiSupportChatClient(new HttpClient(stub), options, new StaffTokenIssuer(options, TimeProvider.System), NullLogger<AiSupportChatClient>.Instance);
    }

    public static ClaimsPrincipal User(string? role, string id = "user-1") =>
        role is null
            ? new ClaimsPrincipal(new ClaimsIdentity())
            : new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, id), new Claim(ClaimTypes.Name, role.ToLowerInvariant() + "@test"), new Claim(ClaimTypes.Role, role)], "test"));
}
