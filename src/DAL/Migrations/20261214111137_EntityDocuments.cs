using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DAL.Migrations
{
    /// <summary>
    /// T504 — documentation files of a business process: <c>nr_files.documented_entity_id</c>, FK to
    /// <c>entities(Id)</c> ON DELETE CASCADE. Reaches a runtime database as db_version 129
    /// (<c>ConsoleClient/DB/Structure/129.sql</c> and <c>Data/129.sql</c>).
    /// </summary>
    public partial class EntityDocuments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "documented_entity_id",
                table: "nr_files",
                type: "int(11)",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "idx_nr_files_documented_entity_id",
                table: "nr_files",
                column: "documented_entity_id");

            migrationBuilder.AddForeignKey(
                name: "fk_nr_files_documented_entity_id",
                table: "nr_files",
                column: "documented_entity_id",
                principalTable: "entities",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_nr_files_documented_entity_id",
                table: "nr_files");

            migrationBuilder.DropIndex(
                name: "idx_nr_files_documented_entity_id",
                table: "nr_files");

            migrationBuilder.DropColumn(
                name: "documented_entity_id",
                table: "nr_files");
        }
    }
}
