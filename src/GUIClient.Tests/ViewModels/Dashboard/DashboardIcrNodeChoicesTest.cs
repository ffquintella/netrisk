using System;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Enums;
using GUIClient.Tools.Dashboard;
using GUIClient.Tools.RiskIndex;
using GUIClient.ViewModels.Dashboard.RiskIndex;
using JetBrains.Annotations;
using Model.Exceptions;
using Model.RiskIndex;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace GUIClient.Tests.ViewModels.Dashboard;

/// <summary>T457 (S61 §6.4): the nodes an index panel's <c>node</c> setting offers, per scope, read once per dashboard.</summary>
[TestSubject(typeof(DashboardIcrNodeChoices))]
public class DashboardIcrNodeChoicesTest
{
    private static readonly NodeLabels Labels = new("Organization", "My scope", "Unassigned");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static RiskIndexNodeRowDto Row(string key, string label) =>
        new(new RiskIndexNodeRef(key, label, "unit"), 40, "b1", RiskIndexDisplayState.Point, RiskIndexProvenance.Official,
            null, 0.9, 10, 0, false, "g", null, null, null);

    private static RiskIndexNodeChildrenDto Children(string parent, params RiskIndexNodeRowDto[] rows) =>
        new(new RiskIndexNodeRef(parent, parent, "organization"), RiskIndexDimension.Unit, [], rows, 0);

    [Fact]
    public async Task TestGlobalScopeOffersTheOrganizationAndItsUnits()
    {
        var index = Substitute.For<IRiskIndexService>();
        index.GetNodesAsync(null, RiskIndexDimension.Unit, null, null, Arg.Any<CancellationToken>())
            .Returns(Children("org", Row("e:1", "Unit A"), Row("e:2", "Unit B")));

        var choices = await DashboardIcrNodeChoices.ReadAsync(index, Labels, Token);

        Assert.Equal(["org", "e:1", "e:2"], choices.Select(c => c.Value));
        Assert.Equal(["Organization", "Unit A", "Unit B"], choices.Select(c => c.Label));
    }

    [Fact]
    public async Task TestAScopedUserIsOfferedTheEntitiesOfTheirScope()
    {
        var index = Substitute.For<IRiskIndexService>();
        index.GetNodesAsync(null, RiskIndexDimension.Unit, null, null, Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidHttpRequestException("refused", "/RiskIndex/Nodes", "GET")
                { StatusCode = HttpStatusCode.Forbidden, ErrorCode = RiskApiCodes.OrgRequiresGlobalScope });
        index.GetNodesAsync("scope", RiskIndexDimension.Unit, null, null, Arg.Any<CancellationToken>())
            .Returns(Children("scope", Row("e:5", "Unit E")));

        var choices = await DashboardIcrNodeChoices.ReadAsync(index, Labels, Token);

        Assert.Equal(["e:5"], choices.Select(c => c.Value));
    }

    [Fact]
    public async Task TestAnyOtherRefusalIsNotHidden()
    {
        var index = Substitute.For<IRiskIndexService>();
        index.GetNodesAsync(null, RiskIndexDimension.Unit, null, null, Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidHttpRequestException("refused", "/RiskIndex/Nodes", "GET")
                { StatusCode = HttpStatusCode.Forbidden, ErrorCode = RiskApiCodes.InShadow });

        await Assert.ThrowsAsync<InvalidHttpRequestException>(() => DashboardIcrNodeChoices.ReadAsync(index, Labels, Token));
    }

    [Fact]
    public async Task TestTheChoicesAreReadOnceAndAFailureIsNotKept()
    {
        var index = Substitute.For<IRiskIndexService>();
        index.GetNodesAsync(null, RiskIndexDimension.Unit, null, null, Arg.Any<CancellationToken>())
            .Returns(_ => throw new InvalidOperationException("down"), _ => Task.FromResult(Children("org", Row("e:1", "Unit A"))));
        var provider = new DashboardIcrNodeChoices(() => index, Labels);

        await Assert.ThrowsAsync<InvalidOperationException>(() => provider.ForAsync(DashboardPanelSetting.Node, Token));
        var first = await provider.ForAsync(DashboardPanelSetting.Node, Token);
        var second = await provider.ForAsync(DashboardPanelSetting.Node, Token);

        Assert.Same(first, second);
        await index.Received(2).GetNodesAsync(null, RiskIndexDimension.Unit, null, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TestAClosedListSettingOffersNothingAndReadsNothing()
    {
        var index = Substitute.For<IRiskIndexService>();
        var provider = new DashboardIcrNodeChoices(() => index, Labels);

        var choices = await provider.ForAsync(DashboardPanelCatalog.Find(DashboardPanelCatalog.IcrTrend)!.FindSetting("series")!, Token);

        Assert.Empty(choices);
        await index.DidNotReceiveWithAnyArgs().GetNodesAsync(default, default, default, default, default);
    }
}
