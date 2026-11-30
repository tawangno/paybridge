namespace Gateway.Integration.Abstractions;

/// <summary>
/// Minimal structured logger for the integration layer. Callers must never pass secrets,
/// signatures or raw payloads as message text or property values.
/// </summary>
public interface IGatewayLogger
{
    void Info(string message, IReadOnlyDictionary<string, object?>? properties = null);

    void Warn(string message, IReadOnlyDictionary<string, object?>? properties = null);

    void Error(string message, Exception? exception = null, IReadOnlyDictionary<string, object?>? properties = null);
}

public interface IGatewayLoggerFactory
{
    IGatewayLogger CreateLogger(string category);
}

/// <summary>Logger that discards everything.</summary>
public sealed class NullGatewayLogger : IGatewayLogger
{
    public static readonly NullGatewayLogger Instance = new();

    private NullGatewayLogger()
    {
    }

    public void Info(string message, IReadOnlyDictionary<string, object?>? properties = null)
    {
    }

    public void Warn(string message, IReadOnlyDictionary<string, object?>? properties = null)
    {
    }

    public void Error(string message, Exception? exception = null, IReadOnlyDictionary<string, object?>? properties = null)
    {
    }
}

public sealed class NullGatewayLoggerFactory : IGatewayLoggerFactory
{
    public static readonly NullGatewayLoggerFactory Instance = new();

    private NullGatewayLoggerFactory()
    {
    }

    public IGatewayLogger CreateLogger(string category) => NullGatewayLogger.Instance;
}
