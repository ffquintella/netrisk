using DAL.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using MySqlConnector;
using Serilog;
using ServerServices.Integrations.Connectors;
using ServerServices.Security;
using ServerServices.Services;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// T36 (connector spec S6 §8) on a real MariaDB: a switch move is one compare-and-set behind <c>SELECT … FOR UPDATE</c>, so
/// of several hosts racing the same move exactly one wins and the rest are told the switch moved; and each move leaves an
/// <c>audit_logs</c> row with the old and new value. The in-memory provider has no transactions or raw SQL. A fresh schema has
/// no built-in Tenable connection, so its switch reads as the plugin's (T428). Needs Docker.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class ConnectorEngineSwitchMariaDbTests(MariaDbContainerFixture fixture)
{
    private const string Tenable = ConnectorIntegrationKinds.TenableVm;

    private SettingsConnectorEngineSwitch Switch() => new(new DalService(
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:ConnectionString"] = fixture.ConnectionString + "ConvertZeroDateTime=True;"
        }).Build(),
        BackgroundServiceHttpContextAccessor.WithUnrestrictedEntityScope()), new LoggerConfiguration().CreateLogger());

    /// <summary>A fresh schema with the background service account the job and console hosts write audit rows as.</summary>
    private async Task SchemaAsync()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        await using var conn = new MySqlConnection(fixture.ConnectionString);
        await conn.OpenAsync();
        await MariaDbContainerFixture.ExecAsync(conn, "SET SESSION sql_mode = ''; SET FOREIGN_KEY_CHECKS = 0;" +
            "INSERT INTO `user` (`value`, `name`, `type`, `lang`) VALUES " +
            $"({BackgroundServiceHttpContextAccessor.ServiceAccountSid}, 'service', 'local', 'en');" +
            "SET FOREIGN_KEY_CHECKS = 1;");
    }

    [Fact]
    public async Task OfHostsRacingTheSameMoveExactlyOneWinsAndOneAuditRowIsWritten()
    {
        await SchemaAsync();

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
        {
            try
            {
                await Switch().TransitionAsync(Tenable, ConnectorEngine.Plugin, ConnectorEngine.Paused, "rollback");
                return "won";
            }
            catch (ConnectorEngineSwitchException ex)
            {
                return ex.Code;
            }
        })));

        Assert.Equal(1, outcomes.Count(o => o == "won"));
        Assert.All(outcomes.Where(o => o != "won"), o => Assert.Equal(ConnectorEngineSwitchErrors.Moved, o));
        Assert.Equal(ConnectorEngine.Paused, await Switch().GetAsync(Tenable));

        await using var db = fixture.NewContext();
        var audit = Assert.Single(await db.AuditLogs.AsNoTracking()
            .Where(a => a.EntityType == nameof(Setting) && a.Field == SettingsConnectorEngineSwitch.Key(Tenable)).ToListAsync());
        Assert.Equal(("", "paused", "rollback"), (audit.OldValue, audit.NewValue, audit.Actor));
    }

    [Fact]
    public async Task AnAdoptionAndARollbackWalkThroughPausedAndARefusedMoveChangesNothing()
    {
        await SchemaAsync();
        var engine = Switch();

        await engine.TransitionAsync(Tenable, ConnectorEngine.Plugin, ConnectorEngine.Paused);
        await engine.TransitionAsync(Tenable, ConnectorEngine.Paused, ConnectorEngine.Builtin);
        var stale = await Assert.ThrowsAsync<ConnectorEngineSwitchException>(() =>
            engine.TransitionAsync(Tenable, ConnectorEngine.Plugin, ConnectorEngine.Paused));
        await engine.TransitionAsync(Tenable, ConnectorEngine.Builtin, ConnectorEngine.Paused);
        await engine.TransitionAsync(Tenable, ConnectorEngine.Paused, ConnectorEngine.Plugin);

        Assert.Equal(ConnectorEngineSwitchErrors.Moved, stale.Code);
        Assert.Equal(ConnectorEngine.Plugin, await engine.GetAsync(Tenable));
        await using var db = fixture.NewContext();
        Assert.Equal(["paused", "builtin", "paused", "plugin"], await db.AuditLogs.AsNoTracking()
            .Where(a => a.Field == SettingsConnectorEngineSwitch.Key(Tenable)).OrderBy(a => a.Id).Select(a => a.NewValue!)
            .ToListAsync());
    }
}
