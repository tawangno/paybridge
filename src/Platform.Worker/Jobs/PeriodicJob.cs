using Microsoft.Extensions.Options;
using Platform.Core.Observability;

namespace Platform.Worker.Jobs;

/// <summary>Runs <see cref="RunOnceAsync"/> immediately and then every <see cref="Interval"/>; failures never stop the loop.</summary>
public abstract partial class PeriodicJob : BackgroundService
{
    private readonly IOptions<WorkerOptions> _options;
    private readonly ILogger _logger;

    protected PeriodicJob(IOptions<WorkerOptions> options, TimeProvider clock, ILogger logger)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        Clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    protected WorkerOptions Options => _options.Value;

    protected TimeProvider Clock { get; }

    protected abstract TimeSpan Interval { get; }

    public abstract Task RunOnceAsync(CancellationToken cancellationToken);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!Options.RunLoops)
        {
            return;
        }

        using var timer = new PeriodicTimer(Interval, Clock);
        do
        {
            // One correlation id per run: it tags the run's logs and every HTTP call it makes.
            using var correlation = CorrelationContext.Begin(_logger, CorrelationContext.NewId());
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // A failed run is logged; the next tick retries.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogRunFailed(_logger, ex, GetType().Name);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "{Job} run failed")]
    private static partial void LogRunFailed(ILogger logger, Exception exception, string job);
}
