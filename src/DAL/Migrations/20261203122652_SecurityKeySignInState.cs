using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DAL.Migrations
{
    /// <inheritdoc />
    public partial class SecurityKeySignInState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "confirmed_at",
                table: "webauthn_credentials",
                type: "datetime",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "registered_by_id",
                table: "webauthn_credentials",
                type: "int(11)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "transports",
                table: "webauthn_credentials",
                type: "varchar(100)",
                maxLength: 100,
                nullable: true,
                collation: "utf8mb4_unicode_ci")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<bool>(
                name: "security_key_enrolment_required",
                table: "user",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "sign_in_method",
                table: "user",
                type: "int(11)",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "security_key_events",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint(20)", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    created_at = table.Column<DateTime>(type: "datetime", nullable: false),
                    event_type = table.Column<int>(type: "int(11)", nullable: false),
                    user_id = table.Column<int>(type: "int(11)", nullable: true),
                    actor_user_id = table.Column<int>(type: "int(11)", nullable: true),
                    actor = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_unicode_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    credential_id = table.Column<int>(type: "int(11)", nullable: true),
                    client_address = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true, collation: "utf8mb4_unicode_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    detail = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true, collation: "utf8mb4_unicode_ci")
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PRIMARY", x => x.id);
                    table.ForeignKey(
                        name: "fk_security_key_events_actor_user_id",
                        column: x => x.actor_user_id,
                        principalTable: "user",
                        principalColumn: "value",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_security_key_events_credential_id",
                        column: x => x.credential_id,
                        principalTable: "webauthn_credentials",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_security_key_events_user_id",
                        column: x => x.user_id,
                        principalTable: "user",
                        principalColumn: "value",
                        onDelete: ReferentialAction.SetNull);
                })
                .Annotation("MySql:CharSet", "utf8mb4")
                .Annotation("Relational:Collation", "utf8mb4_unicode_ci");

            migrationBuilder.CreateIndex(
                name: "idx_webauthn_credentials_registered_by_id",
                table: "webauthn_credentials",
                column: "registered_by_id");

            migrationBuilder.CreateIndex(
                name: "idx_security_key_events_actor_user_id",
                table: "security_key_events",
                column: "actor_user_id");

            migrationBuilder.CreateIndex(
                name: "idx_security_key_events_credential_id",
                table: "security_key_events",
                column: "credential_id");

            migrationBuilder.CreateIndex(
                name: "idx_security_key_events_user_id_created_at",
                table: "security_key_events",
                columns: new[] { "user_id", "created_at" });

            migrationBuilder.AddForeignKey(
                name: "fk_webauthn_credentials_registered_by_id",
                table: "webauthn_credentials",
                column: "registered_by_id",
                principalTable: "user",
                principalColumn: "value",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_webauthn_credentials_registered_by_id",
                table: "webauthn_credentials");

            migrationBuilder.DropTable(
                name: "security_key_events");

            migrationBuilder.DropIndex(
                name: "idx_webauthn_credentials_registered_by_id",
                table: "webauthn_credentials");

            migrationBuilder.DropColumn(
                name: "confirmed_at",
                table: "webauthn_credentials");

            migrationBuilder.DropColumn(
                name: "registered_by_id",
                table: "webauthn_credentials");

            migrationBuilder.DropColumn(
                name: "transports",
                table: "webauthn_credentials");

            migrationBuilder.DropColumn(
                name: "security_key_enrolment_required",
                table: "user");

            migrationBuilder.DropColumn(
                name: "sign_in_method",
                table: "user");
        }
    }
}
