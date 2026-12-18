using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using GUIClient.Tools.Dashboard;
using GUIClient.Tools.RiskIndex;
using JetBrains.Annotations;
using Model.Exceptions;
using Xunit;

namespace GUIClient.Tests.Tools.Dashboard;

/// <summary>
/// T454 (S61 §6.6): the states of one panel and the transitions between them, and how a failed read maps to a state.
/// </summary>
[TestSubject(typeof(DashboardPanelStatus))]
public class DashboardPanelStatusTest
{
    private static readonly DateTimeOffset At = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void TestDataMakesThePanelReadyWithItsDateAndQualifiers()
    {
        var data = new DashboardPanelData(true, At, new DateOnly(2026, 11, 30), IsPartial: true, IsUnofficial: true);

        var status = DashboardPanelStatus.Initial.Complete(data);

        Assert.Equal(DashboardPanelState.Ready, status.State);
        Assert.True(status.ShowsContent);
        Assert.True(status.IsPartial);
        Assert.True(status.IsUnofficial);
        Assert.Equal(At, status.AsOf);
        Assert.Equal(new DateOnly(2026, 11, 30), status.SnapshotDate);
        Assert.Null(status.MessageKey);
        Assert.True(status.IsSettled);
    }

    [Fact]
    public void TestAnAnswerWithoutDataIsEmptyWithItsReasonOrTheGenericOne()
    {
        var generic = DashboardPanelStatus.Initial.Complete(DashboardPanelData.NoData(At));
        var specific = DashboardPanelStatus.Initial.Complete(DashboardPanelData.NoData(At, "NoSnapshotYetMSG"));

        Assert.Equal(DashboardPanelState.Empty, generic.State);
        Assert.Equal(DashboardHostTexts.Empty, generic.MessageKey);
        Assert.Equal("NoSnapshotYetMSG", specific.MessageKey);
        Assert.False(generic.ShowsContent);
        Assert.True(generic.IsSettled);
    }

    [Fact]
    public void TestAReloadKeepsContentAndAnEmptyAnswerOnScreenButNotAFailure()
    {
        var ready = DashboardPanelStatus.Initial.Complete(DashboardPanelData.Loaded(At));
        var empty = DashboardPanelStatus.Initial.Complete(DashboardPanelData.NoData(At));
        var failed = ready.Fail(DashboardFailureKind.Error);

        Assert.Equal(DashboardPanelState.Ready, ready.BeginLoad().State);
        Assert.True(ready.BeginLoad().IsRefreshing);
        Assert.Equal(DashboardPanelState.Empty, empty.BeginLoad().State);
        Assert.Same(DashboardPanelStatus.Initial, failed.BeginLoad());
        Assert.Same(DashboardPanelStatus.Initial, DashboardPanelStatus.PermissionMissing.BeginLoad());
    }

    [Theory]
    [InlineData(DashboardFailureKind.Shadow, DashboardPanelState.Shadow, DashboardHostTexts.Shadow)]
    [InlineData(DashboardFailureKind.NoAccess, DashboardPanelState.NoAccess, DashboardHostTexts.NoAccess)]
    [InlineData(DashboardFailureKind.Unsupported, DashboardPanelState.Empty, DashboardHostTexts.ServerUnsupported)]
    [InlineData(DashboardFailureKind.Error, DashboardPanelState.Error, DashboardHostTexts.Error)]
    public void TestAFailureDropsEverythingOfThePreviousReading(DashboardFailureKind kind, DashboardPanelState state, string key)
    {
        var shown = DashboardPanelStatus.Initial.Complete(
            new DashboardPanelData(true, At, new DateOnly(2026, 11, 30), IsPartial: true, IsUnofficial: true));

        var failed = shown.Fail(kind);

        Assert.Equal(state, failed.State);
        Assert.Equal(key, failed.MessageKey);
        Assert.False(failed.ShowsContent);
        Assert.False(failed.IsPartial);
        Assert.False(failed.IsUnofficial);
        Assert.Null(failed.AsOf);
        Assert.Null(failed.SnapshotDate);
        Assert.False(failed.IsSettled);
    }

    [Fact]
    public void TestTheUnofficialFlagFollowsTheDataAndSurvivesAnEmptyAnswer()
    {
        var empty = DashboardPanelStatus.Initial.Complete(new DashboardPanelData(false, At, IsUnofficial: true));
        var official = empty.Complete(DashboardPanelData.Loaded(At));

        Assert.True(empty.IsUnofficial);
        Assert.False(official.IsUnofficial);
    }

    [Fact]
    public void TestTheStartingStatesCarryNoData()
    {
        Assert.Equal(DashboardPanelState.Loading, DashboardPanelStatus.Initial.State);
        Assert.Equal(DashboardPanelState.Unavailable, DashboardPanelStatus.UnavailableInVersion.State);
        Assert.Equal(DashboardEditMessages.UnavailableInVersion, DashboardPanelStatus.UnavailableInVersion.MessageKey);
        Assert.Equal(DashboardPanelState.NoAccess, DashboardPanelStatus.PermissionMissing.State);
        Assert.Null(DashboardPanelStatus.PermissionMissing.MessageKey);
        Assert.False(DashboardPanelStatus.Initial.IsSettled);
    }

    // --- the classifier ----------------------------------------------------------------------------------------------

    [Fact]
    public void TestTheShadowCodeIsShadowWhereverItSitsInTheChain()
    {
        var shadow = new InvalidHttpRequestException("refused", "/RiskIndex/Headline", "GET")
            { StatusCode = HttpStatusCode.Forbidden, ErrorCode = RiskApiCodes.InShadow };

        Assert.Equal(DashboardFailureKind.Shadow, DashboardPanelFailures.Classify(shadow));
        Assert.Equal(DashboardFailureKind.Shadow, DashboardPanelFailures.Classify(new RestComunicationException("x", shadow)));
    }

    [Fact]
    public void TestAForbiddenWithoutTheShadowCodeIsNoAccess()
    {
        var scope = new InvalidHttpRequestException("refused", "/RiskIndex/Headline", "GET")
            { StatusCode = HttpStatusCode.Forbidden, ErrorCode = "node_out_of_scope" };
        var transport = new RestComunicationException("x",
            new HttpRequestException("forbidden", null, HttpStatusCode.Forbidden));

        Assert.Equal(DashboardFailureKind.NoAccess, DashboardPanelFailures.Classify(scope));
        Assert.Equal(DashboardFailureKind.NoAccess, DashboardPanelFailures.Classify(transport));
        Assert.Equal(DashboardFailureKind.NoAccess,
            DashboardPanelFailures.Classify(new PermissionInvalidException("vulnerabilities", 7, "read")));
    }

    [Fact]
    public void TestANotFoundWithoutACodeIsAnOlderServerButWithACodeIsAnError()
    {
        var missingRoute = new RestComunicationException("x", new HttpRequestException("nf", null, HttpStatusCode.NotFound));
        var namedRefusal = new InvalidHttpRequestException("nf", "/RiskIndex/Object", "GET")
            { StatusCode = HttpStatusCode.NotFound, ErrorCode = RiskApiCodes.ObjectNotFound };

        Assert.Equal(DashboardFailureKind.Unsupported, DashboardPanelFailures.Classify(missingRoute));
        Assert.Equal(DashboardFailureKind.Unsupported, DashboardPanelFailures.Classify(new DataNotFoundException("route", "x")));
        Assert.Equal(DashboardFailureKind.Error, DashboardPanelFailures.Classify(namedRefusal));
    }

    /// <summary>
    /// T457, S61 §6.4: a panel's node that no longer exists or left the user's scope is a "no access" card (with "remove
    /// from dashboard"), not an error with a retry that can never succeed. T454 had classified it as an error.
    /// </summary>
    [Fact]
    public void TestANodeTheUserNoLongerSeesIsNoAccess()
    {
        var vanished = new InvalidHttpRequestException("nf", "/RiskIndex/Summary", "GET")
            { StatusCode = HttpStatusCode.NotFound, ErrorCode = RiskApiCodes.NodeNotFound };

        Assert.Equal(DashboardFailureKind.NoAccess, DashboardPanelFailures.Classify(vanished));
        Assert.Equal(DashboardFailureKind.NoAccess, DashboardPanelFailures.Classify(new RestComunicationException("x", vanished)));
    }

    [Fact]
    public void TestServerFailuresTimeoutsAndUnknownExceptionsAreErrors()
    {
        Assert.Equal(DashboardFailureKind.Error, DashboardPanelFailures.Classify(
            new RestComunicationException("x", new HttpRequestException("boom", null, HttpStatusCode.InternalServerError))));
        Assert.Equal(DashboardFailureKind.Error, DashboardPanelFailures.Classify(new RestComunicationException("no answer")));
        Assert.Equal(DashboardFailureKind.Error, DashboardPanelFailures.Classify(new TaskCanceledException()));
        Assert.Equal(DashboardFailureKind.Error, DashboardPanelFailures.Classify(new InvalidOperationException()));
        Assert.Throws<ArgumentNullException>(() => DashboardPanelFailures.Classify(null!));
    }
}
