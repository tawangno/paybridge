using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Platform.Core.Services;

namespace Platform.Api.Auth;

public static class ApiKeyDefaults
{
    public const string Scheme = "ApiKey";
    public const string HeaderName = "X-Api-Key";
    public const string TenantIdClaim = "tenant_id";
}

/// <summary>
/// Resolves the tenant from <c>X-Api-Key</c> (hash lookup). This is the only source of tenant scope:
/// request bodies never carry a tenant id.
/// </summary>
public sealed class ApiKeyAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    TenantService tenants)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(ApiKeyDefaults.HeaderName, out var values) || string.IsNullOrWhiteSpace(values.ToString()))
        {
            return AuthenticateResult.NoResult();
        }

        if (values.ToString().StartsWith(ApiKeys.SupportPrefix, StringComparison.Ordinal))
        {
            return AuthenticateResult.Fail("Support keys are read-only and only valid for /support.");
        }

        var tenant = await tenants.FindActiveByApiKeyAsync(values.ToString(), Context.RequestAborted);
        if (tenant is null)
        {
            return AuthenticateResult.Fail("Invalid API key.");
        }

        var identity = new ClaimsIdentity(
            [new Claim(ApiKeyDefaults.TenantIdClaim, tenant.TenantId.ToString()), new Claim(ClaimTypes.Name, tenant.Name)],
            ApiKeyDefaults.Scheme);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), ApiKeyDefaults.Scheme));
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        await Results.Problem(
                statusCode: StatusCodes.Status401Unauthorized,
                title: "Unauthorized",
                detail: $"A valid {ApiKeyDefaults.HeaderName} header is required.")
            .ExecuteAsync(Context);
    }
}

public static class TenantClaims
{
    public static Guid GetTenantId(this ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return Guid.Parse(user.FindFirstValue(ApiKeyDefaults.TenantIdClaim)
            ?? throw new InvalidOperationException("Request is not authenticated with an API key."));
    }
}
