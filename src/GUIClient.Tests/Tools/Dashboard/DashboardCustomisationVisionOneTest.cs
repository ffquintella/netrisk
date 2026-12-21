using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Models.Dashboard;
using GUIClient.Tests.Tools.RiskIndex;
using GUIClient.Tools.Dashboard;
using JetBrains.Annotations;
using Model.Authentication;
using Model.Layouts;
using NSubstitute;
using Xunit;
using static GUIClient.Tests.Tools.Dashboard.DashboardTestSupport;
using C = GUIClient.Tools.Dashboard.DashboardPanelCatalog;
using LayoutCodes = Model.Layouts.DashboardLayoutRules;

namespace GUIClient.Tests.Tools.Dashboard;

/// <summary>
/// T459 (S61 §6.5): the user's Vision One connection, asked at sign-in beside the layout — the factory default's
/// <c>vendor.v1cri</c> and a new entry of that type start on it; nothing, a refused id or a failed read leaves the panel
/// out of the default, and a user who cannot read the index is never asked.
/// </summary>
[TestSubject(typeof(DashboardCustomisation))]
public class DashboardCustomisationVisionOneTest : IDisposable
{
    private static readonly IReadOnlySet<string> EveryView = new HashSet<string>(C.All.Select(d => d.Key), StringComparer.Ordinal);

    private readonly DashboardHost _host;
    private readonly DashboardCustomisation _customisation;
    private readonly IDashboardLayoutsService _layouts = Substitute.For<IDashboardLayoutsService>();
    private readonly List<(string What, Exception Failure)> _failures = [];
    private readonly List<AuthenticatedUserInfo?> _asked = [];
    private Func<AuthenticatedUserInfo?, CancellationToken, Task<string?>>? _resolver;

    public DashboardCustomisationVisionOneTest()
    {
        _host = new DashboardHost(new DashboardHostOptions
        {
            Text = RiskIndexTestText.English,
            Culture = CultureInfo.InvariantCulture,
            Clock = new DashboardClock(),
            CreateContent = (_, _) => new FakePanelContent()
        });
        _layouts.GetAsync(Arg.Any<string>()).Returns(Task.FromResult(DashboardLayoutLookup.None));
        _layouts.GetDefaultAsync(Arg.Any<string>()).Returns(Task.FromResult(DashboardLayoutLookup.None));
        _layouts.GetDefaultReachAsync(Arg.Any<string>()).Returns(Task.FromResult(new DashboardDefaultLayoutReach(0)));
        ConnectionIs("7");
        _customisation = new DashboardCustomisation(_host, new DashboardCustomisationOptions
        {
            Layouts = _layouts,
            Text = RiskIndexTestText.English,
            Culture = CultureInfo.InvariantCulture,
            CanRender = EveryView.Contains,
            Confirm = (_, _) => Task.FromResult(true),
            ReportFailure = (what, ex) => _failures.Add((what, ex)),
            VisionOneConnection = (user, ct) =>
            {
                _asked.Add(user);
                return _resolver!(user, ct);
            }
        });
    }

    public void Dispose()
    {
        _customisation.Dispose();
        _host.Dispose();
    }

    private void ConnectionIs(string? connection) => _resolver = (_, _) => Task.FromResult(connection);

    private IReadOnlyList<DashboardPanel> VendorPanels() => _host.Layout.Panels.Where(p => p.Type == C.VendorV1Cri).ToList();

    [Fact]
    public async Task TestTheDefaultOfAnIndexReaderStartsItsVisionOnePanelOnTheUsersConnection()
    {
        var user = Everything();

        await _customisation.StartAsync(user);

        var vendor = Assert.Single(VendorPanels());
        Assert.Equal("7", vendor.Setting("connection"));
        Assert.Same(user, Assert.Single(_asked));
        Assert.Empty(_failures);
    }

    [Fact]
    public async Task TestAnAdministratorWithoutTheIndexPermissionIsAsked()
    {
        await _customisation.StartAsync(Admin());

        Assert.Equal("7", Assert.Single(VendorPanels()).Setting("connection"));
    }

    [Fact]
    public async Task TestAUserWhoCannotReadTheIndexIsNeverAskedAndGetsNoVisionOnePanel()
    {
        await _customisation.StartAsync(ModulesOnly());

        Assert.Empty(_asked);
        Assert.Empty(VendorPanels());
    }

    [Fact]
    public async Task TestWithoutAResolverTheDefaultLeavesTheVisionOnePanelOut()
    {
        using var host = new DashboardHost(new DashboardHostOptions
        {
            Text = RiskIndexTestText.English, Culture = CultureInfo.InvariantCulture, Clock = new DashboardClock(),
            CreateContent = (_, _) => new FakePanelContent()
        });
        using var customisation = new DashboardCustomisation(host, new DashboardCustomisationOptions
        {
            Layouts = _layouts, Text = RiskIndexTestText.English, Culture = CultureInfo.InvariantCulture,
            CanRender = EveryView.Contains, Confirm = (_, _) => Task.FromResult(true)
        });

        await customisation.StartAsync(Everything());

        Assert.DoesNotContain(host.Layout.Panels, p => p.Type == C.VendorV1Cri);
    }

    [Fact]
    public async Task TestAUserWithNoVisionOneConnectionGetsNoVisionOnePanel()
    {
        ConnectionIs(null);

        await _customisation.StartAsync(Everything());

        Assert.Single(_asked);
        Assert.Empty(VendorPanels());
        Assert.Empty(_failures);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("-4")]
    [InlineData("07")]
    [InlineData("conn")]
    public async Task TestAnIdTheSettingDoesNotAcceptCountsAsNone(string connection)
    {
        ConnectionIs(connection);

        await _customisation.StartAsync(Everything());

        Assert.Empty(VendorPanels());
    }

    [Fact]
    public async Task TestAFailedReadIsReportedAndOnlyCostsTheDefaultItsVisionOnePanel()
    {
        var failure = new InvalidOperationException("unreachable");
        _resolver = (_, _) => Task.FromException<string?>(failure);

        await _customisation.StartAsync(Everything());

        var (what, reported) = Assert.Single(_failures);
        Assert.Equal("GET /RiskIndex/Indicators", what);
        Assert.Same(failure, reported);
        Assert.Empty(VendorPanels());
        Assert.NotEmpty(_host.Layout.Panels);
        Assert.Equal(DashboardCustomiseAvailability.Available, _customisation.Availability);
    }

    [Fact]
    public async Task TestASavedLayoutIsShownAsSavedWhateverTheConnection()
    {
        var saved = new DashboardLayoutDto(LayoutCodes.MainKey, DashboardLayout.CurrentSchema, 2,
            new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc),
            [DashboardLayoutConversion.ToDto(Panel("p1", C.IcrQuality, 4, 1, ("node", "org")))]);
        _layouts.GetAsync(Arg.Any<string>()).Returns(Task.FromResult(DashboardLayoutLookup.Found(saved)));

        await _customisation.StartAsync(Everything());

        Assert.Equal(["p1"], _host.Layout.Panels.Select(p => p.Id));
        Assert.Empty(VendorPanels());
    }

    [Fact]
    public async Task TestANewVisionOnePanelStartsOnTheUsersConnectionUnlessAnEntryAlreadyShowsIt()
    {
        await _customisation.StartAsync(Everything());
        await _customisation.BeginEditAsync();
        _customisation.Remove(Assert.Single(VendorPanels()).Id);

        await AddFromThePickerAsync(C.VendorV1Cri);
        var first = Assert.Single(VendorPanels());
        Assert.Equal("7", first.Setting("connection"));

        await AddFromThePickerAsync(C.VendorV1Cri);
        var second = VendorPanels().Single(p => p.Id != first.Id);
        Assert.Null(second.Setting("connection"));
    }

    [Fact]
    public async Task TestANewVisionOnePanelOfAUserWithoutAConnectionStartsOnChoose()
    {
        ConnectionIs(null);
        await _customisation.StartAsync(Everything());
        await _customisation.BeginEditAsync();

        await AddFromThePickerAsync(C.VendorV1Cri);

        Assert.Null(Assert.Single(VendorPanels()).Setting("connection"));
    }

    private async Task AddFromThePickerAsync(string type)
    {
        await _customisation.BtAddPanelClicked.Execute();
        var item = _customisation.PickerGroups.SelectMany(g => g.Items).Single(i => i.Type == type);
        Assert.True(item.IsEnabled, item.Reason);
        await item.BtAddClicked.Execute();
    }
}
