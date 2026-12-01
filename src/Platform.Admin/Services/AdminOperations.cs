using System.Security.Claims;
using Gateway.Integration.Providers.MockPayA;
using Gateway.Integration.Providers.MockPayB;
using Microsoft.EntityFrameworkCore;
using Platform.Admin.Security;
using Platform.Core.Data;
using Platform.Core.Entities;
using Platform.Core.Services;

namespace Platform.Admin.Services;

/// <summary>
/// Everything the admin pages do goes through here. Each method checks the caller's role first (the UI only
/// hides buttons), reads through the read-only context, writes through Core services (which invalidate the
/// cache after commit) and records an audit entry with secrets masked. Secrets never leave this class.
/// </summary>
public sealed class AdminOperations(
    TenantService tenants,
    SupportKeyService supportKeys,
    ProviderAccountService accounts,
    AuditService audit,
    SecretProtector protector,
    IDbContextFactory<AppReadOnlyDbContext> readContexts)
{
    /// <summary>Providers the platform integrates with (names come from the integration module).</summary>
    public static readonly IReadOnlyList<string> ProviderNames = [MockPayAApiClient.ProviderName, MockPayBApiClient.ProviderName];

    /// <summary>Totals above this are reported as "at least" instead of being counted exactly.</summary>
    public const int CountCap = 10_000;

    public async Task<IReadOnlyList<TenantRow>> ListTenantsAsync(ClaimsPrincipal user, CancellationToken ct = default)
    {
        AdminGuard.RequireView(user);
        await using var db = await readContexts.CreateDbContextAsync(ct);
        return await db.Tenants
            .OrderBy(t => t.Name)
            .Select(t => new TenantRow(
                t.Id,
                t.Name,
                t.IsActive,
                t.CreatedAt,
                db.ProviderAccounts.Count(a => a.TenantId == t.Id && a.IsEnabled),
                t.WebhookUrl != null))
            .ToListAsync(ct);
    }

    public async Task<CreatedTenant> CreateTenantAsync(ClaimsPrincipal user, string name, CancellationToken ct = default)
    {
        AdminGuard.RequireAdminister(user);
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200)
        {
            throw new ArgumentException("Name is required (max 200 characters).", nameof(name));
        }

        var (tenant, apiKey) = await tenants.CreateAsync(name.Trim(), ct);
        await audit.WriteAsync(AdminGuard.UserName(user), "Tenant.Create", "Tenant", tenant.Id.ToString(), null,
            new Dictionary<string, object?> { ["Name"] = tenant.Name, ["ApiKey"] = apiKey }, ct);
        return new CreatedTenant(tenant.Id, apiKey);
    }

    public async Task SetTenantActiveAsync(ClaimsPrincipal user, Guid tenantId, bool active, CancellationToken ct = default)
    {
        AdminGuard.RequireAdminister(user);
        await tenants.SetActiveAsync(tenantId, active, ct);
        await audit.WriteAsync(AdminGuard.UserName(user), active ? "Tenant.Enable" : "Tenant.Disable", "Tenant", tenantId.ToString(),
            new Dictionary<string, object?> { ["IsActive"] = !active }, new Dictionary<string, object?> { ["IsActive"] = active }, ct);
    }

    /// <summary>Returns the new key once; only its hash is stored.</summary>
    public async Task<string> RotateApiKeyAsync(ClaimsPrincipal user, Guid tenantId, CancellationToken ct = default)
    {
        AdminGuard.RequireAdminister(user);
        var key = await tenants.RotateApiKeyAsync(tenantId, ct);
        await audit.WriteAsync(AdminGuard.UserName(user), "Tenant.RotateApiKey", "Tenant", tenantId.ToString(),
            new Dictionary<string, object?> { ["ApiKey"] = "(previous)" }, new Dictionary<string, object?> { ["ApiKey"] = key }, ct);
        return key;
    }

    /// <summary>Issues the tenant's read-only support key (shown once) and revokes the previous one.</summary>
    public async Task<string> IssueSupportKeyAsync(ClaimsPrincipal user, Guid tenantId, CancellationToken ct = default)
    {
        AdminGuard.RequireAdminister(user);
        var key = await supportKeys.IssueAsync(tenantId, ct);
        await audit.WriteAsync(AdminGuard.UserName(user), "Tenant.IssueSupportKey", "Tenant", tenantId.ToString(),
            null, new Dictionary<string, object?> { ["SupportApiKey"] = key }, ct);
        return key;
    }

    public async Task<TenantConfigView?> GetConfigAsync(ClaimsPrincipal user, Guid tenantId, CancellationToken ct = default)
    {
        AdminGuard.RequireView(user);
        await using var db = await readContexts.CreateDbContextAsync(ct);
        var tenant = await db.Tenants.Where(t => t.Id == tenantId)
            .Select(t => new { t.Id, t.Name, t.WebhookUrl, HasSecret = t.EncryptedWebhookSecret != null })
            .SingleOrDefaultAsync(ct);
        if (tenant is null)
        {
            return null;
        }

        // Project away EncryptedSecret: only "has a secret" ever reaches the browser.
        var list = await db.ProviderAccounts.Where(a => a.TenantId == tenantId).OrderBy(a => a.Provider)
            .Select(a => new ProviderAccountView(a.Provider, a.MerchantId, a.IsEnabled, a.EncryptedSecret != string.Empty))
            .ToListAsync(ct);
        return new TenantConfigView(tenant.Id, tenant.Name, tenant.WebhookUrl, tenant.HasSecret, list);
    }

    public async Task SaveConfigAsync(ClaimsPrincipal user, Guid tenantId, TenantConfigEdit edit, CancellationToken ct = default)
    {
        AdminGuard.RequireOperate(user);
        ArgumentNullException.ThrowIfNull(edit);
        var userName = AdminGuard.UserName(user);

        // Validate everything first so a bad entry cannot leave the tenant half saved.
        var used = edit.Accounts.Where(a => !a.IsUnused).ToList();
        foreach (var account in used)
        {
            if (!ProviderNames.Contains(account.Provider))
            {
                throw new ArgumentException($"Unknown provider '{account.Provider}'.", nameof(edit));
            }

            if (string.IsNullOrWhiteSpace(account.MerchantId) || account.MerchantId.Length > 64)
            {
                throw new ArgumentException($"{account.Provider}: merchant id is required (max 64).", nameof(edit));
            }
        }

        var webhookUrl = string.IsNullOrWhiteSpace(edit.WebhookUrl) ? null : new Uri(edit.WebhookUrl.Trim(), UriKind.Absolute);
        string? currentWebhook;
        await using (var db = await readContexts.CreateDbContextAsync(ct))
        {
            var tenant = await db.Tenants.Where(t => t.Id == tenantId).Select(t => new { t.WebhookUrl }).SingleOrDefaultAsync(ct)
                ?? throw new ArgumentException("Unknown tenant.", nameof(tenantId));
            currentWebhook = tenant.WebhookUrl;
        }

        var changes = used.Select(a => new ProviderAccountChange(a.Provider, a.MerchantId.Trim(), a.NewSecret, a.IsEnabled)).ToList();
        var previous = await accounts.SaveManyAsync(tenantId, changes, ct);
        var entries = changes.Select((change, i) => new AuditEntry(
                previous[i] is null ? "ProviderAccount.Create" : "ProviderAccount.Update",
                "ProviderAccount",
                $"{tenantId}/{change.Provider}",
                previous[i] is { } old ? new Dictionary<string, object?> { ["MerchantId"] = old.MerchantId, ["IsEnabled"] = old.IsEnabled } : null,
                new Dictionary<string, object?>
                {
                    ["MerchantId"] = change.MerchantId,
                    ["IsEnabled"] = change.IsEnabled,
                    ["Secret"] = string.IsNullOrWhiteSpace(change.NewSecret) ? null : change.NewSecret,
                }))
            .ToList();

        if (webhookUrl?.AbsoluteUri != currentWebhook || !string.IsNullOrEmpty(edit.NewWebhookSecret))
        {
            await tenants.SetWebhookAsync(tenantId, webhookUrl, edit.NewWebhookSecret, protector, ct);
            entries.Add(new AuditEntry("Tenant.Webhook", "Tenant", tenantId.ToString(),
                new Dictionary<string, object?> { ["WebhookUrl"] = currentWebhook },
                new Dictionary<string, object?> { ["WebhookUrl"] = webhookUrl?.AbsoluteUri, ["WebhookSecret"] = edit.NewWebhookSecret }));
        }

        await audit.WriteManyAsync(userName, entries, ct);
    }

    /// <summary>Feature toggle: switch a tenant's provider channel on or off.</summary>
    public async Task SetProviderEnabledAsync(ClaimsPrincipal user, Guid tenantId, string provider, bool enabled, CancellationToken ct = default)
    {
        AdminGuard.RequireOperate(user);
        await accounts.SetEnabledAsync(tenantId, provider, enabled, ct);
        await audit.WriteAsync(AdminGuard.UserName(user), "ProviderAccount.Toggle", "ProviderAccount", $"{tenantId}/{provider}",
            new Dictionary<string, object?> { ["IsEnabled"] = !enabled }, new Dictionary<string, object?> { ["IsEnabled"] = enabled }, ct);
    }

    public async Task<PagedResult<TransactionRow>> SearchTransactionsAsync(ClaimsPrincipal user, TransactionFilter filter, CancellationToken ct = default)
    {
        AdminGuard.RequireView(user);
        ArgumentNullException.ThrowIfNull(filter);
        var size = Math.Clamp(filter.PageSize, 5, 100);

        await using var db = await readContexts.CreateDbContextAsync(ct);
        IQueryable<MoneyTransaction> query = filter.Kind == "payouts" ? db.Payouts : db.Payments;
        if (Enum.TryParse<PaymentStatus>(filter.Status, out var status))
        {
            query = query.Where(t => t.Status == status);
        }

        if (!string.IsNullOrWhiteSpace(filter.Provider))
        {
            query = query.Where(t => t.Provider == filter.Provider);
        }

        if (filter.From is { } from)
        {
            var start = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            query = query.Where(t => t.CreatedAt >= start);
        }

        if (filter.To is { } to)
        {
            var end = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            query = query.Where(t => t.CreatedAt < end);
        }

        if (!string.IsNullOrWhiteSpace(filter.Reference))
        {
            query = query.Where(t => t.Reference.StartsWith(filter.Reference.Trim()));
        }

        // Counting every matching row costs a scan of all of them; past CountCap the page only says "10,000+".
        var total = await query.Take(CountCap + 1).CountAsync(ct);
        var capped = total > CountCap;
        if (capped)
        {
            total = CountCap;
        }

        // Keyset paging: continue strictly after the previous page's last row (CreatedAt, then Id, descending),
        // which the (CreatedAt, Id) index serves directly, however deep the page. An unreadable cursor starts over.
        if (TransactionCursor.TryParse(filter.After, out var afterCreatedAt, out var afterId))
        {
            // "CreatedAt <= c AND (...)" rather than a plain OR: Postgres turns the first condition into the
            // index start point; with only the OR it walks every newer row first (10,103 blocks vs 30 at row 10,000).
            query = query.Where(t => t.CreatedAt <= afterCreatedAt && (t.CreatedAt < afterCreatedAt || t.Id.CompareTo(afterId) < 0));
        }

        // Page first, then names (one query for the page's distinct tenants, not a subquery per row).
        // One extra row tells whether an older page exists.
        var rows = await query
            .OrderByDescending(t => t.CreatedAt)
            .ThenByDescending(t => t.Id)
            .Take(size + 1)
            .Select(t => new { t.Id, t.TenantId, t.Reference, t.Amount, t.Currency, t.Provider, t.Status, t.ProviderTxnId, t.FailureCode, t.CreatedAt, t.UpdatedAt })
            .ToListAsync(ct);
        var next = rows.Count > size ? TransactionCursor.Format(rows[size - 1].CreatedAt, rows[size - 1].Id) : null;
        rows = rows.Take(size).ToList();

        var tenantIds = rows.Select(r => r.TenantId).Distinct().ToList();
        var names = tenantIds.Count == 0
            ? []
            : await db.Tenants.Where(x => tenantIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var items = rows.Select(t => new TransactionRow(
                t.TenantId, names.GetValueOrDefault(t.TenantId, "?"),
                t.Reference, t.Amount, t.Currency, t.Provider, t.Status.ToString(), t.ProviderTxnId, t.FailureCode, t.CreatedAt, t.UpdatedAt))
            .ToList();

        return new PagedResult<TransactionRow>(items, size, total, capped, next);
    }

    /// <summary>Callback log entries whose (truncated) body mentions the reference.</summary>
    public async Task<IReadOnlyList<CallbackLogRow>> CallbackLogsAsync(ClaimsPrincipal user, string provider, string reference, CancellationToken ct = default)
    {
        AdminGuard.RequireView(user);
        await using var db = await readContexts.CreateDbContextAsync(ct);
        return await db.CallbackLogs
            .Where(l => l.Provider == provider && l.RawBody.Contains(reference))
            .OrderByDescending(l => l.ReceivedAt)
            .Take(50)
            .Select(l => new CallbackLogRow(l.Id, l.Provider, l.SignatureValid, l.Outcome, l.ReceivedAt, l.ProcessedAt, l.RawBody))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<DailyTotal>> DailyTotalsAsync(ClaimsPrincipal user, int days, CancellationToken ct = default)
    {
        AdminGuard.RequireView(user);
        var since = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-Math.Clamp(days, 1, 90));
        await using var db = await readContexts.CreateDbContextAsync(ct);
        var rows = await db.DailyPaymentSummaries
            .Where(s => s.Day >= since)
            .GroupBy(s => new { s.Day, s.Provider, s.Status })
            .Select(g => new { g.Key.Day, g.Key.Provider, g.Key.Status, Count = g.Sum(x => x.PaymentCount), Amount = g.Sum(x => x.TotalAmount) })
            .OrderByDescending(d => d.Day).ThenBy(d => d.Provider).ThenBy(d => d.Status)
            .ToListAsync(ct);
        return rows.Select(r => new DailyTotal(r.Day, r.Provider, r.Status, r.Count, r.Amount)).ToList();
    }

    public async Task<IReadOnlyList<AuditRow>> AuditAsync(ClaimsPrincipal user, int take, CancellationToken ct = default)
    {
        AdminGuard.RequireView(user);
        await using var db = await readContexts.CreateDbContextAsync(ct);
        return await db.AuditLogs.OrderByDescending(a => a.At).Take(Math.Clamp(take, 1, 500))
            .Select(a => new AuditRow(a.At, a.UserName, a.Action, a.EntityType, a.EntityId, a.OldValues, a.NewValues))
            .ToListAsync(ct);
    }
}
