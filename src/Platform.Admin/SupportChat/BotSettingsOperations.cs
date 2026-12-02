using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Platform.Admin.Security;
using Platform.Core.Data;
using Platform.Core.Entities;
using Platform.Core.Services;

namespace Platform.Admin.SupportChat;

/// <summary>A PayBridge tenant and its bot in AiSupportChat (null when it never had one).</summary>
public sealed record BotTenantRow(Guid TenantId, string Name, bool TenantIsActive, BotInfo? Bot)
{
    public bool BotIsEnabled => Bot is { IsEnabled: true, HasSupportKey: true };
}

/// <summary>The settings page's tenant list. <see cref="Unavailable"/> is true when AiSupportChat could not be asked.</summary>
public sealed record BotOverview(IReadOnlyList<BotTenantRow> Tenants, bool Unavailable);

/// <summary>The bot settings page's operations (an interface so the page can be tested without AiSupportChat).</summary>
public interface IBotSettings
{
    bool IsConfigured { get; }

    /// <summary>Base URL that shops' pages load <c>widget.js</c> from.</summary>
    Uri? PublicUrl { get; }

    Task<BotOverview> OverviewAsync(ClaimsPrincipal user, CancellationToken ct = default);

    Task<ChatCallResult<BotInfo>> EnableAsync(ClaimsPrincipal user, Guid tenantId, CancellationToken ct = default);

    Task<ChatCallResult<BotInfo>> DisableAsync(ClaimsPrincipal user, Guid tenantId, CancellationToken ct = default);

    Task<ChatCallResult<BotInfo>> UpdateAsync(ClaimsPrincipal user, Guid tenantId, BotSettingsPatch patch, CancellationToken ct = default);

    Task<ChatCallResult<string>> RotateSigningSecretAsync(ClaimsPrincipal user, Guid tenantId, CancellationToken ct = default);

    Task<ChatCallResult<IReadOnlyList<AiProviderInfo>>> ProvidersAsync(ClaimsPrincipal user, CancellationToken ct = default);

    Task<ChatCallResult<AiProviderInfo>> SaveProviderAsync(ClaimsPrincipal user, string provider, AiProviderUpdate update, CancellationToken ct = default);

    Task<ChatCallResult<IReadOnlyList<PromptInfo>>> PromptsAsync(ClaimsPrincipal user, string mode, CancellationToken ct = default);

    Task<ChatCallResult<PromptInfo>> CreatePromptAsync(ClaimsPrincipal user, string mode, string text, CancellationToken ct = default);

    Task<ChatCallResult<PromptInfo>> ActivatePromptAsync(ClaimsPrincipal user, string mode, int version, CancellationToken ct = default);

    Task<ChatCallResult<IReadOnlyList<ConversationInfo>>> ConversationsAsync(ClaimsPrincipal user, Guid? tenantId, CancellationToken ct = default);

    Task<ChatCallResult<ConversationDetailInfo>> ConversationAsync(ClaimsPrincipal user, Guid conversationId, CancellationToken ct = default);

    Task<ChatCallResult<IReadOnlyList<UsageInfo>>> UsageAsync(ClaimsPrincipal user, Guid? tenantId, CancellationToken ct = default);

    Task<ChatCallResult<IReadOnlyList<ConfigChangeInfo>>> ChangesAsync(ClaimsPrincipal user, CancellationToken ct = default);
}

/// <summary>
/// What the "bot settings" page does. The settings live in AiSupportChat; this class checks the console role first
/// (Viewer: nothing; Operator: everything except AI API keys and the widget signing secret; Admin: everything),
/// calls AiSupportChat with the user's staff token (which checks the role again) and writes PayBridge's own audit
/// entry with secrets masked. Turning the bot on and off also issues and revokes the tenant's support key.
/// </summary>
public sealed class BotSettingsOperations(
    AiSupportChatClient chat,
    AiSupportChatOptions options,
    SupportKeyService supportKeys,
    AuditService audit,
    IDbContextFactory<AppReadOnlyDbContext> readContexts,
    ILogger<BotSettingsOperations> logger) : IBotSettings
{
    public bool IsConfigured => chat.IsConfigured;

    public Uri? PublicUrl => options.PublicUrl ?? options.BaseUrl;

    public async Task<BotOverview> OverviewAsync(ClaimsPrincipal user, CancellationToken ct = default)
    {
        AdminGuard.RequireOperate(user);
        List<(Guid Id, string Name, bool IsActive)> tenants;
        await using (var db = await readContexts.CreateDbContextAsync(ct))
        {
            tenants = (await db.Tenants.OrderBy(t => t.Name).Select(t => new { t.Id, t.Name, t.IsActive }).ToListAsync(ct))
                .Select(t => (t.Id, t.Name, t.IsActive)).ToList();
        }

        var bots = await chat.ListBotsAsync(user, ct);
        var byTenant = bots.Value?.ToDictionary(b => b.TenantId) ?? [];
        return new BotOverview(
            tenants.Select(t => new BotTenantRow(t.Id, t.Name, t.IsActive, byTenant.GetValueOrDefault(t.Id))).ToList(),
            !bots.Succeeded);
    }

    /// <summary>
    /// Turns the bot on: issues a new support key (purpose aisupportchat, which revokes the previous one) and hands it
    /// to AiSupportChat. If that fails, the new key is revoked at once, so no key is left that nobody holds. Safe to repeat.
    /// </summary>
    public async Task<ChatCallResult<BotInfo>> EnableAsync(ClaimsPrincipal user, Guid tenantId, CancellationToken ct = default)
    {
        AdminGuard.RequireOperate(user);
        var tenant = await TenantAsync(tenantId, ct);
        if (!tenant.IsActive)
        {
            throw new ArgumentException("The tenant is disabled. Enable the tenant first.", nameof(tenantId));
        }

        if (!chat.IsConfigured)
        {
            return new ChatCallResult<BotInfo>(ChatCallStatus.Unavailable, null, "not_configured");
        }

        var key = await supportKeys.IssueAsync(tenantId, SupportKeyPurpose.AiSupportChat, ct);
        ChatCallResult<BotInfo> result;
        try
        {
            result = await chat.EnableBotAsync(user, tenantId, tenant.Name, key, ct);
        }
        catch
        {
            await RollBackAsync(tenantId, key);
            throw;
        }

        if (!result.Succeeded)
        {
            await RollBackAsync(tenantId, key);
            await audit.WriteAsync(AdminGuard.UserName(user), "Bot.EnableFailed", "Tenant", tenantId.ToString(), null,
                new Dictionary<string, object?> { ["Reason"] = result.Code ?? result.Status.ToString(), ["SupportKeyRevoked"] = true }, CancellationToken.None);
            return result;
        }

        await audit.WriteAsync(AdminGuard.UserName(user), "Bot.Enable", "Tenant", tenantId.ToString(), null,
            new Dictionary<string, object?> { ["IsEnabled"] = true, ["WidgetId"] = result.Value!.WidgetId, ["SupportApiKey"] = key }, ct);
        return result;
    }

    /// <summary>
    /// Turns the bot off: tells AiSupportChat, then revokes the support key, which happens even when AiSupportChat
    /// cannot be reached (it then fails closed with 401 from PayBridge). Safe to repeat; the result says whether
    /// AiSupportChat acknowledged, so the page can ask to press again.
    /// </summary>
    public async Task<ChatCallResult<BotInfo>> DisableAsync(ClaimsPrincipal user, Guid tenantId, CancellationToken ct = default)
    {
        AdminGuard.RequireOperate(user);
        _ = await TenantAsync(tenantId, ct);
        var result = await chat.DisableBotAsync(user, tenantId, ct);
        var revoked = await supportKeys.RevokeAsync(tenantId, SupportKeyPurpose.AiSupportChat, CancellationToken.None);
        var acknowledged = result.Succeeded || result.Status == ChatCallStatus.NotFound;
        await audit.WriteAsync(AdminGuard.UserName(user), "Bot.Disable", "Tenant", tenantId.ToString(), null,
            new Dictionary<string, object?> { ["IsEnabled"] = false, ["AiSupportChatAcknowledged"] = acknowledged, ["SupportKeyRevoked"] = revoked },
            CancellationToken.None);
        return result.Status == ChatCallStatus.NotFound ? new ChatCallResult<BotInfo>(ChatCallStatus.Ok, null) : result;
    }

    public async Task<ChatCallResult<BotInfo>> UpdateAsync(ClaimsPrincipal user, Guid tenantId, BotSettingsPatch patch, CancellationToken ct = default)
    {
        AdminGuard.RequireOperate(user);
        ArgumentNullException.ThrowIfNull(patch);
        var result = await chat.UpdateBotAsync(user, tenantId, patch, ct);
        if (result.Succeeded)
        {
            await audit.WriteAsync(AdminGuard.UserName(user), "Bot.Update", "Tenant", tenantId.ToString(), null,
                new Dictionary<string, object?>
                {
                    ["AllowedOrigins"] = patch.AllowedOrigins is null ? null : string.Join(' ', patch.AllowedOrigins),
                    ["AllowFallbackForm"] = patch.AllowFallbackForm,
                    ["DailyCostCap"] = patch.DailyCostCap,
                    ["MaxMessagesPerConversation"] = patch.MaxMessagesPerConversation,
                    ["RetentionDays"] = patch.RetentionDays,
                }, ct);
        }

        return result;
    }

    /// <summary>Admin only. The new signing secret is returned this once for the page to show.</summary>
    public async Task<ChatCallResult<string>> RotateSigningSecretAsync(ClaimsPrincipal user, Guid tenantId, CancellationToken ct = default)
    {
        AdminGuard.RequireAdminister(user);
        var result = await chat.RotateSigningSecretAsync(user, tenantId, ct);
        if (result.Succeeded)
        {
            await audit.WriteAsync(AdminGuard.UserName(user), "Bot.RotateSigningSecret", "Tenant", tenantId.ToString(),
                new Dictionary<string, object?> { ["SigningSecret"] = "(previous)" },
                new Dictionary<string, object?> { ["SigningSecret"] = result.Value }, ct);
        }

        return result;
    }

    public async Task<ChatCallResult<IReadOnlyList<AiProviderInfo>>> ProvidersAsync(ClaimsPrincipal user, CancellationToken ct = default)
    {
        AdminGuard.RequireOperate(user);
        return await chat.ListProvidersAsync(user, ct);
    }

    /// <summary>Operators may change model, order, prices and on/off; a new API key needs Admin.</summary>
    public async Task<ChatCallResult<AiProviderInfo>> SaveProviderAsync(ClaimsPrincipal user, string provider, AiProviderUpdate update, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        if (string.IsNullOrEmpty(update.ApiKey))
        {
            AdminGuard.RequireOperate(user);
            update = update with { ApiKey = null };
        }
        else
        {
            AdminGuard.RequireAdminister(user);
        }

        var result = await chat.UpsertProviderAsync(user, provider, update, ct);
        if (result.Succeeded)
        {
            await audit.WriteAsync(AdminGuard.UserName(user), "Bot.Provider", "AiProvider", provider, null,
                new Dictionary<string, object?>
                {
                    ["Model"] = update.Model,
                    ["Priority"] = update.Priority,
                    ["IsEnabled"] = update.IsEnabled,
                    ["InputPricePerMTok"] = update.InputPricePerMTok,
                    ["OutputPricePerMTok"] = update.OutputPricePerMTok,
                    ["ApiKey"] = update.ApiKey,
                }, ct);
        }

        return result;
    }

    public async Task<ChatCallResult<IReadOnlyList<PromptInfo>>> PromptsAsync(ClaimsPrincipal user, string mode, CancellationToken ct = default)
    {
        AdminGuard.RequireOperate(user);
        return await chat.ListPromptsAsync(user, mode, ct);
    }

    public async Task<ChatCallResult<PromptInfo>> CreatePromptAsync(ClaimsPrincipal user, string mode, string text, CancellationToken ct = default)
    {
        AdminGuard.RequireOperate(user);
        var result = await chat.CreatePromptAsync(user, mode, text, activate: true, ct);
        if (result.Succeeded)
        {
            await audit.WriteAsync(AdminGuard.UserName(user), "Bot.Prompt.Create", "AiPrompt", mode, null,
                new Dictionary<string, object?> { ["Version"] = result.Value!.Version, ["Length"] = text.Length }, ct);
        }

        return result;
    }

    public async Task<ChatCallResult<PromptInfo>> ActivatePromptAsync(ClaimsPrincipal user, string mode, int version, CancellationToken ct = default)
    {
        AdminGuard.RequireOperate(user);
        var result = await chat.ActivatePromptAsync(user, mode, version, ct);
        if (result.Succeeded)
        {
            await audit.WriteAsync(AdminGuard.UserName(user), "Bot.Prompt.Activate", "AiPrompt", mode, null,
                new Dictionary<string, object?> { ["Version"] = version }, ct);
        }

        return result;
    }

    public async Task<ChatCallResult<IReadOnlyList<ConversationInfo>>> ConversationsAsync(ClaimsPrincipal user, Guid? tenantId, CancellationToken ct = default)
    {
        AdminGuard.RequireOperate(user);
        return await chat.ListConversationsAsync(user, tenantId, null, null, 50, ct);
    }

    public async Task<ChatCallResult<ConversationDetailInfo>> ConversationAsync(ClaimsPrincipal user, Guid conversationId, CancellationToken ct = default)
    {
        AdminGuard.RequireOperate(user);
        return await chat.GetConversationAsync(user, conversationId, ct);
    }

    public async Task<ChatCallResult<IReadOnlyList<UsageInfo>>> UsageAsync(ClaimsPrincipal user, Guid? tenantId, CancellationToken ct = default)
    {
        AdminGuard.RequireOperate(user);
        return await chat.UsageAsync(user, tenantId, ct);
    }

    public async Task<ChatCallResult<IReadOnlyList<ConfigChangeInfo>>> ChangesAsync(ClaimsPrincipal user, CancellationToken ct = default)
    {
        AdminGuard.RequireOperate(user);
        return await chat.ListChangesAsync(user, 50, ct);
    }

    private async Task<(string Name, bool IsActive)> TenantAsync(Guid tenantId, CancellationToken ct)
    {
        await using var db = await readContexts.CreateDbContextAsync(ct);
        var tenant = await db.Tenants.Where(t => t.Id == tenantId).Select(t => new { t.Name, t.IsActive }).SingleOrDefaultAsync(ct)
            ?? throw new ArgumentException("Unknown tenant.", nameof(tenantId));
        return (tenant.Name, tenant.IsActive);
    }

    /// <summary>Revokes exactly the key just issued, even if the request was cancelled.</summary>
    private async Task RollBackAsync(Guid tenantId, string key)
    {
        try
        {
            await supportKeys.RevokeAsync(tenantId, SupportKeyPurpose.AiSupportChat, CancellationToken.None, key);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not revoke the support key of tenant {TenantId} after a failed enable.", tenantId);
            throw;
        }
    }
}
