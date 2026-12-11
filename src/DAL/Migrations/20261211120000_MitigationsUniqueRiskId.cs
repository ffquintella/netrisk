using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DAL.Migrations
{
    /// <inheritdoc />
    public partial class MitigationsUniqueRiskId : Migration
    {
        /// <summary>The error a database with duplicate mitigations stops on, before any index changes (T500).</summary>
        public const string DuplicateGuardSql = """
            SET @nr_ddl = (SELECT IF(COUNT(*) = 0, 'DO 0',
                    CONCAT('SIGNAL SQLSTATE ''45000'' SET MESSAGE_TEXT = ''Cannot add uq_mitigations_risk_id: ', COUNT(*),
                           ' risk(s) have more than one mitigation. Nothing was changed. Keep one mitigation per risk ',
                           '(docs/product-guides/installation.md, db_version 128), then run the upgrade again.'''))
                FROM (SELECT `risk_id` FROM `mitigations` GROUP BY `risk_id` HAVING COUNT(*) > 1) AS `duplicated`);
            PREPARE nr_ddl FROM @nr_ddl;
            EXECUTE nr_ddl;
            DEALLOCATE PREPARE nr_ddl;
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(DuplicateGuardSql);

            // fk_risks (the constraint) needs an index on risk_id, so the unique one goes in before the legacy one goes.
            migrationBuilder.CreateIndex(
                name: "uq_mitigations_risk_id",
                table: "mitigations",
                column: "risk_id",
                unique: true);

            migrationBuilder.DropIndex(
                name: "fk_risks",
                table: "mitigations");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "fk_risks",
                table: "mitigations",
                column: "risk_id");

            migrationBuilder.DropIndex(
                name: "uq_mitigations_risk_id",
                table: "mitigations");
        }
    }
}
