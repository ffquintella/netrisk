using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Contracts.Connectors;
using Contracts.Ui;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Model.Integrations;
using Model.Secrets;
using NSubstitute;
using Serilog;
using ServerServices.Integrations.Connectors;
using ServerServices.Interfaces;
using ServerServices.Plugins;
using ServerServices.Services;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Track4.Connectors;

/// <summary>
/// T11 and T34 (connector spec S2 §2.4, S4 §4–§6, S6 §3–§8, S5 Host): connection CRUD over the generic store. Settings
/// pass the host's checks before the plugin's; a secret is stored encrypted or as a reference and never read back; every
/// write of settings or a secret moves <c>config_version</c>; a <c>BindsSecrets</c> change demands every secret again; an
/// invalid declaration still lets an operator rotate, clear, disable and delete; the probe runs only on a stored connection.
/// </summary>
[TestSubject(typeof(ConnectorConnectionService))]
public class ConnectorConnectionServiceTest : InMemoryServiceTestBase
{
    private const string Kind = ConnectorIntegrationKinds.TenableVm;
    private const string PluginName = "TenablePlugin";
    private const int Law = 8, Conn = 5001, Other = 5002;
    private const string Access = "AK-6f1e0d9c8b7a-ACCESS";
    private const string VaultValue = "VAULT-SECRET-0123456789";
    private static readonly string Reference = SecretReference.Create(3, "tenable-secret").ToString();
    private static readonly string OtherReference = SecretReference.Create(4, "other").ToString();

    private readonly FakeConnector _plugin = new();
    private readonly IPluginsService _plugins = Substitute.For<IPluginsService>();
    private readonly IConnectorEngineSwitch _switch = Substitute.For<IConnectorEngineSwitch>();
    private readonly ISecretResolver _resolver = Substitute.For<ISecretResolver>();
    private readonly IConnectorTestRunner _runner = Substitute.For<IConnectorTestRunner>();
    private readonly ISecretProtector _protector;

    public ConnectorConnectionServiceTest()
    {
        _protector = GetService<ISecretProtector>();
        _switch.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(ConnectorEngine.Plugin);
        _resolver.ResolveAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var stored = call.ArgAt<string?>(0);
            return SecretReference.IsReference(stored) ? VaultValue : _protector.Unprotect(stored);
        });
        _runner.TestAsync(Arg.Any<IntegrationConnection>(), Arg.Any<INetriskIntegrationConnectorPlugin>(),
                Arg.Any<CancellationToken>())
            .Returns(new ConnectorTestResult { Steps = [new ConnectorTestStep { StepKey = "authentication", Passed = true, MessageKey = "Fx_Ok" }] });
        PluginIs(enabled: true);

        Seed(ctx => ctx.Entities.Add(new Entity
        {
            Id = Law, DefinitionName = "organizationUnit", DefinitionVersion = "1", Status = "active"
        }));

        // The stored switch agrees with the substitute: a write re-reads the row itself in its own transaction (S6 §8).
        Seed(ctx => ctx.Settings.Add(new Setting { Name = SettingsConnectorEngineSwitch.Key(Kind), Value = "plugin" }));
    }

    /// <summary>A transition committing after the early check, as <see cref="SettingsConnectorEngineSwitch"/> writes it.</summary>
    private void StoredSwitch(string value) =>
        Seed(ctx => ctx.Settings.Single(s => s.Name == SettingsConnectorEngineSwitch.Key(Kind)).Value = value);

    // --- harness -------------------------------------------------------------------------------------------------------

    private ConnectorConnectionService Service() =>
        new(new LoggerConfiguration().CreateLogger(), GetService<IDalService>(), _plugins, _switch, _protector, _resolver,
            _runner);

    private void PluginIs(bool enabled, string? refusal = null, bool installed = true)
    {
        var plugin = installed && refusal is null ? _plugin : null;
        _plugins.GetConnectorsAsync().Returns(installed
            ? [new ConnectorCandidate(plugin, PluginName, Kind, enabled, refusal, false)]
            : []);
        _plugins.ResolveConnectorAsync(PluginName).Returns(new ConnectorResolution(plugin, refusal));
        _plugins.PluginIsEnabledAsync(PluginName).Returns(enabled);
    }

    private void Stored(int id = Conn, string settings = """{"min_severity":"1"}""", bool enabled = true,
        params (string Key, string Value)[] secrets) =>
        Seed(ctx =>
        {
            ctx.IntegrationConnections.Add(new IntegrationConnection
            {
                Id = id, Kind = Kind, PluginName = PluginName, Name = $"conn-{id}", Enabled = enabled, SettingsJson = settings,
                ConfigVersion = 1, CreatedAt = DateTime.UtcNow
            });
            foreach (var (key, value) in secrets)
                ctx.IntegrationConnectionSecrets.Add(new IntegrationConnectionSecret
                {
                    ConnectionId = id, FieldKey = key, EncryptedValue = value, CreatedAt = DateTime.UtcNow
                });
        });

    private void StoredWithKeys(int id = Conn, string settings = """{"min_severity":"1"}""") =>
        Stored(id, settings, true, ("access_key", _protector.Protect(Access)!), ("secret_key", Reference));

    private static ConnectorConnectionUpsert Upsert(Dictionary<string, string?>? settings = null,
        Dictionary<string, ConnectorSecretInput>? secrets = null, string name = "Tenable FGV", bool enabled = true) =>
        new()
        {
            Kind = Kind, Name = name, EntityId = Law, Enabled = enabled, SyncIntervalHours = 24,
            Settings = settings ?? new Dictionary<string, string?> { ["min_severity"] = "2" }, Secrets = secrets
        };

    private static Dictionary<string, ConnectorSecretInput> Keys() => new()
    {
        ["access_key"] = new ConnectorSecretInput { Value = Access },
        ["secret_key"] = new ConnectorSecretInput { VaultReference = Reference }
    };

    private IntegrationConnection Row(int id = Conn)
    {
        using var db = OpenContext();
        return db.IntegrationConnections.Single(c => c.Id == id);
    }

    private List<IntegrationConnectionSecret> SecretRows(int id = Conn)
    {
        using var db = OpenContext();
        return db.IntegrationConnectionSecrets.Where(s => s.ConnectionId == id).OrderBy(s => s.FieldKey).ToList();
    }

    private static async Task<ConnectorConnectionException> Refused(Func<Task> action) =>
        await Assert.ThrowsAsync<ConnectorConnectionException>(action);

    // --- create --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestCreateStoresDeclaredSettingsAndProtectedSecretsAndTheViewCarriesNoSecret()
    {
        var view = await Service().CreateConnectionAsync(Upsert(secrets: Keys()));

        var row = Row(view.Id);
        var secrets = SecretRows(view.Id);
        Assert.Equal((Kind, PluginName, 1), (row.Kind, row.PluginName, row.ConfigVersion));
        Assert.Equal("""{"base_url":"https://cloud.tenable.com","min_severity":"2","product":"VulnerabilityManagement","sync_assets":"true"}""",
            row.SettingsJson);
        Assert.Equal(["access_key", "secret_key"], secrets.Select(s => s.FieldKey));
        Assert.StartsWith("enc:v2:", secrets[0].EncryptedValue);
        Assert.Equal(Access, _protector.Unprotect(secrets[0].EncryptedValue));
        Assert.Equal(Reference, secrets[1].EncryptedValue);

        var json = JsonSerializer.Serialize(await Service().GetConnectionAsync(view.Id)) +
                   JsonSerializer.Serialize(await Service().GetConnectionsAsync());
        Assert.DoesNotContain(Access, json);
        Assert.DoesNotContain("enc:v2", json);
        Assert.Equal([("access_key", true, (string?)null), ("secret_key", true, Reference)],
            view.Secrets.Select(s => (s.FieldKey, s.IsSet, s.VaultReference)));
    }

    [Fact]
    public async Task TestCreateRequiresEveryRequiredSecret()
    {
        var ex = await Refused(() => Service().CreateConnectionAsync(Upsert(secrets: new()
        {
            ["access_key"] = new ConnectorSecretInput { Value = Access }
        })));

        Assert.Equal((400, ConnectorErrors.CredentialsRequired, "secret_key"), (ex.Status, ex.Code, ex.Field));
    }

    [Fact]
    public async Task TestCreateRefusesAKindTheHostDoesNotKnow()
    {
        var request = Upsert(secrets: Keys());
        request.Kind = "acme-vm";

        Assert.Equal(ConnectorErrors.KindUnknown, (await Refused(() => Service().CreateConnectionAsync(request))).Code);
    }

    [Theory]
    [InlineData(ConnectorEngine.Builtin, ConnectorErrors.EngineBuiltin)]
    [InlineData(ConnectorEngine.Paused, ConnectorErrors.AdoptionInProgress)]
    public async Task TestEveryWriteNeedsTheKindsEngineSwitchAtPlugin(ConnectorEngine engine, string code)
    {
        StoredWithKeys();
        _switch.GetAsync(Kind, Arg.Any<CancellationToken>()).Returns(engine);
        var service = Service();

        foreach (var action in new Func<Task>[]
                 {
                     () => service.CreateConnectionAsync(Upsert(secrets: Keys(), name: "new")),
                     () => service.UpdateConnectionAsync(Conn, Upsert()),
                     () => service.DeleteConnectionAsync(Conn),
                     () => service.TestConnectionAsync(Conn),
                     () => service.QueueSyncAsync(Conn)
                 })
        {
            var ex = await Refused(action);
            Assert.Equal((409, code), (ex.Status, ex.Code));
        }

        // Nothing was deleted. T36 (S6 §5) moved this check off the list: a kind at builtin is read from the built-in
        // store, so its generic rows are no longer listed (TestAKindAtBuiltinIsNotReadFromTheGenericStore).
        await using (var db = OpenContext()) Assert.Single(db.IntegrationConnections.Where(c => c.Id == Conn));
        Assert.Equal(engine == ConnectorEngine.Paused ? 1 : 0, (await service.GetConnectionsAsync()).Count);
        await _runner.DidNotReceiveWithAnyArgs().TestAsync(default!, default!, default);
    }

    /// <summary>
    /// S6 §8: the early check is only a fast refusal. A rollback that pauses the kind after it — before the save — is
    /// caught by the re-check each write makes in its own transaction, so a rotation the operator was told succeeded can
    /// never land in a store the copy has already read.
    /// </summary>
    [Fact]
    public async Task TestAWriteThatPassedTheEarlyCheckJustBeforeThePauseLandsNowhere()
    {
        StoredWithKeys();
        var before = SecretRows().Select(s => s.EncryptedValue).ToList();
        _switch.GetAsync(Kind, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            StoredSwitch("paused");
            return ConnectorEngine.Plugin;
        });
        var service = Service();
        var rotate = Upsert(secrets: new Dictionary<string, ConnectorSecretInput>
        {
            ["access_key"] = new() { Value = "AK-rotated-after-the-check" }
        });

        foreach (var write in new Func<Task>[]
                 {
                     () => service.UpdateConnectionAsync(Conn, rotate),
                     () => service.CreateConnectionAsync(Upsert(secrets: Keys(), name: "created after the check")),
                     () => service.DeleteConnectionAsync(Conn)
                 })
        {
            StoredSwitch("plugin");
            var ex = await Refused(write);
            Assert.Equal((409, ConnectorErrors.AdoptionInProgress), (ex.Status, ex.Code));
        }

        var row = Row();
        Assert.Equal((1, "conn-5001"), (row.ConfigVersion, row.Name));
        Assert.Equal(before, SecretRows().Select(s => s.EncryptedValue).ToList());
        await using var db = OpenContext();
        Assert.Single(db.IntegrationConnections);
    }

    [Fact]
    public async Task TestAKindAtBuiltinIsNotReadFromTheGenericStore()
    {
        StoredWithKeys();
        _switch.GetAsync(Kind, Arg.Any<CancellationToken>()).Returns(ConnectorEngine.Builtin);
        Seed(ctx => ctx.IntegrationSyncLogs.Add(new IntegrationSyncLog
        {
            Integration = IntegrationKind.Tenable, ConnectionId = Conn, ConnectionName = "shadow", StartedAt = DateTime.UtcNow,
            Status = IntegrationSyncStatus.Succeeded
        }));
        var service = Service();

        Assert.Empty(await service.GetConnectionsAsync());
        Assert.Empty(await service.GetConnectionsAsync(Kind));
        Assert.Empty(await service.GetSyncLogAsync(Kind));
        var refused = await Refused(() => service.GetConnectionAsync(Conn));
        Assert.Equal((409, ConnectorErrors.EngineBuiltin), (refused.Status, refused.Code));

        _switch.GetAsync(Kind, Arg.Any<CancellationToken>()).Returns(ConnectorEngine.Plugin);
        Assert.Equal(Conn, Assert.Single(await service.GetConnectionsAsync()).Id);
        Assert.Single(await service.GetSyncLogAsync(Kind));
    }

    [Theory]
    [InlineData("not-installed", ConnectorErrors.NotInstalled)]
    [InlineData("disabled", ConnectorErrors.PluginDisabled)]
    [InlineData("incompatible", ConnectorErrors.Incompatible)]
    [InlineData("invalid-declaration", ConnectorErrors.DeclarationInvalid)]
    public async Task TestCreateSaysWhyTheConnectorCannotTakeAConnection(string state, string code)
    {
        switch (state)
        {
            case "not-installed": PluginIs(enabled: true, installed: false); break;
            case "disabled": PluginIs(enabled: false); break;
            case "incompatible": PluginIs(enabled: true, refusal: "Built for connector contract 2.0."); break;
            default: _plugin.Fields = [new PluginFieldSpec { Key = "env", Label = "env", Kind = PluginFieldKind.Choice }]; break;
        }

        var ex = await Refused(() => Service().CreateConnectionAsync(Upsert(secrets: Keys())));

        Assert.Equal((409, code), (ex.Status, ex.Code));
        Assert.Equal(0, _plugin.ValidateCalls);
    }

    [Fact]
    public async Task TestTheHostChecksComeFirstAndThePluginsValidateSecondWithItsOwnCode()
    {
        var undeclared = await Refused(() => Service().CreateConnectionAsync(Upsert(
            new Dictionary<string, string?> { ["nope"] = "1" }, Keys())));
        Assert.Equal((ConnectorErrors.FieldNotDeclared, 0), (undeclared.Code, _plugin.ValidateCalls));

        _plugin.Validation = _ => ConnectorValidation.Fail("credentials_required", "Tenable_CredentialsRequired", "access_key");
        var refused = await Refused(() => Service().CreateConnectionAsync(Upsert(secrets: Keys())));

        Assert.Equal((400, "credentials_required", "access_key"), (refused.Status, refused.Code, refused.Field));
        Assert.Equal(1, _plugin.ValidateCalls);
        Assert.Equal(new[] { "access_key", "secret_key" }, _plugin.LastSettings!.SecretFieldsSet.Order());
        Assert.Equal("2", _plugin.LastSettings.Values["min_severity"]);
    }

    [Fact]
    public async Task TestAPluginWhoseValidateThrowsIsAConflictNotACrash()
    {
        _plugin.Validation = _ => throw new InvalidOperationException("boom");

        Assert.Equal(ConnectorErrors.ValidationFailed,
            (await Refused(() => Service().CreateConnectionAsync(Upsert(secrets: Keys())))).Code);
    }

    [Fact]
    public async Task TestTheNameIsUniqueWithinTheKindAndTheEntityMustExist()
    {
        StoredWithKeys();

        var taken = await Refused(() => Service().CreateConnectionAsync(Upsert(secrets: Keys(), name: $"conn-{Conn}")));
        var request = Upsert(secrets: Keys());
        request.EntityId = 999;
        var entity = await Refused(() => Service().CreateConnectionAsync(request));

        Assert.Equal((409, ConnectorErrors.NameTaken), (taken.Status, taken.Code));
        Assert.Equal(ConnectorErrors.EntityNotFound, entity.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(169)]
    public async Task TestTheIntervalIsHeldToTheHostsRange(int hours)
    {
        var request = Upsert(secrets: Keys());
        request.SyncIntervalHours = hours;

        Assert.Equal(ConnectorErrors.InvalidParameter, (await Refused(() => Service().CreateConnectionAsync(request))).Code);
    }

    [Fact]
    public async Task TestASettingKeyIsNotASecretAndAnUndeclaredSecretIsRefused()
    {
        var ex = await Refused(() => Service().CreateConnectionAsync(Upsert(secrets: new()
        {
            ["min_severity"] = new ConnectorSecretInput { Value = "x" }
        })));

        Assert.Equal((ConnectorErrors.FieldNotDeclared, "min_severity"), (ex.Code, ex.Field));
    }

    // --- update --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestConfigVersionMovesWithASettingsOrSecretWriteAndNotWithNameIntervalOrEnabled()
    {
        StoredWithKeys(settings: """{"base_url":"https://cloud.tenable.com","min_severity":"2","product":"VulnerabilityManagement","sync_assets":"true"}""");
        var service = Service();

        var renamed = Upsert(name: "renamed", enabled: false);
        renamed.SyncIntervalHours = 48;
        Assert.Equal(1, (await service.UpdateConnectionAsync(Conn, renamed)).ConfigVersion);
        Assert.Equal(1, (await service.UpdateConnectionAsync(Conn, Upsert())).ConfigVersion);
        Assert.Equal(2, (await service.UpdateConnectionAsync(Conn, Upsert(new() { ["min_severity"] = "3" }))).ConfigVersion);

        var rotate = Upsert(secrets: new() { ["access_key"] = new ConnectorSecretInput { Value = "AK-rotated-value" } });
        Assert.Equal(3, (await service.UpdateConnectionAsync(Conn, rotate)).ConfigVersion);
        Assert.Equal("AK-rotated-value", _protector.Unprotect(SecretRows()[0].EncryptedValue));
    }

    [Fact]
    public async Task TestAnOmittedSecretIsKeptAndAClearDeletesItsRow()
    {
        StoredWithKeys();
        var before = SecretRows();

        await Service().UpdateConnectionAsync(Conn, Upsert());
        Assert.Equal(before.Select(s => s.EncryptedValue), SecretRows().Select(s => s.EncryptedValue));

        var view = await Service().UpdateConnectionAsync(Conn, Upsert(secrets: new()
        {
            ["secret_key"] = new ConnectorSecretInput { Clear = true }
        }));

        Assert.Equal(["access_key"], SecretRows().Select(s => s.FieldKey));
        Assert.Equal(["access_key"], view.Secrets.Select(s => s.FieldKey));
    }

    [Fact]
    public async Task TestAStaleStoredKeyIsIgnoredAndNotKeptOnTheNextWrite()
    {
        StoredWithKeys(settings: """{"gone":"old","access_key":"was-a-setting","min_severity":"1"}""");

        await Service().UpdateConnectionAsync(Conn, Upsert());

        var settings = ConnectorDeclaration.ParseSettings(Row().SettingsJson)!;
        Assert.False(settings.ContainsKey("gone"));
        Assert.False(settings.ContainsKey("access_key"));
    }

    [Fact]
    public async Task TestChangingABindsSecretsFieldRequiresEverySecretToBeEnteredAgain()
    {
        _plugin.Fields =
        [
            new PluginFieldSpec { Key = "access_key", Label = "a", Kind = PluginFieldKind.Secret, Required = true },
            new PluginFieldSpec { Key = "secret_key", Label = "s", Kind = PluginFieldKind.Secret, Required = true },
            new PluginFieldSpec { Key = "endpoint", Label = "e", BindsSecrets = true, Required = true, MaxLength = 200 }
        ];
        StoredWithKeys(settings: """{"endpoint":"https://sc.example"}""");
        var service = Service();
        var moved = new Dictionary<string, string?> { ["endpoint"] = "https://attacker.example" };

        var blank = await Refused(() => service.UpdateConnectionAsync(Conn, Upsert(moved)));
        var half = await Refused(() => service.UpdateConnectionAsync(Conn, Upsert(moved, new()
        {
            ["access_key"] = new ConnectorSecretInput { Value = "AK-new" }
        })));
        await service.UpdateConnectionAsync(Conn, Upsert(new() { ["endpoint"] = "https://sc.example" }));
        await service.UpdateConnectionAsync(Conn, Upsert(moved, new()
        {
            ["access_key"] = new ConnectorSecretInput { Value = "AK-new" },
            ["secret_key"] = new ConnectorSecretInput { VaultReference = OtherReference }
        }));

        Assert.Equal((ConnectorErrors.SecretsReentryRequired, "access_key"), (blank.Code, blank.Field));
        Assert.Equal((ConnectorErrors.SecretsReentryRequired, "secret_key"), (half.Code, half.Field));
        Assert.Equal("https://attacker.example", ConnectorDeclaration.ParseSettings(Row().SettingsJson)!["endpoint"]);
        Assert.Equal(OtherReference, SecretRows()[1].EncryptedValue);
    }

    [Fact]
    public async Task TestAnInvalidDeclarationStillAllowsRotatingOrClearingASecretDisablingAndDeleting()
    {
        StoredWithKeys();
        _plugin.Fields = [new PluginFieldSpec { Key = "env", Label = "env", Kind = PluginFieldKind.Choice }];
        var service = Service();

        var edit = await Refused(() => service.UpdateConnectionAsync(Conn, Upsert()));
        var create = await Refused(() => service.CreateConnectionAsync(Upsert(secrets: Keys(), name: "new")));

        var keepSettings = Upsert(secrets: new() { ["access_key"] = new ConnectorSecretInput { Value = "AK-rotated" } },
            enabled: false);
        keepSettings.Settings = null;
        var rotated = await service.UpdateConnectionAsync(Conn, keepSettings);

        keepSettings.Secrets = new() { ["secret_key"] = new ConnectorSecretInput { Clear = true } };
        await service.UpdateConnectionAsync(Conn, keepSettings);
        await service.DeleteConnectionAsync(Conn);

        Assert.Equal(ConnectorErrors.DeclarationInvalid, edit.Code);
        Assert.Equal(ConnectorErrors.DeclarationInvalid, create.Code);
        Assert.Equal((false, 2), (rotated.Enabled, rotated.ConfigVersion));
        Assert.Empty(await service.GetConnectionsAsync());
        Assert.Empty(SecretRows());
    }

    [Fact]
    public async Task TestWithoutAUsableDeclarationOnlyAStoredSecretCanBeTouched()
    {
        Stored(secrets: ("access_key", _protector.Protect(Access)!));
        PluginIs(enabled: false);
        var request = Upsert(secrets: new() { ["secret_key"] = new ConnectorSecretInput { Value = "SK-new" } });
        request.Settings = null;

        Assert.Equal(ConnectorErrors.FieldNotDeclared, (await Refused(() => Service().UpdateConnectionAsync(Conn, request))).Code);
    }

    [Fact]
    public async Task TestAPluginThatDeclaresItsCredentialAsTextCannotStoreAValueThatEqualsAResolvedSecret()
    {
        _plugin.Fields =
        [
            new PluginFieldSpec { Key = "access_key", Label = "a", Kind = PluginFieldKind.Secret },
            new PluginFieldSpec { Key = "secret_key", Label = "s", Kind = PluginFieldKind.Secret },
            new PluginFieldSpec { Key = "api_token", Label = "t", MaxLength = 200 }
        ];
        StoredWithKeys(settings: "{}");
        var service = Service();

        var stored = await Refused(() => service.UpdateConnectionAsync(Conn, Upsert(new() { ["api_token"] = Access })));
        var vault = await Refused(() => service.UpdateConnectionAsync(Conn, Upsert(new() { ["api_token"] = "x" + VaultValue })));
        var typed = await Refused(() => service.CreateConnectionAsync(Upsert(new() { ["api_token"] = "AK-typed-now" },
            new() { ["access_key"] = new ConnectorSecretInput { Value = "AK-typed-now" } }, name: "other")));

        Assert.All(new[] { stored, vault, typed }, ex => Assert.Equal((ConnectorErrors.SettingsContainSecret, "api_token"),
            (ex.Code, ex.Field)));
        Assert.Equal("{}", Row().SettingsJson);
    }

    [Fact]
    public async Task TestAConnectionsKindCannotChange()
    {
        StoredWithKeys();
        var request = Upsert();
        request.Kind = "fixture-vm";

        Assert.Equal(ConnectorErrors.InvalidParameter, (await Refused(() => Service().UpdateConnectionAsync(Conn, request))).Code);
    }

    [Fact]
    public async Task TestAMissingConnectionIsNotFound()
    {
        var service = Service();

        foreach (var action in new Func<Task>[]
                 {
                     () => service.GetConnectionAsync(404), () => service.UpdateConnectionAsync(404, Upsert()),
                     () => service.DeleteConnectionAsync(404), () => service.TestConnectionAsync(404),
                     () => service.QueueSyncAsync(404)
                 })
        {
            var ex = await Refused(action);
            Assert.Equal((404, ConnectorErrors.NotFound), (ex.Status, ex.Code));
        }
    }

    // --- delete ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestDeleteRemovesSecretsMappingsAndTheFrozenBuiltInRowAndLeavesLogsAndOtherConnections()
    {
        StoredWithKeys();
        StoredWithKeys(Other);
        Seed(ctx =>
        {
            var row = ctx.IntegrationConnections.Single(c => c.Id == Conn);
            row.AdoptedFromId = Conn;
            ctx.TenableConnections.Add(new TenableConnection
            {
                Id = Conn, Name = "frozen", BaseUrl = "https://cloud.tenable.com", Enabled = false, CreatedAt = DateTime.UtcNow
            });
            foreach (var id in new[] { Conn, Other })
                ctx.VendorEntityMappings.Add(new VendorEntityMapping
                {
                    Provider = IntegrationKind.Tenable, ConnectionId = id, MatchKind = VendorMatchKind.TenableTag,
                    MatchValue = $"site:{id}", EntityId = Law, CreatedAt = DateTime.UtcNow
                });
            ctx.IntegrationSyncLogs.Add(new IntegrationSyncLog
            {
                Integration = IntegrationKind.Tenable, ConnectionId = Conn, ConnectionName = "conn", StartedAt = DateTime.UtcNow,
                Status = IntegrationSyncStatus.Succeeded
            });
        });

        await Service().DeleteConnectionAsync(Conn);

        await using var db = OpenContext();
        Assert.False(db.IntegrationConnections.Any(c => c.Id == Conn));
        Assert.False(db.IntegrationConnectionSecrets.Any(s => s.ConnectionId == Conn));
        Assert.False(db.TenableConnections.Any(t => t.Id == Conn));
        Assert.Equal([Other], db.VendorEntityMappings.Select(m => m.ConnectionId).ToList());
        Assert.Equal(2, db.IntegrationConnectionSecrets.Count(s => s.ConnectionId == Other));
        Assert.True(db.IntegrationSyncLogs.Any(l => l.ConnectionId == Conn));
    }

    // --- test and sync ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestTheProbeRunsOnlyAgainstTheStoredConnection()
    {
        StoredWithKeys(settings: """{"min_severity":"3"}""");

        var result = await Service().TestConnectionAsync(Conn);

        Assert.True(result.Success);
        await _runner.Received(1).TestAsync(
            Arg.Is<IntegrationConnection>(c => c.Id == Conn && c.SettingsJson == """{"min_severity":"3"}"""),
            Arg.Is<INetriskIntegrationConnectorPlugin>(p => p == _plugin), Arg.Any<CancellationToken>());
        Assert.Equal(1, typeof(IConnectorConnectionService).GetMethod(nameof(IConnectorConnectionService.TestConnectionAsync))!
            .GetParameters().Count(p => p.ParameterType != typeof(CancellationToken)));
    }

    [Theory]
    [InlineData("not-installed", ConnectorConnectionService.NotInstalledKey)]
    [InlineData("disabled", ConnectorConnectionService.DisabledKey)]
    [InlineData("incompatible", ConnectorConnectionService.IncompatibleKey)]
    [InlineData("wrong-kind", ConnectorConnectionService.IncompatibleKey)]
    public async Task TestTheProbeReportsNotInstalledDisabledAndIncompatibleAtOnce(string state, string key)
    {
        StoredWithKeys();
        switch (state)
        {
            case "not-installed": PluginIs(enabled: true, installed: false); break;
            case "disabled": PluginIs(enabled: false); break;
            case "incompatible": PluginIs(enabled: true, refusal: "Built for connector contract 2.0."); break;
            default: _plugin.Kind = "fixture-vm"; break;
        }

        var result = await Service().TestConnectionAsync(Conn);

        var step = Assert.Single(result.Steps);
        Assert.Equal((false, false, key), (result.Success, step.Passed, step.MessageKey));
        await _runner.DidNotReceiveWithAnyArgs().TestAsync(default!, default!, default);
    }

    [Fact]
    public async Task TestAManualSyncIsQueuedForTheJobHostAndARunningOrDisabledOneIsRefused()
    {
        StoredWithKeys();
        Stored(Other, enabled: false);
        var service = Service();

        var queued = await service.QueueSyncAsync(Conn);
        var busy = await Refused(() => service.QueueSyncAsync(Conn));
        var disabled = await Refused(() => service.QueueSyncAsync(Other));

        await using var db = OpenContext();
        var row = db.IntegrationSyncLogs.Single(l => l.Id == queued.LogId);
        Assert.Equal((IntegrationKind.Tenable, IntegrationSyncStatus.Queued, Conn), (row.Integration, row.Status, row.ConnectionId));
        Assert.Equal((409, ConnectorErrors.SyncRunning), (busy.Status, busy.Code));
        Assert.Equal((409, ConnectorErrors.ConnectionDisabled), (disabled.Status, disabled.Code));
        Assert.Single(await service.GetSyncLogAsync(Kind));
    }

    // --- kinds -----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestTheKindsListCarriesTheEditorOrTheReasonThereIsNone()
    {
        _plugins.GetConnectorsAsync().Returns(
        [
            new ConnectorCandidate(_plugin, PluginName, Kind, true, null, false),
            new ConnectorCandidate(null, "Clash", "nessus", true, "Its connector kind 'nessus' collides.", true)
        ]);

        var kinds = await Service().GetKindsAsync();

        Assert.Equal(9, kinds[0].Fields.Count);
        Assert.Equal("plugin", kinds[0].Engine);
        Assert.Contains(kinds[0].Fields, f => f is { Key: "base_url", ReadOnly: true, Kind: "text" });
        Assert.Equal(("Clash", 0), (kinds[1].PluginName, kinds[1].Fields.Count));
        Assert.Contains("collides", kinds[1].Refusal);
    }

    /// <summary>T28: a string table that breaks a bound is named in the kind's view and blocks nothing else.</summary>
    [Fact]
    public async Task TestTheKindsListNamesADroppedStringTableAndKeepsTheEditor()
    {
        _plugin.Strings = new ConnectorStringTable
        {
            ByCulture = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["en-US"] = new Dictionary<string, string> { ["Fx_Ok"] = new string('t', ConnectorStrings.MaxTextLength + 1) }
            }
        };
        _plugins.GetConnectorsAsync().Returns([new ConnectorCandidate(_plugin, PluginName, Kind, true, null, false)]);

        var kind = Assert.Single(await Service().GetKindsAsync());

        Assert.Contains("1000 characters", kind.StringsProblem);
        Assert.Equal((9, (string?)null), (kind.Fields.Count, kind.DeclarationProblem));
    }

    /// <summary>T28: a probe step carries its key resolved through the bounded table, else its detail, else the key.</summary>
    [Fact]
    public async Task TestAProbeStepIsResolvedThroughTheBoundedStringTable()
    {
        StoredWithKeys();
        _plugin.Strings = new ConnectorStringTable
        {
            ByCulture = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["en-US"] = new Dictionary<string, string> { ["Fx_Ok"] = "Signed in as {0}" }
            }
        };
        _runner.TestAsync(Arg.Any<IntegrationConnection>(), Arg.Any<INetriskIntegrationConnectorPlugin>(),
                Arg.Any<CancellationToken>())
            .Returns(new ConnectorTestResult
            {
                Steps =
                [
                    new ConnectorTestStep { StepKey = "authentication", Passed = true, MessageKey = "Fx_Ok", Values = ["netrisk"] },
                    new ConnectorTestStep { StepKey = "export", Passed = false, MessageKey = "Fx_Unknown", Detail = "403 from the vendor" },
                    new ConnectorTestStep { StepKey = "assets", Passed = false, MessageKey = "Fx_Bare" }
                ]
            });

        var steps = (await Service().TestConnectionAsync(Conn)).Steps;

        Assert.Equal(new[] { "Signed in as netrisk", "403 from the vendor", "Fx_Bare" }, steps.Select(s => s.Text));
    }

    private void TranslatedProbe(Func<ConnectorTestResult>? answer = null)
    {
        StoredWithKeys();
        _plugin.Strings = new ConnectorStringTable
        {
            ByCulture = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["en-US"] = new Dictionary<string, string> { ["Fx_Ok"] = "Signed in as {0}" },
                ["pt-BR"] = new Dictionary<string, string> { ["Fx_Ok"] = "Conectado como {0}" },
                ["de"] = new Dictionary<string, string> { ["Fx_Ok"] = "Angemeldet als {0}" }
            }
        };
        _runner.TestAsync(Arg.Any<IntegrationConnection>(), Arg.Any<INetriskIntegrationConnectorPlugin>(),
                Arg.Any<CancellationToken>())
            .Returns(_ => answer?.Invoke() ?? Answer());

        static ConnectorTestResult Answer() => new()
        {
            Steps =
            [
                new ConnectorTestStep { StepKey = "authentication", Passed = true, MessageKey = "Fx_Ok", Values = ["netrisk"] },
                new ConnectorTestStep { StepKey = "assets", Passed = false, MessageKey = "Fx_Bare" }
            ]
        };
    }

    /// <summary>
    /// T28 gap: a step reads in the caller's culture (the API sets it from Accept-Language) — the exact culture, its
    /// language, then en-US, then the key — not in the culture the server happens to run in.
    /// </summary>
    [Theory]
    [InlineData("pt-BR", "Conectado como netrisk")]
    [InlineData("de-AT", "Angemeldet als netrisk")]
    [InlineData("fr-FR", "Signed in as netrisk")]
    public async Task TestAProbeStepIsResolvedInTheCallersCulture(string culture, string expected)
    {
        TranslatedProbe();
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);

        var steps = (await Service().TestConnectionAsync(Conn)).Steps;

        Assert.Equal(new[] { expected, "Fx_Bare" }, steps.Select(s => s.Text));
    }

    /// <summary>The culture is the one the probe was asked in: plugin code that changes the ambient culture cannot move it.</summary>
    [Fact]
    public async Task TestTheProbeKeepsTheCallersCultureWhenThePluginChangesIt()
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("pt-BR");
        TranslatedProbe(() =>
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("fr-FR");
            return new ConnectorTestResult
            {
                Steps = [new ConnectorTestStep { StepKey = "authentication", Passed = true, MessageKey = "Fx_Ok", Values = ["x"] }]
            };
        });

        var step = Assert.Single((await Service().TestConnectionAsync(Conn)).Steps);

        Assert.Equal("Conectado como x", step.Text);
    }

    // --- the fake connector --------------------------------------------------------------------------------------------

    /// <summary>A connector that declares S3 §1's Tenable editor unless a test gives it another.</summary>
    private sealed class FakeConnector : INetriskIntegrationConnectorPlugin
    {
        public IReadOnlyList<PluginFieldSpec> Fields { get; set; } =
        [
            new() { Key = "access_key", Label = "Access key", Kind = PluginFieldKind.Secret, Required = true },
            new() { Key = "secret_key", Label = "Secret key", Kind = PluginFieldKind.Secret, Required = true },
            new() { Key = "base_url", Label = "URL", ReadOnly = true, DefaultValue = "https://cloud.tenable.com", MaxLength = 200 },
            new() { Key = "product", Label = "Product", ReadOnly = true, DefaultValue = "VulnerabilityManagement" },
            new() { Key = "sync_assets", Label = "Assets", Kind = PluginFieldKind.Toggle, DefaultValue = "true" },
            new() { Key = "min_severity", Label = "Severity", Kind = PluginFieldKind.Number, Minimum = 0, Maximum = 4 },
            new() { Key = "initial_window_days", Label = "Window", Kind = PluginFieldKind.Number, Minimum = 30, Maximum = 365 },
            new() { Key = "collect_acr", Label = "ACR", Kind = PluginFieldKind.Toggle },
            new() { Key = "region", Label = "Region", Format = PluginFieldFormat.Identifier }
        ];

        public Func<ConnectorSettings, ConnectorValidation> Validation { get; set; } = _ => ConnectorValidation.Ok;
        public int ValidateCalls { get; private set; }
        public ConnectorSettings? LastSettings { get; private set; }
        public string Kind { get; set; } = ConnectorIntegrationKinds.TenableVm;

        public string PluginName => "TenablePlugin";
        public string PluginVersion => "1.0.0";
        public string PluginDescription => "fake";
        public string ConnectorKind => Kind;
        public string DisplayName => "Tenable VM";
        public int ContractMajor => ConnectorContract.Major;
        public int ContractMinor => ConnectorContract.Minor;
        public ConnectorCapabilities Capabilities => ConnectorCapabilities.Assets;
        public ConnectorCadence Cadence { get; } = new();
        public ConnectorStringTable Strings { get; set; } = ConnectorStringTable.Empty;

        public void Initialize(ILogger? logger)
        {
        }

        public void Dispose()
        {
        }

        public IReadOnlyList<PluginFieldSpec> DescribeConnection() => Fields;

        public ConnectorValidation Validate(ConnectorSettings settings)
        {
            ValidateCalls++;
            LastSettings = settings;
            return Validation(settings);
        }

        public Task<ConnectorTestResult> TestAsync(ConnectorContext ctx, CancellationToken ct) =>
            throw new InvalidOperationException("The service probes through IConnectorTestRunner.");

        public Task<ConnectorRunOutcome> SyncAsync(ConnectorContext ctx, CancellationToken ct) =>
            throw new InvalidOperationException("The service never syncs.");
    }
}
