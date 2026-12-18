using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using GUIClient.Models.Dashboard;
using GUIClient.Tools.Dashboard;
using GUIClient.Tools.RiskIndex;
using JetBrains.Annotations;
using Model.Exceptions;
using Xunit;
using static GUIClient.Tests.Tools.Dashboard.DashboardHostLayouts;
using static GUIClient.Tests.Tools.Dashboard.DashboardTestSupport;
using C = GUIClient.Tools.Dashboard.DashboardPanelCatalog;

namespace GUIClient.Tests.Tools.Dashboard;

/// <summary>
/// T454 (S61 §6.6, §6.7, §9.1, §9.3): the main dashboard as a panel host — every panel loads, fails and refreshes on its
/// own, on its type's cadence, with reads shared and nothing read while the dashboard is hidden or being customised.
/// </summary>
[TestSubject(typeof(DashboardHost))]
public class DashboardHostTest
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Quarter = TimeSpan.FromMinutes(15);

    private static DashboardPanel Quality(string id = "q1") => Panel(id, C.IcrQuality, 4, 1, ("node", "org"));

    [Fact]
    public async Task TestEveryPanelOfTheLayoutLoadsOnceAndShowsItsContent()
    {
        using var f = new DashboardHostFixture();
        f.Host.Start(ModulesOnly(), TodaysFour());

        Assert.All(f.Host.Slots, s => Assert.True(s.IsLoading));
        await f.Host.RefreshAsync();

        Assert.Equal(["p1", "p2", "p3", "p4"], f.Host.Slots.Select(s => s.Id));
        Assert.All(f.Host.Slots, s => Assert.True(s.ShowsContent));
        Assert.All(f.Contents.Values, c => Assert.Equal(1, c.Loads));
        Assert.Equal(DashboardClock.Start, f.Host.LastUpdatedAt);
        Assert.Equal("T:" + DashboardHostTexts.LastUpdated, f.Host.LastUpdatedText);
        Assert.False(f.Host.IsEmpty);
    }

    [Fact]
    public async Task TestAFailingPanelFailsAloneWithTryAgainAndIsReported()
    {
        using var f = new DashboardHostFixture
        {
            OnCreate = (id, content) =>
            {
                if (id == "p2") content.Fail(new RestComunicationException("x",
                    new HttpRequestException("down", null, HttpStatusCode.InternalServerError)));
            }
        };
        f.Host.Start(ModulesOnly(), TodaysFour());

        await f.Host.RefreshAsync();

        Assert.Equal([DashboardPanelState.Ready, DashboardPanelState.Error, DashboardPanelState.Ready, DashboardPanelState.Ready],
            States(f.Host));
        var failed = f.Slot("p2");
        Assert.True(failed.IsError);
        Assert.True(failed.HasMessage);
        Assert.False(failed.ShowsContent);
        Assert.Equal("T:" + DashboardHostTexts.Error, failed.StateText);
        Assert.Equal($"{C.VulnerabilitiesStats}#p2", Assert.Single(f.Failures).What);
    }

    [Fact]
    public async Task TestAPanelThatHangsHoldsUpNoOther()
    {
        using var f = new DashboardHostFixture();
        var gate = new TaskCompletionSource();
        f.OnCreate = (id, content) => { if (id == "p1") content.WaitFor(gate); };
        f.Host.Start(ModulesOnly(), TodaysFour());

        var refresh = f.Host.RefreshAsync();

        Assert.False(refresh.IsCompleted);
        Assert.True(f.Slot("p1").IsLoading);
        Assert.All(f.Host.Slots.Skip(1), s => Assert.True(s.ShowsContent));
        gate.SetResult();
        await refresh;
        Assert.True(f.Slot("p1").ShowsContent);
    }

    [Fact]
    public async Task TestAStatisticsPanelReloadsWhenItsMinuteHasPassedWithItsContentStillShown()
    {
        using var f = new DashboardHostFixture();
        f.Host.Start(ModulesOnly(), TodaysFour());
        await f.Host.RefreshAsync();

        f.Clock.Advance(TimeSpan.FromSeconds(50));
        await f.Host.RefreshAsync();
        Assert.All(f.Contents.Values, c => Assert.Equal(1, c.Loads));

        var gate = new TaskCompletionSource();
        f.Contents["p1"].WaitFor(gate);
        f.Clock.Advance(TimeSpan.FromSeconds(10));
        var refresh = f.Host.RefreshAsync();

        Assert.True(f.Slot("p1").ShowsContent);
        Assert.True(f.Slot("p1").IsRefreshing);
        gate.SetResult();
        await refresh;
        Assert.All(f.Contents.Values, c => Assert.Equal(2, c.Loads));
        Assert.False(f.Slot("p1").IsRefreshing);
    }

    [Fact]
    public async Task TestAPanelStillLoadingIsNotStartedAgain()
    {
        using var f = new DashboardHostFixture();
        var gate = new TaskCompletionSource();
        f.OnCreate = (_, content) => content.WaitFor(gate);
        f.Host.Start(ModulesOnly(), TodaysFour());

        var first = f.Host.RefreshAsync();
        f.Clock.Advance(TimeSpan.FromMinutes(5));
        await f.Host.RefreshAsync();
        await f.Host.RetryAsync(f.Slot("p1"));
        gate.SetResult();
        await first;

        Assert.All(f.Contents.Values, c => Assert.Equal(1, c.Loads));
    }

    [Fact]
    public async Task TestAHiddenDashboardReadsNothingAndCatchesUpWhenShownAgain()
    {
        using var f = new DashboardHostFixture();
        f.Host.Start(ModulesOnly(), TodaysFour());
        await f.Host.RefreshAsync();

        await f.Host.SetVisibleAsync(false);
        f.Clock.Advance(TimeSpan.FromMinutes(10));
        await f.Host.RefreshAsync();
        Assert.True(f.Host.IsRefreshSuspended);
        Assert.All(f.Contents.Values, c => Assert.Equal(1, c.Loads));

        await f.Host.SetVisibleAsync(true);
        Assert.All(f.Contents.Values, c => Assert.Equal(2, c.Loads));
    }

    [Fact]
    public async Task TestNoPanelReloadsWhileTheLayoutIsCustomised()
    {
        using var f = new DashboardHostFixture();
        f.Host.Start(ModulesOnly(), TodaysFour());
        await f.Host.RefreshAsync();

        await f.Host.SetEditingAsync(true);
        f.Clock.Advance(TimeSpan.FromMinutes(2));
        await f.Host.RefreshAsync();
        await f.Host.RetryAsync(f.Slot("p1"));
        Assert.Equal(1, f.Contents["p1"].Loads);

        await f.Host.SetEditingAsync(false);
        Assert.All(f.Contents.Values, c => Assert.Equal(2, c.Loads));
    }

    [Fact]
    public async Task TestAnIndexPanelRereadsOnlyWhenTheLatestSnapshotChanges()
    {
        using var f = new DashboardHostFixture(withProbe: true);
        f.Host.Start(Everything(), Layout(Quality(), Panel("p1", C.RisksOverTime, 6, 2)));
        await f.Host.RefreshAsync();
        Assert.Equal(1, f.Probes);
        Assert.Equal(1, f.Contents["q1"].Loads);

        f.Clock.Advance(Quarter);
        await f.Host.RefreshAsync();
        Assert.Equal(2, f.Probes);
        Assert.Equal(1, f.Contents["q1"].Loads); // same snapshot: checked, not read
        Assert.Equal(2, f.Contents["p1"].Loads); // a /Statistics panel is on its own minute

        f.Clock.Advance(TimeSpan.FromMinutes(5));
        await f.Host.RefreshAsync();
        Assert.Equal(2, f.Probes); // the index panel is not due before its next quarter

        f.Stamp = () => "2026-12-02/1/Published";
        f.Clock.Advance(TimeSpan.FromMinutes(10));
        await f.Host.RefreshAsync();
        Assert.Equal(3, f.Probes);
        Assert.Equal(2, f.Contents["q1"].Loads);
    }

    [Fact]
    public async Task TestAnIndexPanelInShadowIsAskedAgainOnItsCadenceEvenOnTheSameSnapshot()
    {
        using var f = new DashboardHostFixture(withProbe: true);
        f.OnCreate = (_, content) => content.Fail(new InvalidHttpRequestException("shadow", "/RiskIndex/Quality", "GET")
            { StatusCode = HttpStatusCode.Forbidden, ErrorCode = RiskApiCodes.InShadow });
        f.Host.Start(Everything(), Layout(Quality()));

        await f.Host.RefreshAsync();
        var slot = f.Slot("q1");
        Assert.Equal(DashboardPanelState.Shadow, slot.Status.State);
        Assert.Equal("T:" + DashboardHostTexts.Shadow, slot.StateText);
        Assert.False(slot.IsError); // no "try again": the index is not broken, it is unpublished

        f.Clock.Advance(Quarter);
        await f.Host.RefreshAsync();
        Assert.Equal(2, f.Contents["q1"].Loads);
    }

    [Fact]
    public async Task TestWithoutTheSnapshotStampTheDueIndexPanelReadsAndTheProbeFailureIsReported()
    {
        using var f = new DashboardHostFixture(withProbe: true) { Stamp = () => throw new HttpRequestException("down") };
        f.Host.Start(Everything(), Layout(Quality()));

        await f.Host.RefreshAsync();
        f.Clock.Advance(Quarter);
        await f.Host.RefreshAsync();

        Assert.Equal(2, f.Contents["q1"].Loads);
        Assert.All(f.Failures, x => Assert.Equal(DashboardHost.LatestSnapshotRoute, x.What));
        Assert.Equal(2, f.Failures.Count);
    }

    [Fact]
    public async Task TestAPanelTheUserCannotReadSaysWhyAndIsNeverRead()
    {
        using var f = new DashboardHostFixture(withProbe: true);
        f.Host.Start(ModulesOnly(), Layout(Quality(), Panel("p1", C.RisksOverTime, 6, 2)));

        await f.Host.RefreshAsync();

        var refused = f.Slot("q1");
        Assert.Equal(DashboardPanelState.NoAccess, refused.Status.State);
        Assert.False(refused.IsReadable);
        Assert.Null(refused.Content);
        Assert.False(f.Contents.ContainsKey("q1"));
        Assert.Equal(0, f.Probes); // no readable index panel: the snapshot is not even asked
        Assert.Equal("T:" + DashboardEditMessages.RequiresPermission, refused.StateText);
        Assert.False(refused.IsError);
    }

    [Fact]
    public async Task TestAServerRefusalIsNoAccessWithTheGenericReason()
    {
        using var f = new DashboardHostFixture
        {
            OnCreate = (_, content) => content.Fail(new RestComunicationException("x",
                new HttpRequestException("forbidden", null, HttpStatusCode.Forbidden)))
        };
        f.Host.Start(ModulesOnly(), Layout(Panel("p1", C.RisksOverTime, 6, 2)));

        await f.Host.RefreshAsync();

        Assert.Equal(DashboardPanelState.NoAccess, f.Slot("p1").Status.State);
        Assert.Equal("T:" + DashboardHostTexts.NoAccess, f.Slot("p1").StateText);
    }

    [Fact]
    public async Task TestAnUnknownTypeOrOneWithoutAViewIsUnavailableNeverReadAndKeptInTheLayout()
    {
        using var f = new DashboardHostFixture(hasView: type => type != C.RisksPanel);
        var layout = Layout(Panel("x1", FutureType, 4, 1), Panel("p3", C.RisksPanel, 6, 2), Panel("p1", C.RisksOverTime, 6, 2));
        f.Host.Start(Admin(), layout);

        await f.Host.RefreshAsync();

        Assert.Equal([DashboardPanelState.Unavailable, DashboardPanelState.Unavailable, DashboardPanelState.Ready], States(f.Host));
        Assert.Equal(FutureType, f.Slot("x1").StrTitle);
        Assert.Equal("T:" + DashboardEditMessages.UnavailableInVersion, f.Slot("x1").StateText);
        Assert.Equal(layout, f.Host.Layout);
        Assert.Equal(["p1"], f.Contents.Keys);
    }

    [Fact]
    public async Task TestTryAgainReadsAFailedPanelAtOnce()
    {
        using var f = new DashboardHostFixture
        {
            OnCreate = (_, content) => content.Fail(new HttpRequestException("down"))
        };
        f.Host.Start(ModulesOnly(), Layout(Panel("p1", C.RisksOverTime, 6, 2)));
        await f.Host.RefreshAsync();
        var slot = f.Slot("p1");
        Assert.True(slot.IsError);

        f.Contents["p1"].Answer = (load, _) => Task.FromResult(load.Loaded());
        f.Clock.Advance(TimeSpan.FromSeconds(5));
        await f.Host.RetryAsync(slot);

        Assert.True(slot.ShowsContent);
        Assert.Equal(2, f.Contents["p1"].Loads);
        Assert.Equal(f.Clock.Now, slot.Status.AsOf);
    }

    [Fact]
    public async Task TestTheTryAgainCommandRetriesThroughTheHost()
    {
        using var f = new DashboardHostFixture
        {
            OnCreate = (_, content) => content.Fail(new HttpRequestException("down"))
        };
        f.Host.Start(ModulesOnly(), Layout(Panel("p1", C.RisksOverTime, 6, 2)));
        await f.Host.RefreshAsync();

        f.Contents["p1"].Answer = (load, _) => Task.FromResult(load.Loaded());
        f.Slot("p1").BtRetryClicked.Execute().Subscribe();

        Assert.Equal(2, f.Contents["p1"].Loads);
        Assert.Equal("T:" + DashboardHostTexts.Retry, f.Slot("p1").StrRetry);
    }

    [Fact]
    public async Task TestAnErrorNeverLeavesTheLastReadingOnScreen()
    {
        using var f = new DashboardHostFixture();
        f.Host.Start(ModulesOnly(), Layout(Panel("p1", C.RisksOverTime, 6, 2)));
        await f.Host.RefreshAsync();
        var slot = f.Slot("p1");
        Assert.True(slot.HasDataDate);

        f.Contents["p1"].Fail(new HttpRequestException("down"));
        f.Clock.Advance(Minute);
        await f.Host.RefreshAsync();

        Assert.False(slot.ShowsContent);
        Assert.False(slot.HasDataDate);
        Assert.Null(slot.DataDateText);
        Assert.True(slot.IsError);
    }

    [Fact]
    public async Task TestQualifiersFollowTheDataTheContentReturns()
    {
        using var f = new DashboardHostFixture
        {
            OnCreate = (_, content) => content.Answer = (load, _) =>
                Task.FromResult(new DashboardPanelData(true, load.Now, IsPartial: true, IsUnofficial: true))
        };
        f.Host.Start(Admin(), Layout(Panel("v1", C.VendorV1Cri, 4, 1, ("connection", "7"))));

        await f.Host.RefreshAsync();

        var slot = f.Slot("v1");
        Assert.True(slot.IsPartial);
        Assert.True(slot.IsUnofficial);
        Assert.Equal("T:" + DashboardHostTexts.Unofficial, slot.StrUnofficial);

        f.Contents["v1"].Answer = (load, _) => Task.FromResult(load.Loaded());
        await f.Host.RetryAsync(slot);
        Assert.False(slot.IsPartial);
        Assert.False(slot.IsUnofficial);
    }

    [Fact]
    public async Task TestEqualReadsOfTwoPanelsAreOneCall()
    {
        using var f = new DashboardHostFixture();
        var calls = 0;
        f.OnCreate = (_, content) => content.Answer = async (load, ct) =>
        {
            await load.ReadAsync("/Statistics/Numbers", _ => Task.FromResult(++calls), ct, ("days", "30"));
            return load.Loaded();
        };
        f.Host.Start(ModulesOnly(), TodaysFour());

        await f.Host.RefreshAsync();

        Assert.Equal(1, calls);
        Assert.Equal(1, f.Host.Cache.ReadsStarted);
    }

    [Fact]
    public async Task TestMovingOrResizingAPanelKeepsItsSlotAndDoesNotReadItAgain()
    {
        using var f = new DashboardHostFixture();
        f.Host.Start(ModulesOnly(), TodaysFour());
        await f.Host.RefreshAsync();
        var p1 = f.Slot("p1");
        var p4 = f.Slot("p4");

        f.Host.Show(Layout(Panel("p4", C.VulnerabilitiesSla, 12, 1), Panel("p1", C.RisksOverTime, 6, 2)));
        await f.Host.RefreshAsync();

        Assert.Same(p4, f.Host.Slots[0]);
        Assert.Same(p1, f.Host.Slots[1]);
        Assert.Equal(12, p4.ColSpan);
        Assert.Equal(1, p4.RowSpan);
        Assert.Equal(2, f.Host.Slots.Count);
        Assert.Equal(4, f.Created.Count);
        Assert.All(f.Created, c => Assert.Equal(1, c.Loads));
        Assert.False(f.Contents["p1"].Disposed);
        Assert.False(f.Contents["p4"].Disposed);
        Assert.True(f.Contents["p2"].Disposed);
        Assert.True(f.Contents["p3"].Disposed);
    }

    [Fact]
    public async Task TestChangingAPanelsSettingsReplacesItsContentAndReadsAgain()
    {
        using var f = new DashboardHostFixture();
        f.Host.Start(ModulesOnly(), Layout(Panel("p1", C.RisksOverTime, 6, 2)));
        await f.Host.RefreshAsync();
        var before = f.Contents["p1"];

        f.Host.Show(Layout(Panel("p1", C.RisksOverTime, 6, 2, ("windowDays", "90"))));
        await f.Host.RefreshAsync();

        Assert.True(before.Disposed);
        Assert.NotSame(before, f.Contents["p1"]);
        Assert.Equal(1, f.Contents["p1"].Loads);
        Assert.True(f.Slot("p1").ShowsContent);
    }

    [Fact]
    public async Task TestANewSessionForgetsThePanelsTheCacheAndTheLastUpdate()
    {
        using var f = new DashboardHostFixture();
        var calls = 0;
        f.OnCreate = (_, content) => content.Answer = async (load, ct) =>
        {
            await load.ReadAsync("/Statistics/Numbers", _ => Task.FromResult(++calls), ct);
            return load.Loaded();
        };
        f.Host.Start(ModulesOnly(), TodaysFour());
        await f.Host.RefreshAsync();
        var previous = f.Slot("p1");

        f.Host.Start(ModulesOnly(), TodaysFour());

        Assert.Null(f.Host.LastUpdatedAt);
        Assert.Null(f.Host.LastUpdatedText);
        Assert.NotSame(previous, f.Slot("p1"));
        Assert.True(f.Created.Take(4).All(c => c.Disposed));
        await f.Host.RefreshAsync();
        Assert.Equal(2, calls);
    }

    [Fact]
    public void TestAnEmptyLayoutIsEmptyOnlyOnceASessionStarted()
    {
        using var f = new DashboardHostFixture();
        Assert.False(f.Host.IsEmpty);

        f.Host.Start(ModulesOnly(), DashboardLayout.Empty);

        Assert.True(f.Host.IsEmpty);
        Assert.Empty(f.Host.Slots);
    }

    [Fact]
    public async Task TestALoadSupersededByAReplacementDoesNotOverwriteTheNewPanel()
    {
        using var f = new DashboardHostFixture();
        var gate = new TaskCompletionSource();
        f.OnCreate = (_, content) => content.WaitFor(gate);
        f.Host.Start(ModulesOnly(), Layout(Panel("p1", C.RisksOverTime, 6, 2)));
        var first = f.Host.RefreshAsync();
        var old = f.Contents["p1"];

        f.OnCreate = null;
        f.Host.Show(Layout(Panel("p1", C.RisksOverTime, 6, 2, ("windowDays", "90"))));
        await first; // the old load was cancelled with its slot

        Assert.True(old.Disposed);
        Assert.True(f.Slot("p1").IsLoading);
        Assert.Empty(f.Failures);
        await f.Host.RefreshAsync();
        Assert.True(f.Slot("p1").ShowsContent);
    }

    [Fact]
    public void TestTheHostRefusesWorkAfterDisposal()
    {
        var f = new DashboardHostFixture();
        f.Host.Start(ModulesOnly(), TodaysFour());
        f.Host.Dispose();

        Assert.Throws<ObjectDisposedException>(() => f.Host.Show(TodaysFour()));
        Assert.Empty(f.Host.Slots);
        Assert.True(f.Created.All(c => c.Disposed));
        Assert.True(f.Host.RefreshAsync().IsCompletedSuccessfully);
    }
}
