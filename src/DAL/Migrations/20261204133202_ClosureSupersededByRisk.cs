using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DAL.Migrations
{
    /// <inheritdoc />
    public partial class ClosureSupersededByRisk : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "superseded_by_risk_id",
                table: "closures",
                type: "int(11)",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "idx_closures_superseded_by_risk_id",
                table: "closures",
                column: "superseded_by_risk_id");

            migrationBuilder.AddForeignKey(
                name: "fk_closures_superseded_by_risk_id",
                table: "closures",
                column: "superseded_by_risk_id",
                principalTable: "risks",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_closures_superseded_by_risk_id",
                table: "closures");

            migrationBuilder.DropIndex(
                name: "idx_closures_superseded_by_risk_id",
                table: "closures");

            migrationBuilder.DropColumn(
                name: "superseded_by_risk_id",
                table: "closures");
        }
    }
}
