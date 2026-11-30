using System.Collections.Concurrent;

namespace MockProviders.Host.Common;

/// <summary>In-memory store; references are unique per provider, kind and merchant.</summary>
public sealed class TransactionStore
{
    private readonly ConcurrentDictionary<StoreKey, MockTransaction> _items = new();

    /// <summary>Adds the transaction; returns false when the reference already exists.</summary>
    public bool TryAdd(MockTransaction transaction) =>
        _items.TryAdd(StoreKey.For(transaction), transaction);

    public MockTransaction? Find(string provider, TransactionKind kind, string merchantId, string reference) =>
        _items.TryGetValue(new StoreKey(provider, kind, merchantId, reference), out var transaction)
            ? transaction
            : null;

    private readonly record struct StoreKey(string Provider, TransactionKind Kind, string MerchantId, string Reference)
    {
        public static StoreKey For(MockTransaction t) => new(t.Provider, t.Kind, t.MerchantId, t.Reference);
    }
}
