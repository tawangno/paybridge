using System.Collections;
using Gateway.Integration.Abstractions;
using Microsoft.Extensions.Logging;

namespace Gateway.Integration.Common;

/// <summary>Adapts <see cref="IGatewayLogger"/> to Microsoft.Extensions.Logging with structured properties.</summary>
public sealed class MicrosoftGatewayLoggerFactory(ILoggerFactory loggerFactory) : IGatewayLoggerFactory
{
    public IGatewayLogger CreateLogger(string category) =>
        new Adapter((loggerFactory ?? throw new ArgumentNullException(nameof(loggerFactory))).CreateLogger(category));

    private sealed class Adapter(ILogger logger) : IGatewayLogger
    {
        public void Info(string message, IReadOnlyDictionary<string, object?>? properties = null) =>
            Write(LogLevel.Information, message, null, properties);

        public void Warn(string message, IReadOnlyDictionary<string, object?>? properties = null) =>
            Write(LogLevel.Warning, message, null, properties);

        public void Error(string message, Exception? exception = null, IReadOnlyDictionary<string, object?>? properties = null) =>
            Write(LogLevel.Error, message, exception, properties);

        private void Write(LogLevel level, string message, Exception? exception, IReadOnlyDictionary<string, object?>? properties)
        {
            if (!logger.IsEnabled(level))
            {
                return;
            }

            logger.Log(level, default, new State(message, properties), exception, static (state, _) => state.ToString());
        }
    }

    /// <summary>Structured state: sinks see each property as a field plus the message.</summary>
    private sealed class State(string message, IReadOnlyDictionary<string, object?>? properties) : IReadOnlyList<KeyValuePair<string, object?>>
    {
        private readonly KeyValuePair<string, object?>[] _items =
            [.. (properties ?? new Dictionary<string, object?>()), new("{OriginalFormat}", message)];

        public int Count => _items.Length;

        public KeyValuePair<string, object?> this[int index] => _items[index];

        public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() => ((IEnumerable<KeyValuePair<string, object?>>)_items).GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public override string ToString() =>
            _items.Length == 1
                ? message
                : $"{message} ({string.Join(", ", _items.SkipLast(1).Select(p => $"{p.Key}={p.Value}"))})";
    }
}
