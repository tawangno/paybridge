using System.Globalization;
using System.Security.Claims;
using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Platform.Admin.Components.Pages;
using Platform.Admin.Security;
using Platform.Admin.SupportChat;

namespace Platform.Admin.Tests.SupportChat;

public sealed class BotSettingsPageTests : BunitContext
{
    private static readonly Guid ShopA = Guid.Parse("00000000-0000-0000-0000-0000000000aa");
    private static readonly Guid ShopB = Guid.Parse("00000000-0000-0000-0000-0000000000bb");
    private readonly FakeBotSettings settings = new();

    public BotSettingsPageTests()
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
        Services.AddLocalization(o => o.ResourcesPath = "Resources");
        Services.AddSingleton<IBotSettings>(settings);
        JSInterop.Mode = JSRuntimeMode.Strict;
        JSInterop.Setup<bool>("confirm", _ => true).SetResult(true);
    }

    private IRenderedComponent<BotSettings> RenderAs(string role)
    {
        var auth = AddAuthorization();
        auth.SetAuthorized(role.ToLowerInvariant() + "@test");
        auth.SetRoles(role);
        return Render<BotSettings>();
    }

    [Fact]
    public void Says_so_when_aisupportchat_is_not_configured()
    {
        settings.Configured = false;

        var page = RenderAs(AdminRoles.Admin);

        page.Find("[data-testid=bot-not-configured]").Should().NotBeNull();
        settings.Calls.Should().BeEmpty();
    }

    [Fact]
    public void Lists_tenants_and_shows_the_selected_bot_with_embed_code_but_no_secret()
    {
        var page = RenderAs(AdminRoles.Operator);

        page.Find("[data-testid=empty-state]").Should().NotBeNull();
        page.FindAll("button.item")[0].Click();

        var detail = page.Find("[data-testid=bot-detail]");
        detail.TextContent.Should().Contain("Shop A");
        page.Find("[data-testid=embed-code]").TextContent.Should().Contain("data-widget-id=\"wid_shop_a\"").And.Contain("https://chat.example/widget.js");
        page.Find("[data-testid=bot-origins]").GetAttribute("value").Should().Contain("https://shop.example");
        page.Markup.Should().NotContain(FakeBotSettings.SupportKey).And.NotContain(FakeBotSettings.SigningSecret);
    }

    [Fact]
    public void Operators_see_neither_the_signing_secret_button_nor_api_key_fields()
    {
        var page = RenderAs(AdminRoles.Operator);
        page.FindAll("button.item")[0].Click();

        page.FindAll("[data-testid=bot-rotate]").Should().BeEmpty();
        page.Find("[data-testid=bot-secret-admin-only]").Should().NotBeNull();

        page.Find("[data-testid=tab-providers]").Click();
        page.FindAll("input[type=password]").Should().BeEmpty();
        page.Find("[data-testid=provider-key-admin-only]").Should().NotBeNull();
    }

    [Fact]
    public void An_admins_new_api_key_is_sent_once_and_not_kept_in_the_page()
    {
        var page = RenderAs(AdminRoles.Admin);
        page.Find("[data-testid=tab-providers]").Click();

        page.Find("[data-testid=provider-key-claude]").Change("sk-typed-SECRET");
        page.Find("[data-testid=provider-claude]").Submit();

        settings.SavedProviders.Should().ContainSingle().Which.ApiKey.Should().Be("sk-typed-SECRET");
        page.Find("[data-testid=provider-key-claude]").GetAttribute("value").Should().BeNullOrEmpty();
        page.Markup.Should().NotContain("sk-typed-SECRET");
    }

    [Fact]
    public void A_new_signing_secret_is_shown_once_until_dismissed()
    {
        var page = RenderAs(AdminRoles.Admin);
        page.FindAll("button.item")[0].Click();

        page.Find("[data-testid=bot-rotate]").Click();
        page.Find("[data-testid=signing-secret]").TextContent.Should().Contain(FakeBotSettings.SigningSecret);
        page.Find("[data-testid=signing-secret] button").Click();

        page.Markup.Should().NotContain(FakeBotSettings.SigningSecret);
    }

    [Fact]
    public void Turning_the_bot_on_and_saving_settings_go_through_the_operations()
    {
        var page = RenderAs(AdminRoles.Operator);
        page.FindAll("button.item")[1].Click();

        page.Find("[data-testid=bot-enable]").Click();
        page.Find("[data-testid=bot-message]").TextContent.Should().Contain("on");

        page.FindAll("button.item")[0].Click();
        page.Find("[data-testid=bot-cap]").Change("12.5");
        page.Find("[data-testid=bot-form]").Submit();

        settings.Calls.Should().Contain("Enable").And.Contain("Update");
        settings.LastPatch!.DailyCostCap.Should().Be(12.5m);
        settings.LastPatch.AllowedOrigins.Should().Equal("https://shop.example");
    }

    [Fact]
    public void A_failed_enable_says_aisupportchat_could_not_be_reached()
    {
        settings.EnableResult = new ChatCallResult<BotInfo>(ChatCallStatus.Unavailable, null, "unavailable");
        var page = RenderAs(AdminRoles.Operator);
        page.FindAll("button.item")[1].Click();

        page.Find("[data-testid=bot-enable]").Click();

        page.Find("[data-testid=bot-message]").ClassList.Should().Contain("error");
        page.Find("[data-testid=bot-message]").TextContent.Should().Contain("revoked");
    }

    private sealed class FakeBotSettings : IBotSettings
    {
        public const string SupportKey = "pbs_never-shown";
        public const string SigningSecret = "wss_shown-once";

        private static readonly BotInfo Bot = new(ShopA, "Shop A", true, "wid_shop_a", ["https://shop.example"], true, true, true, 5m, 30, 30,
            new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero));

        public bool Configured { get; set; } = true;

        public List<string> Calls { get; } = [];

        public List<AiProviderUpdate> SavedProviders { get; } = [];

        public BotSettingsPatch? LastPatch { get; private set; }

        public ChatCallResult<BotInfo> EnableResult { get; set; } = new(ChatCallStatus.Ok, Bot);

        public bool IsConfigured => Configured;

        public Uri? PublicUrl => new("https://chat.example/");

        private Task<ChatCallResult<T>> Ok<T>(string name, T value)
        {
            Calls.Add(name);
            return Task.FromResult(new ChatCallResult<T>(ChatCallStatus.Ok, value));
        }

        public Task<BotOverview> OverviewAsync(ClaimsPrincipal user, CancellationToken ct = default)
        {
            Calls.Add("Overview");
            return Task.FromResult(new BotOverview(
                [new BotTenantRow(ShopA, "Shop A", true, Bot), new BotTenantRow(ShopB, "Shop B", true, null)], false));
        }

        public Task<ChatCallResult<BotInfo>> EnableAsync(ClaimsPrincipal user, Guid tenantId, CancellationToken ct = default)
        {
            Calls.Add("Enable");
            return Task.FromResult(EnableResult);
        }

        public Task<ChatCallResult<BotInfo>> DisableAsync(ClaimsPrincipal user, Guid tenantId, CancellationToken ct = default) => Ok("Disable", Bot);

        public Task<ChatCallResult<BotInfo>> UpdateAsync(ClaimsPrincipal user, Guid tenantId, BotSettingsPatch patch, CancellationToken ct = default)
        {
            LastPatch = patch;
            return Ok("Update", Bot);
        }

        public Task<ChatCallResult<string>> RotateSigningSecretAsync(ClaimsPrincipal user, Guid tenantId, CancellationToken ct = default) =>
            Ok("Rotate", SigningSecret);

        public Task<ChatCallResult<IReadOnlyList<AiProviderInfo>>> ProvidersAsync(ClaimsPrincipal user, CancellationToken ct = default) =>
            Ok<IReadOnlyList<AiProviderInfo>>("Providers", [new AiProviderInfo("claude", "claude-opus-5-5", 0, true, true, 5, 25, 0.5m, 6.25m, DateTimeOffset.UnixEpoch)]);

        public Task<ChatCallResult<AiProviderInfo>> SaveProviderAsync(ClaimsPrincipal user, string provider, AiProviderUpdate update, CancellationToken ct = default)
        {
            SavedProviders.Add(update);
            return Ok("SaveProvider", new AiProviderInfo(provider, update.Model, update.Priority, update.IsEnabled, true, 5, 25, 0.5m, 6.25m, DateTimeOffset.UnixEpoch));
        }

        public Task<ChatCallResult<IReadOnlyList<PromptInfo>>> PromptsAsync(ClaimsPrincipal user, string mode, CancellationToken ct = default) =>
            Ok<IReadOnlyList<PromptInfo>>("Prompts", [new PromptInfo(mode, 1, "Be helpful.", true, "seed", DateTimeOffset.UnixEpoch)]);

        public Task<ChatCallResult<PromptInfo>> CreatePromptAsync(ClaimsPrincipal user, string mode, string text, CancellationToken ct = default) =>
            Ok("CreatePrompt", new PromptInfo(mode, 2, text, true, "me", DateTimeOffset.UnixEpoch));

        public Task<ChatCallResult<PromptInfo>> ActivatePromptAsync(ClaimsPrincipal user, string mode, int version, CancellationToken ct = default) =>
            Ok("ActivatePrompt", new PromptInfo(mode, version, "x", true, "me", DateTimeOffset.UnixEpoch));

        public Task<ChatCallResult<IReadOnlyList<ConversationInfo>>> ConversationsAsync(ClaimsPrincipal user, Guid? tenantId, CancellationToken ct = default) =>
            Ok<IReadOnlyList<ConversationInfo>>("Conversations", []);

        public Task<ChatCallResult<ConversationDetailInfo>> ConversationAsync(ClaimsPrincipal user, Guid conversationId, CancellationToken ct = default) =>
            Task.FromResult(new ChatCallResult<ConversationDetailInfo>(ChatCallStatus.NotFound, null));

        public Task<ChatCallResult<IReadOnlyList<UsageInfo>>> UsageAsync(ClaimsPrincipal user, Guid? tenantId, CancellationToken ct = default) =>
            Ok<IReadOnlyList<UsageInfo>>("Usage", [new UsageInfo("claude", 1200, 300, 0, 0.0135m)]);

        public Task<ChatCallResult<IReadOnlyList<ConfigChangeInfo>>> ChangesAsync(ClaimsPrincipal user, CancellationToken ct = default) =>
            Ok<IReadOnlyList<ConfigChangeInfo>>("Changes", []);
    }
}
