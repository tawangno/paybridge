using System.Collections.Frozen;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Gateway.Integration.Abstractions;
using Gateway.Integration.Common;
using Gateway.Integration.Providers.MockPayA.Contract;
using Microsoft.Extensions.Options;

namespace Gateway.Integration.Providers.MockPayA;

/// <summary>HTTP client for MockPay A. The <see cref="HttpClient"/> is injected; the timeout comes from options.</summary>
public sealed class MockPayAApiClient
{
    public const string ProviderName = "mockpay-a";

    private const string JsonContentType = "application/json";

    /// <summary>Fields <see cref="ProviderTransactionRequest.ProviderOptions"/> may not set.</summary>
    internal static readonly FrozenSet<string> ReservedFields = new[]
    {
        MockPayAFieldNames.MerchantId, MockPayAFieldNames.Reference, MockPayAFieldNames.Amount,
        MockPayAFieldNames.Currency, MockPayAFieldNames.CallbackUrl, MockPayAFieldNames.TransactionId,
        MockPayAFieldNames.Status, MockPayAFieldNames.Type, MockPayAFieldNames.Code,
        MockPayAFieldNames.Message, MockPayAFieldNames.Sign, MockPayAFieldNames.Key,
    }.ToFrozenSet(StringComparer.Ordinal);

    private readonly HttpClient _httpClient;
    private readonly GatewayIntegrationOptions _options;
    private readonly IGatewayLogger _logger;

    public MockPayAApiClient(HttpClient httpClient, IOptions<GatewayIntegrationOptions> options, IGatewayLoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(loggerFactory);

        _httpClient = httpClient;
        _options = options.Value;
        _logger = loggerFactory.CreateLogger(typeof(MockPayAApiClient).FullName!);
    }

    private TimeSpan Timeout => _options.MockPayA.Timeout;

    public Task<GatewayResult<ProviderTransaction>> CreatePaymentAsync(
        ProviderCredentials credentials, PaymentRequest request, CancellationToken cancellationToken = default) =>
        CreateAsync(credentials, request, TransactionKind.Payment, "payments", cancellationToken);

    public Task<GatewayResult<ProviderTransaction>> CreatePayoutAsync(
        ProviderCredentials credentials, PayoutRequest request, CancellationToken cancellationToken = default) =>
        CreateAsync(credentials, request, TransactionKind.Payout, "payouts", cancellationToken);

    public Task<GatewayResult<ProviderTransaction>> GetPaymentAsync(
        ProviderCredentials credentials, string reference, CancellationToken cancellationToken = default) =>
        GetAsync(credentials, reference, TransactionKind.Payment, "payments", cancellationToken);

    public Task<GatewayResult<ProviderTransaction>> GetPayoutAsync(
        ProviderCredentials credentials, string reference, CancellationToken cancellationToken = default) =>
        GetAsync(credentials, reference, TransactionKind.Payout, "payouts", cancellationToken);

    private async Task<GatewayResult<ProviderTransaction>> GetAsync(
        ProviderCredentials credentials, string reference, TransactionKind kind, string path, CancellationToken cancellationToken)
    {
        var operation = kind == TransactionKind.Payment ? "GetPayment" : "GetPayout";
        var error = RequestValidator.ValidateCredentials(credentials) ?? RequestValidator.ValidateReference(reference);
        if (error is not null)
        {
            return RejectLocally(operation, reference, error);
        }

        var sign = MockPayASigner.Sign(
            [new(MockPayAFieldNames.MerchantId, credentials.MerchantId), new(MockPayAFieldNames.Reference, reference)],
            credentials.Secret);
        var uri = new Uri(
            $"{path}/{Uri.EscapeDataString(reference)}?{MockPayAFieldNames.MerchantId}={Uri.EscapeDataString(credentials.MerchantId)}&{MockPayAFieldNames.Sign}={sign}",
            UriKind.Relative);

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        return await SendAsync(operation, request, credentials, reference, kind, cancellationToken);
    }

    private async Task<GatewayResult<ProviderTransaction>> CreateAsync(
        ProviderCredentials credentials,
        ProviderTransactionRequest request,
        TransactionKind kind,
        string path,
        CancellationToken cancellationToken)
    {
        var operation = kind == TransactionKind.Payment ? "CreatePayment" : "CreatePayout";
        long minorUnits = 0;
        var error = RequestValidator.ValidateCreate(credentials, request, _options.AllowInsecureCallbackUrl, ReservedFields);
        if (error is null && !MockPayAAmountConverter.TryToWire(request.Amount, out minorUnits, out error))
        {
            // error set by TryToWire
        }

        if (error is not null)
        {
            return RejectLocally(operation, request?.Reference, error);
        }

        // JSON body; the signature covers every field as text (amount as its integer digits), sign included in the body.
        var body = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [MockPayAFieldNames.MerchantId] = credentials.MerchantId,
            [MockPayAFieldNames.Reference] = request.Reference,
            [MockPayAFieldNames.Amount] = minorUnits,
            [MockPayAFieldNames.Currency] = request.Currency,
            [MockPayAFieldNames.CallbackUrl] = request.CallbackUrl.AbsoluteUri,
        };
        foreach (var option in request.ProviderOptions ?? new Dictionary<string, string>())
        {
            body[option.Key] = option.Value;
        }

        var signed = body.Select(f => new KeyValuePair<string, string?>(
            f.Key, f.Value is long number ? number.ToString(CultureInfo.InvariantCulture) : (string?)f.Value));
        body[MockPayAFieldNames.Sign] = MockPayASigner.Sign(signed, credentials.Secret);

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative))
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, JsonContentType),
        };
        return await SendAsync(operation, httpRequest, credentials, request.Reference, kind, cancellationToken);
    }

    private async Task<GatewayResult<ProviderTransaction>> SendAsync(
        string operation,
        HttpRequestMessage request,
        ProviderCredentials credentials,
        string reference,
        TransactionKind expectedKind,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var exchange = await GatewayHttp.SendAsync(_httpClient, request, Timeout, cancellationToken);
        var result = Interpret(exchange, credentials, reference, expectedKind);
        GatewayLogging.LogOutcome(_logger, ProviderName, operation, reference, result, stopwatch.Elapsed);
        return result;
    }

    internal static GatewayResult<ProviderTransaction> Interpret(
        HttpExchange exchange,
        ProviderCredentials credentials,
        string expectedReference,
        TransactionKind expectedKind)
    {
        var failure = GatewayHttp.ClassifyNonSuccess<ProviderTransaction>(exchange, WireParsing.ReadErrorBody);
        if (failure is not null)
        {
            return failure;
        }

        var status = exchange.StatusCode;
        if (!WireParsing.TryReadFlatJson(exchange.Body, out var fields))
        {
            return GatewayHttp.Malformed<ProviderTransaction>(GatewayErrorCodes.MalformedResponse, "Response is not a flat JSON object.", status);
        }

        if (!MockPayASigner.Verify(fields, fields.GetValueOrDefault(MockPayAFieldNames.Sign), credentials.Secret))
        {
            return GatewayHttp.Malformed<ProviderTransaction>(GatewayErrorCodes.InvalidSignature, "Response signature did not verify.", status);
        }

        MockPayAResponse? response;
        try
        {
            response = JsonSerializer.Deserialize<MockPayAResponse>(exchange.Body);
        }
        catch (JsonException)
        {
            response = null;
        }

        if (response is null ||
            response.Reference is null ||
            response.Amount <= 0 ||
            !WireParsing.IsCurrency(response.Currency) ||
            !WireParsing.TryMapKind(response.Type, out var kind) ||
            response.Status is null)
        {
            return GatewayHttp.Malformed<ProviderTransaction>(GatewayErrorCodes.MalformedResponse, "Response is missing required fields.", status);
        }

        if (response.Reference != expectedReference || response.MerchantId != credentials.MerchantId || kind != expectedKind)
        {
            return GatewayHttp.Malformed<ProviderTransaction>(GatewayErrorCodes.ReferenceMismatch, "Response does not match the request.", status);
        }

        if (response.Code != "0000")
        {
            return GatewayResult<ProviderTransaction>.Failure(
                GatewayStatus.Rejected, response.Code ?? "UNKNOWN", response.Message ?? "Provider declined the request.", status);
        }

        var transaction = new ProviderTransaction(
            response.MerchantId,
            response.Reference,
            string.IsNullOrEmpty(response.TransactionId) ? null : response.TransactionId,
            MockPayAAmountConverter.FromWire(response.Amount),
            response.Currency!,
            kind,
            WireParsing.MapStatus(response.Status),
            response.Status);

        return transaction.TransactionId is null
            ? GatewayResult<ProviderTransaction>.Incomplete(transaction, status!.Value)
            : GatewayResult<ProviderTransaction>.Success(transaction, status!.Value);
    }

    private GatewayResult<ProviderTransaction> RejectLocally(string operation, string? reference, string error)
    {
        var result = GatewayResult<ProviderTransaction>.Failure(GatewayStatus.Rejected, GatewayErrorCodes.ValidationFailed, error);
        GatewayLogging.LogOutcome(_logger, ProviderName, operation, reference, result, TimeSpan.Zero);
        return result;
    }
}
