using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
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
/// M101 (T640, T641) under T362: in <see cref="ClassifiedWorld"/> entity 22 and risk 1 are visible, entities 20 and 30 and
/// risks 2–5 are withheld. A Risk Governance record on a withheld entity, or naming a withheld or unknown risk, is never
/// returned; what a visible record names that is withheld is dropped and counted.
/// </summary>
[TestSubject(typeof(AgentWorkspaceReadTools))]
public class AgentWorkspaceClassificationTest
{
    private const string Marker = ClassifiedWorld.Marker;
    private static readonly DateTime At = new(2026, 11, 2, 0, 0, 0, DateTimeKind.Utc);

    private sealed class World
    {
        public ClassifiedWorld Classified { get; } = new();
        public AgentWorkspaceFixtures Workspace { get; } = new();

        public World()
        {
            // Risk 6: a second visible risk, so a correlation can join two visible ones.
            Classified.Risks.Add(new Risk { Id = 6, Subject = "Portal latency", Status = "New", EntityId = 22, LastUpdate = At });
        }

        public AgentReadRig Rig()
        {
            var c = Classified;
            var services = new AgentReadServices(c.RisksService, c.Mitigations, c.FindingsService, c.IncidentsService, c.Plans,
                c.AssessmentsService, c.Evidence, c.EntitiesService, c.HostsService, c.Users, c.Signals, c.Flags)
            {
                Workspace = Workspace.Services()
            };
            return AgentReadRig.OverTools(AgentReadToolCatalog.Create(services, Array.Empty<IAgentTool>()), c.Classification(),
                AgentReadRig.Everything());
        }
    }

    private static JsonObject Args(string json) => JsonNode.Parse(json)!.AsObject();

    private static IReadOnlyList<int> Ids(JsonNode? list, string id = "id") =>
        list!["items"]!.AsArray().Select(i => (int)i![id]!).ToList();

    private static void Clean(ToolAnswer answer) =>
        Assert.DoesNotContain(Marker, answer.Body, StringComparison.Ordinal);

    private static int Withheld(ToolAnswer answer) => (int)answer.Structured["withheld_classified_items"]!;

    private static void AssertWithheld(ToolAnswer answer)
    {
        Assert.True(answer.IsError, answer.Body);
        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Clean(answer);
    }

    // ---- T640: the computed sections ----------------------------------------------------------------------------------

    [Fact]
    public async Task TestTopRisksAndFlaggedRisksListOnlyVisibleRisks()
    {
        var world = new World();
        world.Classified.Flags.GetCatalogueAsync().Returns(_ => Task.FromResult(RiskFlagCatalogue.Flags.ToList()));
        world.Classified.Flags.GetTopRisksAsync(Arg.Any<int>()).Returns(_ => Task.FromResult(new TopRisksDto
        {
            OpenRisks = 3,
            Items = new()
            {
                new() { Rank = 1, RiskId = 2, Subject = Marker, EntityId = 30 },
                new() { Rank = 2, RiskId = 1, Subject = "Portal outage", EntityId = 22 },
                new() { Rank = 3, RiskId = 3, Subject = Marker }
            }
        }));

        var top = await world.Rig().CallAsync("get_top_risks");
        var flagged = await world.Rig().CallAsync("list_flagged_risks");

        Clean(top);
        Assert.Equal(new[] { 1 }, Ids(top.Data, "risk_id"));
        Assert.Equal(2, Withheld(top));
        Clean(flagged);
        Assert.Empty(flagged.Data!["risks"]!["items"]!.AsArray()); // risk 3 carries flag 5
        Assert.Equal(1, Withheld(flagged));
    }

    [Fact]
    public async Task TestThePortfoliosAreComputedOverVisibleRisksOnly()
    {
        var world = new World();
        world.Classified.Risks.First(r => r.Id == 1).MitigationId = 11;
        world.Classified.Risks.First(r => r.Id == 2).MitigationId = 12;
        var rig = world.Rig();

        var portfolio = await rig.CallAsync("get_treatment_portfolio", Args("{\"budget\":100}"));
        var exposure = await rig.CallAsync("get_portfolio_exposure");
        var named = await rig.CallAsync("get_treatment_portfolio", Args("{\"budget\":100,\"risk_ids\":[2]}"));

        Assert.Equal(new[] { 11 }, Ids(portfolio.Data!["items"], "mitigation_id"));
        await world.Workspace.TreatmentEconomics.Received(1).SelectPortfolioAsync(Arg.Is<PortfolioSelectionRequest>(r =>
            r.MitigationIds!.SequenceEqual(new[] { 11 })));
        Assert.Equal(new[] { 1, 6 }, Ids(exposure.Data!["members"], "risk_id"));
        await world.Workspace.TailRisk.Received(1).AggregatePortfolioAsync(Arg.Is<PortfolioTailRequest>(r =>
            r.RiskIds!.OrderBy(i => i).SequenceEqual(new[] { 1, 6 })));
        // Naming a withheld risk is refused like naming one that does not exist: nothing says which, or why.
        Assert.Equal(AgentToolErrors.Invalid, named.Status);
        Clean(named);
    }

    [Fact]
    public async Task TestSupplierConcentrationDropsWithheldSuppliersAndProcesses()
    {
        var world = new World();
        var parties = world.Workspace.ThirdParties;
        parties.GetThirdPartiesAsync(Arg.Any<ThirdPartyStatus?>(), Arg.Any<bool>()).Returns(_ => Task.FromResult(
            new List<ThirdPartySummaryDto> { new() { Id = 1, Name = "Mail host", EntityId = 22 }, new() { Id = 2, Name = Marker, EntityId = 30 } }));
        parties.GetConcentrationAsync().Returns(_ => Task.FromResult(new ThirdPartyConcentrationReportDto
        {
            Suppliers = new()
            {
                MostConcentratedThirdPartyId = 2,
                Entries = new()
                {
                    new() { ThirdPartyId = 2, Name = Marker },
                    new()
                    {
                        ThirdPartyId = 1, Name = "Mail host",
                        CriticalProcesses = new() { new() { EntityId = 40 }, new() { EntityId = 30, Name = Marker } }
                    },
                    new() { ThirdPartyId = 3, Name = Marker + " not in the register" }
                }
            }
        }));

        var answer = await world.Rig().CallAsync("get_supplier_concentration");

        Clean(answer);
        var suppliers = answer.Data!["suppliers"]!;
        Assert.Equal(new[] { 1 }, Ids(suppliers["entries"], "third_party_id"));
        Assert.Equal(new[] { 40 }, suppliers["entries"]!["items"]![0]!["critical_process_ids"]!["items"]!.AsArray().Select(i => (int)i!));
        Assert.Null(suppliers["most_concentrated_third_party_id"]);
        Assert.Equal(3, Withheld(answer));
    }

    // ---- T641: the risk-level registers -------------------------------------------------------------------------------

    [Fact]
    public async Task TestACorrelationIsWithheldWithEitherRiskAndAnUnknownRiskFailsClosed()
    {
        var world = new World();
        world.Workspace.TailRisk.GetCorrelationsAsync(Arg.Any<int?>()).Returns(_ => Task.FromResult(new List<RiskCorrelationDto>
        {
            new() { Id = 1, RiskAId = 1, RiskBId = 6, Rationale = "Same portal" },
            new() { Id = 2, RiskAId = 1, RiskBId = 2, Rationale = Marker },
            new() { Id = 3, RiskAId = 99, RiskBId = 1, Rationale = Marker }
        }));
        var rig = world.Rig();

        var all = await rig.CallAsync("list_risk_correlations");
        var ofWithheld = await rig.CallAsync("list_risk_correlations", Args("{\"risk_id\":2}"));

        Clean(all);
        Assert.Equal(new[] { 1 }, Ids(all.Data));
        Assert.Equal(2, Withheld(all));
        AssertWithheld(ofWithheld);
    }

    [Fact]
    public async Task TestIndicatorsAreClassifiedByTheirEntityAndTheirRisksDropped()
    {
        var world = new World();
        var monitoring = world.Workspace.Monitoring;
        monitoring.GetKrisAsync(Arg.Any<bool>()).Returns(_ => Task.FromResult(new List<KriDto>
        {
            new() { Id = 1, Name = "Portal errors", EntityId = 22 }, new() { Id = 2, Name = Marker, EntityId = 30 }
        }));
        monitoring.GetKriAsync(2).Returns(_ => Task.FromResult(new KriDetailDto { Id = 2, Name = Marker, EntityId = 30 }));
        monitoring.GetKriAsync(1).Returns(_ => Task.FromResult(new KriDetailDto
        {
            Id = 1, Name = "Portal errors", EntityId = 22,
            Risks = new() { new() { RiskId = 1 }, new() { RiskId = 2, Subject = Marker } }
        }));
        var rig = world.Rig();

        var list = await rig.CallAsync("list_kris");
        var visible = await rig.CallAsync("get_kri", Args("{\"kri_id\":1}"));
        var withheld = await rig.CallAsync("get_kri", Args("{\"kri_id\":2}"));

        Clean(list);
        Assert.Equal(new[] { 1 }, Ids(list.Data));
        Assert.Equal(new[] { 1 }, Ids(visible.Data!["risks"], "risk_id"));
        Assert.Equal(1, Withheld(visible));
        AssertWithheld(withheld);
    }

    [Fact]
    public async Task TestAnEventIsWithheldWithAnyRiskItTriggeredOrTheIndicatorThatRaisedIt()
    {
        var world = new World();
        var monitoring = world.Workspace.Monitoring;
        monitoring.GetKrisAsync(Arg.Any<bool>()).Returns(_ => Task.FromResult(new List<KriDto>
        {
            new() { Id = 7, Name = Marker, EntityId = 30 }, new() { Id = 9, Name = "Portal errors", EntityId = 22 }
        }));
        ReassessmentEventDto Event(int id, int riskId, int? kriId) => new()
        {
            Id = id, Title = id == 1 || id == 5 ? "Visible" : Marker, OccurredAt = At.AddDays(id), KriId = kriId,
            Triggers = new() { new() { Id = id * 10, RiskId = riskId } }
        };
        monitoring.GetEventsAsync(Arg.Any<ReassessmentTriggerType?>(), Arg.Any<int?>()).Returns(_ => Task.FromResult(
            new List<ReassessmentEventDto> { Event(1, 1, null), Event(2, 2, null), Event(3, 1, 7), Event(4, 1, 8), Event(5, 6, 9) }));
        monitoring.GetTriggersAsync(Arg.Any<int?>(), Arg.Any<bool>()).Returns(_ => Task.FromResult(new List<ReassessmentTriggerDto>
        {
            new() { Id = 1, RiskId = 1, RiskSubject = "x" }, new() { Id = 2, RiskId = 5, RiskSubject = Marker }
        }));
        var rig = world.Rig();

        var events = await rig.CallAsync("list_reassessment_events");
        var triggers = await rig.CallAsync("list_reassessment_triggers");
        var ofWithheld = await rig.CallAsync("list_reassessment_triggers", Args("{\"risk_id\":5}"));

        Clean(events);
        Assert.Equal(new[] { 5, 1 }, Ids(events.Data));  // newest first; 8 is an indicator the register does not hold
        Assert.Equal(3, Withheld(events));
        Assert.Equal(new[] { 1 }, Ids(triggers.Data));
        AssertWithheld(ofWithheld);
    }

    [Fact]
    public async Task TestArchivesBacktestsAndCommitteesWithholdWhatTheyName()
    {
        var world = new World();
        var cycle = world.Workspace.DecisionCycle;
        cycle.GetArchivesAsync(Arg.Any<bool>(), Arg.Any<bool>()).Returns(_ => Task.FromResult(new List<RiskArchiveDto>
        {
            new() { Id = 1, RiskId = 1, Justification = "Out of scope" }, new() { Id = 2, RiskId = 4, Justification = Marker }
        }));
        BacktestIncidentDto Backtest(int id, int entity) => new()
        {
            IncidentId = id, EntityId = entity, Note = entity == 22 ? "Foreseen" : Marker,
            Risks = new() { new() { RiskId = 1 }, new() { RiskId = 2, Subject = Marker } }
        };
        cycle.GetBacktestingReportAsync(Arg.Any<DateTime?>(), Arg.Any<DateTime?>(), Arg.Any<int?>()).Returns(_ =>
            Task.FromResult(new BacktestReportDto { Items = new() { Backtest(1, 22), Backtest(2, 30) } }));
        cycle.GetIncidentBacktestAsync(1).Returns(_ => Task.FromResult(Backtest(1, 22)));
        cycle.GetIncidentBacktestAsync(2).Returns(_ => Task.FromResult(Backtest(2, 30)));
        cycle.GetCommitteeAsync(1).Returns(_ => Task.FromResult(new RiskCommitteeDto { Id = 1, Name = "Board", EntityId = 22 }));
        cycle.GetCommitteeAsync(2).Returns(_ => Task.FromResult(new RiskCommitteeDto { Id = 2, Name = Marker, EntityId = 30 }));
        cycle.GetCommitteeDecisionsAsync(Arg.Any<int?>(), Arg.Any<int?>(), Arg.Any<bool>()).Returns(_ => Task.FromResult(
            new List<RiskCommitteeDecisionDto>
            {
                new() { Id = 1, CommitteeId = 1, RiskId = 1, OpenedAt = At },
                new() { Id = 2, CommitteeId = 1, RiskId = 2, BusinessJustification = Marker, OpenedAt = At }
            }));
        var rig = world.Rig();

        var archives = await rig.CallAsync("list_risk_archives");
        var archiveOfWithheld = await rig.CallAsync("list_risk_archives", Args("{\"risk_id\":4}"));
        var report = await rig.CallAsync("list_incident_backtests");
        var reportOfWithheld = await rig.CallAsync("list_incident_backtests", Args("{\"entity_id\":30}"));
        var backtest = await rig.CallAsync("get_incident_backtest", Args("{\"incident_id\":1}"));
        var withheldBacktest = await rig.CallAsync("get_incident_backtest", Args("{\"incident_id\":2}"));
        var committee = await rig.CallAsync("get_committee", Args("{\"committee_id\":1}"));
        var withheldCommittee = await rig.CallAsync("get_committee", Args("{\"committee_id\":2}"));

        Assert.Equal(new[] { 1 }, Ids(archives.Data));
        AssertWithheld(archiveOfWithheld);
        await cycle.DidNotReceive().GetRiskArchivesAsync(4);
        Assert.Equal(new[] { 1 }, Ids(report.Data!["items"], "incident_id"));
        AssertWithheld(reportOfWithheld);
        Assert.Equal(new[] { 1 }, Ids(backtest.Data!["risks"], "risk_id"));
        AssertWithheld(withheldBacktest);
        Assert.Equal(new[] { 1 }, Ids(committee.Data!["decisions"]));
        Assert.Equal(1, Withheld(committee));
        AssertWithheld(withheldCommittee);
        foreach (var answer in new[] { archives, report, backtest, committee }) Clean(answer);
    }

    // ---- T641: the three registers ------------------------------------------------------------------------------------

    [Fact]
    public async Task TestAThirdPartyIsClassifiedByItsEntityAndDropsWithheldLinksAndSubprocessors()
    {
        var world = new World();
        var parties = world.Workspace.ThirdParties;
        parties.GetThirdPartiesAsync(Arg.Any<ThirdPartyStatus?>(), Arg.Any<bool>()).Returns(_ => Task.FromResult(
            new List<ThirdPartySummaryDto> { new() { Id = 1, Name = "Mail host", EntityId = 22 }, new() { Id = 2, Name = Marker, EntityId = 30 } }));
        parties.GetThirdPartyAsync(2).Returns(_ => Task.FromResult(new ThirdPartyDto { Id = 2, Name = Marker, EntityId = 30 }));
        parties.GetThirdPartyAsync(1).Returns(_ => Task.FromResult(new ThirdPartyDto
        {
            Id = 1, Name = "Mail host", EntityId = 22,
            Links = new() { new() { EntityId = 22 }, new() { EntityId = 30, Description = Marker } },
            Subprocessors = new() { new() { Id = 1, Name = "Hosting" }, new() { Id = 2, Name = Marker, SubprocessorThirdPartyId = 2 } }
        }));
        var rig = world.Rig();

        var list = await rig.CallAsync("list_third_parties");
        var visible = await rig.CallAsync("get_third_party", Args("{\"third_party_id\":1}"));
        var withheld = await rig.CallAsync("get_third_party", Args("{\"third_party_id\":2}"));

        Assert.Equal(new[] { 1 }, Ids(list.Data));
        Assert.Equal(new[] { 22 }, Ids(visible.Data!["links"], "entity_id"));
        Assert.Equal(new[] { 1 }, Ids(visible.Data["subprocessors"]));
        Assert.Equal(2, Withheld(visible));
        AssertWithheld(withheld);
        Clean(list);
        Clean(visible);
    }

    [Fact]
    public async Task TestTheDataCatalogueChecksTheEntityBeforeItReadsTheRecord()
    {
        var world = new World();
        var catalogue = world.Workspace.DataCatalogue;
        catalogue.GetRecordsAsync(Arg.Any<bool>()).Returns(_ => Task.FromResult(new List<DataRecordSummaryDto>
        {
            new() { EntityId = 30, Name = Marker }, new() { EntityId = 31, Name = "Public catalogue" }, new() { EntityId = 33, Name = "Contacts" }
        }));
        catalogue.GetDpiaAsync(1).Returns(_ => Task.FromResult(new DpiaDto
        {
            Id = 1, Title = "Admissions DPIA", Links = new() { new() { EntityId = 31 }, new() { EntityId = 30, EntityName = Marker } }
        }));
        var rig = world.Rig();

        var list = await rig.CallAsync("list_data_records");
        var withheld = await rig.CallAsync("get_data_record", Args("{\"entity_id\":30}"));
        var dpia = await rig.CallAsync("get_dpia", Args("{\"dpia_id\":1}"));
        var requirements = await rig.CallAsync("list_legal_requirements");

        Assert.Equal(new[] { 31, 33 }, Ids(list.Data, "entity_id"));
        AssertWithheld(withheld);
        await catalogue.DidNotReceive().GetRecordAsync(30);
        Assert.Equal(new[] { 31 }, Ids(dpia.Data!["links"], "entity_id"));
        Assert.Equal(1, Withheld(dpia));
        // A legal requirement belongs to no entity: nothing to classify, nothing withheld.
        Assert.Equal("ok", requirements.Status);
        Assert.Equal(0, Withheld(requirements));
        Clean(list);
        Clean(dpia);
    }

    [Fact]
    public async Task TestAnAiModelIsClassifiedByItsEntityAndDropsWithheldDataAndRisks()
    {
        var world = new World();
        var models = world.Workspace.AiModels;
        models.GetModelsAsync(Arg.Any<AiModelStatus?>(), Arg.Any<bool>(), Arg.Any<bool>()).Returns(_ => Task.FromResult(
            new List<AiModelSummaryDto> { new() { Id = 1, Name = "Triage", EntityId = 22 }, new() { Id = 2, Name = Marker, EntityId = 20 } }));
        models.GetModelAsync(2).Returns(_ => Task.FromResult(new AiModelDto { Id = 2, Name = Marker, EntityId = 20 }));
        models.GetModelAsync(1).Returns(_ => Task.FromResult(new AiModelDto
        {
            Id = 1, Name = "Triage", EntityId = 22,
            Data = new() { new() { Id = 1, EntityId = 31 }, new() { Id = 2, EntityId = 30, Name = Marker } },
            Risks = new() { new() { RiskId = 1 }, new() { RiskId = 2, Subject = Marker } }
        }));
        var rig = world.Rig();

        var list = await rig.CallAsync("list_ai_models");
        var visible = await rig.CallAsync("get_ai_model", Args("{\"model_id\":1}"));
        var withheld = await rig.CallAsync("get_ai_model", Args("{\"model_id\":2}"));

        Assert.Equal(new[] { 1 }, Ids(list.Data));
        Assert.Equal(new[] { 1 }, Ids(visible.Data!["data"]));
        Assert.Equal(new[] { 1 }, visible.Data["risk_ids"]!["items"]!.AsArray().Select(i => (int)i!));
        Assert.Equal(2, Withheld(visible));
        AssertWithheld(withheld);
        await models.DidNotReceive().GetReadingsAsync(2, Arg.Any<AiModelMetric?>(), Arg.Any<bool>());
        Clean(list);
        Clean(visible);
    }

    [Fact]
    public async Task TestAnAiModelReaderTheRiskRegisterRefusesGetsTheModelWithEveryRiskWithheld()
    {
        // An AI-governance reader without riskmanagement: GET /Risks is refused, so no linked risk can be classified.
        var world = new World();
        world.Classified.RisksService.GetAllRisksAsync(Arg.Any<bool>()).Returns<Task<List<Risk>>>(_ =>
            throw new Model.Exceptions.InvalidHttpRequestException("Forbidden", "/Risks", "GET")
            {
                StatusCode = System.Net.HttpStatusCode.Forbidden
            });
        world.Workspace.AiModels.GetModelAsync(1).Returns(_ => Task.FromResult(new AiModelDto
        {
            Id = 1, Name = "Triage", EntityId = 22, Risks = new() { new() { RiskId = 1 }, new() { RiskId = 6 } }
        }));

        var answer = await world.Rig().CallAsync("get_ai_model", Args("{\"model_id\":1}"));

        Assert.Equal("ok", answer.Status);
        Assert.Empty(answer.Data!["risk_ids"]!["items"]!.AsArray());
        Assert.Equal(2, Withheld(answer));
    }
}
