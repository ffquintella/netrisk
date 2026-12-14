using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DAL.Migrations
{
    /// <summary>
    /// S68 (T519) — <c>idx_audit_logs_entity_type_field</c>, so an entity's history finds its properties' create and
    /// delete rows by their owner field (<c>entity:‹id›</c>) instead of matching every dump's text. Reaches a runtime
    /// database as db_version 131 (<c>Structure/131.sql</c>, <c>Data/131.sql</c>).
    /// </summary>
    public partial class AuditLogsEntityTypeFieldIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "idx_audit_logs_entity_type_field",
                table: "audit_logs",
                columns: new[] { "entity_type", "field" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "idx_audit_logs_entity_type_field",
                table: "audit_logs");
        }
    }
}
