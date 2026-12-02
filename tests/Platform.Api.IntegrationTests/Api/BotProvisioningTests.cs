extern alias AdminHost;

using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Core.Data;
using Platform.Core.Entities;
using Platform.Core.Services;
using Chat = AdminHost::Platform.Admin.SupportChat;

namespace Platform.Api.IntegrationTests.Api;

/// <summary>
/// Turning the AI support chat on and off from the Admin console, against the real database and a scripted
/// AiSupportChat: the support key it issues is revoked whenever AiSupportChat does not take it, and repeating
/// either action leaves exactly one (or no) active key.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class BotProvisioningTests(ApiTestEnvironment env)
{
    private static readonly ClaimsPrincipal Operator = new(new ClaimsIdentity(
        [new Claim(ClaimTypes.NameIdentifier, "op-1"), new Claim(ClaimTypes.Name, "operator@test"), new Claim(ClaimTypes.Role, "Operator")], "test"));

    private readonly ScriptedChat chat = new();

    private SupportKeyService Keys => env.Api.Services.GetRequiredService<SupportKeyService>();

    private Chat.BotSettingsOperations Operations()
    {
        var options = new Chat.AiSupportChatOptions { BaseUrl = new Uri("http://aisupportchat.test/"), StaffTokenSecret = "staff-token-secret-for-provisioning-tests-0123" };
        var client = new Chat.AiSupportChatClient(new HttpClient(chat), options, new Chat.StaffTokenIssuer(options, TimeProvider.System),
            NullLogger<Chat.AiSupportChatClient>.Instance);
        return new Chat.BotSettingsOperations(client, options, Keys, env.Api.Services.GetRequiredService<AuditService>(),
            env.Api.Services.GetRequiredService<IDbContextFactory<AppReadOnlyDbContext>>(), NullLogger<Chat.BotSettingsOperations>.Instance);
    }

    private Task<int> ActiveChatKeysAsync(Guid tenantId) =>
        env.WithDbAsync(db => db.SupportApiKeys.CountAsync(k => k.TenantId == tenantId && k.Purpose == SupportKeyPurpose.AiSupportChat && k.IsActive));

    [Fact]
    public async Task Enabling_hands_a_working_key_to_aisupportchat_and_repeating_it_keeps_one_active_key()
    {
        using var tenant = await env.CreateTenantAsync();
        var manual = await Keys.IssueAsync(tenant.TenantId, CancellationToken.None);

        var first = await Operations().EnableAsync(Operator, tenant.TenantId);
        var second = await Operations().EnableAsync(Operator, tenant.TenantId);

        first.Succeeded.Should().BeTrue();
        second.Succeeded.Should().BeTrue();
        chat.SentKeys.Should().HaveCount(2);
        (await Keys.FindActiveAsync(chat.SentKeys[0], CancellationToken.None)).Should().BeNull("the second enable replaced the first key");
        (await Keys.FindActiveAsync(chat.SentKeys[1], CancellationToken.None))!.Purpose.Should().Be(SupportKeyPurpose.AiSupportChat);
        (await ActiveChatKeysAsync(tenant.TenantId)).Should().Be(1);
        (await Keys.FindActiveAsync(manual, CancellationToken.None)).Should().NotBeNull("the manual key is not touched");
        chat.Bodies[0].GetProperty("tenantName").GetString().Should().StartWith("Tenant ");

        var audit = await env.WithDbAsync(db => db.AuditLogs.Where(a => a.EntityId == tenant.TenantId.ToString() && a.Action == "Bot.Enable").ToListAsync());
        audit.Should().HaveCount(2);
        audit.Should().OnlyContain(a => a.UserName == "operator@test" && !a.NewValues!.Contains("pbs_", StringComparison.Ordinal), "the key is masked");
    }

    [Theory]
    [InlineData("refused")]
    [InlineData("down")]
    public async Task When_aisupportchat_does_not_take_the_key_it_is_revoked_at_once(string failure)
    {
        using var tenant = await env.CreateTenantAsync();
        chat.Failure = failure;

        var result = await Operations().EnableAsync(Operator, tenant.TenantId);

        result.Succeeded.Should().BeFalse();
        (await ActiveChatKeysAsync(tenant.TenantId)).Should().Be(0, "no key may stay active that AiSupportChat does not hold");
        if (chat.SentKeys.Count > 0)
        {
            (await Keys.FindActiveAsync(chat.SentKeys.Single(), CancellationToken.None)).Should().BeNull();
        }

        (await env.WithDbAsync(db => db.AuditLogs.AnyAsync(a => a.EntityId == tenant.TenantId.ToString() && a.Action == "Bot.EnableFailed"))).Should().BeTrue();
    }

    [Fact]
    public async Task A_failed_retry_after_a_working_enable_fails_closed()
    {
        using var tenant = await env.CreateTenantAsync();
        await Operations().EnableAsync(Operator, tenant.TenantId);
        chat.Failure = "down";

        var retry = await Operations().EnableAsync(Operator, tenant.TenantId);

        retry.Succeeded.Should().BeFalse();
        (await ActiveChatKeysAsync(tenant.TenantId)).Should().Be(0, "the old key was replaced and the new one revoked: AiSupportChat gets 401 instead of a key nobody tracks");
    }

    [Fact]
    public async Task Disabling_revokes_the_key_even_when_aisupportchat_is_down_and_can_be_repeated()
    {
        using var tenant = await env.CreateTenantAsync();
        await Operations().EnableAsync(Operator, tenant.TenantId);
        var key = chat.SentKeys.Single();
        chat.Failure = "down";

        var whileDown = await Operations().DisableAsync(Operator, tenant.TenantId);
        chat.Failure = null;
        var again = await Operations().DisableAsync(Operator, tenant.TenantId);

        whileDown.Status.Should().Be(Chat.ChatCallStatus.Unavailable, "the page asks to press again so AiSupportChat also forgets the key");
        again.Succeeded.Should().BeTrue();
        (await Keys.FindActiveAsync(key, CancellationToken.None)).Should().BeNull();
        (await ActiveChatKeysAsync(tenant.TenantId)).Should().Be(0);
        chat.Paths.Count(p => p.EndsWith("/disable", StringComparison.Ordinal)).Should().Be(2);
    }

    [Fact]
    public async Task A_disabled_tenant_cannot_get_a_bot()
    {
        using var tenant = await env.CreateTenantAsync();
        await env.Api.Services.GetRequiredService<TenantService>().SetActiveAsync(tenant.TenantId, false, CancellationToken.None);

        var act = () => Operations().EnableAsync(Operator, tenant.TenantId);

        await act.Should().ThrowAsync<ArgumentException>();
        chat.Paths.Should().BeEmpty();
        (await ActiveChatKeysAsync(tenant.TenantId)).Should().Be(0);
    }

    /// <summary>AiSupportChat's config API: records enable bodies; <see cref="Failure"/> "refused" answers 503, "down" throws.</summary>
    private sealed class ScriptedChat : HttpMessageHandler
    {
        public string? Failure { get; set; }

        public List<string> Paths { get; } = [];

        public List<JsonElement> Bodies { get; } = [];

        public List<string> SentKeys { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Paths.Add(request.RequestUri!.AbsolutePath);
            if (request.Content is not null)
            {
                var body = JsonDocument.Parse(await request.Content.ReadAsStringAsync(cancellationToken)).RootElement.Clone();
                Bodies.Add(body);
                if (body.TryGetProperty("supportKey", out var key))
                {
                    SentKeys.Add(key.GetString()!);
                }
            }

            if (Failure == "down")
            {
                throw new HttpRequestException("connection refused");
            }

            if (Failure == "refused")
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }

            var tenantId = request.RequestUri.Segments[4].TrimEnd('/');
            var bot = $$"""{"tenantId":"{{tenantId}}","tenantName":"T","isEnabled":true,"widgetId":"wid_x","allowedOrigins":[],"hasSupportKey":true,"hasSigningSecret":false,"allowFallbackForm":true,"dailyCostCap":5,"maxMessagesPerConversation":30,"retentionDays":30,"updatedAt":"2026-12-02T00:00:00Z"}""";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(bot, Encoding.UTF8, "application/json") };
        }
    }
}
