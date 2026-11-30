using System.Collections.Concurrent;
using System.Globalization;
using Gateway.Integration.Abstractions;

namespace Gateway.Integration.Tests.TestSupport;

public sealed record LogEntry(string Level, string Category, string Message, Exception? Exception, IReadOnlyDictionary<string, object?> Properties)
{
    /// <summary>Everything a log sink could ever render, flattened for leak checks.</summary>
    public string Rendered =>
        string.Join(
            " | ",
            new[] { Level, Category, Message, Exception?.ToString() ?? string.Empty }
                .Concat(Properties.Select(p => $"{p.Key}={Convert.ToString(p.Value, CultureInfo.InvariantCulture)}")));
}

/// <summary>Captures every log call from every logger it creates.</summary>
public sealed class RecordingGatewayLoggerFactory : IGatewayLoggerFactory
{
    private readonly ConcurrentQueue<LogEntry> _entries = new();

    public IReadOnlyList<LogEntry> Entries => _entries.ToArray();

    public string AllText => string.Join(Environment.NewLine, _entries.Select(e => e.Rendered));

    public IGatewayLogger CreateLogger(string category) => new Logger(category, _entries);

    private sealed class Logger(string category, ConcurrentQueue<LogEntry> entries) : IGatewayLogger
    {
        public void Info(string message, IReadOnlyDictionary<string, object?>? properties = null) =>
            entries.Enqueue(new LogEntry("Info", category, message, null, properties ?? new Dictionary<string, object?>()));

        public void Warn(string message, IReadOnlyDictionary<string, object?>? properties = null) =>
            entries.Enqueue(new LogEntry("Warn", category, message, null, properties ?? new Dictionary<string, object?>()));

        public void Error(string message, Exception? exception = null, IReadOnlyDictionary<string, object?>? properties = null) =>
            entries.Enqueue(new LogEntry("Error", category, message, exception, properties ?? new Dictionary<string, object?>()));
    }
}
