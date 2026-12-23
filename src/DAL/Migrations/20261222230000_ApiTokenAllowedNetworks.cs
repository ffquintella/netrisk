using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DAL.Migrations
{
    /// <summary>
    /// M110, T596 (S77, S82 N8) — the client networks an API token is accepted from, as canonical CIDR ranges joined by
    /// commas. NULL is "no restriction", so every token issued before the column keeps working. Reaches a runtime
    /// database as db_version 142 (<c>Structure/142.sql</c>, <c>Data/142.sql</c>).
    /// </summary>
    public partial class ApiTokenAllowedNetworks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "allowed_networks",
                table: "api_tokens",
                type: "varchar(1024)",
                maxLength: 1024,
                nullable: true,
                collation: "utf8mb4_unicode_ci")
                .Annotation("MySql:CharSet", "utf8mb4");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "allowed_networks",
                table: "api_tokens");
        }
    }
}
