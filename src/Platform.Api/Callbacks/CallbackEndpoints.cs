using System.Text;
using Gateway.Integration.Abstractions;
using Platform.Api.Payments;
using Platform.Core.Services;

namespace Platform.Api.Callbacks;

public static class CallbackEndpoints
{
    private const int MaxBodyBytes = 64 * 1024;

    public static IEndpointRouteBuilder MapCallbackEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/callbacks/{provider}", HandleAsync)
            .AllowAnonymous()
            .WithTags("Callbacks")
            .WithSummary("Provider callback: logged, verified, then applied idempotently")
            .ExcludeFromDescription();

        return app;
    }

    /// <summary>
    /// 1. record CallbackLog  2. verify signature (401 if invalid)  3. apply status + ledger in one
    /// transaction, idempotently  4. 200. Final statuses are never overwritten.
    /// </summary>
    private static async Task<IResult> HandleAsync(
        string provider,
        HttpRequest request,
        CallbackLogService logs,
        IPaymentProviderRegistry providers,
        ProviderAccountService accounts,
        TransactionService transactions,
        CancellationToken ct)
    {
        var body = await ReadBodyAsync(request, ct);
        if (body is null)
        {
            return Results.Problem(statusCode: StatusCodes.Status413PayloadTooLarge, title: "Callback too large");
        }

        var logId = await logs.RecordAsync(provider, Encoding.UTF8.GetString(body), ct);

        if (!providers.TryGet(provider, out var gateway))
        {
            await logs.CompleteAsync(logId, false, "UNKNOWN_PROVIDER", processed: false, ct);
            return Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Unknown provider");
        }

        var headers = request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase);
        var callback = new ProviderCallback(request.ContentType, headers, body);

        var merchantId = gateway.ReadUnverifiedMerchantId(callback);
        var account = merchantId is null ? null : await accounts.FindByMerchantAsync(gateway.Name, merchantId, ct);
        if (account is null)
        {
            await logs.CompleteAsync(logId, false, "UNKNOWN_MERCHANT", processed: false, ct);
            return Unauthorized();
        }

        var verification = gateway.VerifyCallback(new ProviderCredentials(account.MerchantId, account.Secret), callback);
        if (!verification.IsValid)
        {
            await logs.CompleteAsync(logId, false, verification.FailureReason!, processed: false, ct);
            return Unauthorized();
        }

        var transaction = verification.Transaction!;
        var applied = await transactions.ApplyAsync(
            GatewayMapping.ToMoneyKind(transaction.Kind),
            account.TenantId,
            transaction.Reference,
            GatewayMapping.FromTransaction(transaction),
            CancellationToken.None);

        await logs.CompleteAsync(logId, true, applied.Outcome.ToString(), processed: applied.Outcome is ApplyOutcome.Changed or ApplyOutcome.AlreadyApplied or ApplyOutcome.NoChange, CancellationToken.None);

        return applied.Outcome switch
        {
            ApplyOutcome.Changed or ApplyOutcome.AlreadyApplied or ApplyOutcome.NoChange => Results.Ok(),
            ApplyOutcome.NotFound => Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Unknown reference"),
            ApplyOutcome.Mismatch => Results.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "Callback does not match the transaction"),
            _ => Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Transaction already has a different final status"),
        };
    }

    private static IResult Unauthorized() =>
        Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Callback verification failed");

    private static async Task<byte[]?> ReadBodyAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.ContentLength > MaxBodyBytes)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > MaxBodyBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }
}
