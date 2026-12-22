using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Agents;
using GUIClient.Agents.ReadTools;
using JetBrains.Annotations;
using Model.AiGovernance;
using Model.DataCatalogue;
using Model.DecisionCycle;
using Model.Monitoring;
using Model.RiskFlags;
using Model.TailRisk;
using Model.ThirdParties;
using Model.TreatmentEconomics;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M101 (T640, T641, S80): the Risk Governance workspace read tools — what each returns and what it never does (a name the
/// record only points at, a vote, a review, a tax id, an override), the read policy of each section, the data-class exclusion
/// over every record that names an entity or a risk, paging, an empty register and an unknown id.
/// </summary>
[TestSubject(typeof(AgentWorkspaceReadTools))]
[Collection(ClientServicesAccessorCollection.Name)]
public class AgentWorkspaceReadToolTest
{
    private static readonly string[] WorkspaceTools =
    {
        "get_top_risks", "list_flagged_risks", "get_treatment_portfolio", "get_portfolio_exposure", "get_methodology_metrics",
        "get_supplier_concentration", "list_risk_correlations", "list_kris", "get_kri", "list_reassessment_events",
        "list_reassessment_triggers", "list_risk_archives", "list_incident_backtests", "get_incident_backtest",
        "list_committees", "get_committee", "list_third_parties", "get_third_party", "list_data_records",
        "get_data_record", "list_legal_requirements", "list_dpias", "get_dpia", "list_ai_models", "get_ai_model"
    };

    public static TheoryData<string> Tools()
    {
        var data = new TheoryData<string>();
        foreach (var tool in WorkspaceTools) data.Add(tool);
        return data;
    }

    private static JsonObject Args(string json) => JsonNode.Parse(json)!.AsObject();

    private static IReadOnlyList<int> Ids(JsonNode? list, string id = "id") =>
        list!["items"]!.AsArray().Select(i => (int)i![id]!).ToList();

    private static int Withheld(ToolAnswer answer) => (int)answer.Structured["withheld_classified_items"]!;

    // ---- the catalogue ------------------------------------------------------------------------------------------------

    [Fact]
    public void TestTheWorkspaceIsTwentyFiveReadToolsAndNoneWithoutItsServices()
    {
        var fixtures = new AgentReadFixtures();
        var tools = AgentWorkspaceReadTools.Reads(fixtures.Services()).ToList();

        Assert.Equal(WorkspaceTools.OrderBy(n => n), tools.Select(t => t.Name).OrderBy(n => n));
        Assert.All(tools, t => Assert.False(t.RequiresEdit, t.Name));
        Assert.All(tools, t => Assert.False(t is IAgentEditTool, t.Name));
        Assert.Empty(AgentWorkspaceReadTools.Reads(fixtures.Services() with { Workspace = null }));
    }

    [Theory]
    [MemberData(nameof(Tools))]
    public async Task TestEveryToolAnswersAndDropsWhatIsNotForAgents(string tool)
    {
        var answer = await AgentReadRig.OverFixtures().CallAsync(tool);

        Assert.False(answer.IsError, tool + ": " + answer.Body);
        Assert.Equal("ok", answer.Status);
        Assert.DoesNotContain(AgentWorkspaceFixtures.NotForAgents, answer.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("vault:v1:", answer.Body, StringComparison.Ordinal);
        Assert.Equal(1, answer.Text.Split("</" + AgentUntrustedData.Tag).Length - 1);
    }

    // ---- the read policy each section's routes need (S80 D4) ----------------------------------------------------------

    [Theory]
    [InlineData("third_party_manage")]
    [InlineData("data_catalogue_manage")]
    [InlineData("ai_governance_manage")]
    public void TestARegisterReadAdmitsTheAdminClaimTheAdministratorRoleRiskmanagementOrTheManager(string manage)
    {
        var rule = AgentToolPermission.RegisterRead(manage);
        Model.Authentication.AuthenticatedUserInfo User(string role = "Analyst", bool admin = false, params string[] keys)
        {
            var user = AgentRig.DefaultUser(keys.DefaultIfEmpty("nothing_at_all").ToArray());
            user.UserRole = role;
            user.IsAdmin = admin;
            return user;
        }

        Assert.Equal($"role Admin or Administrator or any of riskmanagement, {manage}", rule.Description);
        Assert.Equal(new[] { "riskmanagement", manage }, rule.Keys);
        Assert.True(rule.IsHeldBy(User(admin: true)));
        Assert.True(rule.IsHeldBy(User("Admin")));
        Assert.True(rule.IsHeldBy(User("Administrator")));
        Assert.True(rule.IsHeldBy(User(keys: "riskmanagement")));
        Assert.True(rule.IsHeldBy(User(keys: manage)));
        Assert.False(rule.IsHeldBy(User(keys: "entities_manage")));
        Assert.False(rule.IsHeldBy(null));
        Assert.Throws<ArgumentException>(() => AgentToolPermission.RegisterRead(" "));
    }

    [Fact]
    public async Task TestAManagerOfOneRegisterSeesThatRegisterAndNoRiskSection()
    {
        var dpo = AgentRig.DefaultUser("data_catalogue_manage");
        var rig = AgentReadRig.OverFixtures(user: dpo);

        var listed = await rig.ListAsync();

        Assert.Contains("list_dpias", listed);
        Assert.Contains("get_data_record", listed);
        Assert.DoesNotContain("list_third_parties", listed);
        Assert.DoesNotContain("list_ai_models", listed);
        Assert.DoesNotContain("list_kris", listed);
        Assert.DoesNotContain("get_top_risks", listed);
        var refused = await rig.CallAsync("list_kris");
        Assert.Equal("forbidden", refused.Status);
    }

    // ---- T640: the computed sections ----------------------------------------------------------------------------------

    [Fact]
    public async Task TestTopRisksAreTheSectionsRankingWithTheOwnerById()
    {
        var services = new AgentReadFixtures().Services();
        var rig = AgentReadRig.OverTools(AgentReadToolCatalog.Create(services, Array.Empty<IAgentTool>()));

        var answer = await rig.CallAsync("get_top_risks", Args("{\"limit\":5}"));
        var invalid = await rig.CallAsync("get_top_risks", Args("{\"limit\":51}"));

        var top = answer.Data!["items"]![0]!;
        Assert.Equal(1, (int)top["risk_id"]!);
        Assert.Equal(4, (int)top["owner_id"]!);
        Assert.Equal(new[] { (int)RiskFlagCode.KnownExploitation }, top["flags"]!.AsArray().Select(f => (int)f!));
        await services.RiskFlags.Received(1).GetTopRisksAsync(5);
        Assert.Equal(AgentToolErrors.Invalid, invalid.Status);
    }

    [Fact]
    public async Task TestFlaggedRisksCarryTheCatalogueAndFilterOnAFlagTheCatalogueCodes()
    {
        var fixtures = new AgentReadFixtures();
        var services = fixtures.Services();
        var rig = AgentReadRig.OverTools(AgentReadToolCatalog.Create(services, Array.Empty<IAgentTool>()));

        var answer = await rig.CallAsync("list_flagged_risks", Args("{\"flag\":3,\"gate_a\":true}"));
        var outside = await rig.CallAsync("list_flagged_risks", Args("{\"flag\":13}"));

        Assert.Equal(RiskFlagCatalogue.Flags.Count, answer.Data!["catalogue"]!.AsArray().Count);
        Assert.Equal(new[] { 1 }, Ids(answer.Data["risks"], "risk_id"));
        await services.RiskFlags.Received(1).GetFlaggedAsync((RiskFlagCode)3, true);
        Assert.Equal(AgentToolErrors.Invalid, outside.Status);
    }

    private static (AgentReadRig Rig, AgentWorkspaceFixtures Workspace) PortfolioRig()
    {
        var fixtures = new AgentReadFixtures();
        fixtures.Risks[0].MitigationId = 7;
        fixtures.Risks.Add(new Risk { Id = 2, Subject = "Supplier outage", Status = "New", MitigationId = 8 });
        fixtures.Risks.Add(new Risk { Id = 3, Subject = "No plan yet", Status = "New" });
        return (AgentReadRig.OverTools(fixtures.Catalog()), fixtures.Workspace);
    }

    [Fact]
    public async Task TestTheTreatmentPortfolioSendsTheVisibleCandidatesAndReturnsOnlyThem()
    {
        var (rig, workspace) = PortfolioRig();

        var all = await rig.CallAsync("get_treatment_portfolio", Args("{\"budget\":5000,\"start_date\":\"2026-12-01\"}"));
        var one = await rig.CallAsync("get_treatment_portfolio", Args("{\"budget\":5000,\"risk_ids\":[2]}"));

        Assert.Equal(new[] { 7, 8 }, Ids(all.Data!["items"], "mitigation_id")); // never the 999 the server added
        Assert.Equal(new[] { 8 }, Ids(one.Data!["items"], "mitigation_id"));
        await workspace.TreatmentEconomics.Received(1).SelectPortfolioAsync(Arg.Is<PortfolioSelectionRequest>(r =>
            r.Budget == 5000 && r.StartDate == new DateOnly(2026, 12, 1) && r.MitigationIds!.SequenceEqual(new[] { 7, 8 })));
        await workspace.TreatmentEconomics.Received(1).SelectPortfolioAsync(Arg.Is<PortfolioSelectionRequest>(r =>
            r.MitigationIds!.SequenceEqual(new[] { 8 })));
    }

    [Theory]
    [InlineData("{}", "budget")]
    [InlineData("{\"budget\":-1}", "budget")]
    [InlineData("{\"budget\":10,\"start_date\":\"2026-12-02\",\"deadline\":\"2026-12-01\"}", "deadline")]
    [InlineData("{\"budget\":10,\"start_date\":\"02/12/2026\"}", "start_date")]
    [InlineData("{\"budget\":10,\"risk_ids\":[3]}", "risk_ids")]   // an open risk with no plan
    [InlineData("{\"budget\":10,\"risk_ids\":[99]}", "risk_ids")]  // no such risk: answered alike
    [InlineData("{\"budget\":10,\"risk_ids\":[]}", "risk_ids")]
    public async Task TestABadPortfolioRequestIsInvalidBeforeTheSelectionRuns(string arguments, string argument)
    {
        var (rig, workspace) = PortfolioRig();

        var answer = await rig.CallAsync("get_treatment_portfolio", Args(arguments));

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        Assert.Contains(argument, (string?)answer.Structured["message"]);
        Assert.DoesNotContain("99", (string?)answer.Structured["message"]);
        await workspace.TreatmentEconomics.DidNotReceive().SelectPortfolioAsync(Arg.Any<PortfolioSelectionRequest>());
    }

    [Fact]
    public async Task TestThePortfolioExposureSimulatesTheVisibleOpenRisksAndReturnsOnlyThem()
    {
        var (rig, workspace) = PortfolioRig();

        var answer = await rig.CallAsync("get_portfolio_exposure", Args("{\"basis\":\"inherent\",\"seed\":7}"));
        var badBasis = await rig.CallAsync("get_portfolio_exposure", Args("{\"basis\":\"galaxy\"}"));

        Assert.Equal(new[] { 1, 2, 3 }, Ids(answer.Data!["members"], "risk_id"));
        Assert.Equal(new[] { 1, 2, 3 }, Ids(answer.Data["not_quantified"], "risk_id"));
        Assert.Equal("inherent", (string?)answer.Data["basis"]);
        await workspace.TailRisk.Received(1).AggregatePortfolioAsync(Arg.Is<PortfolioTailRequest>(r =>
            r.Basis == PortfolioBasis.Inherent && r.Seed == 7 && r.RiskIds!.SequenceEqual(new[] { 1, 2, 3 })));
        Assert.Equal(AgentToolErrors.Invalid, badBasis.Status);
    }

    [Fact]
    public async Task TestTheSupplierConcentrationNamesCriticalProcessesByIdOnly()
    {
        var answer = await AgentReadRig.OverFixtures().CallAsync("get_supplier_concentration");

        var entry = answer.Data!["suppliers"]!["entries"]!["items"]![0]!;
        Assert.Equal("Supplier A", (string?)entry["name"]);
        Assert.Equal(new[] { 1 }, entry["critical_process_ids"]!["items"]!.AsArray().Select(i => (int)i!));
        Assert.Equal(1, (int)answer.Data["suppliers"]!["most_concentrated_third_party_id"]!);
    }

    // ---- T641: the editable sections ----------------------------------------------------------------------------------

    [Fact]
    public async Task TestAKriComesWithItsReadingsNewestFirstAndItsRisksById()
    {
        var answer = await AgentReadRig.OverFixtures().CallAsync("get_kri");

        Assert.Equal(new[] { 1, 2 }, Ids(answer.Data!["readings"]));
        Assert.Equal(new[] { 1 }, Ids(answer.Data["risks"], "risk_id"));
        Assert.Null(answer.Data["risks"]!["items"]![0]!["subject"]);
        Assert.False(string.IsNullOrEmpty((string?)answer.Data["version"]));
    }

    [Fact]
    public void TestARecordsVersionChangesWithWhatItsWriteToolWouldChange()
    {
        var kri = new KriDto { Id = 1, Name = "Rate", ToleranceThreshold = 10, Status = new KriStatusDto() };
        var before = AgentVersions.Kri(kri);
        kri.ToleranceThreshold = 11;
        var correlation = new RiskCorrelationDto { Id = 1, RiskAId = 1, RiskBId = 2, Coefficient = 0.4m };
        var correlationBefore = AgentVersions.RiskCorrelation(correlation);
        correlation.Coefficient = 0.5m;

        Assert.NotEqual(before, AgentVersions.Kri(kri));
        Assert.NotEqual(correlationBefore, AgentVersions.RiskCorrelation(correlation));
        Assert.Equal(AgentVersions.Kri(kri), AgentVersions.Kri(kri));
    }

    [Fact]
    public async Task TestACommitteeShowsItsMembersByIdAndItsDecisionsTalliedNeverItsVotes()
    {
        var answer = await AgentReadRig.OverFixtures().CallAsync("get_committee");

        Assert.Equal(new[] { 4 }, Ids(answer.Data!["members"], "user_id"));
        var decision = answer.Data["decisions"]!["items"]![0]!.AsObject();
        Assert.Equal(1, (int)decision["approvals"]!);
        Assert.Equal(2, (int)decision["eligible_voters"]!);
        Assert.False(decision.ContainsKey("votes"));
        Assert.False(decision.ContainsKey("risk_subject"));
    }

    [Fact]
    public async Task TestAnArchiveEntryCountsItsReviewsAndListsNone()
    {
        var answer = await AgentReadRig.OverFixtures().CallAsync("list_risk_archives", Args("{\"risk_id\":1}"));

        var entry = answer.Data!["items"]![0]!.AsObject();
        Assert.Equal(1, (int)entry["review_count"]!);
        Assert.False(entry.ContainsKey("reviews"));
        Assert.False(entry.ContainsKey("risk_subject"));
    }

    [Fact]
    public async Task TestAThirdPartyHasNoTaxIdAndCountsItsAssessmentsAndBillsOfMaterials()
    {
        var answer = await AgentReadRig.OverFixtures().CallAsync("get_third_party");

        var party = answer.Data!.AsObject();
        Assert.False(party.ContainsKey("tax_id"));
        Assert.False(party.ContainsKey("owner_name"));
        Assert.Equal(1, (int)party["assessment_count"]!);
        Assert.Equal(1, (int)party["bill_of_materials_count"]!);
        var subprocessors = party["subprocessors"]!["items"]!.AsArray();
        Assert.Equal("Hosting provider", (string?)subprocessors[0]!["name"]);
        Assert.Null(subprocessors[1]!["name"]);                       // a registered third party: by id only
        Assert.Equal(1, (int)subprocessors[1]!["subprocessor_third_party_id"]!);
    }

    [Fact]
    public async Task TestAnAiModelCountsItsOverridesAndNeverReadsThem()
    {
        var fixtures = new AgentReadFixtures();
        var rig = AgentReadRig.OverTools(fixtures.Catalog());

        var answer = await rig.CallAsync("get_ai_model", Args("{\"model_id\":1,\"items_per_page\":1,\"reading_page\":2}"));

        Assert.Equal(2, (int)answer.Data!["override_count"]!);
        Assert.Equal(new[] { 2 }, Ids(answer.Data["readings"]));      // newest first, one a page: the older one second
        Assert.Equal(new[] { 1 }, answer.Data["risk_ids"]!["items"]!.AsArray().Select(i => (int)i!));
        await fixtures.Workspace.AiModels.DidNotReceive().GetOverridesAsync(Arg.Any<int>(), Arg.Any<bool>());
    }

    [Fact]
    public async Task TestALegalRequirementAndAnImpactReportNameOtherRecordsByIdOnly()
    {
        var requirements = await AgentReadRig.OverFixtures().CallAsync("list_legal_requirements");
        var dpia = await AgentReadRig.OverFixtures().CallAsync("get_dpia");

        Assert.Equal(1, (int)requirements.Data!["items"]![0]!["third_party_id"]!);
        Assert.Equal(4, (int)dpia.Data!["approved_by_id"]!);
        Assert.Equal(new[] { 1 }, Ids(dpia.Data["links"], "entity_id"));
    }

    // ---- paging, an empty register, an unknown id ----------------------------------------------------------------------

    [Theory]
    [InlineData("list_kris", "{\"page_size\":51}", "page_size")]
    [InlineData("list_risk_archives", "{\"page_size\":21}", "page_size")]
    [InlineData("get_committee", "{\"committee_id\":1,\"items_per_page\":21}", "items_per_page")]
    [InlineData("list_dpias", "{\"status\":\"galaxy\"}", "status")]
    [InlineData("list_incident_backtests", "{\"from\":\"2026-12-02\",\"to\":\"2026-12-01\"}", "to")]
    [InlineData("get_kri", "{}", "kri_id")]
    public async Task TestBadArgumentsAreACleanInvalidError(string tool, string arguments, string argument)
    {
        var answer = await AgentReadRig.OverFixtures().CallAsync(tool, Args(arguments));

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        Assert.Contains(argument, (string?)answer.Structured["message"]);
    }

    [Fact]
    public async Task TestALongRegisterIsReadInPagesThatReportTheTotal()
    {
        var rig = AgentReadRig.OverTools(AgentReadWorstCase.Catalog());

        var first = await rig.CallAsync("list_kris", Args("{\"page_size\":50}"));
        var last = await rig.CallAsync("list_kris", Args("{\"page\":4,\"page_size\":50}"));
        var archives = await rig.CallAsync("list_risk_archives", Args("{\"page\":8}"));

        Assert.Equal(AgentReadWorstCase.Items, (int)first.Data!["total"]!);
        Assert.Equal(50, first.Data["items"]!.AsArray().Count);
        Assert.Empty(last.Data!["items"]!.AsArray());
        Assert.Equal(AgentReadWorstCase.Items - 7 * AgentWorkspaceReadTools.ArchivePageSize, archives.Data!["items"]!.AsArray().Count);
    }

    [Fact]
    public async Task TestAnEmptyRegisterIsAnEmptyPage()
    {
        var fixtures = new AgentReadFixtures();
        fixtures.Workspace.ThirdParties.GetThirdPartiesAsync(Arg.Any<ThirdPartyStatus?>(), Arg.Any<bool>())
            .Returns(Task.FromResult(new List<ThirdPartySummaryDto>()));
        fixtures.Workspace.ThirdParties.GetConcentrationAsync().Returns(Task.FromResult(new ThirdPartyConcentrationReportDto()));
        var rig = AgentReadRig.OverTools(fixtures.Catalog());

        var parties = await rig.CallAsync("list_third_parties");
        var concentration = await rig.CallAsync("get_supplier_concentration");

        Assert.Equal("ok", parties.Status);
        Assert.Equal(0, (int)parties.Data!["total"]!);
        Assert.Empty(parties.Data["items"]!.AsArray());
        Assert.Empty(concentration.Data!["cloud"]!["entries"]!["items"]!.AsArray());
    }

    [Theory]
    [InlineData("get_kri", "{\"kri_id\":404}")]
    [InlineData("get_committee", "{\"committee_id\":404}")]
    [InlineData("get_third_party", "{\"third_party_id\":404}")]
    [InlineData("get_dpia", "{\"dpia_id\":404}")]
    [InlineData("get_ai_model", "{\"model_id\":404}")]
    [InlineData("get_incident_backtest", "{\"incident_id\":404}")]
    [InlineData("get_data_record", "{\"entity_id\":404}")]
    public async Task TestAnItemThatDoesNotExistIsNotFound(string tool, string arguments)
    {
        var api = new RefusingRestService(HttpStatusCode.NotFound);
        var rig = AgentReadRig.OverRealServices(api);

        var answer = await rig.CallAsync(tool, Args(arguments));

        Assert.True(answer.IsError);
        Assert.Equal(AgentToolErrors.NotFound, answer.Status);
        Assert.Null(answer.Data);
        Assert.Contains(api.Requests, r => r.Contains("/404", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TestWithoutAPolicyNoRegisterIsReadOnlyToClassify()
    {
        var risks = Substitute.For<IRisksService>();
        var workspace = new AgentWorkspaceFixtures();
        var services = new AgentReadServices(risks, Substitute.For<IMitigationService>(), Substitute.For<IVulnerabilitiesService>(),
            Substitute.For<IIncidentsService>(), Substitute.For<IIncidentResponsePlansService>(), Substitute.For<IAssessmentsService>(),
            Substitute.For<IAssessmentEvidenceService>(), Substitute.For<IEntitiesService>(), Substitute.For<IHostsService>(),
            Substitute.For<IUsersService>(), Substitute.For<IExploitationSignalsService>(), Substitute.For<IRiskFlagsService>())
        {
            Workspace = workspace.Services()
        };
        var rig = AgentReadRig.OverTools(AgentReadToolCatalog.Create(services, Array.Empty<IAgentTool>()));

        foreach (var tool in new[] { "list_risk_correlations", "get_kri", "list_reassessment_events", "get_committee", "get_third_party" })
            Assert.Equal("ok", (await rig.CallAsync(tool)).Status);

        await risks.DidNotReceive().GetAllRisksAsync(Arg.Any<bool>());
        await workspace.ThirdParties.DidNotReceive().GetThirdPartiesAsync(Arg.Any<ThirdPartyStatus?>(), Arg.Any<bool>());
        await workspace.Monitoring.DidNotReceive().GetKrisAsync(Arg.Any<bool>());
    }
}
