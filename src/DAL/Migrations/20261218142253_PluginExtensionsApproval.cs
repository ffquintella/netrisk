using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DAL.Migrations
{
    /// <summary>
    /// T603 (S79, M92) — the plugin approval tables: <c>plugin_installations</c>, <c>plugin_capability_grants</c>,
    /// <c>plugin_grant_events</c> and <c>plugin_data_access_events</c>. Reaches a runtime database as db_version 136
    /// (<c>Structure/136.sql</c>, <c>Data/136.sql</c>); the triggers that make the two event tables append-only exist
    /// in <c>Structure/136.sql</c> only, as EF migrations are not applied at runtime.
    /// </summary>
    public partial class PluginExtensionsApproval : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "plugin_installations",
                columns: table => new
                {
                    id = table.Column<int>(type: "int(11)", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    plugin_key = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_unicode_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    plugin_name = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_unicode_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    plugin_version = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false, collation: "utf8mb4_unicode_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    publisher = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: true, collation: "utf8mb4_unicode_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    manifest_schema = table.Column<int>(type: "int(11)", nullable: false),
                    manifest_sha256 = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_unicode_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    package_sha256 = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_unicode_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    manifest_json = table.Column<string>(type: "text", nullable: false, collation: "utf8mb4_unicode_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    signature_thumbprint = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true, collation: "utf8mb4_unicode_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    signature_trusted = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    unsigned_acknowledged = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    install_directory = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: false, collation: "utf8mb4_unicode_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    state = table.Column<int>(type: "int(11)", nullable: false),
                    caller_salt = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_unicode_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    decided_by_id = table.Column<int>(type: "int(11)", nullable: true),
                    decided_at = table.Column<DateTime>(type: "datetime", nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime", nullable: false),
                    updated_at = table.Column<DateTime>(type: "datetime", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PRIMARY", x => x.id);
                    table.CheckConstraint("ck_plugin_installations_state", "`state` >= 1 AND `state` <= 8");
                    table.ForeignKey(
                        name: "fk_plugin_installations_decided_by_id",
                        column: x => x.decided_by_id,
                        principalTable: "user",
                        principalColumn: "value",
                        onDelete: ReferentialAction.SetNull);
                })
                .Annotation("MySql:CharSet", "utf8mb4")
                .Annotation("Relational:Collation", "utf8mb4_unicode_ci");

            migrationBuilder.CreateTable(
                name: "plugin_capability_grants",
                columns: table => new
                {
                    id = table.Column<int>(type: "int(11)", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    plugin_installation_id = table.Column<int>(type: "int(11)", nullable: false),
                    capability = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_unicode_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    requested_parameters = table.Column<string>(type: "text", nullable: true, collation: "utf8mb4_unicode_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    granted_parameters = table.Column<string>(type: "text", nullable: true, collation: "utf8mb4_unicode_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    required = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    decision = table.Column<int>(type: "int(11)", nullable: false),
                    carried_over_from_id = table.Column<int>(type: "int(11)", nullable: true),
                    decided_by_id = table.Column<int>(type: "int(11)", nullable: true),
                    decided_at = table.Column<DateTime>(type: "datetime", nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime", nullable: false),
                    updated_at = table.Column<DateTime>(type: "datetime", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PRIMARY", x => x.id);
                    table.CheckConstraint("ck_plugin_capability_grants_decision", "`decision` >= 1 AND `decision` <= 4");
                    table.ForeignKey(
                        name: "fk_plugin_capability_grants_carried_over_from_id",
                        column: x => x.carried_over_from_id,
                        principalTable: "plugin_capability_grants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_plugin_capability_grants_decided_by_id",
                        column: x => x.decided_by_id,
                        principalTable: "user",
                        principalColumn: "value",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_plugin_capability_grants_plugin_installation_id",
                        column: x => x.plugin_installation_id,
                        principalTable: "plugin_installations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4")
                .Annotation("Relational:Collation", "utf8mb4_unicode_ci");

            migrationBuilder.CreateTable(
                name: "plugin_data_access_events",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint(20)", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    plugin_installation_id = table.Column<int>(type: "int(11)", nullable: false),
                    user_id = table.Column<int>(type: "int(11)", nullable: true),
                    capability = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_unicode_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    operation = table.Column<int>(type: "int(11)", nullable: false),
                    source_id = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: true, collation: "utf8mb4_unicode_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    row_count = table.Column<int>(type: "int(11)", nullable: false),
                    outcome = table.Column<int>(type: "int(11)", nullable: false),
                    target_host = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: true, collation: "utf8mb4_unicode_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    correlation_id = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true, collation: "utf8mb4_unicode_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    created_at = table.Column<DateTime>(type: "datetime", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PRIMARY", x => x.id);
                    table.CheckConstraint("ck_plugin_data_access_events_operation", "`operation` >= 1 AND `operation` <= 4");
                    table.CheckConstraint("ck_plugin_data_access_events_outcome", "`outcome` >= 1 AND `outcome` <= 6");
                    table.ForeignKey(
                        name: "fk_plugin_data_access_events_plugin_installation_id",
                        column: x => x.plugin_installation_id,
                        principalTable: "plugin_installations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_plugin_data_access_events_user_id",
                        column: x => x.user_id,
                        principalTable: "user",
                        principalColumn: "value",
                        onDelete: ReferentialAction.SetNull);
                })
                .Annotation("MySql:CharSet", "utf8mb4")
                .Annotation("Relational:Collation", "utf8mb4_unicode_ci");

            migrationBuilder.CreateTable(
                name: "plugin_grant_events",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint(20)", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    plugin_installation_id = table.Column<int>(type: "int(11)", nullable: false),
                    plugin_key = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_unicode_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    @event = table.Column<int>(name: "event", type: "int(11)", nullable: false),
                    capability = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true, collation: "utf8mb4_unicode_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    parameters = table.Column<string>(type: "text", nullable: true, collation: "utf8mb4_unicode_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    actor_id = table.Column<int>(type: "int(11)", nullable: true),
                    actor = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_unicode_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    correlation_id = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true, collation: "utf8mb4_unicode_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    created_at = table.Column<DateTime>(type: "datetime", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PRIMARY", x => x.id);
                    table.CheckConstraint("ck_plugin_grant_events_event", "`event` >= 1 AND `event` <= 14");
                    table.ForeignKey(
                        name: "fk_plugin_grant_events_actor_id",
                        column: x => x.actor_id,
                        principalTable: "user",
                        principalColumn: "value",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_plugin_grant_events_plugin_installation_id",
                        column: x => x.plugin_installation_id,
                        principalTable: "plugin_installations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4")
                .Annotation("Relational:Collation", "utf8mb4_unicode_ci");

            migrationBuilder.CreateIndex(
                name: "idx_plugin_capability_grants_carried_over_from_id",
                table: "plugin_capability_grants",
                column: "carried_over_from_id");

            migrationBuilder.CreateIndex(
                name: "idx_plugin_capability_grants_decided_by_id",
                table: "plugin_capability_grants",
                column: "decided_by_id");

            migrationBuilder.CreateIndex(
                name: "uq_plugin_capability_grants_plugin_installation_id_capability",
                table: "plugin_capability_grants",
                columns: new[] { "plugin_installation_id", "capability" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "idx_plugin_data_access_events_plugin_installation_id_created_at",
                table: "plugin_data_access_events",
                columns: new[] { "plugin_installation_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "idx_plugin_data_access_events_user_id_created_at",
                table: "plugin_data_access_events",
                columns: new[] { "user_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "idx_plugin_grant_events_actor_id",
                table: "plugin_grant_events",
                column: "actor_id");

            migrationBuilder.CreateIndex(
                name: "idx_plugin_grant_events_plugin_installation_id_created_at",
                table: "plugin_grant_events",
                columns: new[] { "plugin_installation_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "idx_plugin_grant_events_plugin_key_created_at",
                table: "plugin_grant_events",
                columns: new[] { "plugin_key", "created_at" });

            migrationBuilder.CreateIndex(
                name: "idx_plugin_installations_decided_by_id",
                table: "plugin_installations",
                column: "decided_by_id");

            migrationBuilder.CreateIndex(
                name: "idx_plugin_installations_plugin_key_state",
                table: "plugin_installations",
                columns: new[] { "plugin_key", "state" });

            migrationBuilder.CreateIndex(
                name: "uq_plugin_installations_plugin_key_package_sha256",
                table: "plugin_installations",
                columns: new[] { "plugin_key", "package_sha256" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "plugin_capability_grants");

            migrationBuilder.DropTable(
                name: "plugin_data_access_events");

            migrationBuilder.DropTable(
                name: "plugin_grant_events");

            migrationBuilder.DropTable(
                name: "plugin_installations");
        }
    }
}
