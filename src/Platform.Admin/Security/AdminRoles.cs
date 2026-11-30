using System.Security.Claims;

namespace Platform.Admin.Security;

/// <summary>
/// Viewer reads everything; Operator also edits provider configuration and toggles; Admin also manages
/// tenants and API keys. Pages hide buttons, but every operation re-checks the role on the server.
/// </summary>
public static class AdminRoles
{
    public const string Admin = "Admin";
    public const string Operator = "Operator";
    public const string Viewer = "Viewer";

    public static readonly string[] All = [Admin, Operator, Viewer];

    public const string CanView = "CanView";
    public const string CanOperate = "CanOperate";
    public const string CanAdminister = "CanAdminister";

    public static bool MayView(this ClaimsPrincipal user) => user.IsInAnyRole(Admin, Operator, Viewer);

    public static bool MayOperate(this ClaimsPrincipal user) => user.IsInAnyRole(Admin, Operator);

    public static bool MayAdminister(this ClaimsPrincipal user) => user.IsInAnyRole(Admin);

    private static bool IsInAnyRole(this ClaimsPrincipal user, params string[] roles)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.Identity?.IsAuthenticated == true && roles.Any(user.IsInRole);
    }
}

/// <summary>Server-side guard used at the top of every admin operation, before any data access.</summary>
public static class AdminGuard
{
    public static void RequireView(ClaimsPrincipal user) => Require(user.MayView(), "view");

    public static void RequireOperate(ClaimsPrincipal user) => Require(user.MayOperate(), "change configuration");

    public static void RequireAdminister(ClaimsPrincipal user) => Require(user.MayAdminister(), "manage tenants");

    public static string UserName(ClaimsPrincipal user) => user?.Identity?.Name ?? "unknown";

    private static void Require(bool allowed, string action)
    {
        if (!allowed)
        {
            throw new UnauthorizedAccessException($"Your role is not allowed to {action}.");
        }
    }
}
