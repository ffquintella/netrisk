using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DAL.Migrations
{
    /// <summary>
    /// M90, T581 (S77 D7) — delegated API tokens: the delegation, entity-bound, rotation, revocation-reason and
    /// last-used-address columns on <c>api_tokens</c>, and <c>api_token_permissions</c>. Reaches a runtime database as
    /// db_version 139 (<c>Structure/139.sql</c>, <c>Data/139.sql</c>).
    /// </summary>
    public partial class ApiTokenDelegation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Default 1: every token that exists is a legacy token and keeps its owner's permissions. The model has no
            // default (the service writes the value for every new token), so this is the column's only default.
            migrationBuilder.AddColumn<bool>(
                name: "inherits_user_permissions",
                table: "api_tokens",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_entity_bound",
                table: "api_tokens",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "last_used_ip",
                table: "api_tokens",
                type: "varchar(45)",
                maxLength: 45,
                nullable: true,
                collation: "utf8mb4_unicode_ci")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<int>(
                name: "replaces_token_id",
                table: "api_tokens",
                type: "int(11)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "revocation_reason",
                table: "api_tokens",
                type: "int(11)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "api_token_permissions",
                columns: table => new
                {
                    id = table.Column<int>(type: "int(11)", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    api_token_id = table.Column<int>(type: "int(11)", nullable: false),
                    permission_id = table.Column<int>(type: "int(11)", nullable: false),
                    created_at = table.Column<DateTime>(type: "datetime", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PRIMARY", x => x.id);
                    table.ForeignKey(
                        name: "fk_api_token_permissions_api_token_id",
                        column: x => x.api_token_id,
                        principalTable: "api_tokens",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_api_token_permissions_permission_id",
                        column: x => x.permission_id,
                        principalTable: "permissions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4")
                .Annotation("Relational:Collation", "utf8mb4_unicode_ci");

            // Unique: a token has at most one successor, which is what makes two racing rotations issue one (T590 review).
            migrationBuilder.CreateIndex(
                name: "uq_api_tokens_replaces_token_id",
                table: "api_tokens",
                column: "replaces_token_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "idx_api_token_permissions_permission_id",
                table: "api_token_permissions",
                column: "permission_id");

            migrationBuilder.CreateIndex(
                name: "uq_api_token_permissions_api_token_id_permission_id",
                table: "api_token_permissions",
                columns: new[] { "api_token_id", "permission_id" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_api_tokens_replaces_token_id",
                table: "api_tokens",
                column: "replaces_token_id",
                principalTable: "api_tokens",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_api_tokens_replaces_token_id",
                table: "api_tokens");

            migrationBuilder.DropTable(
                name: "api_token_permissions");

            migrationBuilder.DropIndex(
                name: "uq_api_tokens_replaces_token_id",
                table: "api_tokens");

            migrationBuilder.DropColumn(
                name: "inherits_user_permissions",
                table: "api_tokens");

            migrationBuilder.DropColumn(
                name: "is_entity_bound",
                table: "api_tokens");

            migrationBuilder.DropColumn(
                name: "last_used_ip",
                table: "api_tokens");

            migrationBuilder.DropColumn(
                name: "replaces_token_id",
                table: "api_tokens");

            migrationBuilder.DropColumn(
                name: "revocation_reason",
                table: "api_tokens");
        }
    }
}
