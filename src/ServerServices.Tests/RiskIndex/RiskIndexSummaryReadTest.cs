using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Model.RiskIndex;
using ServerServices.RiskIndex;
using ServerServices.RiskIndex.Engine;
using ServerServices.RiskIndex.Read;
using Xunit;

namespace ServerServices.Tests.RiskIndex;

/// <summary>
/// M71 (S61 §5.5, §10; T451): <c>GetSummaryAsync</c> over a real snapshot of the Unit X organization is a composition with
/// no rule of its own — equal, part by part, to the overview, the 90-day trend and the tab overviews of the same node and
/// day; refused in shadow to a viewer (it is not on the exemption list); refused at the organization without global scope;
/// the default node of a single-claim caller; no sparkline for a partial view; and the same redaction as the overview.
/// </summary>
[TestSubject(typeof(RiskIndexReadService))]
public class RiskIndexSummaryReadTest : RiskIndexSeedTestBase
{
    private static readonly DateOnly D = DateOnly.FromDateTime(Now);
    private static readonly DateTime Pilot = new(2026, 9, 1, 5, 0, 0, DateTimeKind.Utc);
    private static readonly int[] UnitXMembers = [UnitX, Lab, Enrolment, Portal];

    private IRiskIndexReadService Service => GetService<IRiskIndexReadService>();

    public RiskIndexSummaryReadTest()
    {
        SeedUnscoped(ctx => ctx.RiskIndexProfiles.Add(new RiskIndexProfile
        {
            Id = 1, Version = 1, Name = "Pilot", Mode = RiskIndexMode.Interim, Status = RiskIndexProfileStatus.Active,
            Parameters = RiskIndexParametersJson.Serialize(new RiskIndexParameters()), Justification = "pilot",
            SubmittedAt = Pilot.AddDays(-7), ApprovedAt = Pilot.AddDays(-1), CommitteeDecisionRef = "REF-1",
            EffectiveFrom = Pilot, CreatedAt = Pilot.AddDays(-10)
        }));
        var outcome = GetService<IRiskIndexSnapshotService>().RunAsync(Now).GetAwaiter().GetResult();
        Assert.Equal(RiskIndexSnapshotResult.Written, outcome.Result);
    }

    private static RiskIndexCaller Committee() =>
        new(1, false, new HashSet<string>(new[] { RiskIndexPermissions.View, RiskIndexPermissions.Approve }
            .Concat(RiskIndexModulePermissions.All)));

    private static RiskIndexCaller Caller(params string[] permissions) =>
        new(2, false, new HashSet<string>(permissions.Append(RiskIndexPermissions.View)));

    private static readonly RiskIndexCaller Admin = new(3, true, new HashSet<string>());

    private void Publish() =>
        SeedUnscoped(ctx => ctx.Settings.Add(new Setting { Name = RiskIndexSettingKeys.Publication, Value = "published" }));

    private static string Json(object? value) => JsonSerializer.Serialize(value);

    private static string Key(int entity) => RiskIndexNodeKey.ForEntity(entity).ToString();

    [Fact]
    public async Task TestTheSummaryIsTheOverviewTrendAndTabsOfOneNodeAndDay()
    {
        var summary = await Service.GetSummaryAsync(RiskIndexNodeKey.Organization, null, Committee());
        var overview = await Service.GetOverviewAsync(RiskIndexNodeKey.Organization, null, Committee());
        var trend = await Service.GetTrendAsync(RiskIndexNodeKey.Organization, 90, RiskIndexCategory.Icr, D, Committee());

        Assert.Equal((overview.Node.Key, D, overview.Provenance), (summary.Node.Key, summary.SnapshotDate, summary.Provenance));
        Assert.NotNull(summary.Headline);
        Assert.Equal(Json(overview.Headline), Json(summary.Headline));
        Assert.Equal(Json(overview.Categories), Json(summary.Categories));
        Assert.Equal(Json(overview.Bands), Json(summary.Bands));
        Assert.Equal(Json(overview.Quality), Json(summary.Quality));
        Assert.Equal(Json(trend.Points.Select(p => p with { TopMovers = [] })), Json(summary.Sparkline));
        Assert.Contains(summary.Sparkline, p => p.Date == D && !p.IsGap);

        Assert.Equal(RiskIndexTabMap.All, summary.AssetClasses.Select(c => c.TabGroup));
        foreach (var band in summary.AssetClasses)
        {
            var tab = await Service.GetOverviewAsync(RiskIndexNodeKey.Org.WithTabGroup(band.TabGroup).ToString(), D, Committee());
            Assert.Equal(tab.ObjectCount, band.VisibleObjects);
            Assert.Equal(tab.ObjectCount == 0 ? null : tab.Headline?.Displayed, band.Displayed);
            Assert.Equal(tab.ObjectCount == 0 ? null : tab.Headline?.BandKey, band.BandKey);
        }

        var devices = summary.AssetClasses.Single(c => c.TabGroup == RiskIndexTabGroup.Devices);
        Assert.Equal(RiskIndexCategoryState.Available, devices.State);
        Assert.NotNull(devices.Displayed);
        Assert.Contains(summary.AssetClasses, c => c is { State: RiskIndexCategoryState.NotApplicable, VisibleObjects: 0, Displayed: null });
    }

    [Fact]
    public async Task TestATabNodeHasOnlyItsOwnBand()
    {
        var node = RiskIndexNodeKey.ForEntity(UnitX).WithTabGroup(RiskIndexTabGroup.Devices).ToString();

        var summary = await Service.GetSummaryAsync(node, null, Committee());

        var band = Assert.Single(summary.AssetClasses);
        Assert.Equal((RiskIndexTabGroup.Devices, summary.Headline!.Displayed), (band.TabGroup, band.Displayed));
    }

    /// <summary>The summary is a value of the index: unlike the indicators, it is not on the shadow rule's exemption list.</summary>
    [Fact]
    public async Task TestInShadowTheSummaryIsTheCommitteesAndAdministratorsAlone()
    {
        var viewer = Caller(RiskIndexModulePermissions.RiskManagement);

        var refusal = await Assert.ThrowsAsync<RiskIndexException>(() => Service.GetSummaryAsync(null, null, viewer));

        Assert.Equal((403, RiskIndexErrors.InShadow), (refusal.Status, refusal.Code));
        Assert.NotNull((await Service.GetSummaryAsync(null, null, Admin)).Headline);
        Publish();
        Assert.NotNull((await Service.GetSummaryAsync(null, null, viewer)).Headline);
    }

    [Fact]
    public async Task TestTheOrganizationsSummaryNeedsGlobalScope()
    {
        ScopeTo(UnitXMembers);

        var named = await Assert.ThrowsAsync<RiskIndexException>(() =>
            Service.GetSummaryAsync(RiskIndexNodeKey.Organization, null, Committee()));
        // Four claims name no single entity: the default is the organization, which the scope then refuses.
        var byDefault = await Assert.ThrowsAsync<RiskIndexException>(() => Service.GetSummaryAsync(null, null, Committee()));

        Assert.Equal((403, RiskIndexErrors.OrgRequiresGlobalScope), (named.Status, named.Code));
        Assert.Equal((403, RiskIndexErrors.OrgRequiresGlobalScope), (byDefault.Status, byDefault.Code));
        Assert.Equal(RiskIndexProvenance.Official, (await Service.GetSummaryAsync(Key(UnitX), null, Committee())).Provenance);
    }

    [Fact]
    public async Task TestASingleClaimIsTheDefaultNodeAndItsPartialViewHasNoSparkline()
    {
        ScopeTo(UnitX);

        var summary = await Service.GetSummaryAsync(null, null, Committee());

        Assert.Equal((Key(UnitX), RiskIndexProvenance.PartialRestricted), (summary.Node.Key, summary.Provenance));
        Assert.Empty(summary.Sparkline);
        Assert.Equal(RiskIndexTabMap.All.Length, summary.AssetClasses.Count);
    }

    [Fact]
    public async Task TestTheScopeRootIsNotASummaryNode()
    {
        var refusal = await Assert.ThrowsAsync<RiskIndexException>(() =>
            Service.GetSummaryAsync(RiskIndexNodeKey.Scope, null, Committee()));

        Assert.Equal((400, RiskIndexErrors.InvalidNode), (refusal.Status, refusal.Code));
    }

    [Fact]
    public async Task TestTheSummaryRedactsAsTheOverviewDoesAndCarriesNoTopMovers()
    {
        Publish();
        var reader = Caller(RiskIndexModulePermissions.Hosts);

        var summary = await Service.GetSummaryAsync(RiskIndexNodeKey.Organization, null, reader);
        var overview = await Service.GetOverviewAsync(RiskIndexNodeKey.Organization, null, reader);

        Assert.Equal(Json(overview.Headline), Json(summary.Headline));
        Assert.Equal(Json(overview.Categories), Json(summary.Categories));
        Assert.All(summary.Sparkline, p => Assert.Empty(p.TopMovers));
    }

    [Fact]
    public async Task TestAnUnknownDayIsRefusedAsTheOverviewRefusesIt()
    {
        var summary = await Assert.ThrowsAsync<RiskIndexException>(() =>
            Service.GetSummaryAsync(RiskIndexNodeKey.Organization, D.AddDays(-400), Committee()));
        var overview = await Assert.ThrowsAsync<RiskIndexException>(() =>
            Service.GetOverviewAsync(RiskIndexNodeKey.Organization, D.AddDays(-400), Committee()));

        Assert.Equal((overview.Status, overview.Code), (summary.Status, summary.Code));
    }
}
