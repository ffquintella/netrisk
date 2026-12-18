using System;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Enums;
using GUIClient.ViewModels.Dashboard.RiskIndex;
using JetBrains.Annotations;
using Model.RiskIndex;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.ViewModels.Dashboard;

/// <summary>
/// T454 (S61 §6.7): the snapshot probe the index panels' cadence is gated by. A new day, another profile or a publication
/// changes the stamp; no snapshot is null.
/// </summary>
[TestSubject(typeof(DashboardRiskIndexReads))]
public class DashboardRiskIndexReadsTest
{
    private static IRiskIndexService Index(RiskIndexLatestDto? latest)
    {
        var service = Substitute.For<IRiskIndexService>();
        service.GetLatestAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(latest));
        return service;
    }

    [Fact]
    public async Task TestTheStampNamesTheDayTheProfileAndThePublication()
    {
        var latest = new RiskIndexLatestDto(new DateOnly(2026, 11, 30), 3, RiskIndexMode.Full, RiskIndexPublicationState.Published);

        var stamp = await DashboardRiskIndexReads.LatestSnapshotStampAsync(Index(latest), TestContext.Current.CancellationToken);

        Assert.Equal("2026-11-30/3/Published", stamp);
    }

    [Fact]
    public async Task TestAPublicationChangesTheStampOfTheSameDay()
    {
        var day = new DateOnly(2026, 11, 30);
        var ct = TestContext.Current.CancellationToken;

        var shadow = await DashboardRiskIndexReads.LatestSnapshotStampAsync(
            Index(new RiskIndexLatestDto(day, 3, RiskIndexMode.Full, RiskIndexPublicationState.Shadow)), ct);
        var published = await DashboardRiskIndexReads.LatestSnapshotStampAsync(
            Index(new RiskIndexLatestDto(day, 3, RiskIndexMode.Full, RiskIndexPublicationState.Published)), ct);

        Assert.NotEqual(shadow, published);
    }

    [Fact]
    public async Task TestNoSnapshotYetIsNoStamp() =>
        Assert.Null(await DashboardRiskIndexReads.LatestSnapshotStampAsync(Index(null), TestContext.Current.CancellationToken));

    [Fact]
    public async Task TestTheProbeResolvesTheServiceWhenItRunsAndFailsLoudlyWithoutOne()
    {
        var services = Substitute.For<IServiceProvider>();
        var probe = DashboardRiskIndexReads.LatestSnapshotStamp(services);
        var index = Index(new RiskIndexLatestDto(new DateOnly(2026, 11, 30), 1, RiskIndexMode.Interim, RiskIndexPublicationState.Shadow));
        services.GetService(typeof(IRiskIndexService)).Returns(index);

        Assert.Equal("2026-11-30/1/Shadow", await probe(TestContext.Current.CancellationToken));

        var missing = DashboardRiskIndexReads.LatestSnapshotStamp(Substitute.For<IServiceProvider>());
        await Assert.ThrowsAsync<InvalidOperationException>(() => missing(TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentNullException>(() => DashboardRiskIndexReads.LatestSnapshotStamp(null!));
    }
}
