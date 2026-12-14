using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DAL.Migrations
{
    /// <summary>
    /// T505 — <c>nr_files.risk_id</c> loses its legacy <c>DEFAULT 0</c> and stays nullable, so an attachment without a
    /// risk stores NULL rather than a risk 0 that does not exist. Reaches a runtime database as db_version 130
    /// (<c>Structure/130.sql</c>; <c>Data/130.sql</c> turns the existing zeros into NULL).
    /// </summary>
    public partial class NrFilesRiskIdNoDefault : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<int>(
                name: "risk_id",
                table: "nr_files",
                type: "int(11)",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "int(11)",
                oldNullable: true,
                oldDefaultValueSql: "'0'");

            migrationBuilder.Sql("UPDATE `nr_files` SET `risk_id` = NULL WHERE `risk_id` = 0;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<int>(
                name: "risk_id",
                table: "nr_files",
                type: "int(11)",
                nullable: true,
                defaultValueSql: "'0'",
                oldClrType: typeof(int),
                oldType: "int(11)",
                oldNullable: true);
        }
    }
}
