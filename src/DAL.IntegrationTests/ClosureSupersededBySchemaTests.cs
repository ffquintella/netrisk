using MySqlConnector;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// M72 D6 (T465/T467) on a real MariaDB: <c>closures.superseded_by_risk_id</c>. An existing closure keeps no successor;
/// deleting the superseding risk clears the link instead of blocking the delete (<c>ON DELETE SET NULL</c>); reopening —
/// deleting the closure row — takes the link with it; the column refuses a risk that does not exist. The version is
/// found by its marker.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class ClosureSupersededBySchemaTests(MariaDbContainerFixture fixture)
{
    private static int V => MariaDbContainerFixture.VersionIntroducing("ADD COLUMN IF NOT EXISTS `superseded_by_risk_id`");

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

    /// <summary>Bare rows, as the sibling tests seed them: the session mode and the key checks are restored afterwards.</summary>
    private static Task InsertRisksAndAClosureAsync(MySqlConnection conn) => ExecAsync(conn,
        "SET SESSION sql_mode = ''; SET FOREIGN_KEY_CHECKS = 0;" +
        "INSERT INTO `risks` (`id`,`status`,`subject`) VALUES (9401,'Closed','closed risk'),(9402,'New','successor');" +
        "INSERT INTO `closures` (`id`,`risk_id`,`user_id`,`close_reason`,`note`) VALUES (9501,9401,1,1,'replaced');" +
        "SET FOREIGN_KEY_CHECKS = 1; SET SESSION sql_mode = DEFAULT;");

    [Fact]
    public async Task TestAnExistingClosureKeepsNoSuccessorAndADeletedSuccessorClearsTheLink()
    {
        await fixture.InitializeNumberedSchemaAsync(V - 1);
        await using var conn = await OpenAsync();
        await InsertRisksAndAClosureAsync(conn);

        await ApplyAsync(conn, V, "Structure");
        await ApplyAsync(conn, V, "Data");

        Assert.Equal(V.ToString(), await ScalarAsync(conn, "SELECT value FROM settings WHERE name = 'db_version'"));
        Assert.Null(await ScalarAsync(conn, "SELECT `superseded_by_risk_id` FROM `closures` WHERE `id` = 9501"));

        await ExecAsync(conn, "UPDATE `closures` SET `superseded_by_risk_id` = 9402 WHERE `id` = 9501;");
        Assert.Equal(9402, Convert.ToInt32(await ScalarAsync(conn,
            "SELECT `superseded_by_risk_id` FROM `closures` WHERE `id` = 9501")));

        await ExecAsync(conn, "DELETE FROM `risks` WHERE `id` = 9402;");
        Assert.Equal(1L, Convert.ToInt64(await ScalarAsync(conn, "SELECT COUNT(*) FROM `closures` WHERE `id` = 9501")));
        Assert.Null(await ScalarAsync(conn, "SELECT `superseded_by_risk_id` FROM `closures` WHERE `id` = 9501"));

        await Assert.ThrowsAsync<MySqlException>(() => ExecAsync(conn,
            "UPDATE `closures` SET `superseded_by_risk_id` = 999999 WHERE `id` = 9501;"));
    }

    /// <summary>Reopening deletes the closure row; the link goes with it and the successor stays.</summary>
    [Fact]
    public async Task TestReopeningTakesTheLinkWithTheClosure()
    {
        await fixture.InitializeNumberedSchemaAsync(V);
        await using var conn = await OpenAsync();
        await InsertRisksAndAClosureAsync(conn);
        await ExecAsync(conn, "UPDATE `closures` SET `superseded_by_risk_id` = 9402 WHERE `id` = 9501;");

        await ExecAsync(conn, "DELETE FROM `closures` WHERE `risk_id` = 9401;");

        Assert.Equal(0L, Convert.ToInt64(await ScalarAsync(conn,
            "SELECT COUNT(*) FROM `closures` WHERE `superseded_by_risk_id` = 9402")));
        Assert.Equal(1L, Convert.ToInt64(await ScalarAsync(conn, "SELECT COUNT(*) FROM `risks` WHERE `id` = 9402")));
    }

    /// <summary>The Structure script twice and the Data script twice: one column, one index, one key, one history row.</summary>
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
            "SELECT COUNT(*) FROM `__EFMigrationsHistory` WHERE MigrationId LIKE '%_ClosureSupersededByRisk'")));
        Assert.Equal("int(11)", await ScalarAsync(conn,
            "SELECT COLUMN_TYPE FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() " +
            "AND BINARY TABLE_NAME = 'closures' AND BINARY COLUMN_NAME = 'superseded_by_risk_id'"));
        Assert.Equal(1L, Convert.ToInt64(await ScalarAsync(conn,
            "SELECT COUNT(DISTINCT INDEX_NAME) FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() " +
            "AND BINARY TABLE_NAME = 'closures' AND BINARY INDEX_NAME = 'idx_closures_superseded_by_risk_id'")));
        Assert.Equal("SET NULL", await ScalarAsync(conn,
            "SELECT DELETE_RULE FROM information_schema.REFERENTIAL_CONSTRAINTS WHERE CONSTRAINT_SCHEMA = DATABASE() " +
            "AND BINARY CONSTRAINT_NAME = 'fk_closures_superseded_by_risk_id'"));
    }
}
