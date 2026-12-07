using System.Globalization;
using Microsoft.Extensions.Configuration;
using MySqlConnector;
using ServerServices.Integrations.Connectors;
using ServerServices.Security;
using ServerServices.Services;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// T428 on a real MariaDB: the engine switch defaults to <c>plugin</c> for every kind, so the upgrade that ships it stores
/// <c>builtin</c> for <c>tenable-vm</c> on every install that has built-in Tenable connections and a switch that read as
/// the old default (missing, NULL, blank or unrecognised). Such an install keeps its connections on the built-in engine; a
/// switch already set is kept; an install with no built-in connection takes the new default; every write has its audit
/// row; and a second application changes nothing. The version is found by its marker, not by number. Needs Docker.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class ConnectorEngineBuiltinPinMariaDbTests(MariaDbContainerFixture fixture)
{
    private const string Tenable = ConnectorIntegrationKinds.TenableVm;
    private static readonly string Key = SettingsConnectorEngineSwitch.Key(Tenable);
    private static int V => MariaDbContainerFixture.TenableEnginePinVersion;

    private SettingsConnectorEngineSwitch Switch() => new(new DalService(
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:ConnectionString"] = fixture.ConnectionString + "ConvertZeroDateTime=True;"
        }).Build(),
        BackgroundServiceHttpContextAccessor.WithUnrestrictedEntityScope()));

    private async Task<MySqlConnection> OpenAsync()
    {
        var conn = new MySqlConnection(fixture.ConnectionString);
        await conn.OpenAsync();
        await MariaDbContainerFixture.ExecAsync(conn, "SET SESSION sql_mode = '';");
        return conn;
    }

    private static async Task<object?> ScalarAsync(MySqlConnection conn, string sql)
    {
        await using var cmd = new MySqlCommand(sql, conn);
        var value = await cmd.ExecuteScalarAsync();
        return value is DBNull ? null : value;
    }

    private static async Task<long> CountAsync(MySqlConnection conn, string sql) =>
        Convert.ToInt64(await ScalarAsync(conn, sql), CultureInfo.InvariantCulture);

    /// <summary>The audit rows the upgrade wrote for the switch, oldest first.</summary>
    private static async Task<List<(int Action, string? Old, string? New, string Actor)>> AuditAsync(MySqlConnection conn)
    {
        var rows = new List<(int, string?, string?, string)>();
        await using var cmd = new MySqlCommand(
            "SELECT `action`, `old_value`, `new_value`, `actor` FROM `audit_logs` " +
            $"WHERE `entity_type` = 'Setting' AND `entity_id` = 0 AND `field` = '{Key}' ORDER BY `id`", conn);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            rows.Add((reader.GetInt32(0), reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetString(3)));
        return rows;
    }

    /// <summary>
    /// The schema at <see cref="V"/> − 1 with the switch row as <paramref name="stored"/> left it (<c>"(none)"</c>: no row,
    /// <c>null</c>: a NULL value) and <paramref name="builtin"/> built-in connections, then upgraded to the target version.
    /// </summary>
    private Task UpgradeAsync(string? stored, int builtin) =>
        fixture.InitializeNumberedSchemaAcrossAsync(V, conn =>
        {
            var sql = builtin > 0 ? MariaDbContainerFixture.InsertTenableConnectionsSql(builtin, "enc:v2:a", "enc:v2:s") : "";
            if (stored != "(none)")
                sql += $"INSERT INTO `settings` (`name`, `value`) VALUES ('{Key}', {(stored is null ? "NULL" : $"'{stored}'")});";
            return sql.Length == 0 ? Task.CompletedTask : MariaDbContainerFixture.ExecAsync(conn, sql);
        });

    /// <summary>Every value the switch read as the old <c>builtin</c> default becomes an explicit <c>builtin</c>, audited.</summary>
    [Theory]
    [InlineData("(none)", 1, null)]
    [InlineData("", 2, "")]
    [InlineData("   ", 1, "   ")]
    [InlineData(null, 1, null)]
    [InlineData("plug-in", 1, "plug-in")]
    public async Task AnInstallWithBuiltinConnectionsAndAnUnsetSwitchKeepsTheBuiltinEngine(string? stored, int builtin,
        string? auditedOld)
    {
        await UpgradeAsync(stored, builtin);

        await using var conn = await OpenAsync();
        Assert.Equal("builtin", await ScalarAsync(conn, $"SELECT `value` FROM `settings` WHERE `name` = '{Key}'"));
        Assert.Equal(ConnectorEngine.Builtin, await Switch().GetAsync(Tenable));

        var action = stored == "(none)" ? 1 : 2;
        Assert.Equal(new List<(int, string?, string?, string)> { (action, auditedOld, "builtin", "schema-upgrade") },
            await AuditAsync(conn));
        Assert.Equal(1, await CountAsync(conn,
            "SELECT COUNT(*) FROM `audit_logs` WHERE `correlation_id` = 'T428-connector-engine-builtin-pin'"));
    }

    /// <summary>A switch that already reads builtin, paused or plugin is an operator's decision: never rewritten.</summary>
    [Theory]
    [InlineData("plugin", ConnectorEngine.Plugin)]
    [InlineData("paused", ConnectorEngine.Paused)]
    [InlineData(" Builtin ", ConnectorEngine.Builtin)]
    [InlineData("PLUGIN", ConnectorEngine.Plugin)]
    public async Task ASwitchAlreadySetIsKept(string stored, ConnectorEngine expected)
    {
        await UpgradeAsync(stored, 1);

        await using var conn = await OpenAsync();
        Assert.Equal(stored, await ScalarAsync(conn, $"SELECT `value` FROM `settings` WHERE `name` = '{Key}'"));
        Assert.Equal(expected, await Switch().GetAsync(Tenable));
        Assert.Empty(await AuditAsync(conn));
    }

    /// <summary>With no built-in connection there is nothing to orphan: the install takes the plugin default.</summary>
    [Theory]
    [InlineData("(none)")]
    [InlineData("")]
    public async Task AnInstallWithoutBuiltinConnectionsTakesThePluginDefault(string stored)
    {
        await UpgradeAsync(stored, 0);

        await using var conn = await OpenAsync();
        Assert.Equal(stored == "(none)" ? 0 : 1, await CountAsync(conn, $"SELECT COUNT(*) FROM `settings` WHERE `name` = '{Key}'"));
        Assert.Equal(ConnectorEngine.Plugin, await Switch().GetAsync(Tenable));
        Assert.Empty(await AuditAsync(conn));
    }

    [Theory]
    [InlineData("(none)")]
    [InlineData("")]
    public async Task ASecondApplicationChangesNothing(string stored)
    {
        await fixture.InitializeNumberedSchemaAsync(V - 1);
        await using var conn = await OpenAsync();
        await MariaDbContainerFixture.ExecAsync(conn, MariaDbContainerFixture.InsertTenableConnectionsSql(1, "enc:v2:a", "enc:v2:s") +
            (stored == "(none)" ? "" : $"INSERT INTO `settings` (`name`, `value`) VALUES ('{Key}', '{stored}');"));

        await fixture.ApplyNumberedVersionsAsync(V, V);
        var audits = await CountAsync(conn, "SELECT COUNT(*) FROM `audit_logs`");
        await fixture.ApplyNumberedVersionsAsync(V, V);

        Assert.Equal("builtin", await ScalarAsync(conn, $"SELECT `value` FROM `settings` WHERE `name` = '{Key}'"));
        Assert.Equal(1, await CountAsync(conn, $"SELECT COUNT(*) FROM `settings` WHERE `name` = '{Key}'"));
        Assert.Equal(audits, await CountAsync(conn, "SELECT COUNT(*) FROM `audit_logs`"));
        Assert.Equal(1, await CountAsync(conn,
            "SELECT COUNT(*) FROM `audit_logs` WHERE `correlation_id` = 'T428-connector-engine-builtin-pin'"));
        Assert.Equal(V.ToString(CultureInfo.InvariantCulture),
            await ScalarAsync(conn, "SELECT `value` FROM `settings` WHERE `name` = 'db_version'"));
    }
}
