using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Contracts.Connectors;
using Contracts.Importers;
using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Model.Integrations;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Serilog;
using ServerServices.Integrations;
using ServerServices.Integrations.Connectors;
using ServerServices.Integrations.Tenable;
using ServerServices.Interfaces;
using ServerServices.Services;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Track4.Connectors;

/// <summary>
/// Connector spec S2 §2.2 and §2.7, S4 §4 sink table, S5 §Host "Sink tests" (T9): assets land through the built-in
/// matching chain with fill-only-empty refresh, rules and readings; the step-commit protocol ingests once, then closes,
/// then records EPSS as the maximum per CVE, and moves the cursor only after ingestion and closure succeeded and only
/// while <c>config_version</c> is unchanged; every limit fails or truncates as stated; a full scan, a concurrent call, a
/// write in Test mode and any call after invalidation are refused.
/// </summary>
[TestSubject(typeof(ConnectorSink))]
public class ConnectorSinkTest : InMemoryServiceTestBase
{
    private const int Conn = 3001, Law = 8, Medicine = 9;
    private const string Secret = "SK-0123456789abcdef-SECRET";
    private const string Provider = TenableService.ProviderName;
    private static readonly DateTime Now = new(2026, 11, 18, 2, 0, 0, DateTimeKind.Utc);

    private readonly ILogger _logger = new LoggerConfiguration().CreateLogger();
    private readonly ConnectorRedactor _redactor = new();
    private readonly FailingDal _dal;

    public ConnectorSinkTest()
    {
        _redactor.Add(Secret);
        _dal = new FailingDal(GetService<IDalService>());
        Seed(ctx =>
        {
            foreach (var id in new[] { Law, Medicine })
                ctx.Entities.Add(new Entity { Id = id, DefinitionName = "organizationUnit", DefinitionVersion = "1", Status = "active" });
            ctx.IntegrationConnections.Add(new IntegrationConnection
            {
                Id = Conn, Kind = ConnectorIntegrationKinds.TenableVm, PluginName = "FixtureConnectorPlugin", Name = "conn",
                EntityId = Law, ConfigVersion = 1, CursorsJson = "{}", CreatedAt = Now
            });
        });
    }

    // --- harness -------------------------------------------------------------------------------------------------------

    private IntegrationConnection Connection()
    {
        using var db = OpenContext();
        return db.IntegrationConnections.AsNoTracking().Single(c => c.Id == Conn);
    }

    private async Task<(ConnectorSink Sink, IntegrationSyncRun Run)> NewAsync(ConnectorRunMode mode = ConnectorRunMode.Manual,
        IFindingIngestionService? ingestion = null, IFindingLifecycleService? lifecycle = null,
        IExploitationSignalsSyncService? signals = null, ConnectorSinkLimits? limits = null)
    {
        var tracker = new IntegrationSyncTracker(_logger, GetService<IDalService>(), GetService<IIntegrationSyncNotifier>());
        var run = await tracker.BeginAsync(IntegrationKind.Tenable, Conn, "conn", "Tenable", singleFlight: false);
        var services = new ConnectorSinkServices(_logger, _dal, ingestion ?? GetService<IFindingIngestionService>(),
            lifecycle ?? GetService<IFindingLifecycleService>(), signals ?? GetService<IExploitationSignalsSyncService>(),
            TimeProvider.System);
        return (new ConnectorSink(services, Connection(), ConnectorKindProfiles.TenableVm, mode, _redactor, run, null, limits), run);
    }

    private async Task<string> TrailAsync(IntegrationSyncRun run)
    {
        await run.FlushAsync();
        await using var db = OpenContext();
        return db.IntegrationSyncLogs.Single(l => l.Id == run.LogId).ProgressLog ?? string.Empty;
    }

    private string StoredCursors()
    {
        using var db = OpenContext();
        return db.IntegrationConnections.Single(c => c.Id == Conn).CursorsJson;
    }

    private static ConnectorAsset Asset(string id, string? host = null, string? ip = null, string? mac = null,
        string? fqdn = null, IReadOnlyList<ConnectorTag>? tags = null, IReadOnlyList<ConnectorScore>? scores = null,
        bool gone = false) => new()
    {
        ExternalId = id,
        Hostnames = host is null ? [] : [host],
        Ipv4s = ip is null ? [] : [ip],
        MacAddresses = mac is null ? [] : [mac],
        Fqdns = fqdn is null ? [] : [fqdn],
        Tags = tags ?? [],
        Scores = scores ?? [],
        Gone = gone,
        LastAssessedAt = Now
    };

    private static ConnectorFinding Finding(string id, string? asset = null, params string[] cves) => new()
    {
        AssetExternalId = asset,
        Finding = new NormalizedFinding
        {
            Tool = "nessus", ToolUniqueId = id, RuleId = "19506", Title = $"Finding {id}", Severity = NormalizedSeverity.High,
            Host = new NormalizedHost { Ip = "10.0.0.9", HostName = "web-09" }, Cves = cves.ToList()
        }
    };

    private static ExploitSignal Epss(string cve, double value) => new() { Cve = cve, Value = value };

    private static Host NewHost(int id, string name, string? ip = null, string? mac = null, string? fqdn = null,
        int? entity = null, int? criticality = null) => new()
    {
        Id = id, HostName = name, Ip = ip, MacAddress = mac, Fqdn = fqdn, EntityId = entity, Criticality = criticality,
        Source = "manual", RegistrationDate = Now, Status = 1
    };

    // --- assets (S4 §4: the built-in chain, refresh, rules, readings) -------------------------------------------------------

    [Fact]
    public async Task TestAssetsMatchTheVendorIdBeforeMacFqdnNameAndIpAndCreateTheRest()
    {
        Seed(ctx =>
        {
            ctx.Hosts.AddRange(NewHost(1, "by-id"), NewHost(2, "by-mac", mac: "AA:AA:AA:AA:AA:AA"),
                NewHost(3, "by-fqdn", fqdn: "f3.corp.example"), NewHost(4, "web-04"), NewHost(5, "by-ip", ip: "10.9.9.5"));
            ctx.HostExternalIds.Add(new HostExternalId
            {
                HostId = 1, Provider = Provider, ExternalId = "a-1", FirstSeenAt = Now, LastSeenAt = Now, CreatedAt = Now
            });
        });
        var (sink, _) = await NewAsync();

        await sink.WriteAssetsAsync([
            Asset("a-1", host: "elsewhere", ip: "10.9.9.5"),
            Asset("a-2", host: "x2", mac: "aa:aa:aa:aa:aa:aa"),
            Asset("a-3", host: "f3", fqdn: "F3.corp.example"),
            Asset("a-4", host: "web-04", ip: "10.1.1.4"),
            Asset("a-5", host: "x5", ip: "10.9.9.5"),
            Asset("a-6", host: "new-06", ip: "10.1.1.6")
        ]);

        Assert.Equal((6, 1, 5), (sink.AssetsWritten, sink.HostsCreated, sink.HostsUpdated));
        await using var db = OpenContext();
        Assert.Equal([1, 2, 3, 4, 5],
            new[] { "a-1", "a-2", "a-3", "a-4", "a-5" }.Select(id => db.HostExternalIds.Single(x => x.ExternalId == id).HostId));
        var created = db.Hosts.Single(h => h.HostName == "new-06");
        Assert.Equal((Provider, "a-6", (int?)Law), (created.ExternalProvider, created.ExternalId, created.EntityId));
        Assert.All(db.HostExternalIds, x => Assert.Equal((Provider, (int?)Conn), (x.Provider, x.ConnectionId)));
    }

    [Fact]
    public async Task TestARefreshFillsOnlyWhatTheHostLacksAndNeverItsCriticality()
    {
        Seed(ctx => ctx.Hosts.Add(NewHost(1, "typed-by-a-person", ip: "10.0.0.1", criticality: 2)));
        var (sink, _) = await NewAsync();

        await sink.WriteAssetsAsync([
            Asset("a-1", host: "typed-by-a-person", ip: "10.0.0.99", fqdn: "web.corp.example",
                scores: [new ConnectorScore { Kind = "acr", Value = 9, ScaleMax = 10 }])
        ]);

        await using var db = OpenContext();
        var host = db.Hosts.Single();
        Assert.Equal(("typed-by-a-person", "10.0.0.1", "web.corp.example", (int?)2),
            (host.HostName, host.Ip, host.Fqdn, host.Criticality));
        Assert.Equal((Provider, "a-1"), (host.ExternalProvider, host.ExternalId));
    }

    [Fact]
    public async Task TestATagRuleBeatsTheDefaultEntityAndTagsAreCanonicalAndDeduplicated()
    {
        Seed(ctx => ctx.VendorEntityMappings.Add(new VendorEntityMapping
        {
            Provider = IntegrationKind.Tenable, ConnectionId = Conn, MatchKind = VendorMatchKind.TenableTag, MatchValue = "env: prod",
            EntityId = Medicine, Priority = 1, RestampPolicy = RestampPolicy.OnlyUnassigned, Enabled = true, CreatedAt = Now
        }));
        var (sink, run) = await NewAsync();

        await sink.WriteAssetsAsync([
            Asset("a-1", host: "db-01", tags: [new ConnectorTag { Category = " env ", Value = "prod" },
                new ConnectorTag { Category = "ENV", Value = "PROD" }, new ConnectorTag { Category = "", Value = "pci" }]),
            Asset("a-2", host: "db-02")
        ]);

        await using var db = OpenContext();
        var ruled = db.Hosts.Single(h => h.HostName == "db-01");
        Assert.Equal(((int?)Medicine, EntitySources.Rule), (ruled.EntityId, ruled.EntitySource));
        Assert.Equal((int?)Law, db.Hosts.Single(h => h.HostName == "db-02").EntityId);
        Assert.Equal(["env: prod", "pci"],
            JsonSerializer.Deserialize<List<string>>(db.HostExternalIds.Single(x => x.ExternalId == "a-1").Tags!)!);
        Assert.Equal(1, sink.HostsAssignedByRule);
        Assert.Contains("1 tag rule(s) will be applied", await TrailAsync(run));
    }

    [Fact]
    public async Task TestScoresAreReadingsOnlyAndAnUnknownKindOrAnOutOfScaleValueIsASkippedWarning()
    {
        var (sink, run) = await NewAsync();

        await sink.WriteAssetsAsync([
            Asset("a-1", host: "web-01", scores: [
                new ConnectorScore { Kind = "AES", Value = 820, ScaleMax = 1 },
                new ConnectorScore { Kind = "acr", Value = 9, ScaleMax = 10 },
                new ConnectorScore { Kind = "ces", Value = 5, ScaleMax = 10 }
            ]),
            Asset("a-2", host: "web-02", scores: [new ConnectorScore { Kind = "acr", Value = 11, ScaleMax = 10 }])
        ]);

        Assert.Equal((2, 2), (sink.ScoresWritten, sink.Skipped));
        await using var db = OpenContext();
        var aes = db.VendorScores.Single(v => v.Source == VendorScoreSource.TenableAes);
        Assert.Equal((820.0, 1000.0, "a-1", Conn), (aes.Value, aes.ScaleMax, aes.ExternalRef, aes.ConnectionId));
        Assert.Contains("lastAssessedAt", aes.Details);
        Assert.Equal(9.0, db.VendorScores.Single(v => v.Source == VendorScoreSource.TenableAcr).Value);
        Assert.All(db.Hosts, h => Assert.Null(h.Criticality));
        var trail = await TrailAsync(run);
        Assert.Contains(ConnectorHostMessages.UnknownScoreKind, trail);
        Assert.Contains(ConnectorHostMessages.ScoreOutOfRange, trail);
    }

    [Fact]
    public async Task TestAGoneAssetIsSkippedAndOneWithoutAnIdIsASkippedWarning()
    {
        var (sink, run) = await NewAsync();

        await sink.WriteAssetsAsync([Asset("a-gone", host: "gone", gone: true), Asset("  ", host: "nameless"), Asset("a-1", host: "kept")]);

        await using var db = OpenContext();
        Assert.Equal(["kept"], db.Hosts.Select(h => h.HostName).ToList());
        Assert.Equal((1, 1, 3), (sink.HostsCreated, sink.Skipped, sink.AssetsWritten));
        Assert.Contains(ConnectorHostMessages.AssetWithoutId, await TrailAsync(run));
    }

    // --- the step-commit protocol (S2 §2.2) ------------------------------------------------------------------------------

    [Fact]
    public async Task TestTheCommitIngestsOnceThenClosesThenRecordsTheMaximumEpssThenSavesTheCursor()
    {
        var calls = new List<string>();
        var realIngestion = GetService<IFindingIngestionService>();
        var realLifecycle = GetService<IFindingLifecycleService>();
        var ingestion = Substitute.For<IFindingIngestionService>();
        ingestion.IngestAsync(default!, default!).ReturnsForAnyArgs(ci =>
        {
            calls.Add("ingest:" + ci.ArgAt<ImportResult>(0).Findings.Count);
            return realIngestion.IngestAsync(ci.ArgAt<ImportResult>(0), ci.ArgAt<ImportIngestionRequest>(1),
                ci.ArgAt<Func<ImportProgress, Task>?>(2), ci.ArgAt<CancellationToken>(3));
        });
        var lifecycle = Substitute.For<IFindingLifecycleService>();
        lifecycle.TransitionAsync(default, default, default, default).ReturnsForAnyArgs(ci =>
        {
            calls.Add("close");
            return realLifecycle.TransitionAsync(ci.ArgAt<int>(0), ci.ArgAt<FindingStatus>(1), ci.ArgAt<int?>(2),
                ci.ArgAt<FindingStatusChangeSource>(3), ci.ArgAt<string?>(4));
        });
        IReadOnlyDictionary<string, double>? recorded = null;
        var signals = Substitute.For<IExploitationSignalsSyncService>();
        signals.RecordTenableEpssAsync(default!, default).ReturnsForAnyArgs(ci =>
        {
            calls.Add("epss");
            recorded = ci.ArgAt<IReadOnlyDictionary<string, double>>(0);
            return Task.FromResult(0);
        });
        var (sink, _) = await NewAsync(ingestion: ingestion, lifecycle: lifecycle, signals: signals);

        sink.DeclareFindingsScope(false, Now);
        await sink.WriteFindingsAsync([Finding("f-old")]);
        await sink.CommitStepAsync(ConnectorSteps.Findings);
        calls.Clear();

        await sink.WriteFindingsAsync([Finding("f-1", cves: "CVE-2024-0001")]);
        await sink.CloseFindingsAsync([new ConnectorFixedFinding { ToolUniqueId = "f-old" },
            new ConnectorFixedFinding { ToolUniqueId = "never-imported" }]);
        await sink.WriteSignalsAsync([Epss("CVE-2024-0001", 0.4), Epss("cve-2024-0002", 0.1)]);
        await sink.WriteFindingsAsync([Finding("f-2", cves: "CVE-2024-0002")]);
        await sink.WriteSignalsAsync([Epss("CVE-2024-0001", 0.2), Epss("CVE-2024-0002", 0.3)]);
        await sink.CommitStepAsync(ConnectorSteps.Findings, new Dictionary<string, string> { ["findings_cursor"] = "2026-11-18T02:00:00Z" });

        Assert.Equal(["ingest:2", "close", "epss"], calls);
        Assert.Equal(new Dictionary<string, double> { ["CVE-2024-0001"] = 0.4, ["CVE-2024-0002"] = 0.3 }, recorded);
        Assert.Equal("""{"findings_cursor":"2026-11-18T02:00:00Z"}""", StoredCursors());
        Assert.Equal((3, 1, 0), (sink.FindingsCreated, sink.FindingsClosed, sink.Pending));

        await using var db = OpenContext();
        Assert.All(db.Vulnerabilities, v => Assert.Equal(("tenable-vm", (int?)Law), (v.ImportSource, v.EntityId)));
        var closed = db.Vulnerabilities.Single(v => v.ToolUniqueId == "f-old");
        Assert.Equal(FindingStatus.Mitigated, closed.LifecycleStatus);
        Assert.Contains(db.FindingStatusHistories, h => h.VulnerabilityId == closed.Id && h.Source == FindingStatusChangeSource.Job);
    }

    [Fact]
    public async Task TestTheCursorDoesNotMoveWhenIngestionFailsAndNothingIsClosed()
    {
        var ingestion = Substitute.For<IFindingIngestionService>();
        ingestion.IngestAsync(default!, default!).ThrowsAsyncForAnyArgs(new InvalidOperationException("db said " + Secret));
        var lifecycle = Substitute.For<IFindingLifecycleService>();
        var (sink, _) = await NewAsync(ingestion: ingestion, lifecycle: lifecycle);
        await sink.WriteFindingsAsync([Finding("f-1")]);
        await sink.CloseFindingsAsync([new ConnectorFixedFinding { ToolUniqueId = "f-1" }]);

        var ex = await Assert.ThrowsAsync<ConnectorSinkException>(() =>
            sink.CommitStepAsync("findings", new Dictionary<string, string> { ["findings_cursor"] = "x" }));

        Assert.Equal("{}", StoredCursors());
        Assert.Contains("Ingesting the findings", ex.Message);
        Assert.DoesNotContain(Secret, ex.Message);
        Assert.Equal(ex.Message, sink.Failure);
        await lifecycle.DidNotReceiveWithAnyArgs().TransitionAsync(default, default, default, default);
    }

    [Fact]
    public async Task TestAWrappedDatabaseFailureReportsTheInnermostCauseRedacted()
    {
        // EF says only "see the inner exception"; the run's report must carry the database's own message (the column, the
        // key), or an operator cannot tell a too-long value from a duplicate — and still never the secret.
        var ingestion = Substitute.For<IFindingIngestionService>();
        ingestion.IngestAsync(default!, default!).ThrowsAsyncForAnyArgs(new DbUpdateException(
            "An error occurred while saving the entity changes. See the inner exception for details.",
            new InvalidOperationException("Duplicate entry 'srv-01' for key 'uq_host_external_ids' " + Secret)));
        var (sink, _) = await NewAsync(ingestion: ingestion);
        await sink.WriteFindingsAsync([Finding("f-1")]);

        var ex = await Assert.ThrowsAsync<ConnectorSinkException>(() =>
            sink.CommitStepAsync("findings", new Dictionary<string, string> { ["findings_cursor"] = "x" }));

        Assert.Contains("(DbUpdateException)", ex.Message);
        Assert.Contains("Cause (InvalidOperationException): Duplicate entry 'srv-01' for key 'uq_host_external_ids'", ex.Message);
        Assert.DoesNotContain(Secret, ex.Message);
        Assert.Equal(ex.Message, sink.Failure);
    }

    [Fact]
    public async Task TestTheCursorDoesNotMoveWhenTheClosuresCannotBeRead()
    {
        var (sink, _) = await NewAsync();
        await sink.CloseFindingsAsync([new ConnectorFixedFinding { ToolUniqueId = "f-1" }]);
        _dal.Fail = true;

        var ex = await Assert.ThrowsAsync<ConnectorSinkException>(() =>
            sink.CommitStepAsync("findings", new Dictionary<string, string> { ["findings_cursor"] = "x" }));

        _dal.Fail = false;
        Assert.Contains("Reading the findings to close", ex.Message);
        Assert.Equal("{}", StoredCursors());
    }

    [Fact]
    public async Task TestAClosureTheLifecycleRefusesCountsAsFailedAndTheStepGoesOn()
    {
        var lifecycle = Substitute.For<IFindingLifecycleService>();
        lifecycle.TransitionAsync(default, default, default, default).ThrowsAsyncForAnyArgs(new InvalidOperationException("no"));
        var (sink, run) = await NewAsync(lifecycle: lifecycle);
        await sink.WriteFindingsAsync([Finding("f-1")]);
        await sink.CommitStepAsync("findings");

        await sink.CloseFindingsAsync([new ConnectorFixedFinding { ToolUniqueId = "f-1", Reason = "fixed upstream" }]);
        await sink.CommitStepAsync("findings", new Dictionary<string, string> { ["findings_cursor"] = "c2" });

        Assert.Equal((1, 0, (string?)null), (sink.FailedRecords, sink.FindingsClosed, sink.Failure));
        Assert.Contains("c2", StoredCursors());
        Assert.Contains(ConnectorHostMessages.ClosureFailed, await TrailAsync(run));
        await lifecycle.Received(1).TransitionAsync(Arg.Any<int>(), FindingStatus.Mitigated, null, FindingStatusChangeSource.Job,
            "fixed upstream");
    }

    [Fact]
    public async Task TestASignalFailureIsLoggedAndHoldsNothingBack()
    {
        var signals = Substitute.For<IExploitationSignalsSyncService>();
        signals.RecordTenableEpssAsync(default!, default).ThrowsAsyncForAnyArgs(new InvalidOperationException("down"));
        var (sink, run) = await NewAsync(signals: signals);

        await sink.WriteSignalsAsync([Epss("CVE-2024-0001", 0.5)]);
        await sink.CommitStepAsync("findings", new Dictionary<string, string> { ["findings_cursor"] = "c1" });

        Assert.Null(sink.Failure);
        Assert.Contains("c1", StoredCursors());
        Assert.Contains("signals failed", await TrailAsync(run));
    }

    [Fact]
    public async Task TestABadSignalIsASkippedWarningAndNeverAThrow()
    {
        var (sink, _) = await NewAsync();

        await sink.WriteSignalsAsync([Epss("not-a-cve", 0.5), Epss("CVE-2024-0001", 1.5), Epss("CVE-2024-0001", double.NaN),
            new ExploitSignal { Cve = "CVE-2024-0001", Kind = "kev", Value = 1 }]);

        Assert.Equal((4, 0), (sink.Skipped, sink.Pending));
        Assert.Null(sink.Failure);
    }

    [Fact]
    public async Task TestDiscardDropsTheBufferSoNothingIsIngested()
    {
        var (sink, _) = await NewAsync();
        await sink.WriteFindingsAsync([Finding("f-1")]);
        await sink.CloseFindingsAsync([new ConnectorFixedFinding { ToolUniqueId = "f-0" }]);
        await sink.WriteSignalsAsync([Epss("CVE-2024-0001", 0.5)]);
        Assert.Equal(3, sink.Pending);

        sink.Discard();
        await sink.CommitStepAsync("findings");

        Assert.Equal(0, sink.Pending);
        await using var db = OpenContext();
        Assert.Empty(db.Vulnerabilities);
    }

    [Fact]
    public async Task TestAFullScanIsRefusedAndSoIsASecondDeclaration()
    {
        var (full, _) = await NewAsync();
        var (twice, _) = await NewAsync();

        var refused = Assert.Throws<ConnectorSinkException>(() => full.DeclareFindingsScope(true));
        twice.DeclareFindingsScope(false);
        Assert.Throws<ConnectorSinkException>(() => twice.DeclareFindingsScope(false));

        Assert.Contains("full-scan", refused.Message);
        Assert.Equal(refused.Message, full.Failure);
    }

    [Fact]
    public async Task TestAfterARefusalTheRunWritesNothingMoreEvenIfThePluginSwallowedIt()
    {
        var (sink, _) = await NewAsync();
        await sink.WriteFindingsAsync([Finding("f-1")]);
        Assert.Throws<ConnectorSinkException>(() => sink.DeclareFindingsScope(true));

        var ex = await Assert.ThrowsAsync<ConnectorSinkException>(() =>
            sink.CommitStepAsync("findings", new Dictionary<string, string> { ["findings_cursor"] = "c1" }));
        await sink.StepAsync("findings", "Fixture_StillReporting");

        Assert.Equal(sink.Failure, ex.Message);
        Assert.Equal("{}", StoredCursors());
        await using var db = OpenContext();
        Assert.Empty(db.Vulnerabilities);
    }

    [Fact]
    public async Task TestAConcurrentCallThrows()
    {
        var gate = new TaskCompletionSource<ScanImport>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ingestion = Substitute.For<IFindingIngestionService>();
        ingestion.IngestAsync(default!, default!).ReturnsForAnyArgs(gate.Task);
        var (sink, _) = await NewAsync(ingestion: ingestion);
        await sink.WriteFindingsAsync([Finding("f-1")]);

        var commit = sink.CommitStepAsync("findings");
        var ex = await Assert.ThrowsAsync<ConnectorSinkException>(() => sink.StepAsync("findings", "Fixture_Progress"));
        Assert.Throws<ConnectorSinkException>(() => sink.Warn("Fixture_Warning"));
        gate.SetResult(new ScanImport { Importer = "tenable-vm" });
        await commit;

        Assert.Contains("another sink call", ex.Message);
        Assert.True(sink.Failure is not null);
    }

    [Fact]
    public async Task TestEveryCallAfterInvalidationThrows()
    {
        var (sink, _) = await NewAsync();

        Assert.False(sink.Invalidate());

        await Assert.ThrowsAsync<ConnectorSinkInvalidatedException>(() => sink.StepAsync("s", "K"));
        await Assert.ThrowsAsync<ConnectorSinkInvalidatedException>(() => sink.WriteAssetsAsync([]));
        await Assert.ThrowsAsync<ConnectorSinkInvalidatedException>(() => sink.WriteFindingsAsync([]));
        await Assert.ThrowsAsync<ConnectorSinkInvalidatedException>(() => sink.CloseFindingsAsync([]));
        await Assert.ThrowsAsync<ConnectorSinkInvalidatedException>(() => sink.WriteSignalsAsync([]));
        await Assert.ThrowsAsync<ConnectorSinkInvalidatedException>(() => sink.CommitStepAsync("findings"));
        Assert.Throws<ConnectorSinkInvalidatedException>(() => sink.DeclareFindingsScope(false));
        Assert.Throws<ConnectorSinkInvalidatedException>(() => sink.Warn("K"));
    }

    [Fact]
    public async Task TestTestModeRejectsEveryDataWriteButNotStepsOrWarnings()
    {
        var (sink, run) = await NewAsync(ConnectorRunMode.Test);

        var writes = new Func<Task>[]
        {
            () => sink.WriteAssetsAsync([Asset("a-1", host: "x")]),
            () => sink.WriteFindingsAsync([Finding("f-1")]),
            () => sink.CloseFindingsAsync([new ConnectorFixedFinding { ToolUniqueId = "f-1" }]),
            () => sink.WriteSignalsAsync([Epss("CVE-2024-0001", 0.5)]),
            () => sink.CommitStepAsync("findings", new Dictionary<string, string> { ["c"] = "v" }),
            () => Task.Run(() => sink.DeclareFindingsScope(false))
        };
        foreach (var write in writes) await Assert.ThrowsAsync<ConnectorSinkException>(write);

        await sink.StepAsync("probe", "Fixture_Probing", ["1"]);
        sink.Warn("Fixture_Warning");

        await using var db = OpenContext();
        Assert.Empty(db.Hosts);
        Assert.Equal("{}", StoredCursors());
        Assert.Contains("connection test may not", sink.Failure);
        Assert.Contains("Fixture_Probing", await TrailAsync(run));
    }

    // --- the limits of S2 §2.7 -------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestMoreRecordsThanTheLimitInOneCallIsAContractViolation()
    {
        var limits = new ConnectorSinkLimits { MaxRecordsPerCall = 2 };
        var three = new[] { "1", "2", "3" };
        var calls = new Func<ConnectorSink, Task>[]
        {
            s => s.WriteAssetsAsync(three.Select(i => Asset("a-" + i)).ToList()),
            s => s.WriteFindingsAsync(three.Select(i => Finding("f-" + i)).ToList()),
            s => s.CloseFindingsAsync(three.Select(i => new ConnectorFixedFinding { ToolUniqueId = i }).ToList()),
            s => s.WriteSignalsAsync(three.Select(_ => Epss("CVE-2024-0001", 0.1)).ToList())
        };

        foreach (var call in calls)
        {
            var (sink, _) = await NewAsync(limits: limits);
            var ex = await Assert.ThrowsAsync<ConnectorSinkException>(() => call(sink));
            Assert.Contains("3 records; the limit is 2 per call", ex.Message);
        }

        var (nulls, _) = await NewAsync();
        await Assert.ThrowsAsync<ConnectorSinkException>(() => nulls.WriteAssetsAsync([null!]));
        Assert.Equal(5000, new ConnectorSinkLimits().MaxRecordsPerCall);
        await using var db = OpenContext();
        Assert.Empty(db.Hosts);
    }

    [Fact]
    public async Task TestTheBufferCapFailsTheStepBeforeAnythingIsIngested()
    {
        var (sink, _) = await NewAsync(limits: new ConnectorSinkLimits { MaxBufferedFindings = 3 });
        await sink.WriteFindingsAsync([Finding("f-1"), Finding("f-2")]);

        var ex = await Assert.ThrowsAsync<ConnectorSinkException>(() => sink.WriteFindingsAsync([Finding("f-3"), Finding("f-4")]));

        Assert.Contains("minimum severity", ex.Message);
        Assert.Contains("more than 3 findings", ex.Message);
        await Assert.ThrowsAsync<ConnectorSinkException>(() =>
            sink.CommitStepAsync("findings", new Dictionary<string, string> { ["findings_cursor"] = "c1" }));
        Assert.Equal("{}", StoredCursors());
        await using var db = OpenContext();
        Assert.Empty(db.Vulnerabilities);
        Assert.Equal(500_000, new ConnectorSinkLimits().MaxBufferedFindings);
    }

    [Fact]
    public async Task TestOnlyTheFirstWarningsAreStoredAndTheRestAreCounted()
    {
        var (sink, run) = await NewAsync(limits: new ConnectorSinkLimits { MaxStoredWarnings = 2 });

        for (var i = 0; i < 5; i++) sink.Warn("Fixture_Warning", [$"w{i}"], $"rec-{i}", skipped: i == 0);
        sink.Summarize(null);

        var trail = await TrailAsync(run);
        Assert.Equal((5, 1), (sink.Warnings, sink.Skipped));
        Assert.Contains("w1", trail);
        Assert.DoesNotContain("w2", trail);
        Assert.Contains("3 further warning(s) were counted but not stored", trail);
        Assert.Contains("@ rec-0 (record skipped)", trail);
    }

    public static TheoryData<string, string, string> RefusedCursors() => new()
    {
        { "findings_cursor", new string('x', 1025), "per cursor" },
        { "findings_cursor", "since " + Secret, "contains a secret" },
        { "findings_cursor", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(Secret)), "contains a secret" },
        { "bad key!", "v", "cursor key" },
        { Secret, "v", "cursor key" }
    };

    [Theory]
    [MemberData(nameof(RefusedCursors))]
    public async Task TestACursorThatBreaksABoundOrCarriesASecretIsRefusedAndNothingIsSaved(string key, string value, string reason)
    {
        var (sink, _) = await NewAsync();

        var ex = await Assert.ThrowsAsync<ConnectorSinkException>(() =>
            sink.CommitStepAsync("assets", new Dictionary<string, string> { [key] = value }));

        Assert.Contains(reason, ex.Message);
        Assert.DoesNotContain(Secret, ex.Message);
        Assert.Equal("{}", StoredCursors());
    }

    [Fact]
    public async Task TestTheCursorsTogetherAreBoundedAndAnEarlierStepsCursorIsKept()
    {
        var (sink, _) = await NewAsync();
        var value = new string('v', 1000);

        await sink.CommitStepAsync("assets", new Dictionary<string, string> { ["a1"] = value, ["a2"] = value, ["a3"] = value });
        var ex = await Assert.ThrowsAsync<ConnectorSinkException>(() =>
            sink.CommitStepAsync("findings", new Dictionary<string, string> { ["a4"] = value, ["a5"] = value }));

        Assert.Contains("in total", ex.Message);
        var stored = JsonSerializer.Deserialize<Dictionary<string, string>>(StoredCursors())!;
        Assert.Equal(["a1", "a2", "a3"], stored.Keys.Order());
    }

    [Fact]
    public async Task TestAnOverlongFieldIsTruncatedWithAWarningThatSkipsNothing()
    {
        var (sink, run) = await NewAsync();
        var finding = Finding("f-1");
        finding.Finding.Evidence = new string('e', ConnectorSinkLimits.MaxTextLength + 10);
        finding.Finding.ToolFields["risk_factor"] = new string('r', ConnectorSinkLimits.MaxToolFieldValueLength + 1);

        await sink.WriteFindingsAsync([finding]);
        await sink.WriteAssetsAsync([Asset("a-1", host: "h", tags: [new ConnectorTag { Category = "k", Value = new string('t', 300) }])]);
        await sink.CommitStepAsync("findings");

        Assert.Equal((3, 0), (sink.Warnings, sink.Skipped));
        Assert.Contains(ConnectorHostMessages.FieldTruncated, await TrailAsync(run));
        await using var db = OpenContext();
        Assert.Equal(ConnectorSinkLimits.MaxTextLength, db.Vulnerabilities.Single().Details!.Length);
        Assert.True(JsonSerializer.Deserialize<List<string>>(db.HostExternalIds.Single().Tags!)!.Single().Length <= 255);
    }

    [Fact]
    public async Task TestTheFindingTheHostKeepsIsACopyUnderItsOwnImportSourceAndIdentity()
    {
        var (sink, _) = await NewAsync();
        var record = Finding("f-1");

        await sink.WriteFindingsAsync([record]);
        record.Finding.ToolUniqueId = "changed-after-the-call";
        await sink.CommitStepAsync("findings");

        await using var db = OpenContext();
        Assert.Equal(("f-1", "tenable-vm"), (db.Vulnerabilities.Single().ToolUniqueId, db.Vulnerabilities.Single().ImportSource));
    }

    // --- the config_version guard (S6 §4) --------------------------------------------------------------------------------

    [Fact]
    public async Task TestAStaleConfigVersionMakesTheCursorCommitANoOpReportedAsSuch()
    {
        var (sink, run) = await NewAsync();
        Seed(ctx => ctx.IntegrationConnections.Single(c => c.Id == Conn).ConfigVersion = 2);
        await sink.WriteFindingsAsync([Finding("f-1")]);

        var ex = await Assert.ThrowsAsync<ConnectorConfigurationChangedException>(() =>
            sink.CommitStepAsync("findings", new Dictionary<string, string> { ["findings_cursor"] = "c1" }));

        Assert.Equal("{}", StoredCursors());
        Assert.True(sink.ConfigurationChanged);
        Assert.Equal(ConnectorSink.ConfigurationChangedMessage, sink.Failure);
        Assert.Equal(ConnectorSink.ConfigurationChangedMessage, ex.Message);
        Assert.Contains("The cursor was not saved", await TrailAsync(run));
        await using var db = OpenContext();
        Assert.Single(db.Vulnerabilities);
    }

    [Fact]
    public async Task TestAnEditThatDoesNotBumpTheConfigVersionDoesNotBlockTheCommit()
    {
        var (sink, _) = await NewAsync();
        Seed(ctx =>
        {
            var row = ctx.IntegrationConnections.Single(c => c.Id == Conn);
            row.Name = "renamed";
            row.SyncIntervalHours = 6;
        });

        await sink.CommitStepAsync("assets", new Dictionary<string, string> { ["assets_cursor"] = "2026-11-18T02:00:00Z" });

        Assert.Equal("""{"assets_cursor":"2026-11-18T02:00:00Z"}""", StoredCursors());
        Assert.False(sink.ConfigurationChanged);
    }

    /// <summary>The test database, made to fail on demand where a real one would.</summary>
    private sealed class FailingDal(IDalService inner) : IDalService
    {
        public bool Fail { get; set; }

        public AuditableContext GetContext(bool withIdentity = true, bool bypassEntityScope = false) =>
            Fail ? throw new InvalidOperationException("the database is unreachable") : inner.GetContext(withIdentity, bypassEntityScope);

        public EntityScope GetCurrentEntityScope() => inner.GetCurrentEntityScope();
    }
}
