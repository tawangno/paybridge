using System.Net;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Admin.Components.Pages;
using Platform.Admin.Security;
using Platform.Admin.SupportChat;
using Platform.Core.Data;
using Platform.Core.Services;

namespace Platform.Admin.Tests.SupportChat;

/// <summary>
/// The bot settings operations check the console role before touching the database or AiSupportChat:
/// the database throws "DB touched" and every AiSupportChat call is recorded.
/// </summary>
public sealed class BotSettingsAuthorizationTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private readonly StubAiSupportChat stub = new();

    private BotSettingsOperations Operations()
    {
        var write = new Throwing<AppDbContext>();
        var read = new Throwing<AppReadOnlyDbContext>();
        return new BotSettingsOperations(
            ChatTest.Client(stub), ChatTest.Options(), new SupportKeyService(write, read, TimeProvider.System), new AuditService(write, TimeProvider.System), read,
            NullLogger<BotSettingsOperations>.Instance);
    }

    private static AiProviderUpdate Provider(string? key = null) => new("m", 0, true, 1, 2, 0, 0, key);

    public static TheoryData<string, Func<BotSettingsOperations, ClaimsPrincipal, Task>> Everything => new()
    {
        { "Overview", (o, u) => o.OverviewAsync(u) },
        { "Enable", (o, u) => o.EnableAsync(u, Tenant) },
        { "Disable", (o, u) => o.DisableAsync(u, Tenant) },
        { "Update", (o, u) => o.UpdateAsync(u, Tenant, new BotSettingsPatch(RetentionDays: 3)) },
        { "RotateSecret", (o, u) => o.RotateSigningSecretAsync(u, Tenant) },
        { "Providers", (o, u) => o.ProvidersAsync(u) },
        { "SaveProvider", (o, u) => o.SaveProviderAsync(u, "claude", Provider()) },
        { "Prompts", (o, u) => o.PromptsAsync(u, "Staff") },
        { "CreatePrompt", (o, u) => o.CreatePromptAsync(u, "Staff", "text") },
        { "ActivatePrompt", (o, u) => o.ActivatePromptAsync(u, "Staff", 1) },
        { "Conversations", (o, u) => o.ConversationsAsync(u, Tenant) },
        { "Conversation", (o, u) => o.ConversationAsync(u, Guid.NewGuid()) },
        { "Usage", (o, u) => o.UsageAsync(u, Tenant) },
        { "Changes", (o, u) => o.ChangesAsync(u) },
    };

    [Theory]
    [MemberData(nameof(Everything))]
    public async Task Viewers_and_anonymous_users_cannot_use_the_bot_settings(string name, Func<BotSettingsOperations, ClaimsPrincipal, Task> action)
    {
        foreach (var user in new[] { ChatTest.User(AdminRoles.Viewer), ChatTest.User(null) })
        {
            var act = () => action(Operations(), user);
            await act.Should().ThrowAsync<UnauthorizedAccessException>(name);
        }

        stub.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Operators_cannot_rotate_the_signing_secret_or_set_an_api_key()
    {
        var rotate = () => Operations().RotateSigningSecretAsync(ChatTest.User(AdminRoles.Operator), Tenant);
        var apiKey = () => Operations().SaveProviderAsync(ChatTest.User(AdminRoles.Operator), "claude", Provider("sk-new"));

        await rotate.Should().ThrowAsync<UnauthorizedAccessException>();
        await apiKey.Should().ThrowAsync<UnauthorizedAccessException>();
        stub.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Operators_reach_aisupportchat_for_the_rest()
    {
        stub.Respond = _ => StubAiSupportChat.Json(HttpStatusCode.Forbidden, """{"code":"forbidden"}""");
        var op = ChatTest.User(AdminRoles.Operator);

        var provider = await Operations().SaveProviderAsync(op, "claude", Provider(key: ""));
        await Operations().PromptsAsync(op, "Customer");
        await Operations().UpdateAsync(op, Tenant, new BotSettingsPatch(RetentionDays: 3));

        provider.Status.Should().Be(ChatCallStatus.Forbidden, "AiSupportChat checks the role again; nothing is audited when it refuses");
        stub.Calls.Should().HaveCount(3);
        stub.Calls[0].Body.Should().NotContain("apiKey", "an empty key field means keep the stored key");
    }

    [Fact]
    public async Task Admins_may_rotate_the_secret()
    {
        stub.Respond = _ => StubAiSupportChat.Json(HttpStatusCode.NotFound, "{}");

        var result = await Operations().RotateSigningSecretAsync(ChatTest.User(AdminRoles.Admin), Tenant);

        result.Status.Should().Be(ChatCallStatus.NotFound);
        stub.Calls.Should().ContainSingle();
    }

    [Fact]
    public void The_page_requires_the_operate_policy()
    {
        var attribute = typeof(BotSettings).GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>().Single();

        attribute.Policy.Should().Be(AdminRoles.CanOperate, "Viewers do not see the bot settings page");
    }

    private sealed class Throwing<T> : IDbContextFactory<T>
        where T : DbContext
    {
        public T CreateDbContext() => throw new InvalidOperationException("DB touched");

        public Task<T> CreateDbContextAsync(CancellationToken cancellationToken = default) => throw new InvalidOperationException("DB touched");
    }
}
