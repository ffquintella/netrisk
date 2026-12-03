using Contracts.Connectors;
using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Model.Integrations;
using MySqlConnector;
using NSubstitute;
using Serilog;
using ServerServices.Integrations;
using ServerServices.Integrations.Adoption;
using ServerServices.Integrations.Connectors;
using ServerServices.Integrations.Tenable;
using ServerServices.Interfaces;
using ServerServices.Plugins;
using ServerServices.Security;
using ServerServices.Services;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// Connector spec S6 §8 on a real MariaDB: a connection write re-reads the engine switch in its own transaction with a
/// shared lock, so it serialises with the adoption or rollback copy, which holds the switch row <c>FOR UPDATE</c> until it
/// commits. A write that reaches the store while the copy holds its locks waits, then reads the moved switch and is
/// refused: it never lands in a store the copy has already read. Each write here passed its early check before the pause
/// (a fake switch answers it), which is the window the lock closes. The in-memory provider has no locks. Needs Docker.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class ConnectorEngineWriteLockMariaDbTests(MariaDbContainerFixture fixture)
{
    private const string Kind = ConnectorIntegrationKinds.TenableVm;
    private const string Access = "enc:v2:QUNDRVNTLWNpcGhlcnRleHQtbm90LWRlY3J5cHRlZA==";
    private const string Rotated = "enc:v2:Uk9UQVRFRC1hZnRlci10aGUtY2hlY2s=";
    private const string Reference = "vault:v1:3:tenable-secret";

    /// <summary>How long the copy holds its locks with the write started: long enough for the write to reach them.</summary>
    private static readonly TimeSpan Held = TimeSpan.FromSeconds(2);

    private static readonly ILogger Logger = new LoggerConfiguration().CreateLogger();

    private DalService Dal() => new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Database:ConnectionString"] = fixture.ConnectionString + "ConvertZeroDateTime=True;"
    }).Build(), BackgroundServiceHttpContextAccessor.WithUnrestrictedEntityScope());

    private ConnectorAdoptionService Adoption()
    {
        var plugins = Substitute.For<IPluginsService>();
        plugins.GetConnectorsAsync().Returns([
            new ConnectorCandidate(Substitute.For<INetriskIntegrationConnectorPlugin>(), "TenablePlugin", Kind, true, null, false)
        ]);
        var dal = Dal();
        return new ConnectorAdoptionService(Logger, dal, new SettingsConnectorEngineSwitch(dal, Logger), plugins,
            new ConnectorAdoptionOptions { DrainTimeout = TimeSpan.Zero });
    }

    private static ConnectorAdoptionRequest Request() => new() { Actor = "ops-ana" };

    /// <summary>The early check a write passed just before the adoption or rollback paused the kind.</summary>
    private static IConnectorEngineSwitch AnsweredBeforeThePause(ConnectorEngine engine)
    {
        var early = Substitute.For<IConnectorEngineSwitch>();
        early.GetAsync(Kind, Arg.Any<CancellationToken>()).Returns(engine);
        return early;
    }

    private async Task<int> SchemaWithBuiltinAsync()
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
        var row = new TenableConnection
        {
            Name = "tenable-1", Product = TenableProduct.VulnerabilityManagement, BaseUrl = "https://cloud.tenable.com",
            EncryptedAccessKey = Access, EncryptedSecretKey = Reference, Enabled = true, SyncIntervalHours = 24,
            SyncFindings = true, SyncAssets = true, MinSeverity = 1, InitialWindowDays = 90, CreatedAt = new DateTime(2026, 1, 5)
        };
        db.TenableConnections.Add(row);
        await db.SaveChangesAsync();
        return row.Id;
    }

    /// <summary>Starts <paramref name="write"/> inside the copy's transaction and checks it is still waiting when it commits.</summary>
    private static Func<CancellationToken, Task> StartWhileTheCopyHoldsItsLocks<T>(Func<Task<T>> write, Action<Task<T>> started) =>
        async _ =>
        {
            var task = Task.Run(write);
            started(task);
            await Task.Delay(Held);
            Assert.False(task.IsCompleted, "The write did not wait for the copy's locks.");
        };

    [Fact]
    public async Task AGenericRotationStartedWhileTheRollbackCopyHoldsItsLocksWaitsThenIsRefusedAndLandsNowhere()
    {
        var id = await SchemaWithBuiltinAsync();
        await Adoption().AdoptAsync(Kind, Request());

        var protector = Substitute.For<ISecretProtector>();
        protector.Protect(Arg.Any<string?>()).Returns(Rotated);
        var resolver = Substitute.For<ISecretResolver>();
        resolver.ResolveAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns((string?)null);
        var plugins = Substitute.For<IPluginsService>();
        plugins.ResolveConnectorAsync(Arg.Any<string>()).Returns(new ConnectorResolution(null, null));
        var api = new ConnectorConnectionService(Logger, Dal(), plugins, AnsweredBeforeThePause(ConnectorEngine.Plugin),
            protector, resolver, Substitute.For<IConnectorTestRunner>());
        var rotation = new ConnectorConnectionUpsert
        {
            Name = "tenable-1", Enabled = true,
            Secrets = new Dictionary<string, ConnectorSecretInput> { ["access_key"] = new() { Value = "AK-rotated-after-the-check" } }
        };

        Task<ConnectorConnectionView>? write = null;
        var rollback = Adoption();
        rollback.BeforeCommitAsync = StartWhileTheCopyHoldsItsLocks(() => api.UpdateConnectionAsync(id, rotation), t => write = t);

        await rollback.RollbackAsync(Kind, Request());

        var refused = await Assert.ThrowsAsync<ConnectorConnectionException>(() => write!);
        Assert.Equal(409, refused.Status);
        Assert.Contains(refused.Code, new[] { ConnectorErrors.AdoptionInProgress, ConnectorErrors.EngineBuiltin });

        await using var after = fixture.NewContext();
        Assert.Equal(Access, await after.IntegrationConnectionSecrets.Where(s => s.FieldKey == "access_key")
            .Select(s => s.EncryptedValue).SingleAsync());
        Assert.Equal(Access, (await after.TenableConnections.AsNoTracking().SingleAsync()).EncryptedAccessKey);
        Assert.Equal(ConnectorEngine.Builtin, await new SettingsConnectorEngineSwitch(Dal()).GetAsync(Kind));
    }

    [Fact]
    public async Task ABuiltinEditStartedWhileTheAdoptionCopyHoldsItsLocksWaitsThenIsRefusedAndLandsNowhere()
    {
        var id = await SchemaWithBuiltinAsync();
        var builtin = new TenableService(Logger, Dal(), Substitute.For<ISecretProtector>(), Substitute.For<ISecretResolver>(),
            Substitute.For<ITenableClient>(), Substitute.For<IFindingIngestionService>(),
            Substitute.For<IFindingLifecycleService>(), Substitute.For<IIntegrationSyncTracker>(),
            Substitute.For<IExploitationSignalsSyncService>(), AnsweredBeforeThePause(ConnectorEngine.Builtin));
        var rename = new TenableConnectionUpsert("renamed-after-the-check", TenableProduct.VulnerabilityManagement, null, null,
            true, 24, true, true, false, false, 1, 90, false, false, null, null, null, null, false, false);

        Task<TenableConnectionView>? write = null;
        var adoption = Adoption();
        adoption.BeforeCommitAsync = StartWhileTheCopyHoldsItsLocks(() => builtin.UpdateConnectionAsync(id, rename), t => write = t);

        await adoption.AdoptAsync(Kind, Request());

        var refused = await Assert.ThrowsAsync<TenableException>(() => write!);
        Assert.Equal(409, refused.Status);
        Assert.Contains(refused.Code, new[] { ConnectorErrors.AdoptionInProgress, ConnectorErrors.EnginePlugin });

        // Had it landed, the frozen row would carry an edit the plugin's store never received, lost to both engines.
        await using var after = fixture.NewContext();
        var frozen = await after.TenableConnections.AsNoTracking().SingleAsync();
        Assert.Equal(("tenable-1", false), (frozen.Name, frozen.Enabled));
        Assert.Equal("tenable-1", (await after.IntegrationConnections.AsNoTracking().SingleAsync()).Name);
        Assert.Equal(ConnectorEngine.Plugin, await new SettingsConnectorEngineSwitch(Dal()).GetAsync(Kind));
    }
}
