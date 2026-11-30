extern alias MockHost;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MockHost::MockProviders.Host;

namespace Platform.Api.IntegrationTests.MockProviders;

/// <summary>Fake secrets used only by tests.</summary>
public static class TestSecrets
{
    public const string MockPayA = "test-secret-mockpay-a-0123456789";
    public const string MockPayB = "test-secret-mockpay-b-0123456789";
}

/// <summary>Runs MockProviders.Host in memory with fake secrets, short delays and recorded callbacks.</summary>
public sealed class MockProvidersFactory : WebApplicationFactory<MockProvidersHostMarker>
{
    public static readonly TimeSpan CallbackDelay = TimeSpan.FromMilliseconds(50);
    public static readonly TimeSpan SimulatedTimeout = TimeSpan.FromMilliseconds(400);

    public RecordingCallbackHandler Callbacks { get; } = new();

    /// <summary>Extra configuration applied last; lets a test override or blank out values.</summary>
    public Dictionary<string, string?> Overrides { get; } = new(StringComparer.Ordinal);

    /// <summary>Extra service registrations applied after the host's own.</summary>
    public Action<IServiceCollection>? ConfigureTestServices { get; set; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");

        builder.ConfigureAppConfiguration((_, config) =>
        {
            var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["MockProviders:MockPayA:Secret"] = TestSecrets.MockPayA,
                ["MockProviders:MockPayB:Secret"] = TestSecrets.MockPayB,
                ["MockProviders:CallbackDelay"] = CallbackDelay.ToString("c", System.Globalization.CultureInfo.InvariantCulture),
                ["MockProviders:SimulatedTimeout"] = SimulatedTimeout.ToString("c", System.Globalization.CultureInfo.InvariantCulture),
            };
            foreach (var (key, value) in Overrides)
            {
                settings[key] = value;
            }

            config.AddInMemoryCollection(settings);
        });

        builder.ConfigureServices(services =>
        {
            services.AddHttpClient(MockProviderHttp.CallbackClientName)
                .ConfigurePrimaryHttpMessageHandler(() => Callbacks);
            ConfigureTestServices?.Invoke(services);
        });
    }
}
