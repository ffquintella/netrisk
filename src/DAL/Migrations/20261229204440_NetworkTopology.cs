using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DAL.Migrations;

/// <inheritdoc />
public partial class _20261229204440_NetworkTopology : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "network_locations",
            columns: table => new
            {
                id = table.Column<int>(type: "int(11)", nullable: false)
                    .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                name = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_unicode_ci")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                description = table.Column<string>(type: "varchar(512)", maxLength: 512, nullable: true, collation: "utf8mb4_unicode_ci")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                parent_id = table.Column<int>(type: "int(11)", nullable: true),
                entity_id = table.Column<int>(type: "int(11)", nullable: true),
                created_at = table.Column<DateTime>(type: "datetime", nullable: false),
                updated_at = table.Column<DateTime>(type: "datetime", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PRIMARY", x => x.id);
                table.ForeignKey(
                    name: "fk_network_locations_entity_id",
                    column: x => x.entity_id,
                    principalTable: "entities",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_network_locations_parent_id",
                    column: x => x.parent_id,
                    principalTable: "network_locations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_unicode_ci");

        migrationBuilder.CreateTable(
            name: "network_segments",
            columns: table => new
            {
                id = table.Column<int>(type: "int(11)", nullable: false)
                    .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                name = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_unicode_ci")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                cidr = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_unicode_ci")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                location_id = table.Column<int>(type: "int(11)", nullable: true),
                kind = table.Column<int>(type: "int(11)", nullable: false),
                parent_id = table.Column<int>(type: "int(11)", nullable: true),
                entity_id = table.Column<int>(type: "int(11)", nullable: true),
                created_at = table.Column<DateTime>(type: "datetime", nullable: false),
                updated_at = table.Column<DateTime>(type: "datetime", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PRIMARY", x => x.id);
                table.ForeignKey(
                    name: "fk_network_segments_entity_id",
                    column: x => x.entity_id,
                    principalTable: "entities",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_network_segments_location_id",
                    column: x => x.location_id,
                    principalTable: "network_locations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_network_segments_parent_id",
                    column: x => x.parent_id,
                    principalTable: "network_segments",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_unicode_ci");

        migrationBuilder.CreateIndex(
            name: "idx_network_locations_entity_id",
            table: "network_locations",
            column: "entity_id");

        migrationBuilder.CreateIndex(
            name: "idx_network_locations_parent_id",
            table: "network_locations",
            column: "parent_id");

        migrationBuilder.CreateIndex(
            name: "idx_network_segments_location_id",
            table: "network_segments",
            column: "location_id");

        migrationBuilder.CreateIndex(
            name: "idx_network_segments_parent_id",
            table: "network_segments",
            column: "parent_id");

        migrationBuilder.CreateIndex(
            name: "uq_network_segments_entity_id_cidr",
            table: "network_segments",
            columns: new[] { "entity_id", "cidr" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "network_segments");

        migrationBuilder.DropTable(
            name: "network_locations");
    }
}
