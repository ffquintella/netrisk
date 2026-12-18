using System;
using System.IO;
using System.Threading.Tasks;
using MySqlConnector;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// T603 (S79 D2.11) — the plugin approval tables on a real MariaDB: the upgrade creates them with nothing seeded and a
/// retry converges; the two event tables refuse UPDATE and DELETE by database trigger, the first append-only rule in
/// this schema enforced by the database rather than the application; deleting a user still detaches the actor.
/// The version is found by its marker, never written here (S42 §11, defect 1).
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class PluginEventTablesAreAppendOnlyTests(MariaDbContainerFixture fixture)
{
    private static int V => MariaDbContainerFixture.VersionIntroducing("CREATE TABLE IF NOT EXISTS `plugin_installations`");

    private static readonly string[] Tables =
        ["plugin_installations", "plugin_capability_grants", "plugin_grant_events", "plugin_data_access_events"];

    private const string Installation =
        "INSERT INTO plugin_installations (id, plugin_key, plugin_name, plugin_version, manifest_schema, manifest_sha256, " +
        "package_sha256, manifest_json, signature_trusted, unsigned_acknowledged, install_directory, state, caller_salt, " +
        "created_at) VALUES (9601, 'example.board', 'ExampleBoardPlugin', '1.0.0', 1, REPEAT('A', 64), REPEAT('B', 64), " +
        "'{}', 0, 0, 'ExampleBoardPlugin', 1, REPEAT('C', 64), NOW());";

    private const string GrantEvent =
        "INSERT INTO plugin_grant_events (plugin_installation_id, plugin_key, event, actor_id, actor, created_at) " +
        "VALUES (9601, 'example.board', 1, 960, 'admin960', NOW());";

    private const string AccessEvent =
        "INSERT INTO plugin_data_access_events (plugin_installation_id, user_id, capability, operation, row_count, " +
        "outcome, created_at) VALUES (9601, 960, 'data.risks.read', 1, 3, 1, NOW());";

    private async Task<MySqlConnection> OpenAsync()
    {
        var conn = new MySqlConnection(fixture.ConnectionString);
        await conn.OpenAsync();
        return conn;
    }

    private static Task ExecAsync(MySqlConnection conn, string sql) => MariaDbContainerFixture.ExecAsync(conn, sql);

    private static async Task<long> CountAsync(MySqlConnection conn, string sql)
    {
        await using var cmd = new MySqlCommand(sql, conn);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    private static async Task ApplyVersionAsync(MySqlConnection conn, int version, string part) =>
        await ExecAsync(conn, await File.ReadAllTextAsync(
            Path.Combine(MariaDbContainerFixture.RepoDbDir(), part, $"{version}.sql")));

    private static Task SeedAsync(MySqlConnection conn) => ExecAsync(conn,
        "INSERT INTO `user` (`value`,`enabled`,`lockout`,`type`,`name`,`email`,`salt`,`password`,`role_id`,`admin`,`login`) " +
        "VALUES (960,1,0,'local','U960','u960@x.test','s',REPEAT('x',60),1,1,'admin960');" + Installation);

    private static async Task<MySqlException> RefusedAsync(MySqlConnection conn, string sql) =>
        await Assert.ThrowsAsync<MySqlException>(() => ExecAsync(conn, sql));

    [Fact]
    public async Task TheUpgradeCreatesTheTablesAndTriggersSeedsNothingAndConverges()
    {
        await fixture.InitializeNumberedSchemaAsync(V - 1);
        await using var conn = await OpenAsync();

        await ApplyVersionAsync(conn, V, "Structure");
        await ApplyVersionAsync(conn, V, "Structure");
        await ApplyVersionAsync(conn, V, "Data");

        Assert.Equal((long)V, await CountAsync(conn, "SELECT CAST(value AS UNSIGNED) FROM settings WHERE name = 'db_version'"));
        foreach (var table in Tables)
        {
            Assert.Equal(1L, await CountAsync(conn,
                $"SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = '{table}'"));
            Assert.Equal(0L, await CountAsync(conn, $"SELECT COUNT(*) FROM `{table}`"));
        }

        Assert.Equal(4L, await CountAsync(conn,
            "SELECT COUNT(*) FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA = DATABASE() AND TRIGGER_NAME IN " +
            "('trg_plugin_grant_events_no_update','trg_plugin_grant_events_no_delete'," +
            "'trg_plugin_data_access_events_no_update','trg_plugin_data_access_events_no_delete')"));
        Assert.Equal(1L, await CountAsync(conn,
            "SELECT COUNT(*) FROM `__EFMigrationsHistory` WHERE MigrationId = '20261218142253_PluginExtensionsApproval'"));
    }

    [Fact]
    public async Task AGrantEventCannotBeUpdatedOrDeleted()
    {
        await fixture.InitializeNumberedSchemaAsync(V);
        await using var conn = await OpenAsync();
        await SeedAsync(conn);
        await ExecAsync(conn, GrantEvent);

        var update = await RefusedAsync(conn, "UPDATE plugin_grant_events SET event = 2");
        Assert.Equal("45000", update.SqlState);
        Assert.Contains("append-only", update.Message);

        var delete = await RefusedAsync(conn, "DELETE FROM plugin_grant_events");
        Assert.Equal("45000", delete.SqlState);
        Assert.Equal(1L, await CountAsync(conn, "SELECT COUNT(*) FROM plugin_grant_events WHERE event = 1"));
    }

    [Fact]
    public async Task ADataAccessEventCannotBeUpdatedOrDeleted()
    {
        await fixture.InitializeNumberedSchemaAsync(V);
        await using var conn = await OpenAsync();
        await SeedAsync(conn);
        await ExecAsync(conn, AccessEvent);

        var update = await RefusedAsync(conn, "UPDATE plugin_data_access_events SET row_count = 0");
        Assert.Equal("45000", update.SqlState);

        var delete = await RefusedAsync(conn, "DELETE FROM plugin_data_access_events");
        Assert.Equal("45000", delete.SqlState);
        Assert.Equal(1L, await CountAsync(conn, "SELECT COUNT(*) FROM plugin_data_access_events WHERE row_count = 3"));
    }

    /// <summary>Foreign-key actions do not fire triggers: deleting the user detaches it and keeps the rows.</summary>
    [Fact]
    public async Task DeletingTheActorDetachesItAndKeepsTheEvents()
    {
        await fixture.InitializeNumberedSchemaAsync(V);
        await using var conn = await OpenAsync();
        await SeedAsync(conn);
        await ExecAsync(conn, GrantEvent + AccessEvent + "UPDATE plugin_installations SET decided_by_id = 960;");

        await ExecAsync(conn, "DELETE FROM `user` WHERE `value` = 960");

        Assert.Equal(1L, await CountAsync(conn, "SELECT COUNT(*) FROM plugin_grant_events WHERE actor_id IS NULL AND actor = 'admin960'"));
        Assert.Equal(1L, await CountAsync(conn, "SELECT COUNT(*) FROM plugin_data_access_events WHERE user_id IS NULL"));
        Assert.Equal(1L, await CountAsync(conn, "SELECT COUNT(*) FROM plugin_installations WHERE decided_by_id IS NULL"));
    }

    [Fact]
    public async Task AnInstallationWithEventsCannotBeDeleted()
    {
        await fixture.InitializeNumberedSchemaAsync(V);
        await using var conn = await OpenAsync();
        await SeedAsync(conn);
        await ExecAsync(conn, GrantEvent);

        await RefusedAsync(conn, "DELETE FROM plugin_installations WHERE id = 9601");
        Assert.Equal(1L, await CountAsync(conn, "SELECT COUNT(*) FROM plugin_installations"));
    }

    [Fact]
    public async Task ConstraintsRefuseUndefinedValuesAndASecondRowPerPackage()
    {
        await fixture.InitializeNumberedSchemaAsync(V);
        await using var conn = await OpenAsync();
        await SeedAsync(conn);

        await RefusedAsync(conn, "UPDATE plugin_installations SET state = 9");
        var duplicate = await RefusedAsync(conn, Installation.Replace("9601", "9602"));
        Assert.Contains("uq_plugin_installations_plugin_key_package_sha256", duplicate.Message);

        await RefusedAsync(conn, "INSERT INTO plugin_capability_grants (plugin_installation_id, capability, required, decision, " +
                                 "created_at) VALUES (9601, 'ui.windows', 1, 5, NOW())");
        await ExecAsync(conn, "INSERT INTO plugin_capability_grants (plugin_installation_id, capability, required, decision, " +
                              "created_at) VALUES (9601, 'ui.windows', 1, 1, NOW())");
        await RefusedAsync(conn, "INSERT INTO plugin_capability_grants (plugin_installation_id, capability, required, decision, " +
                                 "created_at) VALUES (9601, 'ui.windows', 1, 1, NOW())");

        await RefusedAsync(conn, GrantEvent.Replace(", 1, 960,", ", 15, 960,"));
        await RefusedAsync(conn, AccessEvent.Replace("1, 3, 1,", "5, 3, 1,"));
        await RefusedAsync(conn, AccessEvent.Replace("1, 3, 1,", "1, 3, 7,"));
    }
}
