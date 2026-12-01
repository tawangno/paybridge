using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;
using MockProviders.Host.Common;

namespace MockProviders.Host.MockPayA;

/// <summary>Request handling for MockPay A (signed flat JSON in and out; <c>sign</c> travels inside the body).</summary>
public sealed class MockPayAHandler(
    TransactionStore store,
    CallbackQueue callbacks,
    IOptions<MockProviderOptions> options,
    TimeProvider timeProvider)
{
    private const string JsonContentType = "application/json";
    private const int MaxBodyBytes = 16 * 1024;

    private string Secret => options.Value.MockPayA.Secret;

    public async Task<IResult> CreateAsync(TransactionKind kind, HttpRequest request, CancellationToken cancellationToken)
    {
        if (!IsJson(request))
        {
            return ProviderErrors.WrongMediaType(JsonContentType);
        }

        var (fields, readError) = await ReadFieldsAsync(request, cancellationToken);
        if (fields is null)
        {
            return ProviderErrors.Invalid(readError!);
        }

        if (!MockPayASigner.Verify(fields, fields.GetValueOrDefault(MockPayASigner.SignField), Secret))
        {
            return ProviderErrors.BadSignature();
        }

        var error = RequestRules.Validate(
            fields.GetValueOrDefault(MockPayAFields.MerchantId),
            fields.GetValueOrDefault(MockPayAFields.Reference),
            fields.GetValueOrDefault(MockPayAFields.Currency),
            fields.GetValueOrDefault(MockPayAFields.CallbackUrl),
            out var callbackUri);
        if (error is not null)
        {
            return ProviderErrors.Invalid(error);
        }

        if (!long.TryParse(fields.GetValueOrDefault(MockPayAFields.Amount), NumberStyles.None, CultureInfo.InvariantCulture, out var minorUnits) ||
            minorUnits <= 0)
        {
            return ProviderErrors.Invalid("amount must be a positive integer in minor units.");
        }

        if (!SimulateModeParser.TryParse(fields.GetValueOrDefault(MockPayAFields.Simulate), out var mode))
        {
            return ProviderErrors.Invalid($"simulate must be one of: {SimulateModeParser.AllowedValues}.");
        }

        var transaction = new MockTransaction
        {
            Provider = MockProviderHttp.MockPayA,
            Kind = kind,
            MerchantId = fields[MockPayAFields.MerchantId]!,
            Reference = fields[MockPayAFields.Reference]!,
            TransactionId = RequestRules.NewTransactionId("A"),
            Amount = MockPayAAmount.FromMinorUnits(minorUnits),
            Currency = fields[MockPayAFields.Currency]!,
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
            : Results.Json(MockPayAResponse.From(transaction, Simulation.IncludeTransactionId(mode)).Signed(Secret));
    }

    public IResult Get(TransactionKind kind, string reference, string? merchantId, string? sign)
    {
        Dictionary<string, string?> fields = new(StringComparer.Ordinal)
        {
            [MockPayAFields.MerchantId] = merchantId,
            [MockPayAFields.Reference] = reference,
        };

        if (!MockPayASigner.Verify(fields, sign, Secret))
        {
            return ProviderErrors.BadSignature();
        }

        if (string.IsNullOrWhiteSpace(merchantId))
        {
            return ProviderErrors.Invalid("merchantId is required.");
        }

        var transaction = store.Find(MockProviderHttp.MockPayA, kind, merchantId, reference);
        return transaction is null
            ? ProviderErrors.Missing(reference)
            : Results.Json(MockPayAResponse.From(transaction, includeTransactionId: true).Signed(Secret));
    }

    private static bool IsJson(HttpRequest request) =>
        request.ContentType is { } contentType &&
        contentType.StartsWith(JsonContentType, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Reads a flat JSON object into text fields for signing: strings as is, numbers as written, booleans as
    /// true/false, null as absent. Nested values and repeated names are rejected so every field is signed once.
    /// </summary>
    private static async Task<(Dictionary<string, string?>? Fields, string? Error)> ReadFieldsAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        if (request.ContentLength > MaxBodyBytes)
        {
            return (null, "Body too large.");
        }

        using var buffer = new MemoryStream();
        await request.Body.CopyToAsync(buffer, cancellationToken);
        if (buffer.Length > MaxBodyBytes)
        {
            return (null, "Body too large.");
        }

        try
        {
            using var document = JsonDocument.Parse(buffer.ToArray());
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return (null, "Body must be a JSON object.");
            }

            var fields = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                string? value = property.Value.ValueKind switch
                {
                    JsonValueKind.String => property.Value.GetString(),
                    JsonValueKind.Number => property.Value.GetRawText(),
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    JsonValueKind.Null => null,
                    _ => throw new JsonException(),
                };

                if (!fields.TryAdd(property.Name, value))
                {
                    return (null, $"Field '{property.Name}' must appear exactly once.");
                }
            }

            return (fields, null);
        }
        catch (JsonException)
        {
            return (null, "Body must be a flat JSON object of strings and numbers.");
        }
    }
}
