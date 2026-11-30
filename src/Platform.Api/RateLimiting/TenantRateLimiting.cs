using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Platform.Api.Auth;

namespace Platform.Api.RateLimiting;

/// <summary>Section <c>RateLimiting</c>: requests per API key (= per tenant) per window.</summary>
public sealed class TenantRateLimitOptions
{
    public int PermitLimit { get; set; } = 600;

    public TimeSpan Window { get; set; } = TimeSpan.FromMinutes(1);
}

/// <summary>
/// Fixed-window limit per tenant on the <c>/v1</c> API. The partition key is the tenant id resolved from the
/// API key, so one tenant cannot use up another's budget. Limits are per API instance (in memory).
/// </summary>
public static class TenantRateLimiting
{
    public const string Policy = "per-tenant";

    public static IServiceCollection AddTenantRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection("RateLimiting").Get<TenantRateLimitOptions>() ?? new TenantRateLimitOptions();
        if (options.PermitLimit < 1 || options.Window <= TimeSpan.Zero)
        {
            throw new InvalidOperationException("RateLimiting:PermitLimit must be at least 1 and RateLimiting:Window positive.");
        }

        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.AddPolicy(Policy, http =>
            {
                // Authorization runs first, so every request that reaches the limiter has a tenant. Support
                // keys get their own budget so the assistant cannot use up the tenant's API quota.
                var tenant = http.User.FindFirstValue(ApiKeyDefaults.TenantIdClaim) ?? "anonymous";
                var keyType = http.User.FindFirstValue(SupportKeyDefaults.KeyTypeClaim) ?? "tenant";
                return RateLimitPartition.GetFixedWindowLimiter(keyType + ":" + tenant, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = options.PermitLimit,
                    Window = options.Window,
                    QueueLimit = 0,
                });
            });
            o.OnRejected = async (context, ct) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter = Math.Ceiling(retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
                }

                await Results.Problem(
                        statusCode: StatusCodes.Status429TooManyRequests,
                        title: "Too many requests",
                        detail: $"At most {options.PermitLimit} requests per {options.Window.TotalSeconds:0} seconds per API key.")
                    .ExecuteAsync(context.HttpContext);
            };
        });
        return services;
    }
}
