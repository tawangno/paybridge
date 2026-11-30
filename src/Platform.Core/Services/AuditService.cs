using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Platform.Core.Data;
using Platform.Core.Entities;

namespace Platform.Core.Services;

/// <summary>One audit entry; values are masked when written.</summary>
public sealed record AuditEntry(
    string Action,
    string EntityType,
    string EntityId,
    IReadOnlyDictionary<string, object?>? OldValues,
    IReadOnlyDictionary<string, object?>? NewValues);

/// <summary>Writes audit entries; any property whose name looks secret is replaced with <c>***</c>.</summary>
public sealed class AuditService(IDbContextFactory<AppDbContext> contexts, TimeProvider clock)
{
    public const string Masked = "***";

    private static readonly string[] SecretMarkers = ["secret", "password", "apikey", "token"];

    public Task WriteAsync(
        string userName,
        string action,
        string entityType,
        string entityId,
        IReadOnlyDictionary<string, object?>? oldValues,
        IReadOnlyDictionary<string, object?>? newValues,
        CancellationToken cancellationToken) =>
        WriteManyAsync(userName, [new AuditEntry(action, entityType, entityId, oldValues, newValues)], cancellationToken);

    /// <summary>Writes several entries in one round trip.</summary>
    public async Task WriteManyAsync(string userName, IReadOnlyCollection<AuditEntry> entries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count == 0)
        {
            return;
        }

        var at = clock.GetUtcNow();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        db.AuditLogs.AddRange(entries.Select(e => new AuditLog
        {
            At = at,
            UserName = userName,
            Action = e.Action,
            EntityType = e.EntityType,
            EntityId = e.EntityId,
            OldValues = Serialize(e.OldValues),
            NewValues = Serialize(e.NewValues),
        }));
        await db.SaveChangesAsync(cancellationToken);
    }

    public static IReadOnlyDictionary<string, object?> Mask(IReadOnlyDictionary<string, object?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return values.ToDictionary(
            kv => kv.Key,
            kv => IsSecret(kv.Key) && kv.Value is not null ? Masked : kv.Value,
            StringComparer.Ordinal);
    }

    public static bool IsSecret(string propertyName) =>
        SecretMarkers.Any(m => propertyName.Replace("_", string.Empty, StringComparison.Ordinal).Contains(m, StringComparison.OrdinalIgnoreCase));

    private static string? Serialize(IReadOnlyDictionary<string, object?>? values) =>
        values is null ? null : JsonSerializer.Serialize(Mask(values));
}
