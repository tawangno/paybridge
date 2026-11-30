namespace MockProviders.Host;

/// <summary>Configuration for the simulated providers (section <c>MockProviders</c>).</summary>
public sealed class MockProviderOptions
{
    public const string SectionName = "MockProviders";

    /// <summary>Minimum secret length accepted at startup.</summary>
    public const int MinimumSecretLength = 16;

    public ProviderSecretOptions MockPayA { get; set; } = new();

    public ProviderSecretOptions MockPayB { get; set; } = new();

    /// <summary>Delay before a callback is sent (spec: 2 seconds).</summary>
    public TimeSpan CallbackDelay { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>How long the <c>timeout</c> simulation holds the response (spec: 30 seconds).</summary>
    public TimeSpan SimulatedTimeout { get; set; } = TimeSpan.FromSeconds(30);
}

public sealed class ProviderSecretOptions
{
    /// <summary>Shared signing secret. Supplied via user-secrets or environment, never appsettings.</summary>
    public string Secret { get; set; } = string.Empty;
}
