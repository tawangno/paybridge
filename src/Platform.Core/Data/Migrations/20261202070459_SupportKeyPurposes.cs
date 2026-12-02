using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class SupportKeyPurposes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Purpose",
                table: "support_api_keys",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "Manual");

            // Existing keys are all manual. Keep only the newest active one per tenant before the unique index.
            migrationBuilder.Sql("""
                UPDATE support_api_keys k SET "IsActive" = false
                WHERE k."IsActive" AND EXISTS (
                    SELECT 1 FROM support_api_keys n
                    WHERE n."TenantId" = k."TenantId" AND n."Purpose" = k."Purpose" AND n."IsActive"
                      AND (n."CreatedAt", n."Id") > (k."CreatedAt", k."Id"));
                """);

            migrationBuilder.CreateIndex(
                name: "IX_support_api_keys_active_purpose",
                table: "support_api_keys",
                columns: new[] { "TenantId", "Purpose" },
                unique: true,
                filter: "\"IsActive\"");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_support_api_keys_active_purpose",
                table: "support_api_keys");

            migrationBuilder.DropColumn(
                name: "Purpose",
                table: "support_api_keys");
        }
    }
}
