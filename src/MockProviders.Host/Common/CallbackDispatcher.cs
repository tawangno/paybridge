using Microsoft.Extensions.Options;

namespace MockProviders.Host.Common;

/// <summary>
/// Reads <see cref="CallbackJob"/>s and, after the configured delay, settles the transaction and
/// POSTs the provider's signed callback. Jobs run concurrently so one slow target never blocks others.
/// </summary>
public sealed partial class CallbackDispatcher(
    CallbackQueue queue,
    IEnumerable<ICallbackRequestFactory> factories,
    IHttpClientFactory httpClientFactory,
    IOptions<MockProviderOptions> options,
    TimeProvider timeProvider,
    ILogger<CallbackDispatcher> logger) : BackgroundService
{
    private readonly Dictionary<string, ICallbackRequestFactory> _factories =
        factories.ToDictionary(f => f.Provider, StringComparer.Ordinal);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var job in queue.Reader.ReadAllAsync(stoppingToken))
            {
                _ = ProcessAsync(job, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host shutting down.
        }
    }

    private async Task ProcessAsync(CallbackJob job, CancellationToken stoppingToken)
    {
        var transaction = job.Transaction;
        try
        {
            await Task.Delay(options.Value.CallbackDelay, timeProvider, stoppingToken);
            transaction.Status = TransactionStatus.Success;

            for (var attempt = 1; attempt <= job.Deliveries; attempt++)
            {
                await DeliverAsync(transaction, attempt, job.CorrelationId, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host shutting down.
        }
#pragma warning disable CA1031 // A failing background job must never take the dispatcher down.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogJobFailed(logger, ex, transaction.Provider, transaction.Reference);
        }
    }

    private async Task DeliverAsync(MockTransaction transaction, int attempt, string? correlationId, CancellationToken stoppingToken)
    {
        using var request = _factories[transaction.Provider].Create(transaction);
        if (correlationId is not null)
        {
            request.Headers.TryAddWithoutValidation(MockCorrelation.HeaderName, correlationId);
        }

        var client = httpClientFactory.CreateClient(MockProviderHttp.CallbackClientName);
        try
        {
            using var response = await client.SendAsync(request, stoppingToken);
            LogDelivered(logger, transaction.Provider, transaction.Reference, attempt, (int)response.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !stoppingToken.IsCancellationRequested)
        {
            LogDeliveryFailed(logger, transaction.Provider, transaction.Reference, attempt, ex.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Callback {Provider}/{Reference} attempt {Attempt} answered {StatusCode}")]
    private static partial void LogDelivered(ILogger logger, string provider, string reference, int attempt, int statusCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Callback {Provider}/{Reference} attempt {Attempt} failed: {ErrorType}")]
    private static partial void LogDeliveryFailed(ILogger logger, string provider, string reference, int attempt, string errorType);

    [LoggerMessage(Level = LogLevel.Error, Message = "Callback job {Provider}/{Reference} failed")]
    private static partial void LogJobFailed(ILogger logger, Exception exception, string provider, string reference);
}
