using System.Security.Claims;
using Platform.Api.Auth;
using Platform.Api.Payments;
using Platform.Core.Services;

namespace Platform.Api.Dev;

/// <summary>Body of the Swagger test endpoint: the tenant's API key travels in the body, not a header.</summary>
/// <param name="ApiKey">The tenant API key (Development only; never send a real key to this endpoint).</param>
/// <param name="Payment">The payment to create, exactly as for <c>POST /v1/payments</c>.</param>
/// <param name="IdempotencyKey">Optional; a new key is generated when omitted.</param>
public sealed record DevTestPaymentRequest(string? ApiKey, CreateTransactionRequest? Payment, string? IdempotencyKey = null);

/// <summary>
/// Development-only helpers for trying the API from Swagger UI without setting headers. They are mapped
/// only when the environment is Development. The tenant still comes from the API key, never from the body's
/// payment fields.
/// </summary>
public static class DevTestEndpoints
{
    public static IEndpointRouteBuilder MapDevTestEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/dev/test-payment", CreateAsync)
            .WithTags("Development")
            .WithSummary("WARNING: creates a real payment (side effect). Development only; the API key is sent in the body.")
            .WithDescription("Runs the same code path as POST /v1/payments for the tenant that owns the API key in the body. Not mapped outside Development.")
            .Produces<TransactionResponse>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        return app;
    }

    private static async Task<IResult> CreateAsync(DevTestPaymentRequest body, HttpContext http, TenantService tenants, TransactionCreator creator, CancellationToken ct)
    {
        if (body.Payment is null)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["payment"] = ["Required."] });
        }

        var tenant = string.IsNullOrWhiteSpace(body.ApiKey) ? null : await tenants.FindActiveByApiKeyAsync(body.ApiKey, ct);
        if (tenant is null)
        {
            return Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Unauthorized", detail: "Unknown or inactive API key.");
        }

        http.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ApiKeyDefaults.TenantIdClaim, tenant.TenantId.ToString()), new Claim(ClaimTypes.Name, tenant.Name)],
            ApiKeyDefaults.Scheme));
        http.Request.Headers[TransactionEndpoints.IdempotencyHeader] =
            string.IsNullOrWhiteSpace(body.IdempotencyKey) ? Guid.NewGuid().ToString() : body.IdempotencyKey;
        return await creator.CreateAsync(MoneyKind.Payment, body.Payment, http, ct);
    }
}
