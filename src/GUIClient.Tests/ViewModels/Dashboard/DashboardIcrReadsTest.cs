using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Enums;
using GUIClient.Models.Dashboard;
using GUIClient.Tools.Dashboard;
using GUIClient.Tools.RiskIndex;
using GUIClient.ViewModels.Dashboard.RiskIndex;
using JetBrains.Annotations;
using Model.Exceptions;
using Model.RiskIndex;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;
using C = GUIClient.Tools.Dashboard.DashboardPanelCatalog;

namespace GUIClient.Tests.ViewModels.Dashboard;

/// <summary>
/// T457 (S61 §6.3, §6.4, §6.6, §6.7): the ICR panels read the node's summary once per tick through the dashboard cache,
/// pin their own read to the node and day it answered, and turn "nothing to show" refusals into the empty state.
/// </summary>
[TestSubject(typeof(DashboardIcrReads))]
public class DashboardIcrReadsTest : IDisposable
{
    private static readonly DateOnly Day = new(2026, 11, 30);
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly DashboardReadCache _cache = new();
    private readonly IRiskIndexService _index = Substitute.For<IRiskIndexService>();

    public void Dispose() => _cache.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private DashboardPanelLoad Load(string type, params (string Key, string Value)[] settings)
    {
        var descriptor = C.Find(type)!;
        var values = new Dictionary<string, string>();
        foreach (var (key, value) in settings) values[key] = value;
        return new DashboardPanelLoad(new DashboardPanel("p-" + type, type, descriptor.DefaultSize, values), descriptor, Now, _cache);
    }

    private static RiskIndexCategoryDto Category(RiskIndexCategory category, RiskIndexCategoryState state) =>
        new(category, state, state == RiskIndexCategoryState.Available ? 40 : null, state == RiskIndexCategoryState.Available ? 40 : null,
            "b1", 0.2, 0.2, 8, null, 0.9, 0.9, null, null, null, []);

    private static RiskIndexSummaryDto Summary(string node = "org", RiskIndexProvenance provenance = RiskIndexProvenance.Official,
        params RiskIndexCategoryDto[] categories) =>
        new(new RiskIndexNodeRef(node, "Organization A", "organization"), Day, provenance,
            new RiskIndexHeadlineDto(42, 42, null, "b1", 1, RiskIndexDisplayState.Point, null, null, false, null, [], false, null),
            categories.Length > 0 ? categories : [Category(RiskIndexCategory.Exp, RiskIndexCategoryState.Available)],
            [new RiskIndexClassBandDto(RiskIndexTabGroup.Devices, 40, "b1", RiskIndexCategoryState.Available, 12)], [],
            [new RiskIndexBandDto("b0", "Baixo", "Low", 0, 1, 0), new RiskIndexBandDto("b1", "Alto", "High", 1, 5, 40)],
            new RiskIndexQualitySummaryDto(0.9, 0.9, 0.9, "good", []));

    private void SummaryIs(RiskIndexSummaryDto summary) =>
        _index.GetSummaryAsync(Arg.Any<string?>(), Arg.Any<DateOnly?>(), Arg.Any<CancellationToken>()).Returns(summary);

    private static RiskIndexTrendDto Trend(int points) =>
        new(new RiskIndexNodeRef("org", "Organization A", "organization"), 90, RiskIndexCategory.Icr,
            points == 0
                ? []
                : [new RiskIndexTrendPointDto(Day, 42, 42, null, null, RiskIndexDisplayState.Point, null, null, [], false, false, null, [])],
            [], [], [], [], [], null, null);

    private static InvalidHttpRequestException Refusal(HttpStatusCode status, string code) =>
        new("refused", "/RiskIndex/Summary", "GET") { StatusCode = status, ErrorCode = code };

    [Fact]
    public async Task TestEveryIndexPanelOfATickReadsTheSummaryOnce()
    {
        SummaryIs(Summary());
        _index.GetTopRisksAsync(Arg.Any<string?>(), Arg.Any<DateOnly?>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new RiskIndexTopRisksDto(new RiskIndexNodeRef("org", "Organization A", "organization"), Day, false,
                "interim", 0, []));

        await DashboardIcrReads.SummaryPanelAsync(Load(C.IcrHeadline, ("node", "org")), _index, _ => true, Token);
        await DashboardIcrReads.SummaryPanelAsync(Load(C.IcrCategories, ("node", "org")), _index, _ => true, Token);
        await DashboardIcrReads.TopRisksAsync(Load(C.IcrTopRisks, ("node", "org")), _index, Token);

        await _index.Received(1).GetSummaryAsync("org", null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TestThePanelsOwnReadIsPinnedToTheNodeAndDayTheSummaryAnswered()
    {
        // No node configured: the server's default answers "e:7", and the trend reads that node on that day.
        SummaryIs(Summary("e:7"));
        _index.GetTrendAsync(Arg.Any<string?>(), Arg.Any<int>(), Arg.Any<RiskIndexCategory>(), Arg.Any<DateOnly?>(),
            Arg.Any<CancellationToken>()).Returns(Trend(1));

        var read = await DashboardIcrReads.TrendAsync(Load(C.IcrTrend), _index, Token);

        await _index.Received(1).GetSummaryAsync(null, null, Arg.Any<CancellationToken>());
        await _index.Received(1).GetTrendAsync("e:7", 90, RiskIndexCategory.Icr, Day, Arg.Any<CancellationToken>());
        Assert.NotNull(read.Value);
        Assert.True(read.Data.HasData);
        Assert.Equal(Day, read.Data.SnapshotDate);
        Assert.Equal(Now, read.Data.AsOf);
    }

    [Fact]
    public async Task TestAPartialViewHasNoTrendAndReadsNone()
    {
        SummaryIs(Summary(provenance: RiskIndexProvenance.PartialRestricted));

        var read = await DashboardIcrReads.TrendAsync(Load(C.IcrTrend, ("node", "org")), _index, Token);

        await _index.DidNotReceiveWithAnyArgs().GetTrendAsync(default, default, default, default, default);
        Assert.Null(read.Value);
        Assert.False(read.Data.HasData);
        Assert.True(read.Data.IsPartial);
        Assert.Equal("RiskApi_trend_unavailable_partialMSG", read.Data.EmptyReasonKey);
    }

    [Fact]
    public async Task TestATrendWithoutPointsIsEmptyWithTheModulesText()
    {
        SummaryIs(Summary());
        _index.GetTrendAsync(Arg.Any<string?>(), Arg.Any<int>(), Arg.Any<RiskIndexCategory>(), Arg.Any<DateOnly?>(),
            Arg.Any<CancellationToken>()).Returns(Trend(0));

        var read = await DashboardIcrReads.TrendAsync(Load(C.IcrTrend, ("node", "org")), _index, Token);

        Assert.False(read.Data.HasData);
        Assert.Equal("RiskTrendNoPoints", read.Data.EmptyReasonKey);
    }

    [Fact]
    public async Task TestAYearOnADerivedNodeFallsBackToTheDefaultWindow()
    {
        SummaryIs(Summary(provenance: RiskIndexProvenance.OfficialDerived));
        _index.GetTrendAsync(Arg.Any<string?>(), Arg.Any<int>(), Arg.Any<RiskIndexCategory>(), Arg.Any<DateOnly?>(),
            Arg.Any<CancellationToken>()).Returns(Trend(1));

        await DashboardIcrReads.TrendAsync(Load(C.IcrTrend, ("node", "org"), ("windowDays", "365")), _index, Token);

        await _index.Received(1).GetTrendAsync("org", 90, RiskIndexCategory.Icr, Day, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("exp", RiskIndexCategory.Exp)]
    [InlineData("ter", RiskIndexCategory.Icr)]
    [InlineData("icr", RiskIndexCategory.Icr)]
    public async Task TestASeriesTheNodeDoesNotOfferReadsTheIcr(string configured, RiskIndexCategory expected)
    {
        SummaryIs(Summary("org", RiskIndexProvenance.Official, Category(RiskIndexCategory.Exp, RiskIndexCategoryState.Available),
            Category(RiskIndexCategory.Ter, RiskIndexCategoryState.Disabled)));
        _index.GetTrendAsync(Arg.Any<string?>(), Arg.Any<int>(), Arg.Any<RiskIndexCategory>(), Arg.Any<DateOnly?>(),
            Arg.Any<CancellationToken>()).Returns(Trend(1));

        await DashboardIcrReads.TrendAsync(Load(C.IcrTrend, ("node", "org"), ("series", configured)), _index, Token);

        await _index.Received(1).GetTrendAsync("org", 90, expected, Day, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TestEveryClassReadsTheNodeAndAClassReadsTheIntersection()
    {
        SummaryIs(Summary());
        var months = new RiskIndexMonthlySummaryDto(null, [RiskIndexCategory.Exp],
            [new RiskIndexMonthDto("2026-11", false, false, new Dictionary<RiskIndexCategory, double?> { [RiskIndexCategory.Exp] = 40 })],
            RiskIndexProvenance.Official);
        _index.GetMonthlySummaryAsync(Arg.Any<string?>(), Arg.Any<RiskIndexTabGroup?>(), Arg.Any<int>(), Arg.Any<DateOnly?>(),
            Arg.Any<CancellationToken>()).Returns(months);

        var all = await DashboardIcrReads.MonthlyAsync(Load(C.IcrMonthly, ("node", "org")), _index, Token);
        await DashboardIcrReads.MonthlyAsync(Load(C.IcrMonthly, ("node", "org"), ("class", "identities")), _index, Token);

        await _index.Received(1).GetMonthlySummaryAsync("org", null, 6, Day, Arg.Any<CancellationToken>());
        await _index.Received(1).GetMonthlySummaryAsync("org", RiskIndexTabGroup.Identities, 6, Day, Arg.Any<CancellationToken>());
        Assert.True(all.Data.HasData);
    }

    [Fact]
    public async Task TestAMonthlySummaryWithoutAValueIsEmpty()
    {
        SummaryIs(Summary());
        _index.GetMonthlySummaryAsync(Arg.Any<string?>(), Arg.Any<RiskIndexTabGroup?>(), Arg.Any<int>(), Arg.Any<DateOnly?>(),
                Arg.Any<CancellationToken>())
            .Returns(new RiskIndexMonthlySummaryDto(null, [RiskIndexCategory.Exp],
                [new RiskIndexMonthDto("2026-11", false, false, new Dictionary<RiskIndexCategory, double?> { [RiskIndexCategory.Exp] = null })],
                RiskIndexProvenance.Official));

        var read = await DashboardIcrReads.MonthlyAsync(Load(C.IcrMonthly, ("node", "org")), _index, Token);

        Assert.Null(read.Value);
        Assert.Equal("RiskMonthlyEmpty", read.Data.EmptyReasonKey);
    }

    [Fact]
    public async Task TestRiskFactorsReadOneClassAndNoFactorIsEmpty()
    {
        SummaryIs(Summary());
        _index.GetRiskFactorsAsync(Arg.Any<string?>(), Arg.Any<RiskIndexTabGroup?>(), Arg.Any<DateOnly?>(), Arg.Any<CancellationToken>())
            .Returns(Array.Empty<RiskIndexRiskFactorDto>());

        var read = await DashboardIcrReads.RiskFactorsAsync(Load(C.IcrRiskFactors, ("node", "org")), _index, Token);

        await _index.Received(1).GetRiskFactorsAsync("org", RiskIndexTabGroup.Devices, Day, Arg.Any<CancellationToken>());
        Assert.False(read.Data.HasData);
        Assert.Equal("RiskFactorsNone", read.Data.EmptyReasonKey);
    }

    [Fact]
    public async Task TestTheInventoryReadsTheConfiguredClass()
    {
        SummaryIs(Summary());
        _index.GetInventoryAsync(Arg.Any<string?>(), Arg.Any<RiskIndexTabGroup?>(), Arg.Any<DateOnly?>(), Arg.Any<CancellationToken>())
            .Returns(new RiskIndexInventoryDto(RiskIndexTabGroup.Clouds, 3, "exp", [], new RiskIndexStateCountsDto(3, 0, 0, 0),
                new Dictionary<string, int>()));

        var read = await DashboardIcrReads.InventoryAsync(Load(C.IcrInventory, ("node", "org"), ("class", "clouds")), _index, Token);

        await _index.Received(1).GetInventoryAsync("org", RiskIndexTabGroup.Clouds, Day, Arg.Any<CancellationToken>());
        Assert.True(read.Data.HasData);
    }

    [Fact]
    public async Task TestTheTopRisksReadTheModulesLimit()
    {
        SummaryIs(Summary());
        _index.GetTopRisksAsync(Arg.Any<string?>(), Arg.Any<DateOnly?>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new RiskIndexTopRisksDto(new RiskIndexNodeRef("org", "Organization A", "organization"), Day, false,
                "interim", 0, []));

        var read = await DashboardIcrReads.TopRisksAsync(Load(C.IcrTopRisks, ("node", "org")), _index, Token);

        await _index.Received(1).GetTopRisksAsync("org", Day, DashboardIcrReads.TopRisksLimit, Arg.Any<CancellationToken>());
        Assert.True(read.Data.HasData);
    }

    [Theory]
    [InlineData(RiskIndexProvenance.PartialRestricted, true, false)]
    [InlineData(RiskIndexProvenance.UnofficialPreview, false, true)]
    [InlineData(RiskIndexProvenance.Official, false, false)]
    public async Task TestPartialAndNotOfficialQualifyTheDataShown(RiskIndexProvenance provenance, bool partial, bool unofficial)
    {
        SummaryIs(Summary(provenance: provenance));

        var read = await DashboardIcrReads.SummaryPanelAsync(Load(C.IcrHeadline, ("node", "org")), _index, _ => true, Token);

        Assert.True(read.Data.HasData);
        Assert.Equal(partial, read.Data.IsPartial);
        Assert.Equal(unofficial, read.Data.IsUnofficial);
    }

    [Theory]
    [InlineData(RiskApiCodes.NoSnapshot)]
    [InlineData(RiskApiCodes.SnapshotMembershipMissing)]
    [InlineData(RiskApiCodes.WindowRequiresPrecomputedNode)]
    public async Task TestANothingToShowRefusalIsTheEmptyStateWithTheModulesText(string code)
    {
        _index.GetSummaryAsync(Arg.Any<string?>(), Arg.Any<DateOnly?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(Refusal(HttpStatusCode.NotFound, code));

        var read = await DashboardIcrReads.SummaryPanelAsync(Load(C.IcrHeadline, ("node", "org")), _index, _ => true, Token);

        Assert.False(read.Data.HasData);
        Assert.Equal("RiskApi_" + code + "MSG", read.Data.EmptyReasonKey);
    }

    [Fact]
    public async Task TestAScopeWithNoSingleDefaultAsksForAUnitOnlyWhenThePanelNamesNone()
    {
        _index.GetSummaryAsync(Arg.Any<string?>(), Arg.Any<DateOnly?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(Refusal(HttpStatusCode.Forbidden, RiskApiCodes.OrgRequiresGlobalScope));

        var unnamed = await DashboardIcrReads.SummaryPanelAsync(Load(C.IcrHeadline), _index, _ => true, Token);

        Assert.Equal(DashboardIcrReads.ChooseNodeKey, unnamed.Data.EmptyReasonKey);
        // A panel that names the organization was saved by someone who saw it: now it is the host's "no access".
        var named = await Assert.ThrowsAsync<InvalidHttpRequestException>(() =>
            DashboardIcrReads.SummaryPanelAsync(Load(C.IcrHeadline, ("node", "org")), _index, _ => true, Token));
        Assert.Equal(DashboardFailureKind.NoAccess, DashboardPanelFailures.Classify(named));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, RiskApiCodes.InShadow, DashboardFailureKind.Shadow)]
    [InlineData(HttpStatusCode.NotFound, RiskApiCodes.NodeNotFound, DashboardFailureKind.NoAccess)]
    [InlineData(HttpStatusCode.ServiceUnavailable, RiskApiCodes.DerivedBusy, DashboardFailureKind.Error)]
    public async Task TestShadowAVanishedNodeAndFailuresAreTheHostsToClassify(HttpStatusCode status, string code,
        DashboardFailureKind expected)
    {
        _index.GetSummaryAsync(Arg.Any<string?>(), Arg.Any<DateOnly?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(Refusal(status, code));

        var failure = await Assert.ThrowsAsync<InvalidHttpRequestException>(() =>
            DashboardIcrReads.SummaryPanelAsync(Load(C.IcrHeadline, ("node", "e:9")), _index, _ => true, Token));

        Assert.Equal(expected, DashboardPanelFailures.Classify(failure));
    }

    [Fact]
    public async Task TestASummaryWithoutTheConceptIsEmpty()
    {
        SummaryIs(Summary() with { Headline = null });

        var read = await DashboardIcrReads.SummaryPanelAsync(Load(C.IcrHeadline, ("node", "org")), _index,
            s => s.Headline is not null, Token);

        Assert.Null(read.Value);
        Assert.False(read.Data.HasData);
        Assert.Equal(Day, read.Data.SnapshotDate);
    }
}
