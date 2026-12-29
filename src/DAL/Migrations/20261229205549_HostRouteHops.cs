using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DAL.Migrations;

/// <inheritdoc />
public partial class _20261229205549_HostRouteHops : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "host_route_hops",
            columns: table => new
            {
                id = table.Column<int>(type: "int(11)", nullable: false)
                    .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                host_id = table.Column<int>(type: "int(11)", nullable: false),
                source = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_unicode_ci")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                hop_index = table.Column<int>(type: "int(11)", nullable: false),
                hop_ip = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_unicode_ci")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                created_at = table.Column<DateTime>(type: "datetime", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PRIMARY", x => x.id);
                table.ForeignKey(
                    name: "fk_host_route_hops_host_id",
                    column: x => x.host_id,
                    principalTable: "hosts",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            })
            .Annotation("MySql:CharSet", "utf8mb4")
            .Annotation("Relational:Collation", "utf8mb4_unicode_ci");

        migrationBuilder.CreateIndex(
            name: "idx_host_route_hops_hop_ip",
            table: "host_route_hops",
            column: "hop_ip");

        migrationBuilder.CreateIndex(
            name: "uq_host_route_hops_host_id_source_hop_index",
            table: "host_route_hops",
            columns: new[] { "host_id", "source", "hop_index" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "host_route_hops");
    }
}
