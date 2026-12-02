using System.Net;
using System.Text.Json;
using FluentAssertions;
using Platform.Admin.Security;
using Platform.Admin.SupportChat;

namespace Platform.Admin.Tests.SupportChat;

public sealed class AiSupportChatClientTests
{
    private readonly StubAiSupportChat stub = new();

    private static async Task<List<ChatStreamEvent>> CollectAsync(IAsyncEnumerable<ChatStreamEvent> events)
    {
        var list = new List<ChatStreamEvent>();
        await foreach (var e in events)
        {
            list.Add(e);
        }

        return list;
    }

    [Fact]
    public async Task Unconfigured_means_unavailable_without_any_network_call()
    {
        var client = ChatTest.Client(stub, ChatTest.Options(configured: false));

        var tenants = await client.ListChatTenantsAsync(ChatTest.User(AdminRoles.Viewer), CancellationToken.None);
        var stream = await CollectAsync(client.SendMessageAsync(ChatTest.User(AdminRoles.Viewer), Guid.NewGuid(), "hi", CancellationToken.None));

        tenants.Status.Should().Be(ChatCallStatus.Unavailable);
        stream.Should().ContainSingle().Which.Should().BeOfType<ChatStreamEvent.Failed>().Which.Status.Should().Be(ChatCallStatus.Unavailable);
        stub.Calls.Should().BeEmpty();
        client.IsConfigured.Should().BeFalse();
    }

    [Fact]
    public async Task Every_call_carries_a_new_staff_token_and_reads_the_json()
    {
        var tenant = Guid.NewGuid();
        stub.Respond = call => call.PathAndQuery switch
        {
            "/staff/v1/tenants" => StubAiSupportChat.Json(HttpStatusCode.OK, $$"""[{"tenantId":"{{tenant}}","tenantName":"Shop A"}]"""),
            _ => StubAiSupportChat.Json(HttpStatusCode.Created, """{"conversationId":"0b9a3c1e-7b51-4d8f-9a3e-0d2a3c4b5e6f"}"""),
        };
        var client = ChatTest.Client(stub);
        var user = ChatTest.User(AdminRoles.Operator);

        var tenants = await client.ListChatTenantsAsync(user, CancellationToken.None);
        var opened = await client.OpenConversationAsync(user, tenant, CancellationToken.None);

        tenants.Value.Should().ContainSingle().Which.Should().Be(new ChatTenant(tenant, "Shop A"));
        opened.Value.Should().Be(Guid.Parse("0b9a3c1e-7b51-4d8f-9a3e-0d2a3c4b5e6f"));
        stub.Calls.Select(c => c.Authorization).Should().OnlyContain(a => a!.StartsWith("Bearer ", StringComparison.Ordinal))
            .And.OnlyHaveUniqueItems("a token is used once");
        stub.Calls[1].Method.Should().Be(HttpMethod.Post);
        stub.Calls[1].PathAndQuery.Should().Be("/staff/v1/conversations");
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, ChatCallStatus.Forbidden)]
    [InlineData(HttpStatusCode.NotFound, ChatCallStatus.NotFound)]
    [InlineData(HttpStatusCode.BadRequest, ChatCallStatus.Invalid)]
    [InlineData(HttpStatusCode.Conflict, ChatCallStatus.Conflict)]
    [InlineData(HttpStatusCode.TooManyRequests, ChatCallStatus.RateLimited)]
    [InlineData(HttpStatusCode.Unauthorized, ChatCallStatus.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError, ChatCallStatus.Unavailable)]
    public async Task Error_responses_become_statuses_with_the_problem_code(HttpStatusCode status, ChatCallStatus expected)
    {
        stub.Respond = _ => StubAiSupportChat.Json(status, """{"title":"x","detail":"Why it failed.","code":"some_code"}""");

        var result = await ChatTest.Client(stub).ListBotsAsync(ChatTest.User(AdminRoles.Admin), CancellationToken.None);

        result.Status.Should().Be(expected);
        result.Code.Should().Be("some_code");
        result.Message.Should().Be("Why it failed.");
    }

    [Fact]
    public async Task A_network_failure_is_unavailable_not_an_exception()
    {
        stub.Respond = _ => throw new HttpRequestException("connection refused");

        var result = await ChatTest.Client(stub).ListBotsAsync(ChatTest.User(AdminRoles.Admin), CancellationToken.None);
        var stream = await CollectAsync(ChatTest.Client(stub).SendMessageAsync(ChatTest.User(AdminRoles.Admin), Guid.NewGuid(), "hi", CancellationToken.None));

        result.Status.Should().Be(ChatCallStatus.Unavailable);
        stream.Should().ContainSingle().Which.Should().BeOfType<ChatStreamEvent.Failed>();
    }

    [Fact]
    public async Task Streams_deltas_tool_use_and_done_in_order()
    {
        stub.Respond = _ => StubAiSupportChat.Sse(
            ("tool", """{"name":"get_payment_status"}"""),
            ("delta", """{"text":"สถานะ "}"""),
            ("delta", """{"text":"Succeeded"}"""),
            ("done", """{"status":"Completed","provider":"claude"}"""));
        var conversation = Guid.NewGuid();

        var events = await CollectAsync(ChatTest.Client(stub).SendMessageAsync(ChatTest.User(AdminRoles.Viewer), conversation, "ORDER-1 ?", CancellationToken.None));

        events.Should().Equal(
            new ChatStreamEvent.ToolUsed("get_payment_status"),
            new ChatStreamEvent.Delta("สถานะ "),
            new ChatStreamEvent.Delta("Succeeded"),
            new ChatStreamEvent.Done("Completed", "claude"));
        stub.Calls.Single().PathAndQuery.Should().Be($"/staff/v1/conversations/{conversation}/messages");
        JsonDocument.Parse(stub.Calls.Single().Body!).RootElement.GetProperty("text").GetString().Should().Be("ORDER-1 ?");
    }

    [Fact]
    public async Task A_stream_that_stops_without_done_ends_with_a_failure_and_a_refusal_before_streaming_keeps_its_code()
    {
        stub.Respond = _ => StubAiSupportChat.Sse(("delta", """{"text":"half"}"""));
        var cut = await CollectAsync(ChatTest.Client(stub).SendMessageAsync(ChatTest.User(AdminRoles.Viewer), Guid.NewGuid(), "x", CancellationToken.None));

        stub.Respond = _ => StubAiSupportChat.Json(HttpStatusCode.ServiceUnavailable, """{"code":"cost_cap","detail":"paused"}""");
        var refused = await CollectAsync(ChatTest.Client(stub).SendMessageAsync(ChatTest.User(AdminRoles.Viewer), Guid.NewGuid(), "x", CancellationToken.None));

        cut.Should().HaveCount(2);
        cut[^1].Should().BeOfType<ChatStreamEvent.Failed>();
        refused.Should().ContainSingle().Which.Should().Be(new ChatStreamEvent.Failed(ChatCallStatus.Unavailable, "cost_cap", "paused"));
    }

    [Fact]
    public async Task Config_calls_send_only_what_is_set_and_read_the_signing_secret_once()
    {
        var tenant = Guid.NewGuid();
        stub.Respond = call => call.PathAndQuery.EndsWith("signing-secret", StringComparison.Ordinal)
            ? StubAiSupportChat.Json(HttpStatusCode.OK, """{"signingSecret":"wss_new","note":"once"}""")
            : StubAiSupportChat.Json(HttpStatusCode.OK, """{"provider":"claude","model":"m","priority":0,"isEnabled":true,"hasApiKey":true,"inputPricePerMTok":1,"outputPricePerMTok":2,"cacheReadPricePerMTok":0.1,"cacheWritePricePerMTok":1.25,"updatedAt":"2026-12-02T00:00:00Z"}""");
        var client = ChatTest.Client(stub);
        var admin = ChatTest.User(AdminRoles.Admin);

        await client.UpdateBotAsync(admin, tenant, new BotSettingsPatch(RetentionDays: 7), CancellationToken.None);
        var provider = await client.UpsertProviderAsync(admin, "claude", new AiProviderUpdate("m", 0, true, 1, 2, 0.1m, 1.25m), CancellationToken.None);
        var secret = await client.RotateSigningSecretAsync(admin, tenant, CancellationToken.None);

        stub.Calls[0].Method.Should().Be(HttpMethod.Patch);
        stub.Calls[0].Body.Should().Be("""{"retentionDays":7}""");
        stub.Calls[1].Body.Should().NotContain("apiKey", "a null key means keep the stored one");
        provider.Value!.CacheWritePricePerMTok.Should().Be(1.25m);
        secret.Value.Should().Be("wss_new");
        new AiProviderUpdate("m", 0, true, 1, 2, 0, 0, "sk-SECRET").ToString().Should().NotContain("sk-SECRET");
    }
}
