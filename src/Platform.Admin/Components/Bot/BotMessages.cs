using Microsoft.Extensions.Localization;
using Platform.Admin.SupportChat;

namespace Platform.Admin.Components.Bot;

/// <summary>Turns a failed AiSupportChat call into a message for the settings page.</summary>
public static class BotMessages
{
    public static string Describe<T>(IStringLocalizer localizer, ChatCallResult<T> result)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(result);
        return result.Status switch
        {
            ChatCallStatus.Ok => string.Empty,
            ChatCallStatus.Forbidden or ChatCallStatus.Unauthorized => localizer["Bot.Error.Denied"],
            ChatCallStatus.NotFound => localizer["Bot.Error.NotFound"],

            // Validation messages come from AiSupportChat in English; they explain which value is out of range.
            ChatCallStatus.Invalid => localizer["Bot.Error.Invalid", result.Message ?? string.Empty],
            ChatCallStatus.RateLimited => localizer["Chat.Error.RateLimited"],
            _ => localizer["Bot.Error.Unavailable"],
        };
    }

    /// <summary>The code a shop's server runs to sign a customer token (shown on the page, with this bot's widget id).</summary>
    public static string TokenSample(string widgetId) =>
        $$"""
        // On the shop's SERVER only (never in the browser). signingSecret comes from your server's secret store.
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var payload = new
        {
            wid = "{{widgetId}}",
            refs = new[] { "ORDER-1001" },          // payments this customer may ask about (1-20)
            cid = "customer-42",                     // optional, your own non-personal customer id
            jti = Guid.NewGuid().ToString("N"),      // single use
            iat = now,
            exp = now + 600,                          // at most 15 minutes
        };
        static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var body = B64(JsonSerializer.SerializeToUtf8Bytes(payload));
        var token = body + "." + B64(HMACSHA256.HashData(Encoding.UTF8.GetBytes(signingSecret), Encoding.ASCII.GetBytes(body)));
        """;

    public static string EmbedCode(Uri? publicUrl, string widgetId)
    {
        var root = publicUrl?.AbsoluteUri.TrimEnd('/') ?? "https://aisupportchat.example";
        return $$"""
            <script src="{{root}}/widget.js" data-widget-id="{{widgetId}}" defer></script>
            <!-- then, with a token made on your server: AiSupportChat.init({ token }) -->
            """;
    }
}
