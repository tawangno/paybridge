using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Platform.Core.Entities;

namespace Platform.Core.Data;

/// <summary>Model configuration shared by the read-write and read-only contexts.</summary>
internal static class PayBridgeModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<Tenant>(e =>
        {
            e.ToTable("tenants");
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.ApiKeyHash).HasMaxLength(64);
            e.Property(x => x.WebhookUrl).HasMaxLength(500);
            e.Property(x => x.EncryptedWebhookSecret).HasMaxLength(2000);
            e.HasIndex(x => x.ApiKeyHash).IsUnique();
        });

        model.Entity<SupportApiKey>(e =>
        {
            e.ToTable("support_api_keys");
            e.Property(x => x.KeyHash).HasMaxLength(64);
            e.Property(x => x.Purpose).HasConversion<string>().HasMaxLength(32).HasDefaultValue(SupportKeyPurpose.Manual).HasSentinel((SupportKeyPurpose)(-1));
            e.HasIndex(x => x.KeyHash).IsUnique();
            e.HasIndex(x => x.TenantId);

            // At most one active key per tenant and purpose, enforced by the database as well as the service.
            e.HasIndex(x => new { x.TenantId, x.Purpose }).IsUnique().HasFilter("\"IsActive\"").HasDatabaseName("IX_support_api_keys_active_purpose");
            e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<ProviderAccount>(e =>
        {
            e.ToTable("provider_accounts");
            e.Property(x => x.Provider).HasMaxLength(32);
            e.Property(x => x.MerchantId).HasMaxLength(64);
            e.Property(x => x.EncryptedSecret).HasMaxLength(2000);
            e.HasIndex(x => new { x.TenantId, x.Provider }).IsUnique();
            e.HasIndex(x => new { x.Provider, x.MerchantId }).IsUnique();
            e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        });

        ConfigureTransaction<Payment>(model, "payments");
        ConfigureTransaction<Payout>(model, "payouts");

        model.Entity<LedgerEntry>(e =>
        {
            e.ToTable("ledger_entries", t => t.HasCheckConstraint(
                "ck_ledger_entries_one_source",
                "(\"PaymentId\" IS NOT NULL AND \"PayoutId\" IS NULL) OR (\"PaymentId\" IS NULL AND \"PayoutId\" IS NOT NULL)"));
            e.Property(x => x.Id).UseIdentityAlwaysColumn();
            e.Property(x => x.Amount).HasPrecision(18, 2);
            e.Property(x => x.Direction).HasConversion<string>().HasMaxLength(8);
            e.HasIndex(x => x.PaymentId).IsUnique().HasFilter("\"PaymentId\" IS NOT NULL");
            e.HasIndex(x => x.PayoutId).IsUnique().HasFilter("\"PayoutId\" IS NOT NULL");
            e.HasIndex(x => new { x.TenantId, x.CreatedAt });
            e.HasOne<Payment>().WithMany().HasForeignKey(x => x.PaymentId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Payout>().WithMany().HasForeignKey(x => x.PayoutId).OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<CallbackLog>(e =>
        {
            e.ToTable("callback_logs");
            e.Property(x => x.Id).UseIdentityAlwaysColumn();
            e.Property(x => x.Provider).HasMaxLength(32);
            e.Property(x => x.RawBody).HasMaxLength(CallbackLog.MaxRawBodyLength);
            e.Property(x => x.Outcome).HasMaxLength(64);
            e.HasIndex(x => x.ReceivedAt);
        });

        model.Entity<IdempotencyRecord>(e =>
        {
            e.ToTable("idempotency_records");
            e.HasKey(x => new { x.TenantId, x.Key });
            e.Property(x => x.Key).HasMaxLength(128);
            e.Property(x => x.RequestHash).HasMaxLength(64);
            // text, not jsonb: a replay must return the stored response byte for byte.
            e.Property(x => x.ResponseJson).HasColumnType("text");
        });

        model.Entity<OutboxMessage>(e =>
        {
            e.ToTable("outbox_messages");
            e.Property(x => x.EventType).HasMaxLength(64);
            e.Property(x => x.PayloadJson).HasColumnType("text");
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.LastError).HasMaxLength(500);
            e.HasIndex(x => new { x.Status, x.NextAttemptAt });
        });

        model.Entity<ReconciliationResult>(e =>
        {
            e.ToTable("reconciliation_results");
            e.Property(x => x.Id).UseIdentityAlwaysColumn();
            e.Property(x => x.Kind).HasMaxLength(8).HasDefaultValue(ReconciliationResult.KindPayment);
            e.Property(x => x.Reference).HasMaxLength(64);
            e.Property(x => x.Provider).HasMaxLength(32);
            e.Property(x => x.Discrepancy).HasMaxLength(32);
            e.Property(x => x.LocalStatus).HasMaxLength(16);
            e.Property(x => x.ProviderStatus).HasMaxLength(32);
            e.Property(x => x.LocalAmount).HasPrecision(18, 2);
            e.Property(x => x.ProviderAmount).HasPrecision(18, 2);
            e.Property(x => x.Detail).HasMaxLength(500);
            e.HasIndex(x => x.RunId);
            e.HasIndex(x => new { x.TenantId, x.RunAt });
        });

        model.Entity<AuditLog>(e =>
        {
            e.ToTable("audit_logs");
            e.Property(x => x.Id).UseIdentityAlwaysColumn();
            e.Property(x => x.UserName).HasMaxLength(256);
            e.Property(x => x.Action).HasMaxLength(64);
            e.Property(x => x.EntityType).HasMaxLength(64);
            e.Property(x => x.EntityId).HasMaxLength(64);
            e.Property(x => x.OldValues).HasColumnType("text");
            e.Property(x => x.NewValues).HasColumnType("text");
            e.HasIndex(x => x.At);
        });

        model.Entity<DailyPaymentSummary>(e =>
        {
            e.HasNoKey();
            e.ToView("daily_payment_summary");
            e.Property(x => x.Day).HasColumnName("day");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.Provider).HasColumnName("provider");
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.PaymentCount).HasColumnName("payment_count");
            e.Property(x => x.TotalAmount).HasColumnName("total_amount").HasPrecision(18, 2);
        });

        model.Entity<DataProtectionKey>().ToTable("data_protection_keys");
    }

    private static void ConfigureTransaction<T>(ModelBuilder model, string table)
        where T : MoneyTransaction
    {
        model.Entity<T>(e =>
        {
            e.ToTable(table);
            e.Property(x => x.Reference).HasMaxLength(64);
            e.Property(x => x.Amount).HasPrecision(18, 2);
            e.Property(x => x.Currency).HasMaxLength(3).IsFixedLength();
            e.Property(x => x.Provider).HasMaxLength(32);
            e.Property(x => x.ProviderTxnId).HasMaxLength(64);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.FailureCode).HasMaxLength(64);
            e.Property(x => x.RowVersion).IsRowVersion();
            e.HasIndex(x => new { x.TenantId, x.Reference }).IsUnique();
            e.HasIndex(x => new { x.Status, x.CreatedAt });

            // Admin list: newest first with keyset paging on (CreatedAt, Id), per-provider date ranges, and
            // reference prefix search (LIKE 'x%' needs pattern ops under a non-C collation). New indexes on
            // these large tables are built CONCURRENTLY so writes are not blocked while they build.
            e.HasIndex(x => new { x.CreatedAt, x.Id }).IsCreatedConcurrently();
            e.HasIndex(x => new { x.Provider, x.CreatedAt });
            e.HasIndex(x => x.Reference).HasOperators("varchar_pattern_ops");
            e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
