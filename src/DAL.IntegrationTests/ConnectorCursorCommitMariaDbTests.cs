using Contracts.Connectors;
using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using MySqlConnector;
using NSubstitute;
using Serilog;
using ServerServices.Integrations;
using ServerServices.Integrations.Connectors;
using ServerServices.Interfaces;
using ServerServices.Security;
using ServerServices.Services;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// Connector spec S6 §4 on a real MariaDB: the cursor commit is one <c>UPDATE</c> guarded by the connection's
/// <c>config_version</c> and by the run's <c>integration_sync_logs</c> row still being Running, so once the engine (or the
/// abandoned-run sweep) has settled the run, no commit of it moves a cursor. The in-memory provider runs another path.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class ConnectorCursorCommitMariaDbTests(MariaDbContainerFixture fixture)
{
    private const string Kind = ConnectorIntegrationKinds.TenableVm;
    private static readonly ILogger Logger = new LoggerConfiguration().CreateLogger();

    private DalService Dal() => new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Database:ConnectionString"] = fixture.ConnectionString + "ConvertZeroDateTime=True;"
    }).Build(), BackgroundServiceHttpContextAccessor.WithUnrestrictedEntityScope());

    private async Task<int> SchemaWithConnectionAsync()
    {
        await fixture.InitializeNumberedSchemaAsync(MariaDbContainerFixture.TargetSchemaVersion);
        await using (var conn = new MySqlConnection(fixture.ConnectionString))
        {
            await conn.OpenAsync();
            await MariaDbContainerFixture.ExecAsync(conn, "SET SESSION sql_mode = ''; SET FOREIGN_KEY_CHECKS = 0;" +
                "INSERT INTO `user` (`value`, `name`, `type`, `lang`) VALUES " +
                $"({BackgroundServiceHttpContextAccessor.ServiceAccountSid}, 'service', 'local', 'en');" +
                "SET FOREIGN_KEY_CHECKS = 1;");
        }

        await using var db = fixture.NewContext();
        var row = new IntegrationConnection
        {
            Kind = Kind, PluginName = "TenablePlugin", Name = "conn", Enabled = true, SyncIntervalHours = 24,
            SettingsJson = "{}", CursorsJson = "{}", ConfigVersion = 1, CreatedAt = new DateTime(2026, 11, 1)
        };
        db.IntegrationConnections.Add(row);
        await db.SaveChangesAsync();
        return row.Id;
    }

    private async Task<string> CursorsAsync(int id)
    {
        await using var db = fixture.NewContext();
        return (await db.IntegrationConnections.AsNoTracking().SingleAsync(c => c.Id == id)).CursorsJson;
    }

    [Fact]
    public async Task ACursorIsSavedWhileTheRunIsRunningAndRefusedOnceItsRowIsSettled()
    {
        var id = await SchemaWithConnectionAsync();
        var dal = Dal();
        var tracker = new IntegrationSyncTracker(Logger, dal, Substitute.For<IIntegrationSyncNotifier>());
        await using var run = await tracker.BeginAsync(IntegrationKind.Tenable, id, "conn", "Tenable", singleFlight: false);
        IntegrationConnection connection;
        await using (var db = fixture.NewContext())
            connection = await db.IntegrationConnections.AsNoTracking().SingleAsync(c => c.Id == id);

        await using var sink = new ConnectorSink(
            new ConnectorSinkServices(Logger, dal, Substitute.For<IFindingIngestionService>(),
                Substitute.For<IFindingLifecycleService>(), Substitute.For<IExploitationSignalsSyncService>(), TimeProvider.System),
            connection, ConnectorKindProfiles.Find(Kind)!, ConnectorRunMode.Scheduled, new ConnectorRedactor(), run);

        await sink.CommitStepAsync(ConnectorSteps.Assets, new Dictionary<string, string> { ["assets_cursor"] = "first" });
        Assert.Equal("""{"assets_cursor":"first"}""", await CursorsAsync(id));

        // The engine settled the run (or the sweep reaped it as abandoned) while a commit of it was still to come.
        await using (var db = fixture.NewContext())
            await db.IntegrationSyncLogs.Where(l => l.Id == run.LogId)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.Status, IntegrationSyncStatus.Failed));

        var refused = await Assert.ThrowsAsync<ConnectorSinkException>(() =>
            sink.CommitStepAsync(ConnectorSteps.Assets, new Dictionary<string, string> { ["assets_cursor"] = "second" }));

        Assert.Equal(ConnectorSink.RunEndedMessage, refused.Message);
        Assert.Equal("""{"assets_cursor":"first"}""", await CursorsAsync(id));
    }
}
