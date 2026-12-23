using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Metadata;

#nullable disable

namespace DAL.Migrations
{
    /// <summary>
    /// M110, T689 (S82 D6) — an entity's tags over the legacy <c>tags</c> and <c>tags_taggees</c>: the link table's
    /// surrogate key (it had none, so EF could not write it) and <c>tags.created_at</c>, which the daily cap on new tags
    /// counts. Reaches a runtime database as db_version 141 (<c>Structure/141.sql</c>, <c>Data/141.sql</c>).
    /// </summary>
    public partial class SystemicEntityTags : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "id",
                table: "tags_taggees",
                type: "int(11)",
                nullable: false,
                defaultValue: 0)
                .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn);

            migrationBuilder.AddPrimaryKey(
                name: "PRIMARY",
                table: "tags_taggees",
                column: "id");

            // Null for every tag that predates the column: its creation time is unknown.
            migrationBuilder.AddColumn<DateTime>(
                name: "created_at",
                table: "tags",
                type: "datetime",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "idx_tags_created_at",
                table: "tags",
                column: "created_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "idx_tags_created_at",
                table: "tags");

            migrationBuilder.DropColumn(
                name: "created_at",
                table: "tags");

            migrationBuilder.DropPrimaryKey(
                name: "PRIMARY",
                table: "tags_taggees");

            migrationBuilder.DropColumn(
                name: "id",
                table: "tags_taggees");
        }
    }
}
