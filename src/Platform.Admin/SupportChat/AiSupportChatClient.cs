using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Platform.Admin.SupportChat;

public enum ChatCallStatus
{
    Ok,

    /// <summary>AiSupportChat is not configured, not reachable, timed out or failed (5xx).</summary>
    Unavailable,
    Unauthorized,
    Forbidden,
    NotFound,
    Invalid,
    Conflict,
    RateLimited,
}

public sealed record ChatCallResult<T>(ChatCallStatus Status, T? Value, string? Code = null, string? Message = null)
{
    public bool Succeeded => Status == ChatCallStatus.Ok;
}

/// <summary>One piece of a streamed answer.</summary>
public abstract record ChatStreamEvent
{
    private ChatStreamEvent()
    {
    }

    public sealed record Delta(string Text) : ChatStreamEvent;

    public sealed record ToolUsed(string Name) : ChatStreamEvent;

    public sealed record Done(string Status, string? Provider) : ChatStreamEvent;

    /// <summary>The turn was refused before it started (or the service failed); nothing more follows.</summary>
    public sealed record Failed(ChatCallStatus Status, string? Code, string? Message) : ChatStreamEvent;
}

public sealed record ChatTenant(Guid TenantId, string TenantName);

public sealed record ConversationInfo(
    Guid Id,
    Guid TenantId,
    string Mode,
    string StartedBy,
    string StartedByName,
    string StarterRole,
    string? LastProvider,
    int UserMessageCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastActivityAt);

public sealed record MessageInfo(int Sequence, string Kind, string Text, string? Provider, DateTimeOffset CreatedAt);

public sealed record ConversationDetailInfo(ConversationInfo Summary, IReadOnlyList<MessageInfo> Messages);

/// <summary>A bot as AiSupportChat reports it: never a secret, only whether one is set.</summary>
public sealed record BotInfo(
    Guid TenantId,
    string TenantName,
    bool IsEnabled,
    string WidgetId,
    IReadOnlyList<string> AllowedOrigins,
    bool HasSupportKey,
    bool HasSigningSecret,
    bool AllowFallbackForm,
    decimal DailyCostCap,
    int MaxMessagesPerConversation,
    int RetentionDays,
    DateTimeOffset UpdatedAt);

/// <summary>Only the fields that are set are changed.</summary>
public sealed record BotSettingsPatch(
    IReadOnlyList<string>? AllowedOrigins = null,
    bool? AllowFallbackForm = null,
    decimal? DailyCostCap = null,
    int? MaxMessagesPerConversation = null,
    int? RetentionDays = null);

public sealed record AiProviderInfo(
    string Provider,
    string Model,
    int Priority,
    bool IsEnabled,
    bool HasApiKey,
    decimal InputPricePerMTok,
    decimal OutputPricePerMTok,
    decimal CacheReadPricePerMTok,
    decimal CacheWritePricePerMTok,
    DateTimeOffset UpdatedAt);

/// <summary><see cref="ApiKey"/> null keeps the stored key.</summary>
public sealed record AiProviderUpdate(
    string Model,
    int Priority,
    bool IsEnabled,
    decimal InputPricePerMTok,
    decimal OutputPricePerMTok,
    decimal CacheReadPricePerMTok,
    decimal CacheWritePricePerMTok,
    string? ApiKey = null)
{
    public override string ToString() => $"AiProviderUpdate {{ Model = {Model}, Priority = {Priority}, ApiKey = {(ApiKey is null ? "unchanged" : "***")} }}";
}

public sealed record PromptInfo(string Mode, int Version, string Text, bool IsActive, string CreatedBy, DateTimeOffset CreatedAt);

public sealed record ConfigChangeInfo(
    string Entity,
    string EntityKey,
    string Action,
    string ChangedBy,
    string ChangedByName,
    string Role,
    string? BeforeJson,
    string? AfterJson,
    DateTimeOffset ChangedAt);

public sealed record UsageInfo(string Provider, long InputTokens, long OutputTokens, long CacheReadTokens, decimal Cost);

/// <summary>
/// Calls AiSupportChat from the Admin server (the browser never talks to it, so the console's CSP stays as strict as
/// before). Every call carries a fresh staff token for the signed-in user. Failures come back as a status rather
/// than an exception, so a broken or missing AiSupportChat only disables the chat and the bot settings page.
/// </summary>
public sealed class AiSupportChatClient(HttpClient http, AiSupportChatOptions options, StaffTokenIssuer tokens, ILogger<AiSupportChatClient> logger)
{
    public const string HttpClientName = "aisupportchat";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public bool IsConfigured => options.IsConfigured;

    // Staff chat --------------------------------------------------------------------------------------------------

    public Task<ChatCallResult<IReadOnlyList<ChatTenant>>> ListChatTenantsAsync(ClaimsPrincipal user, CancellationToken ct) =>
        SendAsync<IReadOnlyList<ChatTenant>>(user, null, HttpMethod.Get, "staff/v1/tenants", null, ct);

    public async Task<ChatCallResult<Guid>> OpenConversationAsync(ClaimsPrincipal user, Guid tenantId, CancellationToken ct)
    {
        var result = await SendAsync<JsonElement>(user, tenantId, HttpMethod.Post, "staff/v1/conversations", null, ct);
        return result.Succeeded && result.Value.TryGetProperty("conversationId", out var id) && id.TryGetGuid(out var conversationId)
            ? new ChatCallResult<Guid>(ChatCallStatus.Ok, conversationId)
            : new ChatCallResult<Guid>(result.Succeeded ? ChatCallStatus.Unavailable : result.Status, default, result.Code, result.Message);
    }

    public Task<ChatCallResult<IReadOnlyList<ConversationInfo>>> ListConversationsAsync(
        ClaimsPrincipal user, Guid? tenantId, string? mode, DateTimeOffset? before, int pageSize, CancellationToken ct)
    {
        var query = new List<string> { $"pageSize={Math.Clamp(pageSize, 1, 100)}" };
        if (tenantId is { } tenant)
        {
            query.Add($"tenantId={tenant}");
        }

        if (!string.IsNullOrEmpty(mode))
        {
            query.Add("mode=" + Uri.EscapeDataString(mode));
        }

        if (before is { } b)
        {
            query.Add("before=" + Uri.EscapeDataString(b.ToString("O", System.Globalization.CultureInfo.InvariantCulture)));
        }

        return SendAsync<IReadOnlyList<ConversationInfo>>(user, null, HttpMethod.Get, "staff/v1/conversations?" + string.Join('&', query), null, ct);
    }

    public Task<ChatCallResult<ConversationDetailInfo>> GetConversationAsync(ClaimsPrincipal user, Guid conversationId, CancellationToken ct) =>
        SendAsync<ConversationDetailInfo>(user, null, HttpMethod.Get, $"staff/v1/conversations/{conversationId}", null, ct);

    /// <summary>Sends a message and yields the answer as it streams. Ends with <see cref="ChatStreamEvent.Done"/> or <see cref="ChatStreamEvent.Failed"/>.</summary>
    public async IAsyncEnumerable<ChatStreamEvent> SendMessageAsync(
        ClaimsPrincipal user, Guid conversationId, string text, [EnumeratorCancellation] CancellationToken ct)
    {
        if (!options.IsConfigured)
        {
            yield return new ChatStreamEvent.Failed(ChatCallStatus.Unavailable, "not_configured", null);
            yield break;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(options.StreamTimeout);
        HttpResponseMessage? response = null;
        ChatStreamEvent? failure = null;
        try
        {
            using var request = Request(user, null, HttpMethod.Post, $"staff/v1/conversations/{conversationId}/messages", new { text });
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                var (status, code, message) = await FailureAsync(response, timeout.Token);
                failure = new ChatStreamEvent.Failed(status, code, message);
            }
        }
        catch (Exception ex) when (IsTransport(ex, ct))
        {
            logger.LogWarning("AiSupportChat is unavailable ({Error}).", ex.GetType().Name);
            failure = new ChatStreamEvent.Failed(ChatCallStatus.Unavailable, "unavailable", null);
        }

        if (failure is not null)
        {
            response?.Dispose();
            yield return failure;
            yield break;
        }

        using (response)
        {
            var reader = new SseReader(await response!.Content.ReadAsStreamAsync(timeout.Token));
            var finished = false;
            while (true)
            {
                (string Name, string Data)? next;
                try
                {
                    next = await reader.NextAsync(timeout.Token);
                }
                catch (Exception ex) when (IsTransport(ex, ct))
                {
                    logger.LogWarning("The AiSupportChat stream broke off ({Error}).", ex.GetType().Name);
                    next = null;
                }

                if (next is not { } item)
                {
                    break;
                }

                var e = Parse(item.Name, item.Data);
                if (e is null)
                {
                    continue;
                }

                finished |= e is ChatStreamEvent.Done;
                yield return e;
            }

            if (!finished)
            {
                yield return new ChatStreamEvent.Failed(ChatCallStatus.Unavailable, "stream_ended", null);
            }
        }
    }

    // Bot settings ------------------------------------------------------------------------------------------------

    public Task<ChatCallResult<IReadOnlyList<BotInfo>>> ListBotsAsync(ClaimsPrincipal user, CancellationToken ct) =>
        SendAsync<IReadOnlyList<BotInfo>>(user, null, HttpMethod.Get, "config/v1/bots", null, ct);

    public Task<ChatCallResult<BotInfo>> EnableBotAsync(ClaimsPrincipal user, Guid tenantId, string tenantName, string supportKey, CancellationToken ct) =>
        SendAsync<BotInfo>(user, tenantId, HttpMethod.Put, $"config/v1/bots/{tenantId}/enable", new { tenantName, supportKey }, ct);

    public Task<ChatCallResult<BotInfo>> DisableBotAsync(ClaimsPrincipal user, Guid tenantId, CancellationToken ct) =>
        SendAsync<BotInfo>(user, tenantId, HttpMethod.Post, $"config/v1/bots/{tenantId}/disable", null, ct);

    public Task<ChatCallResult<BotInfo>> UpdateBotAsync(ClaimsPrincipal user, Guid tenantId, BotSettingsPatch patch, CancellationToken ct) =>
        SendAsync<BotInfo>(user, tenantId, HttpMethod.Patch, $"config/v1/bots/{tenantId}", patch, ct);

    public async Task<ChatCallResult<string>> RotateSigningSecretAsync(ClaimsPrincipal user, Guid tenantId, CancellationToken ct)
    {
        var result = await SendAsync<JsonElement>(user, tenantId, HttpMethod.Post, $"config/v1/bots/{tenantId}/signing-secret", null, ct);
        return result.Succeeded && result.Value.TryGetProperty("signingSecret", out var secret) && secret.GetString() is { Length: > 0 } value
            ? new ChatCallResult<string>(ChatCallStatus.Ok, value)
            : new ChatCallResult<string>(result.Succeeded ? ChatCallStatus.Unavailable : result.Status, null, result.Code, result.Message);
    }

    public Task<ChatCallResult<IReadOnlyList<AiProviderInfo>>> ListProvidersAsync(ClaimsPrincipal user, CancellationToken ct) =>
        SendAsync<IReadOnlyList<AiProviderInfo>>(user, null, HttpMethod.Get, "config/v1/providers", null, ct);

    public Task<ChatCallResult<AiProviderInfo>> UpsertProviderAsync(ClaimsPrincipal user, string provider, AiProviderUpdate update, CancellationToken ct) =>
        SendAsync<AiProviderInfo>(user, null, HttpMethod.Put, "config/v1/providers/" + Uri.EscapeDataString(provider), update, ct);

    public Task<ChatCallResult<IReadOnlyList<PromptInfo>>> ListPromptsAsync(ClaimsPrincipal user, string mode, CancellationToken ct) =>
        SendAsync<IReadOnlyList<PromptInfo>>(user, null, HttpMethod.Get, "config/v1/prompts/" + Uri.EscapeDataString(mode), null, ct);

    public Task<ChatCallResult<PromptInfo>> CreatePromptAsync(ClaimsPrincipal user, string mode, string text, bool activate, CancellationToken ct) =>
        SendAsync<PromptInfo>(user, null, HttpMethod.Post, "config/v1/prompts/" + Uri.EscapeDataString(mode), new { text, activate }, ct);

    public Task<ChatCallResult<PromptInfo>> ActivatePromptAsync(ClaimsPrincipal user, string mode, int version, CancellationToken ct) =>
        SendAsync<PromptInfo>(user, null, HttpMethod.Post, $"config/v1/prompts/{Uri.EscapeDataString(mode)}/{version}/activate", null, ct);

    public Task<ChatCallResult<IReadOnlyList<ConfigChangeInfo>>> ListChangesAsync(ClaimsPrincipal user, int take, CancellationToken ct) =>
        SendAsync<IReadOnlyList<ConfigChangeInfo>>(user, null, HttpMethod.Get, $"config/v1/changes?take={Math.Clamp(take, 1, 200)}", null, ct);

    public Task<ChatCallResult<IReadOnlyList<UsageInfo>>> UsageAsync(ClaimsPrincipal user, Guid? tenantId, CancellationToken ct) =>
        SendAsync<IReadOnlyList<UsageInfo>>(user, null, HttpMethod.Get, "config/v1/usage" + (tenantId is { } t ? $"?tenantId={t}" : ""), null, ct);

    // Plumbing ----------------------------------------------------------------------------------------------------

    private async Task<ChatCallResult<T>> SendAsync<T>(ClaimsPrincipal user, Guid? tenantId, HttpMethod method, string path, object? body, CancellationToken ct)
    {
        if (!options.IsConfigured)
        {
            return new ChatCallResult<T>(ChatCallStatus.Unavailable, default, "not_configured");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(options.Timeout);
        try
        {
            using var request = Request(user, tenantId, method, path, body);
            using var response = await http.SendAsync(request, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                var (status, code, message) = await FailureAsync(response, timeout.Token);
                return new ChatCallResult<T>(status, default, code, message);
            }

            var value = await response.Content.ReadFromJsonAsync<T>(Json, timeout.Token);
            return value is null
                ? new ChatCallResult<T>(ChatCallStatus.Unavailable, default, "empty_response")
                : new ChatCallResult<T>(ChatCallStatus.Ok, value);
        }
        catch (Exception ex) when (IsTransport(ex, ct) || ex is JsonException)
        {
            logger.LogWarning("AiSupportChat call {Method} {Path} failed ({Error}).", method, path.Split('?')[0], ex.GetType().Name);
            return new ChatCallResult<T>(ChatCallStatus.Unavailable, default, "unavailable");
        }
    }

    private HttpRequestMessage Request(ClaimsPrincipal user, Guid? tenantId, HttpMethod method, string path, object? body)
    {
        var root = options.BaseUrl!.AbsoluteUri.EndsWith('/') ? options.BaseUrl : new Uri(options.BaseUrl.AbsoluteUri + "/");
        var request = new HttpRequestMessage(method, new Uri(root, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.Issue(user, tenantId));
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, body.GetType(), options: Json);
        }

        return request;
    }

    /// <summary>Network errors and timeouts, but not the caller's own cancellation.</summary>
    private static bool IsTransport(Exception ex, CancellationToken callerToken) =>
        ex is HttpRequestException or IOException || (ex is OperationCanceledException && !callerToken.IsCancellationRequested);

    private static async Task<(ChatCallStatus Status, string? Code, string? Message)> FailureAsync(HttpResponseMessage response, CancellationToken ct)
    {
        string? code = null;
        string? message = null;
        try
        {
            if (response.Content.Headers.ContentType?.MediaType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true)
            {
                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                code = doc.RootElement.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
                message = doc.RootElement.TryGetProperty("detail", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
            }
        }
        catch (JsonException)
        {
        }

        var status = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => ChatCallStatus.Unauthorized,
            HttpStatusCode.Forbidden => ChatCallStatus.Forbidden,
            HttpStatusCode.NotFound => ChatCallStatus.NotFound,
            HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity => ChatCallStatus.Invalid,
            HttpStatusCode.Conflict => ChatCallStatus.Conflict,
            HttpStatusCode.TooManyRequests => ChatCallStatus.RateLimited,
            _ => ChatCallStatus.Unavailable,
        };
        return (status, code, message);
    }

    private static ChatStreamEvent? Parse(string name, string data)
    {
        try
        {
            using var doc = JsonDocument.Parse(data);
            var root = doc.RootElement;
            return name switch
            {
                "delta" => new ChatStreamEvent.Delta(root.GetProperty("text").GetString() ?? string.Empty),
                "tool" => new ChatStreamEvent.ToolUsed(root.GetProperty("name").GetString() ?? string.Empty),
                "done" => new ChatStreamEvent.Done(root.GetProperty("status").GetString() ?? string.Empty,
                    root.TryGetProperty("provider", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null),
                _ => null,
            };
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Minimal reader for <c>text/event-stream</c>: <c>event:</c> and <c>data:</c> lines, blank line ends an event.</summary>
    private sealed class SseReader(Stream stream)
    {
        private readonly StreamReader reader = new(stream);

        public async Task<(string Name, string Data)?> NextAsync(CancellationToken ct)
        {
            string? name = null;
            var data = new List<string>();
            while (await reader.ReadLineAsync(ct) is { } line)
            {
                if (line.Length == 0)
                {
                    if (name is not null || data.Count > 0)
                    {
                        return (name ?? "message", string.Join('\n', data));
                    }

                    continue;
                }

                if (line.StartsWith("event:", StringComparison.Ordinal))
                {
                    name = line[6..].Trim();
                }
                else if (line.StartsWith("data:", StringComparison.Ordinal))
                {
                    data.Add(line[5..].TrimStart());
                }
            }

            return name is not null || data.Count > 0 ? (name ?? "message", string.Join('\n', data)) : null;
        }
    }
}
