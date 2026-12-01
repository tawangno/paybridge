using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class ReconcilePayouts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "PaymentId",
                table: "reconciliation_results",
                newName: "TransactionId");

            migrationBuilder.AddColumn<string>(
                name: "Kind",
                table: "reconciliation_results",
                type: "character varying(8)",
                maxLength: 8,
                nullable: false,
                defaultValue: "payment");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Kind",
                table: "reconciliation_results");

            migrationBuilder.RenameColumn(
                name: "TransactionId",
                table: "reconciliation_results",
                newName: "PaymentId");
        }
    }
}
