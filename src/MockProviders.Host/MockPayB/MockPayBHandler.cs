using System.Text.Json;
using Microsoft.Extensions.Options;
using MockProviders.Host.Common;

namespace MockProviders.Host.MockPayB;

/// <summary>Request handling for MockPay B (JSON in and out, JCS + HMAC in <c>X-Signature</c>).</summary>
public sealed class MockPayBHandler(
    TransactionStore store,
    CallbackQueue callbacks,
    IOptions<MockProviderOptions> options,
    TimeProvider timeProvider)
{
    private const string JsonContentType = "application/json";
    private const int MaxBodyBytes = 64 * 1024;

    private string Secret => options.Value.MockPayB.Secret;

    public async Task<IResult> CreateAsync(
        TransactionKind kind,
        HttpContext context,
        string? signature,
        CancellationToken cancellationToken)
    {
        var request = context.Request;
        if (request.ContentType is null || !request.ContentType.StartsWith(JsonContentType, StringComparison.OrdinalIgnoreCase))
        {
            return ProviderErrors.WrongMediaType(JsonContentType);
        }

        var body = await ReadBodyAsync(request, cancellationToken);
        if (body is null)
        {
            return ProviderErrors.Invalid($"Body must be at most {MaxBodyBytes} bytes.");
        }

        byte[] canonical;
        try
        {
            canonical = JsonCanonicalizer.Canonicalize(body);
        }
        catch (JsonException)
        {
            return ProviderErrors.Invalid("Body must be a single valid JSON value without duplicate keys.");
        }

        if (!MockPayBSigner.VerifyCanonical(canonical, signature, Secret))
        {
            return ProviderErrors.BadSignature();
        }

        using var document = JsonDocument.Parse(canonical);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            return ProviderErrors.Invalid("Body must be a JSON object.");
        }

        var root = document.RootElement;
        var merchantId = ReadString(root, "merchantId");
        var reference = ReadString(root, "reference");
        var currency = ReadString(root, "currency");

        var error = RequestRules.Validate(merchantId, reference, currency, ReadString(root, "callbackUrl"), out var callbackUri);
        if (error is not null)
        {
            return ProviderErrors.Invalid(error);
        }

        if (!MockPayBAmount.TryParse(ReadString(root, "amount"), out var amount) || amount <= 0)
        {
            return ProviderErrors.Invalid("amount must be a positive decimal string with two places, e.g. \"150.00\".");
        }

        if (!SimulateModeParser.TryParse(ReadString(root, "simulate"), out var mode))
        {
            return ProviderErrors.Invalid($"simulate must be one of: {SimulateModeParser.AllowedValues}.");
        }

        var transaction = new MockTransaction
        {
            Provider = MockProviderHttp.MockPayB,
            Kind = kind,
            MerchantId = merchantId!,
            Reference = reference!,
            TransactionId = RequestRules.NewTransactionId("B"),
            Amount = amount,
            Currency = currency!,
            CallbackUrl = callbackUri!,
            CreatedAt = timeProvider.GetUtcNow(),
        };

        if (!store.TryAdd(transaction))
        {
            return ProviderErrors.Duplicate(transaction.Reference);
        }

        callbacks.Enqueue(new CallbackJob(transaction, Simulation.CallbackDeliveries(mode), MockCorrelation.From(request.HttpContext)));

        if (!await Simulation.HoldIfTimeoutAsync(mode, options.Value.SimulatedTimeout, timeProvider, cancellationToken))
        {
            return Results.Empty;
        }

        return mode == SimulateMode.Malformed
            ? Simulation.MalformedResponse()
            : Signed(context, MockPayBMessage.From(transaction, Simulation.IncludeTransactionId(mode)));
    }

    public IResult Get(TransactionKind kind, HttpContext context, string reference, string? merchantId, string? signature)
    {
        var (canonical, _) = MockPayBWire.Encode(new QuerySignature(merchantId ?? string.Empty, reference), Secret);
        if (!MockPayBSigner.VerifyCanonical(canonical, signature, Secret))
        {
            return ProviderErrors.BadSignature();
        }

        if (string.IsNullOrWhiteSpace(merchantId))
        {
            return ProviderErrors.Invalid("merchantId is required.");
        }

        var transaction = store.Find(MockProviderHttp.MockPayB, kind, merchantId, reference);
        return transaction is null
            ? ProviderErrors.Missing(reference)
            : Signed(context, MockPayBMessage.From(transaction, includeTransactionId: true));
    }

    private IResult Signed<T>(HttpContext context, T payload)
    {
        var (body, signature) = MockPayBWire.Encode(payload, Secret);
        context.Response.Headers[MockPayBSigner.HeaderName] = signature;
        return Results.Bytes(body, JsonContentType);
    }

    private static async Task<byte[]?> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        if (request.ContentLength > MaxBodyBytes)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxBodyBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static string? ReadString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>What a GET signature covers: the canonical JSON of merchantId and reference.</summary>
    public sealed record QuerySignature(string MerchantId, string Reference);
}
