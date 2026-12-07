using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DAL.Migrations
{
    /// <inheritdoc />
    public partial class CommitteeSecretary : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "risk_committee_meetings",
                columns: table => new
                {
                    id = table.Column<int>(type: "int(11)", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    committee_id = table.Column<int>(type: "int(11)", nullable: false),
                    title = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: false, collation: "utf8mb4_unicode_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    agenda = table.Column<string>(type: "text", nullable: true, collation: "utf8mb4_unicode_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    status = table.Column<int>(type: "int(11)", nullable: false),
                    proposed_at = table.Column<DateTime>(type: "datetime", nullable: false),
                    scheduled_at = table.Column<DateTime>(type: "datetime", nullable: true),
                    held_at = table.Column<DateTime>(type: "datetime", nullable: true),
                    requested_by_id = table.Column<int>(type: "int(11)", nullable: true),
                    acting_capacity = table.Column<int>(type: "int(11)", nullable: false),
                    cancellation_reason = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true, collation: "utf8mb4_unicode_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    created_at = table.Column<DateTime>(type: "datetime", nullable: false),
                    updated_at = table.Column<DateTime>(type: "datetime", nullable: true),
                    version = table.Column<int>(type: "int(11)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PRIMARY", x => x.id);
                    table.CheckConstraint("ck_risk_committee_meetings_acting_capacity", "`acting_capacity` >= 1 AND `acting_capacity` <= 3");
                    table.CheckConstraint("ck_risk_committee_meetings_cancelled", "`status` <> 4 OR `cancellation_reason` IS NOT NULL");
                    table.CheckConstraint("ck_risk_committee_meetings_held", "`status` <> 3 OR `held_at` IS NOT NULL");
                    table.CheckConstraint("ck_risk_committee_meetings_scheduled", "`status` <> 2 OR `scheduled_at` IS NOT NULL");
                    table.CheckConstraint("ck_risk_committee_meetings_status", "`status` >= 1 AND `status` <= 4");
                    table.ForeignKey(
                        name: "fk_risk_committee_meetings_committee_id",
                        column: x => x.committee_id,
                        principalTable: "risk_committees",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_risk_committee_meetings_requested_by_id",
                        column: x => x.requested_by_id,
                        principalTable: "user",
                        principalColumn: "value",
                        onDelete: ReferentialAction.SetNull);
                })
                .Annotation("MySql:CharSet", "utf8mb4")
                .Annotation("Relational:Collation", "utf8mb4_unicode_ci");

            migrationBuilder.CreateTable(
                name: "risk_committee_secretaries",
                columns: table => new
                {
                    id = table.Column<int>(type: "int(11)", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    committee_id = table.Column<int>(type: "int(11)", nullable: false),
                    user_id = table.Column<int>(type: "int(11)", nullable: true),
                    appointed_at = table.Column<DateTime>(type: "datetime", nullable: false),
                    appointed_by_id = table.Column<int>(type: "int(11)", nullable: true),
                    ended_at = table.Column<DateTime>(type: "datetime", nullable: true),
                    is_serving = table.Column<bool>(type: "tinyint(1)", nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime", nullable: false),
                    updated_at = table.Column<DateTime>(type: "datetime", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PRIMARY", x => x.id);
                    table.CheckConstraint("ck_risk_committee_secretaries_serving", "(`ended_at` IS NULL AND `is_serving` = 1) OR (`ended_at` IS NOT NULL AND `is_serving` IS NULL)");
                    table.ForeignKey(
                        name: "fk_risk_committee_secretaries_appointed_by_id",
                        column: x => x.appointed_by_id,
                        principalTable: "user",
                        principalColumn: "value",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_risk_committee_secretaries_committee_id",
                        column: x => x.committee_id,
                        principalTable: "risk_committees",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_risk_committee_secretaries_user_id",
                        column: x => x.user_id,
                        principalTable: "user",
                        principalColumn: "value",
                        onDelete: ReferentialAction.SetNull);
                })
                .Annotation("MySql:CharSet", "utf8mb4")
                .Annotation("Relational:Collation", "utf8mb4_unicode_ci");

            migrationBuilder.CreateTable(
                name: "risk_committee_minutes",
                columns: table => new
                {
                    id = table.Column<int>(type: "int(11)", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    meeting_id = table.Column<int>(type: "int(11)", nullable: false),
                    content = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_unicode_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    supersedes_id = table.Column<int>(type: "int(11)", nullable: true),
                    is_original = table.Column<bool>(type: "tinyint(1)", nullable: true),
                    registered_by_id = table.Column<int>(type: "int(11)", nullable: true),
                    acting_capacity = table.Column<int>(type: "int(11)", nullable: false),
                    registered_at = table.Column<DateTime>(type: "datetime", nullable: false),
                    created_at = table.Column<DateTime>(type: "datetime", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PRIMARY", x => x.id);
                    table.CheckConstraint("ck_risk_committee_minutes_acting_capacity", "`acting_capacity` >= 1 AND `acting_capacity` <= 3");
                    table.CheckConstraint("ck_risk_committee_minutes_original", "(`supersedes_id` IS NULL AND `is_original` = 1) OR (`supersedes_id` IS NOT NULL AND `is_original` IS NULL)");
                    table.ForeignKey(
                        name: "fk_risk_committee_minutes_meeting_id",
                        column: x => x.meeting_id,
                        principalTable: "risk_committee_meetings",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_risk_committee_minutes_registered_by_id",
                        column: x => x.registered_by_id,
                        principalTable: "user",
                        principalColumn: "value",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_risk_committee_minutes_supersedes_id",
                        column: x => x.supersedes_id,
                        principalTable: "risk_committee_minutes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4")
                .Annotation("Relational:Collation", "utf8mb4_unicode_ci");

            migrationBuilder.CreateTable(
                name: "risk_committee_resolutions",
                columns: table => new
                {
                    id = table.Column<int>(type: "int(11)", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    meeting_id = table.Column<int>(type: "int(11)", nullable: false),
                    risk_id = table.Column<int>(type: "int(11)", nullable: true),
                    decision_id = table.Column<int>(type: "int(11)", nullable: true),
                    kind = table.Column<int>(type: "int(11)", nullable: false),
                    text = table.Column<string>(type: "text", nullable: false, collation: "utf8mb4_unicode_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    registered_by_id = table.Column<int>(type: "int(11)", nullable: true),
                    acting_capacity = table.Column<int>(type: "int(11)", nullable: false),
                    registered_at = table.Column<DateTime>(type: "datetime", nullable: false),
                    created_at = table.Column<DateTime>(type: "datetime", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PRIMARY", x => x.id);
                    table.CheckConstraint("ck_risk_committee_resolutions_acting_capacity", "`acting_capacity` >= 1 AND `acting_capacity` <= 3");
                    table.CheckConstraint("ck_risk_committee_resolutions_kind", "`kind` >= 1 AND `kind` <= 4");
                    table.ForeignKey(
                        name: "fk_risk_committee_resolutions_decision_id",
                        column: x => x.decision_id,
                        principalTable: "risk_committee_decisions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_risk_committee_resolutions_meeting_id",
                        column: x => x.meeting_id,
                        principalTable: "risk_committee_meetings",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_risk_committee_resolutions_registered_by_id",
                        column: x => x.registered_by_id,
                        principalTable: "user",
                        principalColumn: "value",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_risk_committee_resolutions_risk_id",
                        column: x => x.risk_id,
                        principalTable: "risks",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                })
                .Annotation("MySql:CharSet", "utf8mb4")
                .Annotation("Relational:Collation", "utf8mb4_unicode_ci");

            migrationBuilder.CreateIndex(
                name: "idx_risk_committee_meetings_committee_id_status",
                table: "risk_committee_meetings",
                columns: new[] { "committee_id", "status" });

            migrationBuilder.CreateIndex(
                name: "idx_risk_committee_meetings_requested_by_id",
                table: "risk_committee_meetings",
                column: "requested_by_id");

            migrationBuilder.CreateIndex(
                name: "idx_risk_committee_minutes_registered_by_id",
                table: "risk_committee_minutes",
                column: "registered_by_id");

            migrationBuilder.CreateIndex(
                name: "uq_risk_committee_minutes_meeting_id_is_original",
                table: "risk_committee_minutes",
                columns: new[] { "meeting_id", "is_original" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "uq_risk_committee_minutes_supersedes_id",
                table: "risk_committee_minutes",
                column: "supersedes_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "idx_risk_committee_resolutions_decision_id",
                table: "risk_committee_resolutions",
                column: "decision_id");

            migrationBuilder.CreateIndex(
                name: "idx_risk_committee_resolutions_meeting_id",
                table: "risk_committee_resolutions",
                column: "meeting_id");

            migrationBuilder.CreateIndex(
                name: "idx_risk_committee_resolutions_registered_by_id",
                table: "risk_committee_resolutions",
                column: "registered_by_id");

            migrationBuilder.CreateIndex(
                name: "idx_risk_committee_resolutions_risk_id",
                table: "risk_committee_resolutions",
                column: "risk_id");

            migrationBuilder.CreateIndex(
                name: "idx_risk_committee_secretaries_appointed_by_id",
                table: "risk_committee_secretaries",
                column: "appointed_by_id");

            migrationBuilder.CreateIndex(
                name: "idx_risk_committee_secretaries_user_id",
                table: "risk_committee_secretaries",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "uq_risk_committee_secretaries_committee_id_is_serving",
                table: "risk_committee_secretaries",
                columns: new[] { "committee_id", "is_serving" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "risk_committee_minutes");

            migrationBuilder.DropTable(
                name: "risk_committee_resolutions");

            migrationBuilder.DropTable(
                name: "risk_committee_secretaries");

            migrationBuilder.DropTable(
                name: "risk_committee_meetings");
        }
    }
}
