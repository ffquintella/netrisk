using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DAL.Migrations
{
    /// <summary>
    /// M110, T681 (S82 D1) — an entity's external identity: <c>entities.external_provider</c> and <c>external_id</c>,
    /// compared byte for byte, one entity per pair. Reaches a runtime database as db_version 140
    /// (<c>Structure/140.sql</c>, <c>Data/140.sql</c>).
    /// </summary>
    public partial class EntityExternalIdentity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "external_id",
                table: "entities",
                type: "varchar(128)",
                maxLength: 128,
                nullable: true,
                collation: "utf8mb4_bin")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "external_provider",
                table: "entities",
                type: "varchar(32)",
                maxLength: 32,
                nullable: true,
                collation: "utf8mb4_bin")
                .Annotation("MySql:CharSet", "utf8mb4");

            // NULL pairs never collide, so every entity that exists today satisfies it.
            migrationBuilder.CreateIndex(
                name: "uq_entities_external_provider_external_id",
                table: "entities",
                columns: new[] { "external_provider", "external_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "uq_entities_external_provider_external_id",
                table: "entities");

            migrationBuilder.DropColumn(
                name: "external_id",
                table: "entities");

            migrationBuilder.DropColumn(
                name: "external_provider",
                table: "entities");
        }
    }
}
