using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using MockProviders.Host.Common;

namespace MockProviders.Host.MockPayB;

public static class MockPayBEndpoints
{
    public static IEndpointRouteBuilder MapMockPayB(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/" + MockProviderHttp.MockPayB).WithTags("MockPay B");

        group.MapPost("/payments", (
                HttpContext context,
                [FromHeader(Name = MockPayBSigner.HeaderName)] string? signature,
                MockPayBHandler handler,
                CancellationToken ct) => handler.CreateAsync(TransactionKind.Payment, context, signature, ct))
            .WithSummary("Create a payment (JSON; X-Signature = Base64 HMAC-SHA256 of JCS body)")
            .Accepts<MockPayBCreateRequest>("application/json")
            .Produces<MockPayBMessage>()
            .Produces<ProviderError>(StatusCodes.Status400BadRequest)
            .Produces<ProviderError>(StatusCodes.Status401Unauthorized)
            .Produces<ProviderError>(StatusCodes.Status409Conflict);

        group.MapGet("/payments/{reference}", (
                HttpContext context,
                string reference,
                [FromQuery] string? merchantId,
                [FromHeader(Name = MockPayBSigner.HeaderName)] string? signature,
                MockPayBHandler handler) => handler.Get(TransactionKind.Payment, context, reference, merchantId, signature))
            .WithSummary("Query a payment; X-Signature covers JCS of {\"merchantId\",\"reference\"}")
            .Produces<MockPayBMessage>()
            .Produces<ProviderError>(StatusCodes.Status401Unauthorized)
            .Produces<ProviderError>(StatusCodes.Status404NotFound);

        group.MapGet("/payouts/{reference}", (
                HttpContext context,
                string reference,
                [FromQuery] string? merchantId,
                [FromHeader(Name = MockPayBSigner.HeaderName)] string? signature,
                MockPayBHandler handler) => handler.Get(TransactionKind.Payout, context, reference, merchantId, signature))
            .WithSummary("Query a payout; X-Signature covers JCS of {\"merchantId\",\"reference\"}")
            .Produces<MockPayBMessage>()
            .Produces<ProviderError>(StatusCodes.Status401Unauthorized)
            .Produces<ProviderError>(StatusCodes.Status404NotFound);

        group.MapPost("/payouts", (
                HttpContext context,
                [FromHeader(Name = MockPayBSigner.HeaderName)] string? signature,
                MockPayBHandler handler,
                CancellationToken ct) => handler.CreateAsync(TransactionKind.Payout, context, signature, ct))
            .WithSummary("Create a payout (JSON; X-Signature = Base64 HMAC-SHA256 of JCS body)")
            .Accepts<MockPayBCreateRequest>("application/json")
            .Produces<MockPayBMessage>()
            .Produces<ProviderError>(StatusCodes.Status400BadRequest)
            .Produces<ProviderError>(StatusCodes.Status401Unauthorized)
            .Produces<ProviderError>(StatusCodes.Status409Conflict);

        return app;
    }

    /// <summary>Development-only helper so requests can be signed from Swagger UI. No side effects.</summary>
    public static IEndpointRouteBuilder MapMockPayBDevTools(this IEndpointRouteBuilder app)
    {
        app.MapPost("/" + MockProviderHttp.MockPayB + "/dev/sign", (JsonElement body, IOptions<MockProviderOptions> options) =>
            {
                var canonical = JsonCanonicalizer.Canonicalize(JsonSerializer.SerializeToUtf8Bytes(body));
                return Results.Json(new
                {
                    canonical = System.Text.Encoding.UTF8.GetString(canonical),
                    signature = MockPayBSigner.SignCanonical(canonical, options.Value.MockPayB.Secret),
                });
            })
            .WithTags("MockPay B")
            .WithSummary("[Development only] Canonicalize a JSON body and compute X-Signature (for GET sign {\"merchantId\",\"reference\"})");

        return app;
    }
}
