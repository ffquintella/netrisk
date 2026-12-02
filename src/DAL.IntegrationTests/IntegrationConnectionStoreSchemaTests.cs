using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// T7 (connector spec S6 §2, §5; D16) on a real MariaDB: the id counter starts clear of every built-in Tenable id, deleted
/// ones included, and a Structure retry never moves it; the foreign keys set null and cascade; the unique keys refuse
/// duplicates; EF round-trips a connection with its secrets. The version is found by its marker, so it survives renumbering.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class IntegrationConnectionStoreSchemaTests(MariaDbContainerFixture fixture)
{
    private static int V => MariaDbContainerFixture.VersionIntroducing("CREATE TABLE IF NOT EXISTS `integration_connections`");

    private static int N => MariaDbContainerFixture.TargetSchemaVersion;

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

    private static async Task<long> CounterAsync(MySqlConnection conn, string table) => Convert.ToInt64(await ScalarAsync(conn,
        "SELECT `AUTO_INCREMENT` FROM information_schema.TABLES " +
        $"WHERE TABLE_SCHEMA = DATABASE() AND BINARY TABLE_NAME = '{table}'"));

    private static async Task SeedBuiltInConnectionsAsync(MySqlConnection conn, params int[] ids)
    {
        foreach (var id in ids)
            await ExecAsync(conn,
                "INSERT INTO `tenable_connections` (`id`,`name`,`product`,`base_url`,`enabled`,`sync_interval_hours`," +
                "`sync_findings`,`sync_assets`,`collect_acr`,`collect_aes`,`min_severity`,`initial_window_days`," +
                "`include_unlicensed`,`allow_invalid_certificate`,`created_at`) VALUES " +
                $"({id},'tenable {id}',1,'https://cloud.tenable.com',1,24,1,1,0,0,1,30,0,0,UTC_TIMESTAMP());");
    }

    private static Task InsertConnectionAsync(MySqlConnection conn, string values) => ExecAsync(conn,
        "INSERT INTO `integration_connections` (`id`,`kind`,`plugin_name`,`name`,`entity_id`,`enabled`,`sync_interval_hours`," +
        $"`settings`,`cursors`,`config_version`,`adopted_from_id`,`created_at`) VALUES {values};");

    /// <summary>Built-in ids 1, 2 and 7, then 7 deleted: the highest is 2 but 7 was issued, so the old counter is 8.</summary>
    [Fact]
    public async Task TestTheCounterStartsClearOfEveryIdTheBuiltInConnectorIssued()
    {
        await fixture.InitializeNumberedSchemaAsync(V - 1);
        await using var conn = await OpenAsync();
        await SeedBuiltInConnectionsAsync(conn, 1, 2, 7);
        await ExecAsync(conn, "DELETE FROM `tenable_connections` WHERE `id` = 7;");
        var oldCounter = await CounterAsync(conn, "tenable_connections");
        Assert.Equal(8L, oldCounter);

        await ApplyAsync(conn, V, "Structure");
        await ApplyAsync(conn, V, "Data");

        Assert.Equal(V.ToString(), await ScalarAsync(conn, "SELECT value FROM settings WHERE name = 'db_version'"));
        Assert.Equal(oldCounter + 1000, await CounterAsync(conn, "integration_connections"));
        Assert.Equal(0L, Convert.ToInt64(await ScalarAsync(conn, "SELECT COUNT(*) FROM `integration_connections`")));

        // A new generic connection takes the first id past the reserve, never the deleted built-in 7.
        await InsertConnectionAsync(conn, "(NULL,'tenable-vm','Fixture','prod',NULL,1,24,'{}','{}',1,NULL,UTC_TIMESTAMP())");
        Assert.Equal(oldCounter + 1000, Convert.ToInt64(await ScalarAsync(conn, "SELECT MAX(`id`) FROM `integration_connections`")));
    }

    /// <summary>A retry recomputes the same counter; once the table holds a row it is not touched, whatever the old table did.</summary>
    [Fact]
    public async Task TestRetryingTheStructureScriptNeverMovesTheCounter()
    {
        await fixture.InitializeNumberedSchemaAsync(V - 1);
        await using var conn = await OpenAsync();
        await SeedBuiltInConnectionsAsync(conn, 1, 2);

        await ApplyAsync(conn, V, "Structure");
        var first = await CounterAsync(conn, "integration_connections");
        Assert.Equal(1003L, first);

        await ApplyAsync(conn, V, "Structure");
        Assert.Equal(first, await CounterAsync(conn, "integration_connections"));

        await InsertConnectionAsync(conn, "(NULL,'tenable-vm','Fixture','prod',NULL,1,24,'{}','{}',1,NULL,UTC_TIMESTAMP())");
        await SeedBuiltInConnectionsAsync(conn, 5000);
        await ApplyAsync(conn, V, "Structure");
        Assert.Equal(first + 1, await CounterAsync(conn, "integration_connections"));

        await ApplyAsync(conn, V, "Data");
        Assert.Equal(V.ToString(), await ScalarAsync(conn, "SELECT value FROM settings WHERE name = 'db_version'"));
        Assert.Equal(1L, Convert.ToInt64(await ScalarAsync(conn,
            "SELECT COUNT(*) FROM `__EFMigrationsHistory` WHERE MigrationId LIKE '%_IntegrationConnectionStore'")));
    }

    /// <summary>Deleting an entity clears a connection's default entity; deleting a connection takes its secrets.</summary>
    [Fact]
    public async Task TestTheForeignKeysSetNullAndCascade()
    {
        await fixture.InitializeNumberedSchemaAsync(N);
        await using var conn = await OpenAsync();
        await ExecAsync(conn, "SET FOREIGN_KEY_CHECKS = 0;");
        await ExecAsync(conn,
            "INSERT INTO `entities` (`Id`,`DefinitionName`,`DefinitionVersion`,`CreatedBy`,`UpdatedBy`,`Status`) " +
            "VALUES (10,'organizationUnit','2.7',1,1,'active');");
        await ExecAsync(conn, "SET FOREIGN_KEY_CHECKS = 1;");

        await InsertConnectionAsync(conn,
            "(5001,'tenable-vm','Fixture','a',10,1,24,'{}','{}',1,NULL,UTC_TIMESTAMP())," +
            "(5002,'tenable-vm','Fixture','b',NULL,1,24,'{}','{}',1,NULL,UTC_TIMESTAMP())");
        await ExecAsync(conn,
            "INSERT INTO `integration_connection_secrets` (`connection_id`,`field_key`,`encrypted_value`,`created_at`) VALUES " +
            "(5001,'access_key','enc:v2:a',UTC_TIMESTAMP()),(5001,'secret_key','enc:v2:b',UTC_TIMESTAMP())," +
            "(5002,'access_key','enc:v2:c',UTC_TIMESTAMP());");

        await ExecAsync(conn, "DELETE FROM `entities` WHERE `Id` = 10;");
        Assert.Null(await ScalarAsync(conn, "SELECT `entity_id` FROM `integration_connections` WHERE `id` = 5001"));

        await ExecAsync(conn, "DELETE FROM `integration_connections` WHERE `id` = 5001;");
        Assert.Equal("5002", Convert.ToString(await ScalarAsync(conn,
            "SELECT GROUP_CONCAT(DISTINCT `connection_id`) FROM `integration_connection_secrets`")));

        await Assert.ThrowsAsync<MySqlException>(() => ExecAsync(conn,
            "INSERT INTO `integration_connection_secrets` (`connection_id`,`field_key`,`encrypted_value`,`created_at`) " +
            "VALUES (9999,'access_key','enc:v2:x',UTC_TIMESTAMP());"));
    }

    [Fact]
    public async Task TestTheUniqueKeysRefuseDuplicates()
    {
        await fixture.InitializeNumberedSchemaAsync(N);
        await using var conn = await OpenAsync();
        await InsertConnectionAsync(conn,
            "(5001,'tenable-vm','Fixture','prod',NULL,1,24,'{}','{}',1,1,UTC_TIMESTAMP())," +
            "(5002,'other-kind','Other','prod',NULL,1,24,'{}','{}',1,NULL,UTC_TIMESTAMP())," +
            "(5003,'tenable-vm','Fixture','hml',NULL,1,24,'{}','{}',1,NULL,UTC_TIMESTAMP())");

        async Task<int> Refused(string sql) =>
            (await Assert.ThrowsAsync<MySqlException>(() => ExecAsync(conn, sql))).Number;

        const int duplicateKey = 1062;
        Assert.Equal(duplicateKey, await Refused(
            "INSERT INTO `integration_connections` (`kind`,`plugin_name`,`name`,`enabled`,`sync_interval_hours`,`settings`," +
            "`cursors`,`config_version`,`created_at`) VALUES ('tenable-vm','Fixture','prod',1,24,'{}','{}',1,UTC_TIMESTAMP());"));
        Assert.Equal(duplicateKey, await Refused("UPDATE `integration_connections` SET `adopted_from_id` = 1 WHERE `id` = 5003;"));

        await ExecAsync(conn,
            "INSERT INTO `integration_connection_secrets` (`connection_id`,`field_key`,`encrypted_value`,`created_at`) VALUES " +
            "(5001,'access_key','enc:v2:a',UTC_TIMESTAMP()),(5003,'access_key','enc:v2:b',UTC_TIMESTAMP());");
        Assert.Equal(duplicateKey, await Refused(
            "INSERT INTO `integration_connection_secrets` (`connection_id`,`field_key`,`encrypted_value`,`created_at`) " +
            "VALUES (5001,'access_key','enc:v2:c',UTC_TIMESTAMP());"));
    }

    /// <summary>The model maps onto the shipped DDL: a connection and its secrets written through EF read back as written.</summary>
    [Fact]
    public async Task TestTheModelRoundTripsAConnectionWithItsSecrets()
    {
        await fixture.InitializeNumberedSchemaAsync(N);
        var now = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

        int id;
        await using (var write = fixture.NewContext())
        {
            var connection = new IntegrationConnection
            {
                Kind = "tenable-vm", PluginName = "Fixture", Name = "prod", SettingsJson = """{"min_severity":"high"}""",
                LastSyncStatus = IntegrationSyncStatus.PartiallySucceeded, NextDueAt = now, CreatedAt = now,
                Secrets = [new IntegrationConnectionSecret { FieldKey = "secret_key", EncryptedValue = "enc:v2:x", CreatedAt = now }]
            };
            write.IntegrationConnections.Add(connection);
            await write.SaveChangesAsync();
            id = connection.Id;
        }

        await using var read = fixture.NewContext();
        var stored = await read.IntegrationConnections.AsNoTracking().Include(c => c.Secrets).SingleAsync(c => c.Id == id);
        Assert.Equal(("prod", 1, "{}", (IntegrationSyncStatus?)IntegrationSyncStatus.PartiallySucceeded, (DateTime?)now),
            (stored.Name, stored.ConfigVersion, stored.CursorsJson, stored.LastSyncStatus, stored.NextDueAt));
        Assert.Equal(("secret_key", "enc:v2:x"), (stored.Secrets.Single().FieldKey, stored.Secrets.Single().EncryptedValue));
    }
}
