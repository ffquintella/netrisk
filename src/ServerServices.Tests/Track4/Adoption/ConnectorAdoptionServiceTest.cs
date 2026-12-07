using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Contracts.Connectors;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Model.Secrets;
using NSubstitute;
using Serilog;
using ServerServices.Integrations.Adoption;
using ServerServices.Integrations.Connectors;
using ServerServices.Integrations.Tenable;
using ServerServices.Interfaces;
using ServerServices.Plugins;
using ServerServices.Services;
using ServerServices.Tests.Mock;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Track4.Adoption;

/// <summary>
/// T23 (connector spec S6 §5, §8, §9 Adoption and Rollback; D15, D16): pause, drain, copy in one transaction keeping ids,
/// switch. Secrets move as stored and are never decrypted; cursors become ISO-8601; a re-run never duplicates and never
/// overwrites the authoritative copy; a clash, a timeout or a concurrent move stops with the stores untouched.
/// </summary>
[TestSubject(typeof(ConnectorAdoptionService))]
public class ConnectorAdoptionServiceTest : InMemoryServiceTestBase
{
    private const string Kind = ConnectorIntegrationKinds.TenableVm;
    private const string PluginName = "TenablePlugin";
    private const string Actor = "ops-ana";
    private const int Law = 8;
    private static readonly string Reference = SecretReference.Create(3, "tenable-secret").ToString();

    /// <summary>Well-formed ciphertext this host cannot open: copying it proves nothing was decrypted.</summary>
    private const string Undecryptable = "enc:v2:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    private readonly IPluginsService _plugins = Substitute.For<IPluginsService>();
    private readonly SettingsConnectorEngineSwitch _switch;
    private readonly StoppedClock _clock = new(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly string _cipher;

    public ConnectorAdoptionServiceTest()
    {
        _switch = new SettingsConnectorEngineSwitch(GetService<IDalService>());
        _cipher = GetService<ISecretProtector>().Protect("AK-6f1e0d9c8b7a-ACCESS")!;
        PluginIs(enabled: true);
        Seed(ctx => ctx.Entities.Add(new Entity
        {
            Id = Law, DefinitionName = "organizationUnit", DefinitionVersion = "1", Status = "active"
        }));
    }

    // --- harness -------------------------------------------------------------------------------------------------------

    private void PluginIs(bool enabled, string? refusal = null, bool installed = true) =>
        _plugins.GetConnectorsAsync().Returns(installed
            ? [new ConnectorCandidate(refusal is null ? Substitute.For<INetriskIntegrationConnectorPlugin>() : null, PluginName,
                Kind, enabled, refusal, false)]
            : []);

    private ConnectorAdoptionService Service(IConnectorEngineSwitch? engineSwitch = null, TimeSpan? drain = null,
        Func<Task>? onWait = null) =>
        new(new LoggerConfiguration().CreateLogger(), GetService<IDalService>(), engineSwitch ?? _switch, _plugins,
            new ConnectorAdoptionOptions { DrainTimeout = drain ?? TimeSpan.FromMinutes(30) }, _clock)
        {
            DelayAsync = async (wait, _) =>
            {
                _clock.Advance(wait);
                if (onWait is not null) await onWait();
            }
        };

    private static ConnectorAdoptionRequest Request(bool resume = false, bool leavePluginOnly = false) =>
        new() { Actor = Actor, Resume = resume, LeavePluginOnly = leavePluginOnly };

    private TenableConnection Builtin(int id, string? access = null, string? secret = null) => new()
    {
        Id = id, Name = $"tenable-{id}", Product = TenableProduct.VulnerabilityManagement, BaseUrl = "https://cloud.tenable.com/",
        EncryptedAccessKey = access ?? _cipher, EncryptedSecretKey = secret ?? Reference, EntityId = Law, Enabled = true,
        SyncIntervalHours = 12, SyncFindings = true, SyncAssets = false, CollectAcr = true, MinSeverity = 2,
        InitialWindowDays = 120, IncludeUnlicensed = true,
        FindingsCursor = new DateTime(2026, 11, 30, 8, 15, 42, DateTimeKind.Utc),
        NextDueAt = new DateTime(2026, 12, 1, 18, 0, 0, DateTimeKind.Utc), LastSyncAt = new DateTime(2026, 12, 1, 6, 0, 0),
        LastSyncStatus = IntegrationSyncStatus.Succeeded, LastSyncError = "redacted earlier failure",
        CreatedAt = new DateTime(2026, 1, 5, 0, 0, 0)
    };

    /// <summary>
    /// Built-in rows as an upgraded install holds them: schema version 126 stored <c>builtin</c> in the switch of every install
    /// that had built-in connections (T428). Without that row the switch reads as the plugin's.
    /// </summary>
    private void SeedBuiltin(params TenableConnection[] rows) => Seed(ctx =>
    {
        ctx.TenableConnections.AddRange(rows);
        var key = SettingsConnectorEngineSwitch.Key(Kind);
        if (!ctx.Settings.Any(s => s.Name == key)) ctx.Settings.Add(new Setting { Name = key, Value = "builtin" });
    });

    private void Running(int id = 41, IntegrationKind integration = IntegrationKind.Tenable) =>
        Seed(ctx => ctx.IntegrationSyncLogs.Add(new IntegrationSyncLog
        {
            Id = id, Integration = integration, ConnectionId = 3, Status = IntegrationSyncStatus.Running,
            StartedAt = DateTime.UtcNow
        }));

    private string? Stored(string key)
    {
        using var db = OpenContext();
        return db.Settings.SingleOrDefault(s => s.Name == key)?.Value;
    }

    private async Task<ConnectorAdoptionException> Refused(Func<Task> act) =>
        await Assert.ThrowsAsync<ConnectorAdoptionException>(act);

    // --- adoption: mapping, ids, secrets, cursors --------------------------------------------------------------------

    [Fact]
    public async Task TestAdoptionCopiesEveryColumnKeepingTheIdDisablesTheBuiltinRowAndSwitchesToPlugin()
    {
        SeedBuiltin(Builtin(3), Builtin(7));

        var report = await Service().AdoptAsync(Kind, Request());

        Assert.Equal((ConnectorAdoptionOutcome.Completed, 2, 0, 4, 2), (report.Outcome, report.Created, report.Refreshed,
            report.SecretsCopied, report.CursorsCopied));
        Assert.Equal([3, 7], report.ConnectionIds);
        Assert.Equal(ConnectorEngine.Plugin, await _switch.GetAsync(Kind));

        using var db = OpenContext();
        var g = db.IntegrationConnections.Single(c => c.Id == 3);
        Assert.Equal((Kind, PluginName, "tenable-3", (int?)Law, true, 12, 1, (int?)3),
            (g.Kind, g.PluginName, g.Name, g.EntityId, g.Enabled, g.SyncIntervalHours, g.ConfigVersion, g.AdoptedFromId));
        Assert.Equal((new DateTime(2026, 12, 1, 18, 0, 0), (DateTime?)new DateTime(2026, 12, 1, 6, 0, 0)),
            (g.NextDueAt!.Value, g.LastSyncAt));
        Assert.Equal((IntegrationSyncStatus.Succeeded, "redacted earlier failure"), (g.LastSyncStatus!.Value, g.LastSyncError));
        Assert.Equal("120", ConnectorDeclaration.ParseSettings(g.SettingsJson)!["initial_window_days"]);
        Assert.Equal(ConnectorDeclaration.Serialize(TenableAdoptionMapping.Settings(Builtin(3))), g.SettingsJson);
        Assert.Equal("""{"findings_cursor":"2026-11-30T08:15:42Z"}""", g.CursorsJson);
        Assert.All(db.TenableConnections.ToList(), b => Assert.False(b.Enabled));
    }

    [Fact]
    public async Task TestSecretsAreCopiedAsStoredCiphertextAndReferenceAlikeAndNeverDecrypted()
    {
        SeedBuiltin(Builtin(3), Builtin(5, access: Undecryptable, secret: _cipher));

        await Service().AdoptAsync(Kind, Request());

        using var db = OpenContext();
        var secrets = db.IntegrationConnectionSecrets.OrderBy(s => s.ConnectionId).ThenBy(s => s.FieldKey)
            .Select(s => new { s.ConnectionId, s.FieldKey, s.EncryptedValue }).ToList();
        Assert.Equal([
            (3, "access_key", _cipher), (3, "secret_key", Reference),
            (5, "access_key", Undecryptable), (5, "secret_key", _cipher)
        ], secrets.Select(s => (s.ConnectionId, s.FieldKey, s.EncryptedValue)).ToList());
    }

    [Fact]
    public async Task TestAConnectionWithoutAKeyGetsNoSecretRowForIt()
    {
        SeedBuiltin(Builtin(3, access: ""));

        await Service().AdoptAsync(Kind, Request());

        using var db = OpenContext();
        Assert.Equal(["secret_key"], db.IntegrationConnectionSecrets.Select(s => s.FieldKey).ToList());
    }

    [Fact]
    public async Task TestIdsArePreservedSoMappingsLogsAndTheRiskIndexReaderStillResolve()
    {
        SeedBuiltin(Builtin(7));
        Seed(ctx =>
        {
            ctx.VendorEntityMappings.Add(new VendorEntityMapping
            {
                Provider = IntegrationKind.Tenable, ConnectionId = 7, MatchKind = VendorMatchKind.TenableTag,
                MatchValue = "site:rio", EntityId = Law, CreatedAt = DateTime.UtcNow
            });
            ctx.IntegrationSyncLogs.Add(new IntegrationSyncLog
            {
                Integration = IntegrationKind.Tenable, ConnectionId = 7, Status = IntegrationSyncStatus.Succeeded,
                StartedAt = DateTime.UtcNow
            });
        });

        await Service().AdoptAsync(Kind, Request());

        using var db = OpenContext();
        Assert.True(await TenableConnectionStore.ExistsAsync(db, 7));
        Assert.Equal([7], (await TenableConnectionStore.ListAsync(db)).Select(c => c.Id).ToList());
        var connectionIds = db.IntegrationConnections.Select(c => c.Id).ToHashSet();
        Assert.Contains(db.VendorEntityMappings.Single().ConnectionId, connectionIds);
        Assert.Contains(db.IntegrationSyncLogs.Single().ConnectionId!.Value, connectionIds);
    }

    // --- idempotence ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestASecondAdoptionIsANoOpThatWritesNothing()
    {
        SeedBuiltin(Builtin(3));
        await Service().AdoptAsync(Kind, Request());
        int audits;
        using (var db = OpenContext()) audits = db.AuditLogs.Count();

        var again = await Service().AdoptAsync(Kind, Request());

        Assert.Equal(ConnectorAdoptionOutcome.AlreadyDone, again.Outcome);
        using var after = OpenContext();
        Assert.Single(after.IntegrationConnections);
        Assert.Equal(2, after.IntegrationConnectionSecrets.Count());
        Assert.Equal(audits, after.AuditLogs.Count());
    }

    [Fact]
    public async Task TestReAdoptionAfterARollbackRefreshesTheShadowFromTheBuiltinRowWithoutDuplicating()
    {
        SeedBuiltin(Builtin(3));
        await Service().AdoptAsync(Kind, Request());
        await Service().RollbackAsync(Kind, Request());
        Seed(ctx =>
        {
            // The built-in engine is authoritative again: an operator rotates the key and raises the severity.
            var row = ctx.TenableConnections.Single();
            row.EncryptedAccessKey = Undecryptable;
            row.MinSeverity = 3;
        });

        var report = await Service().AdoptAsync(Kind, Request());

        Assert.Equal((0, 1), (report.Created, report.Refreshed));
        using var db = OpenContext();
        var g = Assert.Single(db.IntegrationConnections.ToList());
        Assert.Equal(("3", 2), (ConnectorDeclaration.ParseSettings(g.SettingsJson)!["min_severity"], g.ConfigVersion));
        Assert.Equal(Undecryptable, db.IntegrationConnectionSecrets.Single(s => s.FieldKey == "access_key").EncryptedValue);
        Assert.Equal(2, db.IntegrationConnectionSecrets.Count());
    }

    [Fact]
    public async Task TestResumeAfterTheCopyCommittedOnlyMovesTheSwitchAndNeverRecopiesTheFrozenRows()
    {
        SeedBuiltin(Builtin(3));
        var crashing = new CrashOnFinish(_switch);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service(crashing).AdoptAsync(Kind, Request()));
        Assert.Equal((ConnectorEngine.Paused, "plugin"), (await _switch.GetAsync(Kind), Stored(ConnectorAdoptionService.StoreKey(Kind))));

        var resumed = await Service().AdoptAsync(Kind, Request(resume: true));

        Assert.Equal(ConnectorAdoptionOutcome.SwitchOnly, resumed.Outcome);
        Assert.Equal(ConnectorEngine.Plugin, await _switch.GetAsync(Kind));
        using var db = OpenContext();
        Assert.True(db.IntegrationConnections.Single().Enabled);
    }

    [Fact]
    public async Task TestAbortReturnsAPausedKindToTheStoreThatHoldsItsConnections()
    {
        SeedBuiltin(Builtin(3));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Service(new CrashOnFinish(_switch)).AdoptAsync(Kind, Request()));

        var moved = await Service().AbortAsync(Kind, Actor);

        Assert.Equal(new ConnectorEngineTransition(Kind, ConnectorEngine.Paused, ConnectorEngine.Plugin), moved);
        Assert.Equal(ConnectorAdoptionErrors.NotPaused, (await Refused(() => Service().AbortAsync(Kind, Actor))).Code);
    }

    // --- refusals that leave everything as it was -------------------------------------------------------------------

    [Fact]
    public async Task TestAnIdHeldByAnotherConnectionStopsTheAdoptionBeforeTheSwitchMoves()
    {
        SeedBuiltin(Builtin(3));
        Seed(ctx => ctx.IntegrationConnections.Add(new IntegrationConnection
        {
            Id = 3, Kind = "fixture-vm", PluginName = "Fixture", Name = "other", CreatedAt = DateTime.UtcNow
        }));

        var refused = await Refused(() => Service().AdoptAsync(Kind, Request()));

        Assert.Equal(ConnectorAdoptionErrors.IdClash, refused.Code);
        Assert.Equal(ConnectorEngine.Builtin, await _switch.GetAsync(Kind));
        using var db = OpenContext();
        Assert.True(db.TenableConnections.Single().Enabled);
        Assert.Equal("fixture-vm", db.IntegrationConnections.Single().Kind);
        Assert.Empty(db.IntegrationConnectionSecrets);
    }

    [Theory]
    [InlineData(false, null, true)]
    [InlineData(true, "built for another contract version", true)]
    [InlineData(true, null, false)]
    public async Task TestAdoptionNeedsTheConnectorPluginInstalledCompatibleAndEnabledHere(bool enabled, string? refusal,
        bool installed)
    {
        SeedBuiltin(Builtin(3));
        PluginIs(enabled, refusal, installed);

        Assert.Equal(ConnectorAdoptionErrors.PluginUnavailable, (await Refused(() => Service().AdoptAsync(Kind, Request()))).Code);
        Assert.Equal(ConnectorEngine.Builtin, await _switch.GetAsync(Kind));
    }

    [Fact]
    public async Task TestAKindWithoutABuiltinImplementationHasNothingToAdoptOrRollBack()
    {
        Assert.Equal(ConnectorAdoptionErrors.KindUnsupported,
            (await Refused(() => Service().AdoptAsync("fixture-vm", Request()))).Code);
        Assert.Equal(ConnectorAdoptionErrors.KindUnsupported,
            (await Refused(() => Service().RollbackAsync("fixture-vm", Request()))).Code);
    }

    // --- drain ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestADrainThatTimesOutReturnsTheSwitchToBuiltinAndCopiesNothing()
    {
        SeedBuiltin(Builtin(3));
        Running();

        var refused = await Refused(() => Service(drain: TimeSpan.FromMinutes(2)).AdoptAsync(Kind, Request()));

        Assert.Equal(ConnectorAdoptionErrors.DrainTimeout, refused.Code);
        Assert.Contains("41", refused.Message);
        Assert.Equal(ConnectorEngine.Builtin, await _switch.GetAsync(Kind));
        Assert.True(_clock.GetUtcNow() >= new DateTimeOffset(2026, 12, 1, 12, 2, 0, TimeSpan.Zero));
        using var db = OpenContext();
        Assert.Empty(db.IntegrationConnections);
        Assert.True(db.TenableConnections.Single().Enabled);
    }

    [Fact]
    public async Task TestTheDrainWaitsForARunningSyncAndLeavesQueuedRowsAlone()
    {
        SeedBuiltin(Builtin(3));
        Running();
        Seed(ctx => ctx.IntegrationSyncLogs.Add(new IntegrationSyncLog
        {
            Id = 42, Integration = IntegrationKind.Tenable, ConnectionId = 3, Status = IntegrationSyncStatus.Queued,
            StartedAt = DateTime.UtcNow
        }));
        var finish = () =>
        {
            Seed(ctx => ctx.IntegrationSyncLogs.Single(l => l.Id == 41).Status = IntegrationSyncStatus.Succeeded);
            return Task.CompletedTask;
        };

        var report = await Service(onWait: finish).AdoptAsync(Kind, Request());

        Assert.Equal(ConnectorAdoptionOutcome.Completed, report.Outcome);
        Assert.True(report.Drained > TimeSpan.Zero);
        using var db = OpenContext();
        Assert.Equal(IntegrationSyncStatus.Queued, db.IntegrationSyncLogs.Single(l => l.Id == 42).Status);
    }

    [Fact]
    public async Task TestAnotherKindsRunningSyncDoesNotHoldTheDrain()
    {
        SeedBuiltin(Builtin(3));
        Running(integration: IntegrationKind.Connector);

        Assert.Equal(ConnectorAdoptionOutcome.Completed,
            (await Service(drain: TimeSpan.Zero).AdoptAsync(Kind, Request())).Outcome);
    }

    // --- concurrency and atomicity -------------------------------------------------------------------------------------

    [Fact]
    public async Task TestASwitchMovedByAnotherOperatorDuringTheDrainStopsTheCopy()
    {
        SeedBuiltin(Builtin(3));
        Running();
        var abortElsewhere = async () =>
        {
            Seed(ctx => ctx.IntegrationSyncLogs.Single(l => l.Id == 41).Status = IntegrationSyncStatus.Succeeded);
            await _switch.TransitionAsync(Kind, ConnectorEngine.Paused, ConnectorEngine.Builtin, "someone else");
        };

        var refused = await Refused(() => Service(onWait: abortElsewhere).AdoptAsync(Kind, Request()));

        Assert.Equal(ConnectorEngineSwitchErrors.Moved, refused.Code);
        Assert.Equal(ConnectorEngine.Builtin, await _switch.GetAsync(Kind));
        using var db = OpenContext();
        Assert.Empty(db.IntegrationConnections);
        Assert.True(db.TenableConnections.Single().Enabled);
    }

    [Fact]
    public async Task TestAConcurrentAdoptionThatPausedFirstIsReportedAsInProgress()
    {
        SeedBuiltin(Builtin(3));
        await _switch.TransitionAsync(Kind, ConnectorEngine.Builtin, ConnectorEngine.Paused, "other console");

        Assert.Equal(ConnectorAdoptionErrors.InProgress, (await Refused(() => Service().AdoptAsync(Kind, Request()))).Code);
        Assert.Equal(ConnectorAdoptionErrors.InProgress, (await Refused(() => Service().RollbackAsync(Kind, Request()))).Code);
    }

    [Fact]
    public async Task TestAFailureInsideTheTransactionLeavesBothStoresUnchangedAndTheKindPausedUntilResumed()
    {
        SeedBuiltin(Builtin(3));
        var failing = Service();
        failing.BeforeCommitAsync = _ => throw new InvalidOperationException("injected");

        await Assert.ThrowsAsync<InvalidOperationException>(() => failing.AdoptAsync(Kind, Request()));

        Assert.Equal((ConnectorEngine.Paused, "builtin"), (await _switch.GetAsync(Kind), Stored(ConnectorAdoptionService.StoreKey(Kind))));
        using (var db = OpenContext())
        {
            Assert.Empty(db.IntegrationConnections);
            Assert.Empty(db.IntegrationConnectionSecrets);
            Assert.True(db.TenableConnections.Single().Enabled);
        }

        Assert.Equal(ConnectorAdoptionErrors.InProgress, (await Refused(() => Service().AdoptAsync(Kind, Request()))).Code);
        Assert.Equal(ConnectorAdoptionOutcome.Completed, (await Service().AdoptAsync(Kind, Request(resume: true))).Outcome);
        Assert.Equal(ConnectorEngine.Plugin, await _switch.GetAsync(Kind));
    }

    // --- rollback ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestRollbackCopiesRotatedSecretsEditedSettingsAndCursorsBackAndKeepsTheShadows()
    {
        SeedBuiltin(Builtin(3));
        await Service().AdoptAsync(Kind, Request());
        Seed(ctx =>
        {
            // Edits made under the plugin: a rotated key, a raised severity, and a run that moved both cursors.
            var g = ctx.IntegrationConnections.Single();
            g.SettingsJson = """{"min_severity":"4","sync_assets":"true"}""";
            g.CursorsJson = """{"assets_cursor":"2026-12-01T10:00:00Z","findings_cursor":"2026-12-01T11:00:00Z"}""";
            g.LastSyncStatus = IntegrationSyncStatus.PartiallySucceeded;
            ctx.IntegrationConnectionSecrets.Single(s => s.FieldKey == "access_key").EncryptedValue = Undecryptable;
        });

        var report = await Service().RollbackAsync(Kind, Request());

        Assert.Equal((ConnectorAdoptionOutcome.Completed, 1, 2, 2), (report.Outcome, report.Refreshed, report.SecretsCopied,
            report.CursorsCopied));
        Assert.Equal(ConnectorEngine.Builtin, await _switch.GetAsync(Kind));
        using var db = OpenContext();
        var b = db.TenableConnections.Single();
        Assert.Equal((true, 4, true, Undecryptable, Reference), (b.Enabled, b.MinSeverity, b.SyncAssets, b.EncryptedAccessKey,
            b.EncryptedSecretKey));
        Assert.Equal((new DateTime(2026, 12, 1, 10, 0, 0), new DateTime(2026, 12, 1, 11, 0, 0)),
            (b.AssetsCursor!.Value, b.FindingsCursor!.Value));
        Assert.Equal(IntegrationSyncStatus.PartiallySucceeded, b.LastSyncStatus);
        Assert.Single(db.IntegrationConnections);
        Assert.Equal("builtin", Stored(ConnectorAdoptionService.StoreKey(Kind)));
    }

    [Fact]
    public async Task TestRollbackRefusesConnectionsThatExistOnlyInThePluginStoreUnlessAsked()
    {
        SeedBuiltin(Builtin(3));
        await Service().AdoptAsync(Kind, Request());
        Seed(ctx => ctx.IntegrationConnections.Add(new IntegrationConnection
        {
            Id = 2001, Kind = Kind, PluginName = PluginName, Name = "created-under-plugin", CreatedAt = DateTime.UtcNow
        }));

        Assert.Equal(ConnectorAdoptionErrors.PluginOnly, (await Refused(() => Service().RollbackAsync(Kind, Request()))).Code);
        Assert.Equal(ConnectorEngine.Plugin, await _switch.GetAsync(Kind));

        var report = await Service().RollbackAsync(Kind, Request(leavePluginOnly: true));

        Assert.Equal([2001], report.PluginOnlyIds);
        Assert.Equal(ConnectorEngine.Builtin, await _switch.GetAsync(Kind));
    }

    [Fact]
    public async Task TestRollingBackABuiltinKindIsANoOp()
    {
        SeedBuiltin();

        Assert.Equal(ConnectorAdoptionOutcome.AlreadyDone, (await Service().RollbackAsync(Kind, Request())).Outcome);
    }

    /// <summary>
    /// T428 regression: a fresh install, with no switch row and no built-in connection, is already the plugin's, so adopting
    /// is a no-op that moves and copies nothing. Before T428 it read as builtin and the adoption paused the kind.
    /// </summary>
    [Fact]
    public async Task TestAdoptingOnAFreshInstallIsANoOpBecauseThePluginAlreadyOwnsTheKind()
    {
        var report = await Service().AdoptAsync(Kind, Request());

        Assert.Equal(ConnectorAdoptionOutcome.AlreadyDone, report.Outcome);
        Assert.Equal(ConnectorEngine.Plugin, await _switch.GetAsync(Kind));
        Assert.Null(Stored(SettingsConnectorEngineSwitch.Key(Kind)));
        using var db = OpenContext();
        Assert.Empty(db.IntegrationConnections);
    }

    /// <summary>A rollback still works after T428: an install that adopted can return to the built-in engine.</summary>
    [Fact]
    public async Task TestAnAdoptedInstallCanStillRollBackToTheBuiltinEngine()
    {
        SeedBuiltin(Builtin(3));
        await Service().AdoptAsync(Kind, Request());
        Assert.Equal(ConnectorEngine.Plugin, await _switch.GetAsync(Kind));

        var report = await Service().RollbackAsync(Kind, Request());

        Assert.Equal(ConnectorAdoptionOutcome.Completed, report.Outcome);
        Assert.Equal(ConnectorEngine.Builtin, await _switch.GetAsync(Kind));
        Assert.Equal("builtin", Stored(SettingsConnectorEngineSwitch.Key(Kind)));
    }

    // --- audit and output ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestTheCopyIsAuditedUnderItsActorAndCorrelationWithoutAnyCredential()
    {
        SeedBuiltin(Builtin(3), Builtin(5, access: Undecryptable));

        var report = await Service().AdoptAsync(Kind, Request());

        using var db = OpenContext();
        var copy = db.AuditLogs.Where(a => a.CorrelationId == report.CorrelationId).ToList();
        Assert.NotEmpty(copy);
        Assert.All(copy, a => Assert.Equal(Actor, a.Actor));
        Assert.Contains(copy, a => a.EntityType == nameof(IntegrationConnection) && a.Action == AuditLogAction.Create && a.EntityId == 5);
        Assert.Contains(copy, a => a.EntityType == nameof(TenableConnection) && a.Field == nameof(TenableConnection.Enabled));
        // "builtin" is the row schema version 126 stored for this install (SeedBuiltin); the adoption then moved it twice.
        Assert.Equal(["builtin", "paused", "plugin"], db.AuditLogs.Where(a => a.Field == SettingsConnectorEngineSwitch.Key(Kind))
            .OrderBy(a => a.Id).Select(a => a.NewValue!).ToList());
        Assert.All(db.AuditLogs.ToList(), a =>
        {
            foreach (var secret in new[] { _cipher, Reference, Undecryptable })
                Assert.DoesNotContain(secret, (a.OldValue ?? "") + (a.NewValue ?? ""));
        });
    }

    [Fact]
    public async Task TestTheSummaryNamesCountsAndIdsButNoCredential()
    {
        SeedBuiltin(Builtin(3));

        var text = (await Service().AdoptAsync(Kind, Request())).ToString();

        Assert.Contains("1 created", text);
        Assert.Contains("ops-ana", text);
        foreach (var secret in new[] { _cipher, Reference })
            Assert.DoesNotContain(secret, text);
    }

    [Fact]
    public async Task TestStatusCountsBothStoresAndTheRunsThatWouldHoldADrain()
    {
        SeedBuiltin(Builtin(3), Builtin(5));
        Running();

        var status = await Service().GetStatusAsync(Kind);

        Assert.Equal(new ConnectorAdoptionStatus(Kind, ConnectorEngine.Builtin, ConnectorEngine.Builtin, 2, 2, 0, 0, 1, 0), status);
    }

    /// <summary>The real switch, except that the final move out of paused dies as a crash would.</summary>
    private sealed class CrashOnFinish(IConnectorEngineSwitch inner) : IConnectorEngineSwitch
    {
        public Task<ConnectorEngine> GetAsync(string kind, CancellationToken ct = default) => inner.GetAsync(kind, ct);

        public Task<ConnectorEngineTransition> TransitionAsync(string kind, ConnectorEngine from, ConnectorEngine to,
            string? actor = null, CancellationToken ct = default) =>
            from == ConnectorEngine.Paused ? throw new InvalidOperationException("crash") : inner.TransitionAsync(kind, from, to, actor, ct);
    }
}
