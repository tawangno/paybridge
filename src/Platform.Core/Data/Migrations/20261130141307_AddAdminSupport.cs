using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Platform.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddAdminSupport : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "audit_logs",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UserName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Action = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    EntityType = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    EntityId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    OldValues = table.Column<string>(type: "text", nullable: true),
                    NewValues = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_audit_logs", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_audit_logs_At",
                table: "audit_logs",
                column: "At");

            // Daily totals for the admin dashboard; refreshed CONCURRENTLY by the worker every 5 minutes,
            // which requires the unique index below.
            migrationBuilder.Sql("""
                CREATE MATERIALIZED VIEW daily_payment_summary AS
                SELECT ("CreatedAt" AT TIME ZONE 'UTC')::date AS day,
                       "TenantId"  AS tenant_id,
                       "Provider"  AS provider,
                       "Status"    AS status,
                       count(*)    AS payment_count,
                       sum("Amount")::numeric(18,2) AS total_amount
                FROM payments
                GROUP BY 1, 2, 3, 4;
                CREATE UNIQUE INDEX ux_daily_payment_summary ON daily_payment_summary (day, tenant_id, provider, status);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP MATERIALIZED VIEW IF EXISTS daily_payment_summary;");

            migrationBuilder.DropTable(
                name: "audit_logs");
        }
    }
}
