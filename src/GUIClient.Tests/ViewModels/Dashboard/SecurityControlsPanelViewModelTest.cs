using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Tests.Tools.Dashboard;
using GUIClient.Tests.Tools.RiskIndex;
using GUIClient.Tools.Dashboard;
using GUIClient.ViewModels.Dashboard.Panels;
using JetBrains.Annotations;
using Model.DTO.Statistics;
using Model.Exceptions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;
using static GUIClient.Tests.Tools.Dashboard.DashboardTestSupport;
using C = GUIClient.Tools.Dashboard.DashboardPanelCatalog;

namespace GUIClient.Tests.ViewModels.Dashboard;

/// <summary>
/// T459 (S61 §6.3, §6.6, §10.1): the <c>controls.security</c> panel — the frameworks and the controls with the most open
/// risk, the empty state when there are none, and, hosted, "no access" for the 403 the route answers without
/// <c>governance</c> and <c>riskmanagement</c> rather than an empty panel, and the error card for anything else.
/// </summary>
[TestSubject(typeof(SecurityControlsPanelViewModel))]
public class SecurityControlsPanelViewModelTest : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-US");

    private readonly List<DashboardReadCache> _caches = [];
    private readonly IStatisticsService _statistics = Substitute.For<IStatisticsService>();

    public void Dispose() => _caches.ForEach(c => c.Dispose());

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private DashboardPanelLoad Load()
    {
        var cache = new DashboardReadCache();
        _caches.Add(cache);
        return new DashboardPanelLoad(Panel("c1", C.ControlsSecurity, 6, 2), C.Find(C.ControlsSecurity)!, Now, cache);
    }

    private SecurityControlsPanelViewModel NewPanel() => new(_statistics, RiskIndexTestText.English, En);

    private void Answers(SecurityControlsStatistics statistics) =>
        _statistics.GetSecurityControlStatisticsOrRefusalAsync(Arg.Any<CancellationToken>()).Returns(statistics);

    private static SecurityControlsStatistics Stats(bool withControls = true) => new()
    {
        FameworkStats = [new FrameworkStatistic { Framework = "Framework A", Count = 4, TotalMaturity = 8, TotalDesiredMaturity = 12 }],
        SecurityControls = withControls
            ? [new SecurityControlStatistic { ControlName = "Policies", ReferemceName = "A.5.1", Framework = "Framework A", TotalRisk = 12.5 }]
            : []
    };

    [Fact]
    public async Task TestTheFrameworksAndTheControlsWithTheMostOpenRiskAreShown()
    {
        Answers(Stats());
        var panel = NewPanel();

        var data = await panel.LoadAsync(Load(), Token);

        Assert.True(data.HasData);
        Assert.Equal(Now, data.AsOf);
        var framework = Assert.Single(panel.Frameworks);
        Assert.Equal(("Framework A", "4", "2.0 / 3.0"), (framework.Framework, framework.ControlsText, framework.MaturityText));
        var control = Assert.Single(panel.TopControls);
        Assert.Equal(("A.5.1 Policies", "12.5"), (control.Control, control.RiskText));
        Assert.True(panel.HasTopControls);
    }

    [Fact]
    public void TestTheHeadersAreTheResourceWords()
    {
        var panel = NewPanel();

        Assert.Equal(RiskIndexTestText.English(SecurityControlsFormatter.FrameworkKey), panel.StrFramework);
        Assert.Equal(RiskIndexTestText.English(SecurityControlsFormatter.MaturityKey), panel.StrMaturity);
        Assert.Equal(RiskIndexTestText.English(SecurityControlsFormatter.OpenRiskKey), panel.StrOpenRisk);
        Assert.Equal(RiskIndexTestText.English(SecurityControlsFormatter.TopControlsKey), panel.StrTopControls);
    }

    [Fact]
    public async Task TestFrameworksWithoutRiskyControlsHideTheSecondTable()
    {
        Answers(Stats(withControls: false));
        var panel = NewPanel();

        var data = await panel.LoadAsync(Load(), Token);

        Assert.True(data.HasData);
        Assert.Single(panel.Frameworks);
        Assert.False(panel.HasTopControls);
    }

    [Fact]
    public async Task TestNoControlsIsTheEmptyStateWithItsReasonAndClearsTheLastReading()
    {
        Answers(Stats());
        var panel = NewPanel();
        await panel.LoadAsync(Load(), Token);

        Answers(new SecurityControlsStatistics());
        var data = await panel.LoadAsync(Load(), Token);

        Assert.False(data.HasData);
        Assert.Equal(SecurityControlsFormatter.NoneKey, data.EmptyReasonKey);
        Assert.Empty(panel.Frameworks);
        Assert.Empty(panel.TopControls);
    }

    [Fact]
    public async Task TestTheReadUsesTheCallThatKeepsARefusalARefusal()
    {
        Answers(Stats());

        await NewPanel().LoadAsync(Load(), Token);

        await _statistics.Received(1).GetSecurityControlStatisticsOrRefusalAsync(Arg.Any<CancellationToken>());
        await _statistics.DidNotReceive().GetSecurityControlStatisticsAsync();
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, DashboardPanelState.NoAccess)]
    [InlineData(HttpStatusCode.InternalServerError, DashboardPanelState.Error)]
    public async Task TestHostedARefusalIsNoAccessAndAFailureIsAnError(HttpStatusCode status, DashboardPanelState expected)
    {
        _statistics.GetSecurityControlStatisticsOrRefusalAsync(Arg.Any<CancellationToken>())
            .ThrowsAsync(new RestComunicationException("refused", new HttpRequestException("refused", null, status)));
        using var host = new DashboardHost(new DashboardHostOptions
        {
            Text = RiskIndexTestText.English, Culture = En, Clock = new DashboardClock(),
            CreateContent = (_, _) => NewPanel()
        });
        host.Start(User(RiskManagement, C.GovernancePermission), Layout(Panel("c1", C.ControlsSecurity, 6, 2)));

        await host.RefreshAsync();

        var slot = Assert.Single(host.Slots);
        Assert.Equal(expected, slot.Status.State);
        Assert.False(slot.ShowsContent);
    }

    [Fact]
    public async Task TestHostedWithoutBothPermissionsThePanelIsNeverRead()
    {
        Answers(Stats());
        using var host = new DashboardHost(new DashboardHostOptions
        {
            Text = RiskIndexTestText.English, Culture = En, Clock = new DashboardClock(),
            CreateContent = (_, _) => NewPanel()
        });
        host.Start(User(C.GovernancePermission), Layout(Panel("c1", C.ControlsSecurity, 6, 2)));

        await host.RefreshAsync();

        Assert.Equal(DashboardPanelState.NoAccess, Assert.Single(host.Slots).Status.State);
        await _statistics.DidNotReceiveWithAnyArgs().GetSecurityControlStatisticsOrRefusalAsync(default);
    }
}
