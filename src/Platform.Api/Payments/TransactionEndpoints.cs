using System.Text.Json;
using Gateway.Integration.Abstractions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Platform.Api.Auth;
using Platform.Core.Data;
using Platform.Core.Entities;
using Platform.Core.Services;

namespace Platform.Api.Payments;

public static class TransactionEndpoints
{
    public const string IdempotencyHeader = "Idempotency-Key";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static IEndpointRouteBuilder MapTransactionEndpoints(this IEndpointRouteBuilder app)
    {
        var v1 = app.MapGroup("/v1").RequireAuthorization().RequireRateLimiting(RateLimiting.TenantRateLimiting.Policy).WithTags("Payments");

        v1.MapPost("/payments", (CreateTransactionRequest body, HttpContext http, TransactionCreator creator, CancellationToken ct) =>
                creator.CreateAsync(MoneyKind.Payment, body, http, ct))
            .WithSummary("Create a payment (requires Idempotency-Key)")
            .Produces<TransactionResponse>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        v1.MapGet("/payments/{reference}", (string reference, HttpContext http, IDbContextFactory<AppReadOnlyDbContext> db, CancellationToken ct) =>
                GetAsync(MoneyKind.Payment, reference, http, db, ct))
            .WithSummary("Get a payment by reference")
            .Produces<TransactionResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        v1.MapPost("/payouts", (CreateTransactionRequest body, HttpContext http, TransactionCreator creator, CancellationToken ct) =>
                creator.CreateAsync(MoneyKind.Payout, body, http, ct))
            .WithSummary("Create a payout (requires Idempotency-Key)")
            .Produces<TransactionResponse>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        v1.MapGet("/payouts/{reference}", (string reference, HttpContext http, IDbContextFactory<AppReadOnlyDbContext> db, CancellationToken ct) =>
                GetAsync(MoneyKind.Payout, reference, http, db, ct))
            .WithSummary("Get a payout by reference")
            .Produces<TransactionResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        return app;
    }

    private static async Task<IResult> GetAsync(
        MoneyKind kind, string reference, HttpContext http, IDbContextFactory<AppReadOnlyDbContext> contexts, CancellationToken ct)
    {
        var tenantId = http.User.GetTenantId();
        await using var db = await contexts.CreateDbContextAsync(ct);
        IQueryable<MoneyTransaction> set = kind == MoneyKind.Payment ? db.Payments : db.Payouts;
        var transaction = await set.SingleOrDefaultAsync(t => t.TenantId == tenantId && t.Reference == reference, ct);

        return transaction is null
            ? Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Not found", detail: $"No {kind.ToString().ToLowerInvariant()} with reference '{reference}'.")
            : Results.Ok(TransactionResponse.From(transaction));
    }

    /// <summary>Validation shared by payments and payouts; returns field errors or null.</summary>
    internal static Dictionary<string, string[]>? Validate(CreateTransactionRequest body, bool allowProviderOptions)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);

        if (string.IsNullOrWhiteSpace(body.Reference) || body.Reference.Length > 64 || body.Reference.Any(char.IsControl))
        {
            errors["reference"] = ["Required, at most 64 characters, no control characters."];
        }

        if (body.Amount is not { } amount || amount <= 0 || decimal.Round(amount, 2) != amount || amount > 9_999_999_999_999_999.99m)
        {
            errors["amount"] = ["Required, greater than zero, at most two decimal places."];
        }

        if (body.Currency is not { Length: 3 } currency || !currency.All(char.IsAsciiLetterUpper))
        {
            errors["currency"] = ["Required 3-letter upper-case ISO 4217 code."];
        }

        if (string.IsNullOrWhiteSpace(body.Provider))
        {
            errors["provider"] = ["Required."];
        }

        if (body.ProviderOptions is { Count: > 0 } && !allowProviderOptions)
        {
            errors["providerOptions"] = ["Not allowed in this environment."];
        }

        return errors.Count == 0 ? null : errors;
    }

    internal static string Normalize(CreateTransactionRequest body) =>
        JsonSerializer.Serialize(
            body with { ProviderOptions = body.ProviderOptions is null ? null : new SortedDictionary<string, string>(body.ProviderOptions, StringComparer.Ordinal).ToDictionary() },
            Json);
}

/// <summary>Create flow: validate → idempotency → persist (Pending) → call provider → apply result → store response.</summary>
public sealed class TransactionCreator(
    IdempotencyStore idempotency,
    TransactionService transactions,
    ProviderAccountService accounts,
    IPaymentProviderRegistry providers,
    IOptions<ApiOptions> options)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<IResult> CreateAsync(MoneyKind kind, CreateTransactionRequest body, HttpContext http, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(http);

        var key = http.Request.Headers[TransactionEndpoints.IdempotencyHeader].ToString();
        if (!IdempotencyEvaluator.IsValidKey(key))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                [TransactionEndpoints.IdempotencyHeader] = [$"Required header, 1-{IdempotencyEvaluator.MaxKeyLength} printable ASCII characters."],
            });
        }

        var errors = TransactionEndpoints.Validate(body, options.Value.AllowProviderOptions);
        if (errors is not null)
        {
            return Results.ValidationProblem(errors);
        }

        var tenantId = http.User.GetTenantId();
        var operation = kind == MoneyKind.Payment ? "POST /v1/payments" : "POST /v1/payouts";
        var begin = await idempotency.BeginAsync(tenantId, key, IdempotencyEvaluator.HashRequest(operation, TransactionEndpoints.Normalize(body)), ct);

        switch (begin.Decision)
        {
            case IdempotencyDecision.Replay:
                return Results.Text(begin.Record!.ResponseJson!, "application/json", statusCode: begin.Record.ResponseStatusCode);
            case IdempotencyDecision.Mismatch:
                return Problem(StatusCodes.Status422UnprocessableEntity, "Idempotency key reused", "This Idempotency-Key was used with a different request body.");
            case IdempotencyDecision.InProgress:
                return Problem(StatusCodes.Status409Conflict, "Request in progress", "A request with this Idempotency-Key is still being processed. Retry later.");
        }

        try
        {
            var (status, payload) = await ProcessAsync(kind, tenantId, body, ct);
            var json = JsonSerializer.Serialize(payload, payload.GetType(), Json);
            await idempotency.CompleteAsync(tenantId, key, status, json, CancellationToken.None);
            return Results.Text(json, status >= 400 ? "application/problem+json" : "application/json", statusCode: status);
        }
        catch
        {
            await idempotency.AbandonAsync(tenantId, key, CancellationToken.None);
            throw;
        }
    }

    private async Task<(int Status, object Payload)> ProcessAsync(MoneyKind kind, Guid tenantId, CreateTransactionRequest body, CancellationToken ct)
    {
        var providerName = body.Provider!;
        if (!providers.TryGet(providerName, out var provider))
        {
            return ProblemPayload(StatusCodes.Status422UnprocessableEntity, "Unknown provider", $"Provider '{providerName}' is not supported.");
        }

        var account = await accounts.FindForTenantAsync(tenantId, provider.Name, ct);
        if (account is null)
        {
            return ProblemPayload(StatusCodes.Status422UnprocessableEntity, "Provider not configured", $"No enabled account for provider '{provider.Name}'.");
        }

        MoneyTransaction created;
        try
        {
            created = await transactions.CreateAsync(kind, tenantId, body.Reference!, body.Amount!.Value, body.Currency!, provider.Name, ct);
        }
        catch (DuplicateReferenceException)
        {
            return ProblemPayload(StatusCodes.Status409Conflict, "Duplicate reference", $"Reference '{body.Reference}' already exists.");
        }

        var credentials = new ProviderCredentials(account.MerchantId, account.Secret);
        var callbackUrl = new Uri(options.Value.PublicBaseUrl!, $"callbacks/{provider.Name}");
        var result = kind == MoneyKind.Payment
            ? await provider.CreatePaymentAsync(credentials, new PaymentRequest(created.Reference, created.Amount, created.Currency, callbackUrl, body.ProviderOptions), ct)
            : await provider.CreatePayoutAsync(credentials, new PayoutRequest(created.Reference, created.Amount, created.Currency, callbackUrl, body.ProviderOptions), ct);

        var applied = await transactions.ApplyAsync(kind, tenantId, created.Reference, GatewayMapping.ToUpdate(result), CancellationToken.None);
        return (StatusCodes.Status201Created, TransactionResponse.From(applied.Transaction ?? created));
    }

    private static (int, object) ProblemPayload(int status, string title, string detail) =>
        (status, new ProblemDetails { Status = status, Title = title, Detail = detail });

    private static IResult Problem(int status, string title, string detail) =>
        Results.Problem(statusCode: status, title: title, detail: detail);
}
