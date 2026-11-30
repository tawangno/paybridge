using System.Globalization;
using Microsoft.Extensions.Options;
using MockProviders.Host.Common;

namespace MockProviders.Host.MockPayA;

/// <summary>Request handling for MockPay A (form-urlencoded in, signed JSON out).</summary>
public sealed class MockPayAHandler(
    TransactionStore store,
    CallbackQueue callbacks,
    IOptions<MockProviderOptions> options,
    TimeProvider timeProvider)
{
    private const string FormContentType = "application/x-www-form-urlencoded";

    private string Secret => options.Value.MockPayA.Secret;

    public async Task<IResult> CreateAsync(TransactionKind kind, HttpRequest request, CancellationToken cancellationToken)
    {
        if (!IsUrlEncodedForm(request))
        {
            return ProviderErrors.WrongMediaType(FormContentType);
        }

        var form = await request.ReadFormAsync(cancellationToken);
        var fields = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, values) in form)
        {
            if (values.Count != 1)
            {
                return ProviderErrors.Invalid($"Field '{key}' must appear exactly once.");
            }

            fields[key] = values[0];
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

    private static bool IsUrlEncodedForm(HttpRequest request) =>
        request.ContentType is { } contentType &&
        contentType.StartsWith(FormContentType, StringComparison.OrdinalIgnoreCase);
}
