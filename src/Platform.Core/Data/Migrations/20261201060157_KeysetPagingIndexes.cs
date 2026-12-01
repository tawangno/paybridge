using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class KeysetPagingIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Build the new indexes first and drop the old ones afterwards, all CONCURRENTLY (outside a
            // transaction), so the list query always has an index and writes are never blocked.
            migrationBuilder.CreateIndex(
                name: "IX_payouts_CreatedAt_Id",
                table: "payouts",
                columns: new[] { "CreatedAt", "Id" })
                .Annotation("Npgsql:CreatedConcurrently", true);

            migrationBuilder.CreateIndex(
                name: "IX_payments_CreatedAt_Id",
                table: "payments",
                columns: new[] { "CreatedAt", "Id" })
                .Annotation("Npgsql:CreatedConcurrently", true);

            migrationBuilder.Sql("DROP INDEX CONCURRENTLY IF EXISTS \"IX_payouts_CreatedAt\";", suppressTransaction: true);
            migrationBuilder.Sql("DROP INDEX CONCURRENTLY IF EXISTS \"IX_payments_CreatedAt\";", suppressTransaction: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_payouts_CreatedAt_Id",
                table: "payouts");

            migrationBuilder.DropIndex(
                name: "IX_payments_CreatedAt_Id",
                table: "payments");

            migrationBuilder.CreateIndex(
                name: "IX_payouts_CreatedAt",
                table: "payouts",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_payments_CreatedAt",
                table: "payments",
                column: "CreatedAt");
        }
    }
}
