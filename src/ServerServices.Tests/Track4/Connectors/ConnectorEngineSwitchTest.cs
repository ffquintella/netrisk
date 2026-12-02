using System.Linq;
using System.Threading.Tasks;
using DAL.Auditing;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using ServerServices.Integrations.Connectors;
using ServerServices.Services;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Track4.Connectors;

/// <summary>
/// Connector spec S6 §8: the per-kind engine switch is the <c>settings</c> row <c>connector_engine_&lt;kind&gt;</c>. An install
/// that never set it keeps the built-in engine for a kind that has one; a kind without one is the plugin's (T36). It moves
/// only by a checked, audited compare-and-set, and every move passes through <c>paused</c>.
/// </summary>
[TestSubject(typeof(SettingsConnectorEngineSwitch))]
public class ConnectorEngineSwitchTest : InMemoryServiceTestBase
{
    private const string Tenable = ConnectorIntegrationKinds.TenableVm;
    private const string Fixture = "fixture-vm";

    private readonly SettingsConnectorEngineSwitch _switch;

    public ConnectorEngineSwitchTest() => _switch = new SettingsConnectorEngineSwitch(GetService<IDalService>());

    private void Store(string kind, string value) =>
        Seed(ctx => ctx.Settings.Add(new Setting { Name = SettingsConnectorEngineSwitch.Key(kind), Value = value }));

    private string? Stored(string kind)
    {
        using var db = OpenContext();
        return db.Settings.SingleOrDefault(s => s.Name == SettingsConnectorEngineSwitch.Key(kind))?.Value;
    }

    private async Task<ConnectorEngineSwitchException> Refused(string kind, ConnectorEngine from, ConnectorEngine to) =>
        await Assert.ThrowsAsync<ConnectorEngineSwitchException>(() => _switch.TransitionAsync(kind, from, to));

    // --- reading -----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestAKindNobodySwitchedReadsAsItsDefault()
    {
        Assert.Equal("connector_engine_tenable-vm", SettingsConnectorEngineSwitch.Key(Tenable));
        Assert.Equal(ConnectorEngine.Builtin, await _switch.GetAsync(Tenable));
        Assert.Equal(ConnectorEngine.Plugin, await _switch.GetAsync(Fixture));
    }

    [Theory]
    [InlineData("builtin", ConnectorEngine.Builtin)]
    [InlineData("paused", ConnectorEngine.Paused)]
    [InlineData("plugin", ConnectorEngine.Plugin)]
    [InlineData(" Plugin ", ConnectorEngine.Plugin)]
    [InlineData("", ConnectorEngine.Builtin)]
    [InlineData("plug-in", ConnectorEngine.Builtin)]
    public async Task TestAKindWithABuiltinReadsItsValueAndAnythingUnrecognisedIsBuiltin(string stored, ConnectorEngine expected)
    {
        Store(Tenable, stored);

        Assert.Equal(expected, await _switch.GetAsync(Tenable));
    }

    /// <summary>T36 changes T8's default here: <c>builtin</c> names an engine this kind does not have, so it reads as plugin.</summary>
    [Theory]
    [InlineData("builtin", ConnectorEngine.Plugin)]
    [InlineData("paused", ConnectorEngine.Paused)]
    [InlineData("plugin", ConnectorEngine.Plugin)]
    [InlineData("", ConnectorEngine.Plugin)]
    [InlineData("plug-in", ConnectorEngine.Plugin)]
    public async Task TestAKindWithoutABuiltinIsThePluginsUnlessPaused(string stored, ConnectorEngine expected)
    {
        Store(Fixture, stored);

        Assert.Equal(expected, await _switch.GetAsync(Fixture));
    }

    [Fact]
    public async Task TestOneKindsSwitchDoesNotMoveAnother()
    {
        Store(Fixture, "paused");

        Assert.Equal(ConnectorEngine.Builtin, await _switch.GetAsync(Tenable));
    }

    [Theory]
    [InlineData("tenable-vm", IntegrationKind.Tenable)]
    [InlineData("fixture-vm", IntegrationKind.Connector)]
    [InlineData("Tenable-VM", IntegrationKind.Connector)]
    public void TestOnlyTenableKeepsItsOwnSyncLogKind(string kind, IntegrationKind expected) =>
        Assert.Equal(expected, ConnectorIntegrationKinds.For(kind));

    // --- moving ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestAnAdoptionAndARollbackWalkThroughPausedAndEachStepIsStored()
    {
        var steps = new[]
        {
            (ConnectorEngine.Builtin, ConnectorEngine.Paused), (ConnectorEngine.Paused, ConnectorEngine.Plugin),
            (ConnectorEngine.Plugin, ConnectorEngine.Paused), (ConnectorEngine.Paused, ConnectorEngine.Builtin)
        };

        foreach (var (from, to) in steps)
        {
            var moved = await _switch.TransitionAsync(Tenable, from, to);

            Assert.Equal(new ConnectorEngineTransition(Tenable, from, to), moved);
            Assert.Equal(to, await _switch.GetAsync(Tenable));
            Assert.Equal(ConnectorEngineRules.Text(to), Stored(Tenable));
        }
    }

    [Fact]
    public async Task TestADrainThatTimesOutReturnsFromPausedToBuiltin()
    {
        await _switch.TransitionAsync(Tenable, ConnectorEngine.Builtin, ConnectorEngine.Paused);
        await _switch.TransitionAsync(Tenable, ConnectorEngine.Paused, ConnectorEngine.Builtin);

        Assert.Equal(ConnectorEngine.Builtin, await _switch.GetAsync(Tenable));
    }

    [Fact]
    public async Task TestAKindWithoutABuiltinCanBePausedAndResumed()
    {
        await _switch.TransitionAsync(Fixture, ConnectorEngine.Plugin, ConnectorEngine.Paused);
        Assert.Equal(ConnectorEngine.Paused, await _switch.GetAsync(Fixture));

        await _switch.TransitionAsync(Fixture, ConnectorEngine.Paused, ConnectorEngine.Plugin);
        Assert.Equal(ConnectorEngine.Plugin, await _switch.GetAsync(Fixture));
    }

    [Theory]
    [InlineData(Tenable, ConnectorEngine.Builtin, ConnectorEngine.Plugin)]
    [InlineData(Tenable, ConnectorEngine.Plugin, ConnectorEngine.Builtin)]
    [InlineData(Tenable, ConnectorEngine.Paused, ConnectorEngine.Paused)]
    [InlineData(Tenable, ConnectorEngine.Builtin, (ConnectorEngine)7)]
    [InlineData(Fixture, ConnectorEngine.Plugin, ConnectorEngine.Builtin)]
    [InlineData(Fixture, ConnectorEngine.Builtin, ConnectorEngine.Paused)]
    [InlineData(Fixture, ConnectorEngine.Paused, ConnectorEngine.Builtin)]
    public async Task TestAMoveS6DoesNotDefineIsRefusedAndWritesNothing(string kind, ConnectorEngine from, ConnectorEngine to)
    {
        Assert.Equal(ConnectorEngineSwitchErrors.TransitionInvalid, (await Refused(kind, from, to)).Code);

        Assert.Null(Stored(kind));
        using var db = OpenContext();
        Assert.Empty(db.AuditLogs);
    }

    [Fact]
    public async Task TestASwitchSomeoneElseMovedFirstIsNotOverwritten()
    {
        Store(Tenable, "plugin");

        var refused = await Refused(Tenable, ConnectorEngine.Builtin, ConnectorEngine.Paused);

        Assert.Equal(ConnectorEngineSwitchErrors.Moved, refused.Code);
        Assert.Equal("plugin", Stored(Tenable));
    }

    [Theory]
    [InlineData("Tenable VM")]
    [InlineData("")]
    [InlineData("-leading-dash")]
    public async Task TestAnIllFormedKindIsRefused(string kind) =>
        Assert.Equal(ConnectorEngineSwitchErrors.KindInvalid,
            (await Refused(kind, ConnectorEngine.Builtin, ConnectorEngine.Paused)).Code);

    // --- audit (S6 O6.3) -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestEveryMoveIsAuditedWithItsOldValueNewValueAndActor()
    {
        await _switch.TransitionAsync(Tenable, ConnectorEngine.Builtin, ConnectorEngine.Paused, actor: "connector adoption");
        await _switch.TransitionAsync(Tenable, ConnectorEngine.Paused, ConnectorEngine.Plugin, actor: "connector adoption");

        using var db = OpenContext();
        var rows = db.AuditLogs.Where(a => a.EntityType == nameof(Setting) && a.Field == "connector_engine_tenable-vm")
            .OrderBy(a => a.Id).ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal((AuditLogAction.Create, (string?)null, "paused", "connector adoption"),
            (rows[0].Action, rows[0].OldValue, rows[0].NewValue, rows[0].Actor));
        Assert.Equal((AuditLogAction.Update, "paused", "plugin", "connector adoption"),
            (rows[1].Action, rows[1].OldValue, rows[1].NewValue, rows[1].Actor));
    }

    [Fact]
    public void TestOnlyTheEngineSwitchFamilyIsAddedToTheAuditedSettings()
    {
        Assert.True(GovernanceAuditInterceptor.IsAuditedSetting("connector_engine_tenable-vm"));
        Assert.True(GovernanceAuditInterceptor.IsAuditedSetting("connector_engine_fixture-vm"));
        Assert.True(GovernanceAuditInterceptor.IsAuditedSetting(RiskIndexSettingKeys.Publication));
        Assert.False(GovernanceAuditInterceptor.IsAuditedSetting("backup_password"));
        Assert.False(GovernanceAuditInterceptor.IsAuditedSetting("Connector_Engine_tenable-vm"));
        Assert.False(GovernanceAuditInterceptor.IsAuditedSetting(null));
    }
}
