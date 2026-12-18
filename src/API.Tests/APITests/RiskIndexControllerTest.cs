using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using API.Controllers;
using API.Tests.Mock;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Model.RiskIndex;
using Xunit;

namespace API.Tests.APITests;

/// <summary>
/// M53, T249 (S40 §8.2, §12.3 <c>RiskIndexControllerTest</c>): each read action's success shape, <c>X-Total-Count</c>, and
/// the mapping of every refusal of the read service onto <c>{ error, message }</c> with its status — 503 with
/// <c>Retry-After</c> for the derived-computation budget.
/// </summary>
[TestSubject(typeof(RiskIndexController))]
public class RiskIndexControllerTest : BaseControllerTest
{
    private readonly RiskIndexController _controller;

    public RiskIndexControllerTest()
    {
        _controller = _serviceProvider.GetRequiredService<RiskIndexController>();
        _controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
    }

    private static string? Error(IActionResult? result) =>
        JsonDocument.Parse(JsonSerializer.Serialize(((ObjectResult)result!).Value)).RootElement.GetProperty("error").GetString();

    [Fact]
    public async Task TestTheReadsAnswer200()
    {
        Assert.IsType<RiskIndexLatestDto>(Assert.IsType<OkObjectResult>((await _controller.GetLatest()).Result).Value);
        Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<DateOnly>>(
            Assert.IsType<OkObjectResult>((await _controller.GetSnapshotDates()).Result).Value));
        var overview = Assert.IsType<RiskIndexOverviewDto>(Assert.IsType<OkObjectResult>((await _controller.GetOverview("org")).Result).Value);
        Assert.Equal(64, overview.Headline!.Displayed);
        Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<RiskIndexCategoryDto>>(
            Assert.IsType<OkObjectResult>((await _controller.GetCategories()).Result).Value));
        Assert.Equal(30, Assert.IsType<RiskIndexTrendDto>(
            Assert.IsType<OkObjectResult>((await _controller.GetTrend(window: 30)).Result).Value).WindowDays);
        Assert.Equal(RiskIndexDimension.Process, Assert.IsType<RiskIndexNodeChildrenDto>(
            Assert.IsType<OkObjectResult>((await _controller.GetNodes(dimension: RiskIndexDimension.Process)).Result).Value).Dimension);
        Assert.IsType<RiskIndexObjectDetailDto>(Assert.IsType<OkObjectResult>(
            (await _controller.GetObject(RiskIndexObjectKind.Host, "101")).Result).Value);
        Assert.Equal(RiskIndexTabGroup.Devices, Assert.IsType<RiskIndexInventoryDto>(Assert.IsType<OkObjectResult>(
            (await _controller.GetInventory(tab: RiskIndexTabGroup.Devices)).Result).Value).Tab);
        Assert.Equal(-4, Assert.IsType<RiskIndexChangesDto>(Assert.IsType<OkObjectResult>((await _controller.GetChanges()).Result).Value)
            .DeltaDisplayed);
        Assert.IsType<RiskIndexContributionsDto>(Assert.IsType<OkObjectResult>((await _controller.GetContributions()).Result).Value);
        Assert.Equal(3, Assert.IsType<RiskIndexGovernanceIndicatorsDto>(
            Assert.IsType<OkObjectResult>((await _controller.GetGovernanceIndicators()).Result).Value).AcceptancesExpiringSoon);
        Assert.IsType<RiskIndexPublicationDto>(Assert.IsType<OkObjectResult>((await _controller.GetPublication()).Result).Value);
    }

    [Fact]
    public async Task TestTheObjectListCarriesItsTotal()
    {
        var result = await _controller.GetObjects(pageSize: 1);

        Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<RiskIndexObjectRowDto>>(Assert.IsType<OkObjectResult>(result.Result).Value));
        Assert.Equal("37", _controller.Response.Headers["X-Total-Count"].ToString());
    }

    [Theory]
    [InlineData("bad", 400, "invalid_node")]
    [InlineData("shadow", 403, "risk_index_in_shadow")]
    [InlineData("gone", 404, "node_not_found")]
    [InlineData("partial", 409, "trend_unavailable_partial")]
    [InlineData("busy", 503, "derived_computation_busy")]
    public async Task TestEachRefusalKeepsItsStatusAndCode(string node, int status, string code)
    {
        var results = new IActionResult?[]
        {
            (await _controller.GetOverview(node)).Result, (await _controller.GetCategories(node)).Result,
            (await _controller.GetTrend(node)).Result, (await _controller.GetNodes(node)).Result,
            (await _controller.GetObjects(node)).Result, (await _controller.GetInventory(node, RiskIndexTabGroup.Devices)).Result,
            (await _controller.GetChanges(node)).Result, (await _controller.GetContributions(node)).Result,
            (await _controller.GetGovernanceIndicators(node)).Result, (await _controller.GetQuality(node)).Result,
            (await _controller.GetMonthlySummary(node, RiskIndexTabGroup.Devices)).Result,
            (await _controller.GetRiskFactors(node, RiskIndexTabGroup.Devices)).Result,
            (await _controller.GetDimensions(node)).Result,
            (await _controller.GetTopRisks(node)).Result, (await _controller.GetMonetary(node)).Result
        };

        Assert.All(results, r =>
        {
            Assert.Equal(status, ((ObjectResult)r!).StatusCode);
            Assert.Equal(code, Error(r));
        });
        if (status == 503) Assert.Equal("5", _controller.Response.Headers["Retry-After"].ToString());
    }

    /// <summary>
    /// M59, T286 (S40 §5.11): Top Risks answers M43's list in full mode and, in interim mode, 200 with the unavailable state
    /// and its reason — never an error, never an approximation; a limit outside 1–50 is a 400.
    /// </summary>
    [Fact]
    public async Task TestTopRisksAnswersTheListInFullModeAndTheUnavailableStateOtherwise()
    {
        var full = Assert.IsType<RiskIndexTopRisksDto>(Assert.IsType<OkObjectResult>((await _controller.GetTopRisks("full")).Result).Value);
        var interim = Assert.IsType<RiskIndexTopRisksDto>(Assert.IsType<OkObjectResult>((await _controller.GetTopRisks("org")).Result).Value);
        var refused = (await _controller.GetTopRisks("org", limit: 0)).Result;

        Assert.True(full.Available);
        Assert.Equal((1, true), (full.Items[0].Rank, full.Items[0].GateA));
        Assert.Equal([2], full.Items[0].GateAConditions);
        Assert.Equal((false, "requires_full_mode", 0), (interim.Available, interim.UnavailableReasonKey, interim.Items.Count));
        Assert.Equal((400, "invalid_limit"), (((ObjectResult)refused!).StatusCode, Error(refused)));
    }

    /// <summary>M59, T287 (S40 §5.10): the monetary panel answers Σ E[L] with "n of N" and, in full mode, the portfolio tail.</summary>
    [Fact]
    public async Task TestTheMonetaryPanelAnswersTheSumsAndThePortfolioInFullMode()
    {
        var full = Assert.IsType<RiskIndexMonetaryDto>(Assert.IsType<OkObjectResult>((await _controller.GetMonetary("full")).Result).Value);
        var interim = Assert.IsType<RiskIndexMonetaryDto>(Assert.IsType<OkObjectResult>((await _controller.GetMonetary("org")).Result).Value);

        Assert.Equal((3, 41, true), (full.Residual.Quantified, full.Residual.Total, full.Residual.Partial));
        Assert.Equal((2100000d, "within"), (full.Portfolio!.P95, full.Portfolio.GateBStateKey));
        Assert.Null(interim.Portfolio);
        Assert.Equal("requires_full_mode", interim.PortfolioUnavailableKey);
    }

    /// <summary>T253 (S40 §8.2): the two tab reads answer their DTOs, the summary keyed by category and null kept as no value.</summary>
    [Fact]
    public async Task TestTheMonthlySummaryAndTheRiskFactorsAnswer200()
    {
        var summary = Assert.IsType<RiskIndexMonthlySummaryDto>(Assert.IsType<OkObjectResult>(
            (await _controller.GetMonthlySummary("e:7", RiskIndexTabGroup.Devices, 12)).Result).Value);
        var factors = Assert.IsAssignableFrom<IReadOnlyList<RiskIndexRiskFactorDto>>(Assert.IsType<OkObjectResult>(
            (await _controller.GetRiskFactors("e:7", RiskIndexTabGroup.Devices)).Result).Value);

        Assert.Equal((RiskIndexTabGroup?)RiskIndexTabGroup.Devices, summary.Tab);
        Assert.Equal(74.2, summary.Months[0].MeanByCategory[RiskIndexCategory.Exp]);
        Assert.Null(summary.Months[0].MeanByCategory[RiskIndexCategory.Gov]);
        Assert.Equal(("EXP.V", 1204, 18, "factor=EXP.V"), (factors[0].FactorKey, factors[0].Count, factors[0].Points, factors[0].ObjectFilter));
    }

    /// <summary>T254 (S40 §8.2): the values present in a node, each with its node-key term, for the Explore panel's filters.</summary>
    [Fact]
    public async Task TestTheDimensionsAnswer200WithTheirTerms()
    {
        var dimensions = Assert.IsType<RiskIndexDimensionsDto>(Assert.IsType<OkObjectResult>(
            (await _controller.GetDimensions("e:7")).Result).Value);

        Assert.Equal(["c:devices", "c:server"], dimensions.AssetClasses.Select(v => v.Term));
        Assert.Equal(("s:V1-DEV", 7), (dimensions.Sources[0].Term, dimensions.Sources[0].VisibleObjects));
        Assert.Equal("k:5", Assert.Single(dimensions.Criticalities).Term);
        Assert.Equal("a:prod", Assert.Single(dimensions.Environments).Term);
    }

    /// <summary>T256 (S40 §5.12, §8.2): the data quality answers its fractions, stale sources and the counts it cannot measure as null.</summary>
    [Fact]
    public async Task TestTheQualityAnswers200WithItsUnmeasuredCountsAsNull()
    {
        var quality = Assert.IsType<RiskIndexQualityDto>(Assert.IsType<OkObjectResult>(
            (await _controller.GetQuality("org", MockedRiskIndexReadService.Date)).Result).Value);

        Assert.Equal((0.12, true, 0.34), (quality.UnassignedWeightFraction, quality.UnassignedWarning,
            quality.DefaultCriticalityWeightFraction));
        Assert.Equal("V1-DEV", Assert.Single(quality.StaleSources).SourceKey);
        Assert.Equal((7, 18, 5), (quality.PresumedCritical, quality.OrphanApplications!.Value, quality.ResidualAboveInherent));
        Assert.Null(quality.SscPseudoHosts);
        Assert.Null(quality.ExitedWithBadReading);
        Assert.Equal("requires_m40", quality.EvidenceConfidenceStateKey);
    }

    [Fact]
    public async Task TestTheMonthlySummaryAndTheRiskFactorsRefuseTheirOwnArguments()
    {
        Assert.Equal("invalid_months", Error((await _controller.GetMonthlySummary(months: 3)).Result));
        Assert.Equal(400, ((ObjectResult)(await _controller.GetMonthlySummary(months: 3)).Result!).StatusCode);
        Assert.Equal("invalid_tab", Error((await _controller.GetRiskFactors()).Result));
    }

    [Fact]
    public async Task TestAnUnexpectedFailureIsABare500()
    {
        var result = (await _controller.GetOverview("boom")).Result;

        Assert.Equal(StatusCodes.Status500InternalServerError, Assert.IsType<StatusCodeResult>(result).StatusCode);
    }

    [Fact]
    public async Task TestTheRemainingRefusals()
    {
        Assert.Equal("object_not_found", Error((await _controller.GetObject(RiskIndexObjectKind.Host, "404")).Result));
        Assert.Equal("invalid_tab", Error((await _controller.GetInventory()).Result));
        Assert.Equal("no_approved_profile",
            Error((await _controller.SetPublication(new RiskIndexPublicationRequest(RiskIndexPublicationState.Published))).Result));
        Assert.Equal("invalid_state", Error((await _controller.SetPublication(null)).Result));
        Assert.IsType<OkObjectResult>((await _controller.SetPublication(new RiskIndexPublicationRequest(RiskIndexPublicationState.Shadow))).Result);
    }

    // --- T263 (S40 §6.5, §8.2): the Sources tab's reads ---------------------------------------------------------------

    [Fact]
    public async Task TestTheSourcesAnswer200()
    {
        var sources = Assert.IsAssignableFrom<IReadOnlyList<RiskIndexSourceDto>>(
            Assert.IsType<OkObjectResult>((await _controller.GetSources()).Result).Value);

        Assert.Equal((RiskIndexSources.V1Cve, 9004), (Assert.Single(sources).SourceId, sources[0].ObjectCount));
    }

    [Fact]
    public async Task TestTheRunsAnswer200AndAScopedRefusalIs403()
    {
        Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<DAL.Entities.IntegrationSyncLog>>(
            Assert.IsType<OkObjectResult>((await _controller.GetRuns(RiskIndexRunKind.Snapshot, 10)).Result).Value));

        var refused = Assert.IsType<ObjectResult>((await _controller.GetRuns(RiskIndexRunKind.Snapshot, 1)).Result);
        Assert.Equal(StatusCodes.Status403Forbidden, refused.StatusCode);
        Assert.Equal("runs_require_global_scope", Error(refused));
    }

    // --- M71 (S61 §5.1, §5.2, §5.5): the reference indicators, their history and the dashboard summary ---------------

    [Fact]
    public async Task TestTheIndicatorsAnswer200WithThePublicationState()
    {
        var indicators = Assert.IsType<RiskIndexReferenceIndicatorsDto>(
            Assert.IsType<OkObjectResult>((await _controller.GetIndicators("e:7", MockedRiskIndexReadService.Date)).Result).Value);

        Assert.Equal(RiskIndexPublicationState.Shadow, indicators.Publication);
        var cri = Assert.Single(indicators.Indicators);
        Assert.Equal((RiskIndexReferenceIndicatorKeys.V1Cri, 41d, "medium"), (cri.Key, cri.Value!.Value, cri.Level));
        Assert.Equal(RiskIndexReferenceIndicatorKeys.PartExposure, Assert.Single(cri.Parts).Key);
    }

    [Fact]
    public async Task TestTheIndicatorHistoryAnswers200WithItsGapsAndWindow()
    {
        var history = Assert.IsType<RiskIndexReferenceIndicatorHistoryDto>(Assert.IsType<OkObjectResult>(
            (await _controller.GetIndicatorHistory(RiskIndexReferenceIndicatorKeys.V1Cri, "e:7", 30)).Result).Value);

        Assert.Equal((RiskIndexReferenceIndicatorKeys.V1Cri, 30), (history.Key, history.WindowDays));
        Assert.Equal([true, false], history.Points.Select(p => p.IsGap));
        Assert.Null(history.Points[0].Value);
    }

    [Fact]
    public async Task TestTheIndicatorHistoryRefusesItsOwnArgumentsAndAnAmbiguousNode()
    {
        var unknown = (await _controller.GetIndicatorHistory("bad-key")).Result;
        var window = (await _controller.GetIndicatorHistory(RiskIndexReferenceIndicatorKeys.V1Cri, days: 7)).Result;
        var ambiguous = (await _controller.GetIndicatorHistory("ambiguous")).Result;
        var chosen = (await _controller.GetIndicatorHistory("ambiguous", connectionId: 2)).Result;

        Assert.Equal((400, "invalid_indicator"), (((ObjectResult)unknown!).StatusCode, Error(unknown)));
        Assert.Equal((400, "unsupported_window"), (((ObjectResult)window!).StatusCode, Error(window)));
        Assert.Equal((409, "indicator_ambiguous"), (((ObjectResult)ambiguous!).StatusCode, Error(ambiguous)));
        Assert.IsType<OkObjectResult>(chosen);
    }

    [Fact]
    public async Task TestTheSummaryAnswers200WithTheAssetClassBands()
    {
        var summary = Assert.IsType<RiskIndexSummaryDto>(
            Assert.IsType<OkObjectResult>((await _controller.GetSummary("org", MockedRiskIndexReadService.Date)).Result).Value);

        Assert.Equal((64, MockedRiskIndexReadService.Date), (summary.Headline!.Displayed, summary.SnapshotDate));
        Assert.Equal((RiskIndexTabGroup.Devices, 61, RiskIndexCategoryState.Available),
            (summary.AssetClasses[0].TabGroup, summary.AssetClasses[0].Displayed, summary.AssetClasses[0].State));
    }

    [Theory]
    [InlineData("bad", 400, "invalid_node")]
    [InlineData("shadow", 403, "risk_index_in_shadow")]
    [InlineData("gone", 404, "node_not_found")]
    [InlineData("busy", 503, "derived_computation_busy")]
    public async Task TestTheM71ReadsKeepEachRefusalsStatusAndCode(string node, int status, string code)
    {
        var results = new IActionResult?[]
        {
            (await _controller.GetIndicators(node)).Result,
            (await _controller.GetIndicatorHistory(RiskIndexReferenceIndicatorKeys.V1Cri, node)).Result,
            (await _controller.GetSummary(node)).Result
        };

        Assert.All(results, r => Assert.Equal((status, code), (((ObjectResult)r!).StatusCode, Error(r))));
    }

    [Fact]
    public async Task TestAnUnexpectedFailureOfAnM71ReadIsABare500()
    {
        Assert.Equal(500, Assert.IsType<StatusCodeResult>((await _controller.GetIndicators("boom")).Result).StatusCode);
        Assert.Equal(500, Assert.IsType<StatusCodeResult>(
            (await _controller.GetIndicatorHistory(RiskIndexReferenceIndicatorKeys.V1Cri, "boom")).Result).StatusCode);
        Assert.Equal(500, Assert.IsType<StatusCodeResult>((await _controller.GetSummary("boom")).Result).StatusCode);
    }
}
