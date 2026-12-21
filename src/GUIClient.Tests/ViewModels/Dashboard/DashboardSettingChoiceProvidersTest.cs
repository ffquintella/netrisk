using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Enums;
using GUIClient.Tests.Tools.RiskIndex;
using GUIClient.Tools.Dashboard;
using GUIClient.ViewModels.Dashboard.RiskIndex;
using JetBrains.Annotations;
using Model.RiskIndex;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace GUIClient.Tests.ViewModels.Dashboard;

/// <summary>
/// T457, T459 (S61 §6.4): the one provider the dashboard's host gives its edit bars — the index nodes for a node setting,
/// the Vision One connections for a connection setting, nothing for a closed list — and the connection choices, read
/// once per dashboard and never kept when the read failed.
/// </summary>
[TestSubject(typeof(DashboardSettingChoiceProviders))]
public class DashboardSettingChoiceProvidersTest
{
    private static readonly DashboardPanelSetting WindowSetting = DashboardPanelSetting.Choice("windowDays", "90", ["30", "90", "365"]);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static IReadOnlyList<DashboardSettingOption> Options(params (string Value, string Label)[] options) =>
        options.Select(o => new DashboardSettingOption(o.Value, o.Label)).ToList();

    private static RiskIndexReferenceIndicatorsDto Cri(int connection, string? name) =>
        new(RiskIndexPublicationState.Shadow,
            [new RiskIndexReferenceIndicatorDto(RiskIndexReferenceIndicatorKeys.V1Cri, 42, 100, "medium", null, false, connection, name,
                null, [])]);

    private static RiskIndexNodeRowDto Row(string key, string label) =>
        new(new RiskIndexNodeRef(key, label, "unit"), 40, "b1", RiskIndexDisplayState.Point, RiskIndexProvenance.Official,
            null, 0.9, 10, 0, false, "g", null, null, null);

    private static IServiceProvider Container(IRiskIndexService? index)
    {
        var services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(IRiskIndexService)).Returns(index);
        return services;
    }

    // --- Compose ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestEachSettingGoesToTheProviderOfItsKindAndAClosedListAsksNeither()
    {
        var asked = new List<string>();
        DashboardSettingChoices nodes = (setting, _) => { asked.Add("nodes:" + setting.Key); return Task.FromResult(Options(("org", "Organization"))); };
        DashboardSettingChoices connections = (setting, _) => { asked.Add("connections:" + setting.Key); return Task.FromResult(Options(("7", "Connection A"))); };
        var choices = DashboardSettingChoiceProviders.Compose(nodes, connections);

        var node = await choices(DashboardPanelSetting.Node, Token);
        var connection = await choices(DashboardPanelSetting.Connection, Token);
        var closed = await choices(WindowSetting, Token);

        Assert.Equal(["org"], node.Select(o => o.Value));
        Assert.Equal(["7"], connection.Select(o => o.Value));
        Assert.Empty(closed);
        Assert.Equal(["nodes:node", "connections:connection"], asked);
    }

    [Fact]
    public async Task TestTheCallersTokenReachesTheProvider()
    {
        using var cts = new CancellationTokenSource();
        CancellationToken seen = default;
        DashboardSettingChoices nodes = (_, ct) => { seen = ct; return Task.FromResult(Options()); };
        var choices = DashboardSettingChoiceProviders.Compose(nodes, (_, _) => Task.FromResult(Options()));

        await choices(DashboardPanelSetting.Node, cts.Token);

        Assert.Equal(cts.Token, seen);
    }

    [Fact]
    public void TestComposeRefusesANullProvider()
    {
        DashboardSettingChoices any = (_, _) => Task.FromResult(Options());
        Assert.Throws<ArgumentNullException>(() => DashboardSettingChoiceProviders.Compose(null!, any));
        Assert.Throws<ArgumentNullException>(() => DashboardSettingChoiceProviders.Compose(any, null!));
    }

    // --- For: the provider over the container ----------------------------------------------------------------------------

    [Fact]
    public async Task TestAConnectionSettingOffersTheVisionOneConnectionsAndNamesAnUnnamedOneByItsId()
    {
        var index = Substitute.For<IRiskIndexService>();
        index.GetIndicatorsAsync(null, null, Arg.Any<CancellationToken>()).Returns(Cri(5, " "));
        var choices = DashboardSettingChoiceProviders.For(Container(index), RiskIndexTestText.English);

        var options = await choices(DashboardPanelSetting.Connection, Token);

        Assert.Equal([("5", "Connection 5")], options.Select(o => (o.Value, o.Label)));
    }

    [Fact]
    public async Task TestANodeSettingOffersTheOrganizationAndItsUnits()
    {
        var index = Substitute.For<IRiskIndexService>();
        index.GetNodesAsync(null, RiskIndexDimension.Unit, null, null, Arg.Any<CancellationToken>())
            .Returns(new RiskIndexNodeChildrenDto(new RiskIndexNodeRef("org", "Organization A", "organization"),
                RiskIndexDimension.Unit, [], [Row("e:1", "Unit A")], 0));
        var choices = DashboardSettingChoiceProviders.For(Container(index), RiskIndexTestText.English);

        var options = await choices(DashboardPanelSetting.Node, Token);

        Assert.Equal(["org", "e:1"], options.Select(o => o.Value));
        await index.DidNotReceiveWithAnyArgs().GetIndicatorsAsync(default, default, default);
    }

    [Fact]
    public async Task TestAClosedListNeverResolvesTheIndexService()
    {
        var services = Container(null);
        var choices = DashboardSettingChoiceProviders.For(services, RiskIndexTestText.English);

        Assert.Empty(await choices(WindowSetting, Token));

        services.DidNotReceiveWithAnyArgs().GetService(default!);
    }

    [Fact]
    public async Task TestAContainerWithoutTheIndexServiceFailsWhenAConnectionIsAsked()
    {
        var choices = DashboardSettingChoiceProviders.For(Container(null), RiskIndexTestText.English);

        await Assert.ThrowsAsync<InvalidOperationException>(() => choices(DashboardPanelSetting.Connection, Token));
    }

    [Fact]
    public void TestForRefusesANullArgument()
    {
        Assert.Throws<ArgumentNullException>(() => DashboardSettingChoiceProviders.For(null!, RiskIndexTestText.English));
        Assert.Throws<ArgumentNullException>(() => DashboardSettingChoiceProviders.For(Container(null), null!));
    }

    // --- DashboardVendorConnectionChoices --------------------------------------------------------------------------------

    private static DashboardVendorConnectionChoices Choices(IRiskIndexService index, Action? onResolve = null) =>
        new(() => { onResolve?.Invoke(); return index; }, id => "Connection " + id);

    [Fact]
    public async Task TestOnlyAConnectionSettingAsksTheService()
    {
        var resolved = 0;
        var choices = Choices(Substitute.For<IRiskIndexService>(), () => resolved++);

        Assert.Empty(await choices.ForAsync(DashboardPanelSetting.Node, Token));
        Assert.Empty(await choices.ForAsync(WindowSetting, Token));

        Assert.Equal(0, resolved);
    }

    [Fact]
    public async Task TestTheConnectionsAreReadOncePerDashboard()
    {
        var index = Substitute.For<IRiskIndexService>();
        index.GetIndicatorsAsync(null, null, Arg.Any<CancellationToken>()).Returns(Cri(3, "Connection A"));
        var choices = Choices(index);

        var first = await choices.ForAsync(DashboardPanelSetting.Connection, Token);
        var second = await choices.ForAsync(DashboardPanelSetting.Connection, Token);

        Assert.Equal([("3", "Connection A")], first.Select(o => (o.Value, o.Label)));
        Assert.Equal(first, second);
        await index.Received(1).GetIndicatorsAsync(null, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TestAFailedReadIsNotKeptSoTheNextCustomiseSessionAsksAgain()
    {
        var index = Substitute.For<IRiskIndexService>();
        index.GetIndicatorsAsync(null, null, Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromException<RiskIndexReferenceIndicatorsDto>(new InvalidOperationException("boom")),
                _ => Task.FromResult(Cri(3, "Connection A")));
        var choices = Choices(index);

        await Assert.ThrowsAsync<InvalidOperationException>(() => choices.ForAsync(DashboardPanelSetting.Connection, Token));
        var retry = await choices.ForAsync(DashboardPanelSetting.Connection, Token);

        Assert.Equal(["3"], retry.Select(o => o.Value));
        await index.Received(2).GetIndicatorsAsync(null, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TestACallerThatStopsWaitingDoesNotCancelTheReadAnotherEditBarWaitsFor()
    {
        var gate = new TaskCompletionSource<RiskIndexReferenceIndicatorsDto>();
        var index = Substitute.For<IRiskIndexService>();
        CancellationToken readToken = default;
        index.GetIndicatorsAsync(null, null, Arg.Any<CancellationToken>()).Returns(call =>
        {
            readToken = call.ArgAt<CancellationToken>(2);
            return gate.Task;
        });
        var choices = Choices(index);
        using var closed = new CancellationTokenSource();

        var waiting = choices.ForAsync(DashboardPanelSetting.Connection, closed.Token);
        await closed.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        gate.SetResult(Cri(3, "Connection A"));
        var next = await choices.ForAsync(DashboardPanelSetting.Connection, Token);

        Assert.False(readToken.IsCancellationRequested);
        Assert.Equal(["3"], next.Select(o => o.Value));
        await index.Received(1).GetIndicatorsAsync(null, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TestConnectionChoicesRefuseNullArguments()
    {
        var index = Substitute.For<IRiskIndexService>();
        Assert.Throws<ArgumentNullException>(() => new DashboardVendorConnectionChoices(null!, id => id));
        Assert.Throws<ArgumentNullException>(() => new DashboardVendorConnectionChoices(() => index, null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => Choices(index).ForAsync(null!, Token));
    }
}
