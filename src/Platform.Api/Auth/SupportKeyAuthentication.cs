using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Platform.Core.Services;

namespace Platform.Api.Auth;

public static class SupportKeyDefaults
{
    public const string Scheme = "SupportKey";
    public const string Policy = "Support";
    public const string KeyTypeClaim = "key_type";
    public const string KeyType = "support";
    public const string PurposeClaim = "key_purpose";
}

/// <summary>
/// Resolves a read-only support key (pbs_..., sent in <c>X-Api-Key</c>) to its tenant. Tenant API keys are
/// not accepted here, and support keys are not accepted by the default scheme used for <c>/v1</c>.
/// </summary>
public sealed class SupportKeyAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    SupportKeyService keys)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(ApiKeyDefaults.HeaderName, out var values) || string.IsNullOrWhiteSpace(values.ToString()))
        {
            return AuthenticateResult.NoResult();
        }

        var owner = await keys.FindActiveAsync(values.ToString(), Context.RequestAborted);
        if (owner is null)
        {
            return AuthenticateResult.Fail("Invalid support key.");
        }

        var identity = new ClaimsIdentity(
            [
                new Claim(ApiKeyDefaults.TenantIdClaim, owner.TenantId.ToString()),
                new Claim(ClaimTypes.Name, owner.TenantName),
                new Claim(SupportKeyDefaults.KeyTypeClaim, SupportKeyDefaults.KeyType),
                new Claim(SupportKeyDefaults.PurposeClaim, owner.Purpose.ToString()),
            ],
            SupportKeyDefaults.Scheme);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SupportKeyDefaults.Scheme));
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        await Results.Problem(
                statusCode: StatusCodes.Status401Unauthorized,
                title: "Unauthorized",
                detail: $"A valid support key in the {ApiKeyDefaults.HeaderName} header is required.")
            .ExecuteAsync(Context);
    }
}
