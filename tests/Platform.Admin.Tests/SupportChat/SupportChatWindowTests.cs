using System.Globalization;
using System.Net;
using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Platform.Admin.Components.Chat;
using Platform.Admin.Security;
using Platform.Admin.SupportChat;

namespace Platform.Admin.Tests.SupportChat;

public sealed class SupportChatWindowTests : BunitContext
{
    private static readonly Guid ShopA = Guid.Parse("00000000-0000-0000-0000-0000000000aa");
    private readonly StubAiSupportChat stub = new();

    public SupportChatWindowTests()
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
        Services.AddLocalization(o => o.ResourcesPath = "Resources");
        JSInterop.Mode = JSRuntimeMode.Strict;
        var auth = AddAuthorization();
        auth.SetAuthorized("viewer@test");
        auth.SetRoles(AdminRoles.Viewer);
    }

    private IRenderedComponent<SupportChatWindow> RenderWindow(bool configured = true)
    {
        Services.AddSingleton(ChatTest.Client(stub, ChatTest.Options(configured)));
        var window = Render<SupportChatWindow>();
        window.Find("[data-testid=chat-open]").Click();
        return window;
    }

    private void Script()
    {
        stub.Respond = call => call.PathAndQuery switch
        {
            "/staff/v1/tenants" => StubAiSupportChat.Json(HttpStatusCode.OK, $$"""[{"tenantId":"{{ShopA}}","tenantName":"Shop A"}]"""),
            "/staff/v1/conversations" => StubAiSupportChat.Json(HttpStatusCode.Created, """{"conversationId":"0b9a3c1e-7b51-4d8f-9a3e-0d2a3c4b5e6f"}"""),
            _ => StubAiSupportChat.Sse(
                ("tool", """{"name":"get_payment_status"}"""),
                ("delta", """{"text":"ORDER-1 is "}"""),
                ("delta", """{"text":"Succeeded."}"""),
                ("done", """{"status":"Completed","provider":"claude"}""")),
        };
    }

    [Fact]
    public void Says_unavailable_when_aisupportchat_is_not_configured()
    {
        var window = RenderWindow(configured: false);

        window.Find("[data-testid=chat-unavailable]").TextContent.Should().Contain("not available");
        stub.Calls.Should().BeEmpty();
    }

    [Fact]
    public void Says_unavailable_when_aisupportchat_is_down()
    {
        stub.Respond = _ => throw new HttpRequestException("refused");

        var window = RenderWindow();

        window.WaitForElement("[data-testid=chat-unavailable]");
    }

    [Fact]
    public void A_viewer_picks_a_tenant_asks_and_sees_the_streamed_answer()
    {
        Script();
        var window = RenderWindow();

        window.WaitForElement("[data-testid=chat-tenant]").Change(ShopA.ToString());
        window.Find("[data-testid=chat-draft]").Input("What about ORDER-1?");
        window.Find("form.chat-input").Submit();

        window.WaitForAssertion(() => window.FindAll(".chat-message.assistant").Single().TextContent.Should().Be("ORDER-1 is Succeeded."));
        window.FindAll(".chat-message.user").Single().TextContent.Should().Be("What about ORDER-1?");
        window.FindAll("[data-testid=chat-error]").Should().BeEmpty();
        stub.Calls.Select(c => c.PathAndQuery).Should().Equal(
            "/staff/v1/tenants", "/staff/v1/conversations", "/staff/v1/conversations/0b9a3c1e-7b51-4d8f-9a3e-0d2a3c4b5e6f/messages");
    }

    [Fact]
    public void A_refused_message_shows_why()
    {
        Script();
        var answer = stub.Respond;
        stub.Respond = call => call.PathAndQuery.EndsWith("/messages", StringComparison.Ordinal)
            ? StubAiSupportChat.Json(HttpStatusCode.Conflict, """{"code":"message_limit"}""")
            : answer(call);
        var window = RenderWindow();

        window.WaitForElement("[data-testid=chat-tenant]").Change(ShopA.ToString());
        window.Find("[data-testid=chat-draft]").Input("again");
        window.Find("form.chat-input").Submit();

        window.WaitForAssertion(() => window.Find("[data-testid=chat-error]").TextContent.Should().Contain("message limit"));
    }

    [Fact]
    public void Shows_that_no_tenant_has_the_bot()
    {
        stub.Respond = _ => StubAiSupportChat.Json(HttpStatusCode.OK, "[]");

        var window = RenderWindow();

        window.WaitForElement("[data-testid=chat-no-tenants]");
    }
}
