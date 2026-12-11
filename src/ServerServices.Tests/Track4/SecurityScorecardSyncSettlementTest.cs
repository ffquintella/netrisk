using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Model.Integrations;
using NSubstitute;
using ServerServices.Integrations;
using ServerServices.Integrations.SecurityScorecard;
using ServerServices.Interfaces;
using ServerServices.Services;
using ServerServices.Tests.Mock;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Track4;

/// <summary>
/// A SecurityScorecard run the abandoned-run sweep settled while it was still alive keeps its real outcome and is not
/// announced a second time — the same contract the Vision One sync has.
/// </summary>
[TestSubject(typeof(SecurityScorecardService))]
public class SecurityScorecardSyncSettlementTest : InMemoryServiceTestBase
{
    private readonly IIntegrationSyncNotifier _notifier = Substitute.For<IIntegrationSyncNotifier>();

    public SecurityScorecardSyncSettlementTest()
    {
        Seed(ctx => ctx.Entities.Add(new Entity
        {
            Id = 7, DefinitionName = "Acme", DefinitionVersion = "1", Status = "active"
        }));

        FakeOutboundHttpClient
            .RuleFor("/issues/potentially_vulnerable", """{"entries":[]}""")
            .RuleFor("/factors", """{"entries":[]}""")
            .RuleFor("/issues", """{"entries":[]}""")
            .RuleFor("/companies/acme.com", """{"domain":"acme.com","name":"Acme","score":88,"grade":"B"}""");
    }

    private SecurityScorecardService Build() => new(
        GetService<Serilog.ILogger>(), GetService<IDalService>(), GetService<ISecretProtector>(),
        GetService<ISecretResolver>(), GetService<ISecurityScorecardClient>(), GetService<IFindingIngestionService>(),
        new IntegrationSyncTracker(GetService<Serilog.ILogger>(), GetService<IDalService>(), _notifier));

    private async Task<int> ConnectionAsync()
    {
        var view = await GetService<ISecurityScorecardService>().CreateConnectionAsync(new SecurityScorecardConnection
        {
            Name = "Acme scorecard", Domain = "acme.com", BaseUrl = "https://api.securityscorecard.io", EntityId = 7,
            Enabled = true, SyncIntervalHours = 24, SyncVulnerabilities = true, SyncIssues = true
        }, "api-token");

        return view.Id;
    }

    private IntegrationSyncLog Row()
    {
        using var db = OpenContext();
        return db.IntegrationSyncLogs.Single();
    }

    [Fact]
    public async Task ARunTheSweepAlreadySettledKeepsItsRealOutcomeAndIsNotAnnouncedAgain()
    {
        var connectionId = await ConnectionAsync();

        // The sweep reaches the row right after the run announces its start, as the hourly job would have done hours in.
        _notifier.StartedAsync(Arg.Any<IntegrationKind>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(async _ => await new IntegrationSyncReaper(GetService<Serilog.ILogger>(),
                GetService<IDalService>(), _notifier).ReapAsync(DateTime.UtcNow.AddHours(3)));

        await Build().SyncAsync(connectionId);

        var row = Row();

        Assert.Equal(IntegrationSyncStatus.Succeeded, row.Status);
        Assert.Null(row.ErrorMessage);
        Assert.Contains("reaped:", row.ProgressLog);
        Assert.Contains("finished after being settled as abandoned", row.ProgressLog);

        await _notifier.Received(1).FinishedAsync(Arg.Any<IntegrationKind>(), Arg.Any<string>(),
            Arg.Any<IntegrationSyncStatus>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _notifier.DidNotReceive().FinishedAsync(Arg.Any<IntegrationKind>(), Arg.Any<string>(),
            IntegrationSyncStatus.Succeeded, Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ARunStillRunningWhenItFinishesIsAnnouncedAsBefore()
    {
        var connectionId = await ConnectionAsync();

        await Build().SyncAsync(connectionId);

        Assert.Equal(IntegrationSyncStatus.Succeeded, Row().Status);
        Assert.DoesNotContain("settled as abandoned", Row().ProgressLog);

        await _notifier.Received(1).FinishedAsync(IntegrationKind.SecurityScorecard, "Acme scorecard",
            IntegrationSyncStatus.Succeeded, Arg.Any<string?>(), Arg.Is<string?>(e => e == null),
            Arg.Any<CancellationToken>());
    }
}
