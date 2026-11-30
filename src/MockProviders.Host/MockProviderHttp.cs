namespace MockProviders.Host;

/// <summary>Shared names used by the host and by tests.</summary>
public static class MockProviderHttp
{
    /// <summary>Named <see cref="HttpClient"/> used to deliver callbacks.</summary>
    public const string CallbackClientName = "mock-provider-callbacks";

    public const string MockPayA = "mockpay-a";
    public const string MockPayB = "mockpay-b";
}
