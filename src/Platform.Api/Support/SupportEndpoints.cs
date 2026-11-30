using Microsoft.EntityFrameworkCore;
using Platform.Api.Auth;
using Platform.Api.RateLimiting;
using Platform.Core.Data;

namespace Platform.Api.Support;

/// <summary>
/// What the support assistant may see about a payment. Deliberately excludes internal ids, the provider's
/// transaction id, merchant ids, ledger data and anything about other tenants.
/// </summary>
public sealed record SupportPaymentView(
    string Reference,
    string Status,
    decimal Amount,
    string Currency,
    string Provider,
    string? FailureCode,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>Read-only endpoints for the AI chat agent, authenticated with a support key.</summary>
public static class SupportEndpoints
{
    public static IEndpointRouteBuilder MapSupportEndpoints(this IEndpointRouteBuilder app)
    {
        var support = app.MapGroup("/support/v1")
            .RequireAuthorization(SupportKeyDefaults.Policy)
            .RequireRateLimiting(TenantRateLimiting.Policy)
            .WithTags("Support");

        support.MapGet("/payments/{reference}", GetPaymentAsync)
            .WithSummary("Look up a payment by reference (read-only, support key)")
            .Produces<SupportPaymentView>()
            .ProducesProblem(StatusCodes.Status404NotFound);
        return app;
    }

    private static async Task<IResult> GetPaymentAsync(
        string reference, HttpContext http, IDbContextFactory<AppReadOnlyDbContext> contexts, CancellationToken ct)
    {
        var tenantId = http.User.GetTenantId();
        await using var db = await contexts.CreateDbContextAsync(ct);
        var payment = await db.Payments
            .Where(p => p.TenantId == tenantId && p.Reference == reference)
            .Select(p => new SupportPaymentView(p.Reference, p.Status.ToString(), p.Amount, p.Currency, p.Provider, p.FailureCode, p.CreatedAt, p.UpdatedAt))
            .SingleOrDefaultAsync(ct);

        return payment is null
            ? Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Not found", detail: "No payment with that reference.")
            : Results.Ok(payment);
    }
}
