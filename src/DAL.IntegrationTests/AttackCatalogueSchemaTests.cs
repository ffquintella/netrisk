using MySqlConnector;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// S62 §4 (T466) on a real MariaDB: <c>attack_techniques</c> and the two new columns of <c>exploitation_signal_syncs</c>.
/// Existing runs keep a NULL digest and zero discarded; (domain, technique_id) is unique; no foreign key ties the
/// association tables to the catalogue (D4); every string column is varchar. The version is found by its marker.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class AttackCatalogueSchemaTests(MariaDbContainerFixture fixture)
{
    private static int V => MariaDbContainerFixture.VersionIntroducing("CREATE TABLE IF NOT EXISTS `attack_techniques`");

    private async Task<MySqlConnection> OpenAsync()
    {
        var conn = new MySqlConnection(fixture.ConnectionString);
        await conn.OpenAsync();
        return conn;
    }

    private static Task ExecAsync(MySqlConnection conn, string sql) => MariaDbContainerFixture.ExecAsync(conn, sql);

    private static async Task<object?> ScalarAsync(MySqlConnection conn, string sql)
    {
        await using var cmd = new MySqlCommand(sql, conn);
        var value = await cmd.ExecuteScalarAsync();
        return value is DBNull ? null : value;
    }

    private static async Task ApplyAsync(MySqlConnection conn, int version, string part) =>
        await ExecAsync(conn, await File.ReadAllTextAsync(
            Path.Combine(MariaDbContainerFixture.RepoDbDir(), part, $"{version}.sql")));

    private const string Technique =
        "INSERT INTO `attack_techniques` (`domain`,`technique_id`,`parent_technique_id`,`name`,`tactics`,`is_subtechnique`," +
        "`revoked`,`deprecated`,`revoked_by_technique_id`,`stix_id`,`stix_modified_at`,`attack_version`,`created_at`) " +
        "VALUES (1,'T1059.001','T1059','PowerShell','execution',1,0,0,NULL," +
        "'attack-pattern--970a3432-3237-47ad-bcca-7d8cbb217736','2025-04-15 19:58:00','17.1',UTC_TIMESTAMP());";

    [Fact]
    public async Task TestTheCatalogueArrivesAndExistingRunsKeepTheirDefaults()
    {
        await fixture.InitializeNumberedSchemaAsync(V - 1);
        await using var conn = await OpenAsync();
        await ExecAsync(conn,
            "INSERT INTO `exploitation_signal_syncs` (`id`,`feed`,`outcome`,`started_at`,`finished_at`,`received_count`," +
            "`added_count`,`updated_count`,`unchanged_count`,`delisted_count`,`relisted_count`,`held_count`," +
            "`findings_updated_count`,`created_at`) VALUES (9601,1,1,UTC_TIMESTAMP(),UTC_TIMESTAMP(),1,1,0,0,0,0,0,0,UTC_TIMESTAMP());");

        await ApplyAsync(conn, V, "Structure");
        await ApplyAsync(conn, V, "Data");

        Assert.Equal(V.ToString(), await ScalarAsync(conn, "SELECT value FROM settings WHERE name = 'db_version'"));
        Assert.Null(await ScalarAsync(conn, "SELECT `content_sha256` FROM `exploitation_signal_syncs` WHERE `id` = 9601"));
        Assert.Equal(0, Convert.ToInt32(await ScalarAsync(conn,
            "SELECT `discarded_count` FROM `exploitation_signal_syncs` WHERE `id` = 9601")));

        await ExecAsync(conn, Technique);
        await Assert.ThrowsAsync<MySqlException>(() => ExecAsync(conn, Technique));

        // Another domain may carry the same id.
        await ExecAsync(conn, Technique.Replace("VALUES (1,", "VALUES (2,"));
        Assert.Equal(2L, Convert.ToInt64(await ScalarAsync(conn, "SELECT COUNT(*) FROM `attack_techniques`")));
    }

    [Fact]
    public async Task TestNoForeignKeyTiesTheCatalogueToAnything()
    {
        await fixture.InitializeNumberedSchemaAsync(V);
        await using var conn = await OpenAsync();

        Assert.Equal(0L, Convert.ToInt64(await ScalarAsync(conn,
            "SELECT COUNT(*) FROM information_schema.REFERENTIAL_CONSTRAINTS WHERE CONSTRAINT_SCHEMA = DATABASE() " +
            "AND (BINARY TABLE_NAME = 'attack_techniques' OR BINARY REFERENCED_TABLE_NAME = 'attack_techniques')")));

        // A risk link to an id the catalogue does not hold is still a valid row.
        await ExecAsync(conn, MariaDbContainerFixture.InsertRisksSql((9701, "New")));
        await ExecAsync(conn,
            "INSERT INTO `risk_attack_techniques` (`risk_id`,`technique_id`,`created_at`) VALUES (9701,'T1999',UTC_TIMESTAMP());");
        Assert.Equal(0L, Convert.ToInt64(await ScalarAsync(conn, "SELECT COUNT(*) FROM `attack_techniques`")));
    }

    [Fact]
    public async Task TestEveryStringColumnIsVarchar()
    {
        await fixture.InitializeNumberedSchemaAsync(V);
        await using var conn = await OpenAsync();

        Assert.Equal(0L, Convert.ToInt64(await ScalarAsync(conn,
            "SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() " +
            "AND BINARY TABLE_NAME = 'attack_techniques' AND DATA_TYPE = 'char'")));
        Assert.Equal("varchar(64)", await ScalarAsync(conn,
            "SELECT COLUMN_TYPE FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() " +
            "AND BINARY TABLE_NAME = 'exploitation_signal_syncs' AND BINARY COLUMN_NAME = 'content_sha256'"));
    }

    /// <summary>The Structure script twice and the Data script twice: one table, two columns, two indexes, one history row.</summary>
    [Fact]
    public async Task TestRetryingBothScriptsConverges()
    {
        await fixture.InitializeNumberedSchemaAsync(V - 1);
        await using var conn = await OpenAsync();

        await ApplyAsync(conn, V, "Structure");
        await ApplyAsync(conn, V, "Structure");
        await ApplyAsync(conn, V, "Data");
        await ApplyAsync(conn, V, "Data");

        Assert.Equal(1L, Convert.ToInt64(await ScalarAsync(conn,
            "SELECT COUNT(*) FROM `__EFMigrationsHistory` WHERE MigrationId LIKE '%_AttackCatalogue'")));
        Assert.Equal(2L, Convert.ToInt64(await ScalarAsync(conn,
            "SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() " +
            "AND BINARY TABLE_NAME = 'exploitation_signal_syncs' " +
            "AND COLUMN_NAME IN ('content_sha256','discarded_count')")));
        Assert.Equal(1L, Convert.ToInt64(await ScalarAsync(conn,
            "SELECT COUNT(DISTINCT INDEX_NAME) FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() " +
            "AND BINARY TABLE_NAME = 'attack_techniques' AND BINARY INDEX_NAME = 'uq_attack_techniques_domain_technique_id' " +
            "AND NON_UNIQUE = 0")));
        Assert.Equal(1L, Convert.ToInt64(await ScalarAsync(conn,
            "SELECT COUNT(DISTINCT INDEX_NAME) FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() " +
            "AND BINARY TABLE_NAME = 'attack_techniques' AND BINARY INDEX_NAME = 'idx_attack_techniques_name'")));
    }
}
