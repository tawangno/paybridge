using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Platform.Admin.Security;

namespace Platform.Admin.SupportChat;

/// <summary>
/// Where AiSupportChat runs and the secret shared with it for staff tokens. Both come from user-secrets or the
/// environment (<c>AiSupportChat__BaseUrl</c>, <c>AiSupportChat__StaffTokenSecret</c>); without them the chat
/// window and the bot settings page say the assistant is not available, and the rest of the console works as usual.
/// </summary>
public sealed class AiSupportChatOptions
{
    public const string SectionName = "AiSupportChat";

    /// <summary>The shared secret must be at least this many bytes (AiSupportChat refuses shorter ones).</summary>
    public const int MinSecretBytes = 32;

    /// <summary>Where this server calls AiSupportChat (may be an internal address).</summary>
    public Uri? BaseUrl { get; set; }

    /// <summary>Where shops' browsers load <c>widget.js</c> from, for the embed code; defaults to <see cref="BaseUrl"/>.</summary>
    public Uri? PublicUrl { get; set; }

    public string? StaffTokenSecret { get; set; }

    /// <summary>Timeout for ordinary calls. A streamed answer may take longer and is limited by <see cref="StreamTimeout"/>.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(15);

    public TimeSpan StreamTimeout { get; set; } = TimeSpan.FromMinutes(3);

    public bool IsConfigured =>
        BaseUrl is { IsAbsoluteUri: true } && Encoding.UTF8.GetByteCount(StaffTokenSecret ?? string.Empty) >= MinSecretBytes;

    public override string ToString() => $"AiSupportChatOptions {{ BaseUrl = {BaseUrl}, StaffTokenSecret = *** }}";
}

/// <summary>
/// Issues the signed staff token sent with every call to AiSupportChat (a new one per call, 5 minutes, single use):
/// <c>base64url(json) "." base64url(HMAC-SHA256(secret, first part))</c> with the staff member's id, name, role,
/// the tenant in question (if any) and a random <c>jti</c>. The role comes from the signed-in user, never from input.
/// </summary>
public sealed class StaffTokenIssuer(AiSupportChatOptions options, TimeProvider clock)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    public string Issue(ClaimsPrincipal user, Guid? tenantId)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (!options.IsConfigured)
        {
            throw new InvalidOperationException("AiSupportChat is not configured.");
        }

        var role = RoleOf(user) ?? throw new UnauthorizedAccessException("Only signed-in staff can use the support chat.");
        var name = AdminGuard.UserName(user);
        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        var payload = new Dictionary<string, object>
        {
            ["sub"] = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? name,
            ["name"] = name,
            ["role"] = role,
            ["jti"] = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)),
            ["iat"] = now,
            ["exp"] = now + (long)Lifetime.TotalSeconds,
        };
        if (tenantId is { } tenant)
        {
            payload["tenant"] = tenant.ToString();
        }

        var body = Base64Url(JsonSerializer.SerializeToUtf8Bytes(payload));
        var signature = HMACSHA256.HashData(Encoding.UTF8.GetBytes(options.StaffTokenSecret!), Encoding.ASCII.GetBytes(body));
        return body + "." + Base64Url(signature);
    }

    /// <summary>The user's highest console role, which is what AiSupportChat applies.</summary>
    public static string? RoleOf(ClaimsPrincipal user) =>
        user.MayAdminister() ? AdminRoles.Admin
        : user.MayOperate() ? AdminRoles.Operator
        : user.MayView() ? AdminRoles.Viewer
        : null;

    private static string Base64Url(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
