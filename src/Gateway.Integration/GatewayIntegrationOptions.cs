namespace Gateway.Integration;

/// <summary>Settings for the integration module. Secrets are never configured here — they come per call.</summary>
public sealed class GatewayIntegrationOptions
{
    /// <summary>Allow plain-http callback URLs. Hosts set this only in Development.</summary>
    public bool AllowInsecureCallbackUrl { get; set; }

    public ProviderEndpointOptions MockPayA { get; set; } = new();

    public ProviderEndpointOptions MockPayB { get; set; } = new();
}

public sealed class ProviderEndpointOptions
{
    /// <summary>Provider API root, e.g. <c>https://mock.example/mockpay-a/</c>.</summary>
    public Uri? BaseAddress { get; set; }

    /// <summary>Per-request timeout; exceeding it yields <c>GatewayStatus.Timeout</c>.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);
}
