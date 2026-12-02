using Contracts.Connectors;
using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using MySqlConnector;
using NSubstitute;
using Serilog;
using ServerServices.Integrations.Adoption;
using ServerServices.Integrations.Connectors;
using ServerServices.Interfaces;
using ServerServices.Plugins;
using ServerServices.Security;
using ServerServices.Services;
using Xunit;

namespace DAL.IntegrationTests;

/// <summary>
/// T23 (connector spec S6 §8, §9) on a real MariaDB: the copy is one transaction — a failure before its commit leaves
/// both stores and the audit trail as they were and the kind paused, and <c>--resume</c> completes it — and a rollback
/// returns the state edited under the plugin to the built-in rows, after which a re-adoption refreshes the shadows.
/// The in-memory provider has no transactions or row locks. Needs Docker.
/// </summary>
[Collection("mariadb")]
[Trait("Category", "Integration")]
public class ConnectorAdoptionMariaDbTests(MariaDbContainerFixture fixture)
{
    private const string Kind = ConnectorIntegrationKinds.TenableVm;
    private const string Access = "enc:v2:QUNDRVNTLWNpcGhlcnRleHQtbm90LWRlY3J5cHRlZA==";
    private const string Rotated = "enc:v2:Uk9UQVRFRC1jaXBoZXJ0ZXh0LW5vdC1kZWNyeXB0ZWQ=";
    private const string Reference = "vault:v1:3:tenable-secret";

    private DalService Dal() => new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Database:ConnectionString"] = fixture.ConnectionString + "ConvertZeroDateTime=True;"
    }).Build(), BackgroundServiceHttpContextAccessor.WithUnrestrictedEntityScope());

    private ConnectorAdoptionService Service()
    {
        var plugins = Substitute.For<IPluginsService>();
        plugins.GetConnectorsAsync().Returns([
            new ConnectorCandidate(Substitute.For<INetriskIntegrationConnectorPlugin>(), "TenablePlugin", Kind, true, null, false)
        ]);
        var dal = Dal();
        var logger = new LoggerConfiguration().CreateLogger();
        return new ConnectorAdoptionService(logger, dal, new SettingsConnectorEngineSwitch(dal, logger), plugins,
            new ConnectorAdoptionOptions { DrainTimeout = TimeSpan.Zero });
    }

    private static ConnectorAdoptionRequest Request(bool resume = false) => new() { Actor = "ops-ana", Resume = resume };

    private async Task SchemaWithBuiltinAsync(int connections)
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
        for (var i = 1; i <= connections; i++)
            db.TenableConnections.Add(new TenableConnection
            {
                Name = $"tenable-{i}", Product = TenableProduct.VulnerabilityManagement, BaseUrl = "https://cloud.tenable.com",
                EncryptedAccessKey = Access, EncryptedSecretKey = Reference, Enabled = true, SyncIntervalHours = 24,
                SyncFindings = true, SyncAssets = true, MinSeverity = 1, InitialWindowDays = 90,
                FindingsCursor = new DateTime(2026, 11, 30, 8, 15, 42), CreatedAt = new DateTime(2026, 1, 5)
            });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task AFailureBeforeTheCommitLeavesBothStoresAndTheTrailUntouchedAndResumeCompletesIt()
    {
        await SchemaWithBuiltinAsync(2);
        var failing = Service();
        failing.BeforeCommitAsync = _ => throw new InvalidOperationException("injected");

        await Assert.ThrowsAsync<InvalidOperationException>(() => failing.AdoptAsync(Kind, Request()));

        await using (var db = fixture.NewContext())
        {
            Assert.Equal(0, await db.IntegrationConnections.CountAsync());
            Assert.Equal(0, await db.IntegrationConnectionSecrets.CountAsync());
            Assert.True(await db.TenableConnections.AllAsync(c => c.Enabled));
            Assert.False(await db.AuditLogs.AnyAsync(a => a.EntityType == nameof(IntegrationConnection)));
            Assert.Equal("builtin", await db.Settings.Where(s => s.Name == ConnectorAdoptionService.StoreKey(Kind))
                .Select(s => s.Value).SingleAsync());
        }

        Assert.Equal(ConnectorEngine.Paused, await new SettingsConnectorEngineSwitch(Dal()).GetAsync(Kind));

        var report = await Service().AdoptAsync(Kind, Request(resume: true));

        Assert.Equal((ConnectorAdoptionOutcome.Completed, 2), (report.Outcome, report.Created));
        await using var after = fixture.NewContext();
        var builtinIds = await after.TenableConnections.OrderBy(c => c.Id).Select(c => c.Id).ToListAsync();
        Assert.Equal(builtinIds, await after.IntegrationConnections.OrderBy(c => c.Id).Select(c => c.Id).ToListAsync());
        Assert.True(await after.IntegrationConnections.AllAsync(c => c.AdoptedFromId == c.Id && c.Enabled));
        Assert.Equal("""{"findings_cursor":"2026-11-30T08:15:42Z"}""",
            (await after.IntegrationConnections.FirstAsync()).CursorsJson);
        Assert.Equal([Access, Access, Reference, Reference],
            await after.IntegrationConnectionSecrets.OrderBy(s => s.EncryptedValue).Select(s => s.EncryptedValue).ToListAsync());
        Assert.False(await after.TenableConnections.AnyAsync(c => c.Enabled));
        Assert.Equal(ConnectorEngine.Plugin, await new SettingsConnectorEngineSwitch(Dal()).GetAsync(Kind));
    }

    [Fact]
    public async Task ARollbackReturnsThePluginsStateToTheBuiltinRowAndAReAdoptionRefreshesTheShadow()
    {
        await SchemaWithBuiltinAsync(1);
        await Service().AdoptAsync(Kind, Request());
        await using (var db = fixture.NewContext())
        {
            // Under the plugin: the key is rotated, the severity raised and a run moves the assets cursor.
            var g = await db.IntegrationConnections.SingleAsync();
            g.SettingsJson = """{"min_severity":"3"}""";
            g.CursorsJson = """{"assets_cursor":"2026-12-01T10:00:00Z","findings_cursor":"2026-12-01T11:00:00Z"}""";
            (await db.IntegrationConnectionSecrets.SingleAsync(s => s.FieldKey == "access_key")).EncryptedValue = Rotated;
            await db.SaveChangesAsync();
        }

        var rollback = await Service().RollbackAsync(Kind, Request());

        Assert.Equal((ConnectorAdoptionOutcome.Completed, 1), (rollback.Outcome, rollback.Refreshed));
        await using (var db = fixture.NewContext())
        {
            var b = await db.TenableConnections.AsNoTracking().SingleAsync();
            Assert.Equal((true, 3, Rotated, Reference), (b.Enabled, b.MinSeverity, b.EncryptedAccessKey, b.EncryptedSecretKey));
            Assert.Equal((new DateTime(2026, 12, 1, 10, 0, 0), new DateTime(2026, 12, 1, 11, 0, 0)),
                (b.AssetsCursor!.Value, b.FindingsCursor!.Value));
            Assert.Equal(1, await db.IntegrationConnections.CountAsync());
        }

        Assert.Equal(ConnectorEngine.Builtin, await new SettingsConnectorEngineSwitch(Dal()).GetAsync(Kind));

        var again = await Service().AdoptAsync(Kind, Request());

        Assert.Equal((0, 1), (again.Created, again.Refreshed));
        await using var after = fixture.NewContext();
        var shadow = await after.IntegrationConnections.AsNoTracking().SingleAsync();
        Assert.Equal("""{"assets_cursor":"2026-12-01T10:00:00Z","findings_cursor":"2026-12-01T11:00:00Z"}""", shadow.CursorsJson);
        Assert.Equal(2, await after.IntegrationConnectionSecrets.CountAsync());
        Assert.Equal(Rotated, await after.IntegrationConnectionSecrets.Where(s => s.FieldKey == "access_key")
            .Select(s => s.EncryptedValue).SingleAsync());
    }
}
