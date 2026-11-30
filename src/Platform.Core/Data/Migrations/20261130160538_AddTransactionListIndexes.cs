using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddTransactionListIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_payouts_CreatedAt",
                table: "payouts",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_payouts_Provider_CreatedAt",
                table: "payouts",
                columns: new[] { "Provider", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_payouts_Reference",
                table: "payouts",
                column: "Reference")
                .Annotation("Npgsql:IndexOperators", new[] { "varchar_pattern_ops" });

            migrationBuilder.CreateIndex(
                name: "IX_payments_CreatedAt",
                table: "payments",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_payments_Provider_CreatedAt",
                table: "payments",
                columns: new[] { "Provider", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_payments_Reference",
                table: "payments",
                column: "Reference")
                .Annotation("Npgsql:IndexOperators", new[] { "varchar_pattern_ops" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_payouts_CreatedAt",
                table: "payouts");

            migrationBuilder.DropIndex(
                name: "IX_payouts_Provider_CreatedAt",
                table: "payouts");

            migrationBuilder.DropIndex(
                name: "IX_payouts_Reference",
                table: "payouts");

            migrationBuilder.DropIndex(
                name: "IX_payments_CreatedAt",
                table: "payments");

            migrationBuilder.DropIndex(
                name: "IX_payments_Provider_CreatedAt",
                table: "payments");

            migrationBuilder.DropIndex(
                name: "IX_payments_Reference",
                table: "payments");
        }
    }
}
