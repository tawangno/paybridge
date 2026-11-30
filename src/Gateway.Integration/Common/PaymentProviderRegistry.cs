using Gateway.Integration.Abstractions;

namespace Gateway.Integration.Common;

public sealed class PaymentProviderRegistry : IPaymentProviderRegistry
{
    private readonly Dictionary<string, IPaymentProvider> _providers;

    public PaymentProviderRegistry(IEnumerable<IPaymentProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);
        _providers = new Dictionary<string, IPaymentProvider>(StringComparer.OrdinalIgnoreCase);
        foreach (var provider in providers)
        {
            if (!_providers.TryAdd(provider.Name, provider))
            {
                throw new InvalidOperationException($"Provider '{provider.Name}' is registered more than once.");
            }
        }
    }

    public IReadOnlyCollection<string> Names => _providers.Keys;

    public bool TryGet(string name, out IPaymentProvider provider) =>
        _providers.TryGetValue(name ?? string.Empty, out provider!);
}
