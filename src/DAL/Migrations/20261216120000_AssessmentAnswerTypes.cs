using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DAL.Migrations
{
    /// <summary>
    /// S71 (M85, T533–T535) — the answer type of an assessment question, its number range and entity filter, and the
    /// entity an answer names (<c>fk_assessment_run_answers_entity_id</c>, ON DELETE SET NULL). Reaches a runtime
    /// database as db_version 133 (<c>Structure/133.sql</c>, <c>Data/133.sql</c>).
    /// </summary>
    public partial class AssessmentAnswerTypes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "answer_type",
                table: "assessment_questions",
                type: "int(11)",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<decimal>(
                name: "min_value",
                table: "assessment_questions",
                type: "decimal(18,6)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "max_value",
                table: "assessment_questions",
                type: "decimal(18,6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "entity_filter_json",
                table: "assessment_questions",
                type: "varchar(2000)",
                maxLength: 2000,
                nullable: true,
                collation: "utf8mb4_unicode_ci")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<int>(
                name: "entity_id",
                table: "assessment_run_answers",
                type: "int(11)",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "idx_assessment_run_answers_entity_id",
                table: "assessment_run_answers",
                column: "entity_id");

            migrationBuilder.AddForeignKey(
                name: "fk_assessment_run_answers_entity_id",
                table: "assessment_run_answers",
                column: "entity_id",
                principalTable: "entities",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_assessment_run_answers_entity_id",
                table: "assessment_run_answers");

            migrationBuilder.DropIndex(
                name: "idx_assessment_run_answers_entity_id",
                table: "assessment_run_answers");

            migrationBuilder.DropColumn(
                name: "entity_id",
                table: "assessment_run_answers");

            migrationBuilder.DropColumn(
                name: "entity_filter_json",
                table: "assessment_questions");

            migrationBuilder.DropColumn(
                name: "max_value",
                table: "assessment_questions");

            migrationBuilder.DropColumn(
                name: "min_value",
                table: "assessment_questions");

            migrationBuilder.DropColumn(
                name: "answer_type",
                table: "assessment_questions");
        }
    }
}
