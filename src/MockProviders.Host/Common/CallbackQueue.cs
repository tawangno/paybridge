using System.Threading.Channels;

namespace MockProviders.Host.Common;

/// <summary>
/// Work item for the dispatcher. After the callback delay the transaction becomes SUCCESS and the
/// callback is delivered <see cref="Deliveries"/> times (0 = settle silently, no callback).
/// </summary>
public sealed record CallbackJob(MockTransaction Transaction, int Deliveries, string? CorrelationId = null);

/// <summary>Unbounded channel between request handlers and <see cref="CallbackDispatcher"/>.</summary>
public sealed class CallbackQueue
{
    private readonly Channel<CallbackJob> _channel = Channel.CreateUnbounded<CallbackJob>(
        new UnboundedChannelOptions { SingleReader = true });

    public ChannelReader<CallbackJob> Reader => _channel.Reader;

    public void Enqueue(CallbackJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentOutOfRangeException.ThrowIfNegative(job.Deliveries);

        // Unbounded channel: TryWrite only fails after completion, which never happens.
        _channel.Writer.TryWrite(job);
    }
}
