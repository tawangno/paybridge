using Microsoft.AspNetCore.Mvc;
using MockProviders.Host.Common;

namespace MockProviders.Host.MockPayA;

public static class MockPayAEndpoints
{
    private const string FormContentType = "application/x-www-form-urlencoded";

    public static IEndpointRouteBuilder MapMockPayA(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/" + MockProviderHttp.MockPayA).WithTags("MockPay A");

        group.MapPost("/payments", (HttpRequest request, MockPayAHandler handler, CancellationToken ct) =>
                handler.CreateAsync(TransactionKind.Payment, request, ct))
            .WithSummary("Create a payment (form-urlencoded, signed with sign)")
            .Accepts<MockPayACreateForm>(FormContentType)
            .Produces<MockPayAResponse>()
            .Produces<ProviderError>(StatusCodes.Status400BadRequest)
            .Produces<ProviderError>(StatusCodes.Status401Unauthorized)
            .Produces<ProviderError>(StatusCodes.Status409Conflict);

        group.MapGet("/payments/{reference}", (
                string reference,
                [FromQuery] string? merchantId,
                [FromQuery] string? sign,
                MockPayAHandler handler) => handler.Get(TransactionKind.Payment, reference, merchantId, sign))
            .WithSummary("Query a payment; sign covers merchantId and reference")
            .Produces<MockPayAResponse>()
            .Produces<ProviderError>(StatusCodes.Status401Unauthorized)
            .Produces<ProviderError>(StatusCodes.Status404NotFound);

        group.MapGet("/payouts/{reference}", (
                string reference,
                [FromQuery] string? merchantId,
                [FromQuery] string? sign,
                MockPayAHandler handler) => handler.Get(TransactionKind.Payout, reference, merchantId, sign))
            .WithSummary("Query a payout; sign covers merchantId and reference")
            .Produces<MockPayAResponse>()
            .Produces<ProviderError>(StatusCodes.Status401Unauthorized)
            .Produces<ProviderError>(StatusCodes.Status404NotFound);

        group.MapPost("/payouts", (HttpRequest request, MockPayAHandler handler, CancellationToken ct) =>
                handler.CreateAsync(TransactionKind.Payout, request, ct))
            .WithSummary("Create a payout (form-urlencoded, signed with sign)")
            .Accepts<MockPayACreateForm>(FormContentType)
            .Produces<MockPayAResponse>()
            .Produces<ProviderError>(StatusCodes.Status400BadRequest)
            .Produces<ProviderError>(StatusCodes.Status401Unauthorized)
            .Produces<ProviderError>(StatusCodes.Status409Conflict);

        return app;
    }

    /// <summary>Development-only helper so requests can be signed from Swagger UI. No side effects.</summary>
    public static IEndpointRouteBuilder MapMockPayADevTools(this IEndpointRouteBuilder app)
    {
        app.MapPost("/" + MockProviderHttp.MockPayA + "/dev/sign", (
                Dictionary<string, string?> fields,
                Microsoft.Extensions.Options.IOptions<MockProviderOptions> options) =>
                Results.Json(new { sign = MockPayASigner.Sign(fields, options.Value.MockPayA.Secret) }))
            .WithTags("MockPay A")
            .WithSummary("[Development only] Compute sign for a set of fields (e.g. merchantId + reference for GET)");

        return app;
    }
}
