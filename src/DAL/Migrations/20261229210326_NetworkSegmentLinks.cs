using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DAL.Migrations;

/// <inheritdoc />
public partial class _20261229210326_NetworkSegmentLinks : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "network_segment_links",
            columns: table => new
            {
                id = table.Column<int>(type: "int(11)", nullable: false)
                    .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                from_segment_id = table.Column<int>(type: "int(11)", nullable: false),
                to_segment_id = table.Column<int>(type: "int(11)", nullable: false),
                created_at = table.Column<DateTime>(type: "datetime", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PRIMARY", x => x.id);
                table.ForeignKey(
                    name: "fk_network_segment_links_from_segment_id",
                    column: x => x.from_segment_id,
                    principalTable: "network_segments",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_network_segment_links_to_segment_id",
                    column: x => x.to_segment_id,
                    principalTable: "network_segments",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_unicode_ci");

        migrationBuilder.CreateIndex(
            name: "idx_network_segment_links_to_segment_id",
            table: "network_segment_links",
            column: "to_segment_id");

        migrationBuilder.CreateIndex(
            name: "uq_network_segment_links_from_segment_id_to_segment_id",
            table: "network_segment_links",
            columns: new[] { "from_segment_id", "to_segment_id" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "network_segment_links");
    }
}
