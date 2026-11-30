using System.Collections.Frozen;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;
using Gateway.Integration.Abstractions;
using Gateway.Integration.Common;
using Gateway.Integration.Providers.MockPayB.Contract;
using Microsoft.Extensions.Options;

namespace Gateway.Integration.Providers.MockPayB;

/// <summary>HTTP client for MockPay B (JSON both ways, signature in <c>X-Signature</c>).</summary>
public sealed class MockPayBApiClient
{
    public const string ProviderName = "mockpay-b";

    private const string JsonMediaType = "application/json";

    internal static readonly FrozenSet<string> ReservedFields = new[]
    {
        MockPayBFieldNames.MerchantId, MockPayBFieldNames.Reference, MockPayBFieldNames.Amount,
        MockPayBFieldNames.Currency, MockPayBFieldNames.CallbackUrl, MockPayBFieldNames.TransactionId,
        MockPayBFieldNames.Status, MockPayBFieldNames.Type, MockPayBFieldNames.Code, MockPayBFieldNames.Message,
    }.ToFrozenSet(StringComparer.Ordinal);

    private readonly HttpClient _httpClient;
    private readonly GatewayIntegrationOptions _options;
    private readonly IGatewayLogger _logger;

    public MockPayBApiClient(HttpClient httpClient, IOptions<GatewayIntegrationOptions> options, IGatewayLoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(loggerFactory);

        _httpClient = httpClient;
        _options = options.Value;
        _logger = loggerFactory.CreateLogger(typeof(MockPayBApiClient).FullName!);
    }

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

        var canonical = Canonical(new MockPayBQuerySignature { MerchantId = credentials.MerchantId, Reference = reference });
        var uri = new Uri(
            $"{path}/{Uri.EscapeDataString(reference)}?{MockPayBFieldNames.MerchantId}={Uri.EscapeDataString(credentials.MerchantId)}",
            UriKind.Relative);

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Add(MockPayBFieldNames.SignatureHeader, MockPayBSigner.SignCanonical(canonical, credentials.Secret));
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
        var wireAmount = string.Empty;
        var error = RequestValidator.ValidateCreate(credentials, request, _options.AllowInsecureCallbackUrl, ReservedFields);
        if (error is null && !MockPayBAmountConverter.TryToWire(request.Amount, out wireAmount, out error))
        {
            // error set by TryToWire
        }

        if (error is not null)
        {
            return RejectLocally(operation, request?.Reference, error);
        }

        var body = Canonical(new MockPayBCreateRequest
        {
            MerchantId = credentials.MerchantId,
            Reference = request.Reference,
            Amount = wireAmount,
            Currency = request.Currency,
            CallbackUrl = request.CallbackUrl.AbsoluteUri,
            Extra = request.ProviderOptions?.ToDictionary(o => o.Key, o => JsonSerializer.SerializeToElement(o.Value), StringComparer.Ordinal),
        });

        var content = new ByteArrayContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue(JsonMediaType);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative)) { Content = content };
        httpRequest.Headers.Add(MockPayBFieldNames.SignatureHeader, MockPayBSigner.SignCanonical(body, credentials.Secret));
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
        var exchange = await GatewayHttp.SendAsync(_httpClient, request, _options.MockPayB.Timeout, cancellationToken);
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
        byte[] canonical;
        MockPayBMessage? message;
        try
        {
            canonical = JsonCanonicalizer.Canonicalize(exchange.Body);
            message = JsonSerializer.Deserialize<MockPayBMessage>(canonical);
        }
        catch (JsonException)
        {
            return GatewayHttp.Malformed<ProviderTransaction>(GatewayErrorCodes.MalformedResponse, "Response is not valid JSON.", status);
        }

        if (!MockPayBSigner.VerifyCanonical(canonical, exchange.GetHeader(MockPayBFieldNames.SignatureHeader), credentials.Secret))
        {
            return GatewayHttp.Malformed<ProviderTransaction>(GatewayErrorCodes.InvalidSignature, "Response signature did not verify.", status);
        }

        var parsed = TryParse(message, out var transaction);
        if (!parsed)
        {
            return GatewayHttp.Malformed<ProviderTransaction>(GatewayErrorCodes.MalformedResponse, "Response is missing required fields.", status);
        }

        if (transaction!.Reference != expectedReference || transaction.MerchantId != credentials.MerchantId || transaction.Kind != expectedKind)
        {
            return GatewayHttp.Malformed<ProviderTransaction>(GatewayErrorCodes.ReferenceMismatch, "Response does not match the request.", status);
        }

        if (message!.Code != "0000")
        {
            return GatewayResult<ProviderTransaction>.Failure(
                GatewayStatus.Rejected, message.Code ?? "UNKNOWN", message.Message ?? "Provider declined the request.", status);
        }

        return transaction.TransactionId is null
            ? GatewayResult<ProviderTransaction>.Incomplete(transaction, status!.Value)
            : GatewayResult<ProviderTransaction>.Success(transaction, status!.Value);
    }

    /// <summary>Shared by responses and callbacks: requires every field except transactionId.</summary>
    internal static bool TryParse(MockPayBMessage? message, out ProviderTransaction? transaction)
    {
        transaction = null;
        if (message is null ||
            string.IsNullOrEmpty(message.MerchantId) ||
            RequestValidator.ValidateReference(message.Reference) is not null ||
            !MockPayBAmountConverter.TryFromWire(message.Amount, out var amount) ||
            amount <= 0 ||
            !WireParsing.IsCurrency(message.Currency) ||
            string.IsNullOrEmpty(message.Status) ||
            !WireParsing.TryMapKind(message.Type, out var kind))
        {
            return false;
        }

        transaction = new ProviderTransaction(
            message.MerchantId,
            message.Reference!,
            string.IsNullOrEmpty(message.TransactionId) ? null : message.TransactionId,
            amount,
            message.Currency!,
            kind,
            WireParsing.MapStatus(message.Status),
            message.Status);
        return true;
    }

    private static byte[] Canonical<T>(T payload) =>
        JsonCanonicalizer.Canonicalize(JsonSerializer.SerializeToUtf8Bytes(payload));

    private GatewayResult<ProviderTransaction> RejectLocally(string operation, string? reference, string error)
    {
        var result = GatewayResult<ProviderTransaction>.Failure(GatewayStatus.Rejected, GatewayErrorCodes.ValidationFailed, error);
        GatewayLogging.LogOutcome(_logger, ProviderName, operation, reference, result, TimeSpan.Zero);
        return result;
    }
}
