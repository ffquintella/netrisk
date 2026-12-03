using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Contracts.Connectors;
using Contracts.Ui;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using Serilog;
using ServerServices.Integrations;
using ServerServices.Integrations.Connectors;
using ServerServices.Interfaces;
using ServerServices.Plugins;
using ServerServices.Services;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Track4.Connectors;

/// <summary>
/// Plugin repo T22 (a parity defect): the built-in Tenable summary told an operator how many hosts were created and
/// updated, attributed or reattributed by a tag rule and how many readings were opened; the generic engine counted all of
/// that in the sink and dropped it, and a failed run's log counted nothing although its committed asset step had written.
/// The run result (and a failure's partial result) now carries the counts, and the sync log states them.
/// </summary>
[TestSubject(typeof(ConnectorSyncService))]
public class ConnectorRunSummaryTest : InMemoryServiceTestBase
{
    private const int Conn = 5001, Acme = 7, Law = 8;
    private static readonly DateTime Now = new(2026, 11, 18, 2, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void TestTheSummaryStatesTheHostRuleAndReadingCountsOfTheAssetStep() =>
        Assert.Equal("6 asset(s) and 3 finding record(s) received; 5 created, 4 updated, 1 closed, 0 failed, 0 skipped. " +
                     "Hosts: 2 created, 4 updated, 1 attributed and 1 reattributed by rule; 3 reading(s) opened.",
            ConnectorSyncService.Summary(new ConnectorRunResult
            {
                AssetsReceived = 6, FindingsReceived = 3, Created = 5, Updated = 4, Closed = 1, HostsCreated = 2,
                HostsUpdated = 4, HostsAssignedByRule = 1, HostsReassignedByRule = 1, ScoresWritten = 3
            }));

    [Fact]
    public void TestARunThatTouchedNoHostKeepsTheOneSentenceSummary() =>
        Assert.Equal("0 asset(s) and 2 finding record(s) received; 2 created, 0 updated, 0 closed, 0 failed, 0 skipped.",
            ConnectorSyncService.Summary(new ConnectorRunResult { FindingsReceived = 2, Created = 2 }));

    private void SeedConnectionAndRule() =>
        Seed(ctx =>
        {
            foreach (var id in new[] { Acme, Law })
                ctx.Entities.Add(new Entity { Id = id, DefinitionName = "organizationUnit", DefinitionVersion = "1", Status = "active" });
            ctx.Hosts.Add(new Host { Id = 1, HostName = "known-01", Source = "manual", RegistrationDate = Now, Status = 1 });
            ctx.IntegrationConnections.Add(new IntegrationConnection
            {
                Id = Conn, Kind = ConnectorIntegrationKinds.TenableVm, PluginName = "Fixture", Name = "conn", EntityId = Acme,
                CreatedAt = Now
            });
            ctx.VendorEntityMappings.Add(new VendorEntityMapping
            {
                Provider = IntegrationKind.Tenable, ConnectionId = Conn, MatchKind = VendorMatchKind.TenableTag,
                MatchValue = "BU: Law", EntityId = Law, Priority = 1, RestampPolicy = RestampPolicy.OnlyUnassigned,
                Enabled = true, CreatedAt = Now
            });
        });

    private static AssetsOnly Plugin(bool thenFail = false) => new(
    [
        new ConnectorAsset { ExternalId = "a-1", Hostnames = ["known-01"], Scores = [new ConnectorScore { Kind = "aes", Value = 500, ScaleMax = 1000 }] },
        new ConnectorAsset { ExternalId = "a-2", Hostnames = ["new-02"], Tags = [new ConnectorTag { Category = "BU", Value = "Law" }] }
    ], thenFail);

    private async Task<ConnectorRunResult> ExecuteAsync(AssetsOnly plugin)
    {
        var logger = new LoggerConfiguration().CreateLogger();
        var dal = GetService<IDalService>();
        var run = await new IntegrationSyncTracker(logger, dal, GetService<IIntegrationSyncNotifier>())
            .BeginAsync(IntegrationKind.Tenable, Conn, "conn", "Tenable", singleFlight: false);
        IntegrationConnection connection;
        await using (var db = OpenContext()) connection = db.IntegrationConnections.AsNoTracking().Single();

        return await new ConnectorRunExecutor(logger, dal, Substitute.For<ISecretResolver>(), FakeOutboundHttpClient,
                GetService<IFindingIngestionService>(), GetService<IFindingLifecycleService>(),
                GetService<IExploitationSignalsSyncService>())
            .ExecuteAsync(new ConnectorRunRequest(connection, plugin, ConnectorRunMode.Manual, run, Now), CancellationToken.None);
    }

    [Fact]
    public async Task TestTheExecutorReportsTheHostsTheRulesAndTheReadingsTheSinkWrote()
    {
        SeedConnectionAndRule();

        var result = await ExecuteAsync(Plugin());

        Assert.Equal((1, 1, 1, 0, 1), (result.HostsCreated, result.HostsUpdated, result.HostsAssignedByRule,
            result.HostsReassignedByRule, result.ScoresWritten));
        Assert.Equal((2, 1, 1), (result.AssetsReceived, result.Created, result.Updated));
    }

    // --- a failed run still counts what its committed steps wrote (the built-in sync log did) ---------------------------

    [Fact]
    public async Task TestAFailedRunCarriesWhatItsCommittedStepsWrote()
    {
        SeedConnectionAndRule();

        var failed = await Assert.ThrowsAsync<ConnectorRunFailedException>(() => ExecuteAsync(Plugin(thenFail: true)));

        Assert.Contains("findings export failed", failed.Message);
        var partial = Assert.IsType<ConnectorRunResult>(failed.Partial);
        Assert.Equal((2, 1, 1, 1, 1), (partial.AssetsReceived, partial.Created, partial.Updated, partial.HostsAssignedByRule,
            partial.ScoresWritten));
    }

    [Fact]
    public async Task TestTheSyncLogOfAFailedRunCountsWhatItWrote()
    {
        Seed(ctx =>
        {
            ctx.Settings.Add(new Setting { Name = SettingsConnectorEngineSwitch.Key(ConnectorIntegrationKinds.TenableVm), Value = "plugin" });
            ctx.IntegrationConnections.Add(new IntegrationConnection
            {
                Id = Conn, Kind = ConnectorIntegrationKinds.TenableVm, PluginName = "Fixture", Name = "conn", CreatedAt = Now
            });
        });
        var plugin = Substitute.For<INetriskIntegrationConnectorPlugin>();
        plugin.ConnectorKind.Returns(ConnectorIntegrationKinds.TenableVm);
        var plugins = Substitute.For<IPluginsService>();
        plugins.ResolveConnectorAsync("Fixture").Returns(new ConnectorResolution(plugin, null));
        plugins.PluginIsEnabledAsync("Fixture").Returns(true);
        var executor = Substitute.For<IConnectorRunExecutor>();
        executor.ExecuteAsync(Arg.Any<ConnectorRunRequest>(), Arg.Any<CancellationToken>()).Returns(
            Task.FromException<ConnectorRunResult>(new ConnectorRunFailedException("The connector failed: boom",
                new ConnectorRunResult
                {
                    AssetsReceived = 3, Created = 2, Updated = 1, Failed = 1, Skipped = 1, HostsCreated = 2, HostsUpdated = 1
                })));
        var logger = new LoggerConfiguration().CreateLogger();
        var dal = GetService<IDalService>();
        var svc = new ConnectorSyncService(logger, dal, new IntegrationSyncTracker(logger, dal, GetService<IIntegrationSyncNotifier>()),
            plugins, new SettingsConnectorEngineSwitch(dal), executor);

        await svc.RunPendingAsync(DateTime.UtcNow);

        await using var db = OpenContext();
        var row = db.IntegrationSyncLogs.Single();
        Assert.Equal((IntegrationSyncStatus.Failed, 2, 1, 2, 1, "The connector failed: boom"),
            (row.Status, row.CreatedCount, row.UpdatedCount, row.FailedCount, row.SkippedCount, row.ErrorMessage));
        Assert.Contains("Hosts: 2 created, 1 updated", row.Summary);
    }

    /// <summary>A connector whose run is one asset batch and the asset step's commit, then optionally a failure.</summary>
    private sealed class AssetsOnly(IReadOnlyList<ConnectorAsset> assets, bool thenFail) : INetriskIntegrationConnectorPlugin
    {
        public string PluginName => "Fixture";
        public string PluginVersion => "1.0.0";
        public string PluginDescription => "fixture";
        public string ConnectorKind => ConnectorIntegrationKinds.TenableVm;
        public string DisplayName => "Fixture";
        public int ContractMajor => ConnectorContract.Major;
        public int ContractMinor => ConnectorContract.Minor;
        public ConnectorCapabilities Capabilities => ConnectorCapabilities.Assets | ConnectorCapabilities.Scores;
        public ConnectorCadence Cadence { get; } = new();
        public ConnectorStringTable Strings => ConnectorStringTable.Empty;

        public void Initialize(ILogger? logger)
        {
        }

        public void Dispose()
        {
        }

        public IReadOnlyList<PluginFieldSpec> DescribeConnection() => [];
        public ConnectorValidation Validate(ConnectorSettings settings) => ConnectorValidation.Ok;
        public Task<ConnectorTestResult> TestAsync(ConnectorContext ctx, CancellationToken ct) => Task.FromResult(new ConnectorTestResult());

        public async Task<ConnectorRunOutcome> SyncAsync(ConnectorContext ctx, CancellationToken ct)
        {
            await ctx.Sink.WriteAssetsAsync(assets, ct);
            await ctx.Sink.CommitStepAsync("assets", new Dictionary<string, string> { ["assets_cursor"] = "2026-11-18T02:00:00Z" }, ct);
            if (thenFail) throw new InvalidOperationException("The findings export failed.");
            return new ConnectorRunOutcome { AssetsReceived = assets.Count };
        }
    }
}
