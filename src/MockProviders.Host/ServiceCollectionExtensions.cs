using MockProviders.Host.Common;
using MockProviders.Host.MockPayA;
using MockProviders.Host.MockPayB;

namespace MockProviders.Host;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddMockProviders(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<MockProviderOptions>()
            .Bind(configuration.GetSection(MockProviderOptions.SectionName))
            .Validate(
                o => o.MockPayA.Secret.Length >= MockProviderOptions.MinimumSecretLength,
                $"MockProviders:MockPayA:Secret must be set (min {MockProviderOptions.MinimumSecretLength} chars) via user-secrets or environment.")
            .Validate(
                o => o.MockPayB.Secret.Length >= MockProviderOptions.MinimumSecretLength,
                $"MockProviders:MockPayB:Secret must be set (min {MockProviderOptions.MinimumSecretLength} chars) via user-secrets or environment.")
            .Validate(o => o.CallbackDelay >= TimeSpan.Zero, "MockProviders:CallbackDelay must not be negative.")
            .Validate(o => o.SimulatedTimeout >= TimeSpan.Zero, "MockProviders:SimulatedTimeout must not be negative.")
            .ValidateOnStart();

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<TransactionStore>();
        services.AddSingleton<CallbackQueue>();
        services.AddHostedService<CallbackDispatcher>();
        services.AddHttpClient(MockProviderHttp.CallbackClientName, client => client.Timeout = TimeSpan.FromSeconds(10));

        services.AddSingleton<MockPayAHandler>();
        services.AddSingleton<ICallbackRequestFactory, MockPayACallbackFactory>();

        services.AddSingleton<MockPayBHandler>();
        services.AddSingleton<ICallbackRequestFactory, MockPayBCallbackFactory>();

        return services;
    }
}
