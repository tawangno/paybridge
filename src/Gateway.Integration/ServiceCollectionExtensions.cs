using Gateway.Integration.Abstractions;
using Gateway.Integration.Common;
using Gateway.Integration.Providers.MockPayA;
using Gateway.Integration.Providers.MockPayB;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Gateway.Integration;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers both providers, <see cref="IPaymentProviderRegistry"/> and typed HttpClients.
    /// Each client's timeout is enforced by the client itself, so <see cref="HttpClient.Timeout"/> is disabled.
    /// An existing <see cref="IGatewayLoggerFactory"/> registration wins; otherwise logs go to ILogger.
    /// </summary>
    public static IServiceCollection AddGatewayIntegration(this IServiceCollection services, Action<GatewayIntegrationOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services.AddOptions<GatewayIntegrationOptions>()
            .Configure(configure)
            .Validate(o => IsValid(o.MockPayA), "GatewayIntegration MockPayA needs an absolute BaseAddress and a positive Timeout.")
            .Validate(o => IsValid(o.MockPayB), "GatewayIntegration MockPayB needs an absolute BaseAddress and a positive Timeout.");

        // AddHttpClient registers logging, so an ILoggerFactory is always available.
        services.TryAddSingleton<IGatewayLoggerFactory, MicrosoftGatewayLoggerFactory>();

        services.AddHttpClient<MockPayAApiClient>((sp, client) => Configure(client, sp.GetRequiredService<IOptions<GatewayIntegrationOptions>>().Value.MockPayA));
        services.AddHttpClient<MockPayBApiClient>((sp, client) => Configure(client, sp.GetRequiredService<IOptions<GatewayIntegrationOptions>>().Value.MockPayB));

        services.TryAddSingleton<MockPayACallbackVerifier>();
        services.TryAddSingleton<MockPayBCallbackVerifier>();
        services.AddTransient<IPaymentProvider, MockPayAProvider>();
        services.AddTransient<IPaymentProvider, MockPayBProvider>();
        services.TryAddTransient<IPaymentProviderRegistry, PaymentProviderRegistry>();

        return services;
    }

    private static bool IsValid(ProviderEndpointOptions endpoint) =>
        endpoint.BaseAddress is { IsAbsoluteUri: true } && endpoint.Timeout > TimeSpan.Zero;

    private static void Configure(HttpClient client, ProviderEndpointOptions endpoint)
    {
        var baseAddress = endpoint.BaseAddress!.AbsoluteUri;
        client.BaseAddress = new Uri(baseAddress.EndsWith('/') ? baseAddress : baseAddress + "/");
        client.Timeout = Timeout.InfiniteTimeSpan;
    }
}
