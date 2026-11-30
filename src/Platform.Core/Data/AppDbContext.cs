using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Platform.Core.Entities;

namespace Platform.Core.Data;

/// <summary>Read-write context. Owns the migrations and the Data Protection key ring.</summary>
public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options), IDataProtectionKeyContext
{
    public DbSet<Tenant> Tenants => Set<Tenant>();

    public DbSet<ProviderAccount> ProviderAccounts => Set<ProviderAccount>();

    public DbSet<SupportApiKey> SupportApiKeys => Set<SupportApiKey>();

    public DbSet<Payment> Payments => Set<Payment>();

    public DbSet<Payout> Payouts => Set<Payout>();

    public DbSet<LedgerEntry> LedgerEntries => Set<LedgerEntry>();

    public DbSet<CallbackLog> CallbackLogs => Set<CallbackLog>();

    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();

    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    public DbSet<ReconciliationResult> ReconciliationResults => Set<ReconciliationResult>();

    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => PayBridgeModel.Configure(modelBuilder);
}

/// <summary>
/// Read-only context (no tracking, separate connection string so it can point at a replica).
/// Any attempt to save throws.
/// </summary>
public class AppReadOnlyDbContext(DbContextOptions<AppReadOnlyDbContext> options) : DbContext(options)
{
    public IQueryable<Tenant> Tenants => Set<Tenant>();

    public IQueryable<ProviderAccount> ProviderAccounts => Set<ProviderAccount>();

    public IQueryable<SupportApiKey> SupportApiKeys => Set<SupportApiKey>();

    public IQueryable<Payment> Payments => Set<Payment>();

    public IQueryable<Payout> Payouts => Set<Payout>();

    public IQueryable<LedgerEntry> LedgerEntries => Set<LedgerEntry>();

    public IQueryable<CallbackLog> CallbackLogs => Set<CallbackLog>();

    public IQueryable<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    public IQueryable<ReconciliationResult> ReconciliationResults => Set<ReconciliationResult>();

    public IQueryable<AuditLog> AuditLogs => Set<AuditLog>();

    public IQueryable<DailyPaymentSummary> DailyPaymentSummaries => Set<DailyPaymentSummary>();

    public override int SaveChanges(bool acceptAllChangesOnSuccess) =>
        throw new InvalidOperationException("AppReadOnlyDbContext is read-only.");

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("AppReadOnlyDbContext is read-only.");

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);
        optionsBuilder.UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder) => PayBridgeModel.Configure(modelBuilder);
}
