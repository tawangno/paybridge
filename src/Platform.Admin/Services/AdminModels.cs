namespace Platform.Admin.Services;

public sealed record TenantRow(Guid Id, string Name, bool IsActive, DateTimeOffset CreatedAt, int EnabledProviders, bool HasWebhook)
{
    /// <summary>"Configured" for the editor's badge: active with at least one enabled provider.</summary>
    public bool IsConfigured => IsActive && EnabledProviders > 0;
}

public sealed record CreatedTenant(Guid Id, string ApiKey);

/// <summary>A provider account as the browser sees it: never the secret, only whether one is stored.</summary>
public sealed record ProviderAccountView(string Provider, string? MerchantId, bool IsEnabled, bool HasSecret);

public sealed record TenantConfigView(Guid TenantId, string Name, string? WebhookUrl, bool HasWebhookSecret, IReadOnlyList<ProviderAccountView> Accounts);

/// <summary>Editable copy of one provider account. A blank <see cref="NewSecret"/> keeps the stored secret.</summary>
public sealed class ProviderAccountEdit
{
    public required string Provider { get; init; }

    public string MerchantId { get; set; } = string.Empty;

    public string? NewSecret { get; set; }

    public bool IsEnabled { get; set; }

    public bool HasSecret { get; init; }

    /// <summary>The account does not exist yet and nothing was entered: it is skipped on save.</summary>
    public bool IsUnused => !HasSecret && string.IsNullOrWhiteSpace(MerchantId) && string.IsNullOrWhiteSpace(NewSecret);
}

public sealed class TenantConfigEdit
{
    public string? WebhookUrl { get; set; }

    public string? NewWebhookSecret { get; set; }

    public List<ProviderAccountEdit> Accounts { get; init; } = [];

    public static TenantConfigEdit From(TenantConfigView view, IEnumerable<string> providers)
    {
        ArgumentNullException.ThrowIfNull(view);
        return new TenantConfigEdit
        {
            WebhookUrl = view.WebhookUrl,
            Accounts = providers.Select(p => view.Accounts.FirstOrDefault(a => a.Provider == p) is { } a
                    ? new ProviderAccountEdit { Provider = p, MerchantId = a.MerchantId ?? string.Empty, IsEnabled = a.IsEnabled, HasSecret = a.HasSecret }
                    : new ProviderAccountEdit { Provider = p, IsEnabled = false, HasSecret = false })
                .ToList(),
        };
    }

    /// <summary>Value fingerprint for dirty tracking (secrets count as a change only when typed).</summary>
    public string Fingerprint() =>
        string.Join("|", new[] { WebhookUrl ?? string.Empty, string.IsNullOrEmpty(NewWebhookSecret) ? "-" : "S" }
            .Concat(Accounts.Select(a => $"{a.Provider}:{a.MerchantId}:{a.IsEnabled}:{(string.IsNullOrEmpty(a.NewSecret) ? "-" : "S")}")));
}

public sealed record TransactionFilter(
    string Kind = "payments",
    string? Status = null,
    string? Provider = null,
    DateOnly? From = null,
    DateOnly? To = null,
    string? Reference = null,
    string? After = null,
    int PageSize = 25);

public sealed record TransactionRow(
    Guid TenantId,
    string TenantName,
    string Reference,
    decimal Amount,
    string Currency,
    string Provider,
    string Status,
    string? ProviderTxnId,
    string? FailureCode,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>One page of a newest-first list, paged by keyset (see <see cref="TransactionCursor"/>).</summary>
/// <param name="TotalIsCapped">True when there are more than <paramref name="TotalCount"/> rows (the count stopped at the cap).</param>
/// <param name="NextCursor">Pass as <c>After</c> to get the next (older) page; null on the last page.</param>
public sealed record PagedResult<T>(IReadOnlyList<T> Items, int PageSize, int TotalCount, bool TotalIsCapped = false, string? NextCursor = null)
{
    public int PageCount => Math.Max(1, (int)Math.Ceiling(TotalCount / (double)PageSize));

    public bool HasNext => NextCursor is not null;
}

/// <summary>
/// Position in a list ordered by CreatedAt, then Id, both descending: the last row of a page. The next page
/// starts strictly after it, so the database seeks with the index instead of skipping rows with OFFSET.
/// </summary>
public static class TransactionCursor
{
    public static string Format(DateTimeOffset createdAt, Guid id) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{createdAt.UtcTicks}.{id:N}");

    public static bool TryParse(string? cursor, out DateTimeOffset createdAt, out Guid id)
    {
        createdAt = default;
        id = default;
        var parts = cursor?.Split('.') ?? [];
        if (parts.Length != 2 ||
            !long.TryParse(parts[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var ticks) ||
            ticks < DateTimeOffset.MinValue.UtcTicks || ticks > DateTimeOffset.MaxValue.UtcTicks ||
            !Guid.TryParseExact(parts[1], "N", out id))
        {
            return false;
        }

        createdAt = new DateTimeOffset(ticks, TimeSpan.Zero);
        return true;
    }
}

public sealed record CallbackLogRow(long Id, string Provider, bool SignatureValid, string? Outcome, DateTimeOffset ReceivedAt, DateTimeOffset? ProcessedAt, string RawBody);

public sealed record DailyTotal(DateOnly Day, string Provider, string Status, long Count, decimal Amount);

public sealed record AuditRow(DateTimeOffset At, string UserName, string Action, string EntityType, string EntityId, string? OldValues, string? NewValues);
