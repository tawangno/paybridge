using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Platform.Core.Data;
using Platform.Core.Entities;

namespace Platform.Core.Services;

/// <summary>Writes audit entries; any property whose name looks secret is replaced with <c>***</c>.</summary>
public sealed class AuditService(IDbContextFactory<AppDbContext> contexts, TimeProvider clock)
{
    public const string Masked = "***";

    private static readonly string[] SecretMarkers = ["secret", "password", "apikey", "token"];

    public async Task WriteAsync(
        string userName,
        string action,
        string entityType,
        string entityId,
        IReadOnlyDictionary<string, object?>? oldValues,
        IReadOnlyDictionary<string, object?>? newValues,
        CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        db.AuditLogs.Add(new AuditLog
        {
            At = clock.GetUtcNow(),
            UserName = userName,
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            OldValues = Serialize(oldValues),
            NewValues = Serialize(newValues),
        });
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
