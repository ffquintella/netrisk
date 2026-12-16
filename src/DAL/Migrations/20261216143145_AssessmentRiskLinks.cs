using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DAL.Migrations
{
    /// <summary>
    /// S72 (M86, T544) — the optional risk links of an assessment run and of each run answer, both many-to-many, the
    /// run, answer and risk FKs ON DELETE CASCADE on the link row only. Reaches a runtime database as db_version 134
    /// (<c>Structure/134.sql</c>, <c>Data/134.sql</c>).
    /// </summary>
    public partial class AssessmentRiskLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "assessment_run_answer_risks",
                columns: table => new
                {
                    id = table.Column<int>(type: "int(11)", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    assessment_run_answer_id = table.Column<int>(type: "int(11)", nullable: false),
                    risk_id = table.Column<int>(type: "int(11)", nullable: false),
                    created_at = table.Column<DateTime>(type: "datetime", nullable: false),
                    created_by_id = table.Column<int>(type: "int(11)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PRIMARY", x => x.id);
                    table.ForeignKey(
                        name: "fk_assessment_run_answer_risks_assessment_run_answer_id",
                        column: x => x.assessment_run_answer_id,
                        principalTable: "assessment_run_answers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_assessment_run_answer_risks_created_by_id",
                        column: x => x.created_by_id,
                        principalTable: "user",
                        principalColumn: "value",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_assessment_run_answer_risks_risk_id",
                        column: x => x.risk_id,
                        principalTable: "risks",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4")
                .Annotation("Relational:Collation", "utf8mb4_unicode_ci");

            migrationBuilder.CreateTable(
                name: "assessment_run_risks",
                columns: table => new
                {
                    id = table.Column<int>(type: "int(11)", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    assessment_run_id = table.Column<int>(type: "int(11)", nullable: false),
                    risk_id = table.Column<int>(type: "int(11)", nullable: false),
                    created_at = table.Column<DateTime>(type: "datetime", nullable: false),
                    created_by_id = table.Column<int>(type: "int(11)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PRIMARY", x => x.id);
                    table.ForeignKey(
                        name: "fk_assessment_run_risks_assessment_run_id",
                        column: x => x.assessment_run_id,
                        principalTable: "assessment_runs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_assessment_run_risks_created_by_id",
                        column: x => x.created_by_id,
                        principalTable: "user",
                        principalColumn: "value",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_assessment_run_risks_risk_id",
                        column: x => x.risk_id,
                        principalTable: "risks",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4")
                .Annotation("Relational:Collation", "utf8mb4_unicode_ci");

            migrationBuilder.CreateIndex(
                name: "idx_assessment_run_answer_risks_created_by_id",
                table: "assessment_run_answer_risks",
                column: "created_by_id");

            migrationBuilder.CreateIndex(
                name: "idx_assessment_run_answer_risks_risk_id",
                table: "assessment_run_answer_risks",
                column: "risk_id");

            migrationBuilder.CreateIndex(
                name: "uq_assessment_run_answer_risks_assessment_run_answer_id_risk_id",
                table: "assessment_run_answer_risks",
                columns: new[] { "assessment_run_answer_id", "risk_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "idx_assessment_run_risks_created_by_id",
                table: "assessment_run_risks",
                column: "created_by_id");

            migrationBuilder.CreateIndex(
                name: "idx_assessment_run_risks_risk_id",
                table: "assessment_run_risks",
                column: "risk_id");

            migrationBuilder.CreateIndex(
                name: "uq_assessment_run_risks_assessment_run_id_risk_id",
                table: "assessment_run_risks",
                columns: new[] { "assessment_run_id", "risk_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "assessment_run_answer_risks");

            migrationBuilder.DropTable(
                name: "assessment_run_risks");
        }
    }
}
