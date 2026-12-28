using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Agents;
using JetBrains.Annotations;
using Model.RiskFlags;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M77 (T498, T499, S67) over the real ClientServices REST services, configured like production: the mitigation and gate
/// writes reach exactly the routes S67 names — POST /Mitigations, PUT /Mitigations/{id}, PUT /RiskFlags/Risks/{id}/Flags/{code}
/// — each carrying <c>X-NetRisk-Agent</c> with the agent's id, and never a route that withdraws a gate condition, re-derives the
/// flags, records a decision, or saves the risk record itself. M108 (T663) adds the withdrawal of a flag no gate rests on.
/// </summary>
[TestSubject(typeof(GUIClient.Agents.EditTools.AgentRiskMitigationTools))]
[Collection(ClientServicesAccessorCollection.Name)]
public class AgentMitigationAndFlagRoutesTest
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static readonly Risk OpenRisk = new()
    {
        Id = 1, Subject = "Payroll fraud", Status = "New", Notes = "", Assessment = "", ReferenceId = "",
        RiskCatalogMapping = "", ThreatCatalogMapping = "", LastUpdate = new DateTime(2026, 2, 1)
    };

    private static readonly Mitigation Plan = new()
    {
        Id = 21, RiskId = 1, SubmissionDate = new DateTime(2026, 3, 1), LastUpdate = new DateTime(2026, 3, 2),
        PlanningStrategy = 1, MitigationEffort = 1, MitigationCost = 1, MitigationOwner = 4, SubmittedBy = 4,
        CurrentSolution = "Manual reconciliation", SecurityRequirements = "", SecurityRecommendations = "",
        PlanningDate = new DateOnly(2027, 1, 31), MitigationPercent = 40
    };

    private static (HttpStatusCode, string)? Lists(string method, string path) => (method, path) switch
    {
        ("GET", "/Risks") => (HttpStatusCode.OK, JsonSerializer.Serialize(new[] { OpenRisk }, Web)),
        ("GET", "/Risks/1/Entity") => (HttpStatusCode.OK, "7"),
        ("GET", "/Mitigations/Strategies") => (HttpStatusCode.OK, "[{\"value\":1,\"name\":\"Mitigate\"}]"),
        ("GET", "/Mitigations/Efforts") => (HttpStatusCode.OK, "[{\"value\":1,\"name\":\"Minor\"}]"),
        ("GET", "/Mitigations/Costs") => (HttpStatusCode.OK, "[{\"value\":1,\"name\":\"Low\"}]"),
        _ => null
    };

    private static (AgentReadRig Rig, ScriptedPrompter Prompter) Rig(RefusingRestService api)
    {
        var prompter = new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) };
        return (AgentReadRig.OverTools(new RealClientServices(api).All, AgentClassificationOptions.Off, AgentReadRig.Everything(),
            prompter: prompter), prompter);
    }

    /// <summary>The <c>X-NetRisk-Agent</c> value of each request, by "METHOD path", in order.</summary>
    private static List<(string Request, string? Agent)> Sent(RefusingRestService api) =>
        api.Requests.Zip(api.AgentHeaders, (r, a) => (r, a)).ToList();

    private static void AssertNoGateLoweringOrRiskSave(RefusingRestService api)
    {
        Assert.DoesNotContain(api.Requests, r => r.Contains("/Withdraw", StringComparison.Ordinal)
                                                 || r.Contains("/Refresh", StringComparison.Ordinal)
                                                 || r.Contains("/Decisions", StringComparison.Ordinal)
                                                 || r.StartsWith("PUT /Risks/", StringComparison.Ordinal)
                                                 || r.StartsWith("POST /Risks/1/Closure", StringComparison.Ordinal)
                                                 || r.StartsWith("DELETE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TestAPlanReachesOnlyPostMitigationsWithTheAgentHeaderForARiskTheServerSaysHasNone()
    {
        var api = new RefusingRestService(HttpStatusCode.NotFound); // GET /Risks/1/Mitigation: 404, the risk has none
        api.Responder = (method, path) => (method, path) switch
        {
            ("POST", "/Mitigations") => (HttpStatusCode.Created, JsonSerializer.Serialize(Plan, Web)),
            _ => Lists(method, path)
        };
        var (rig, prompter) = Rig(api);
        var version = (string?)(await rig.CallAsync("get_risk", new JsonObject { ["risk_id"] = 1 })).Data!["version"];

        var answer = await rig.CallAsync("plan_risk_mitigation", new JsonObject
        {
            ["risk_id"] = 1, ["version"] = version, ["strategy_id"] = 1, ["effort_id"] = 1, ["cost_id"] = 1,
            ["planning_date"] = "2027-01-31", ["current_solution"] = "Manual reconciliation"
        });

        Assert.False(answer.IsError, answer.Body);
        Assert.Single(prompter.WritePrompts);
        var post = Assert.Single(Sent(api), s => s.Request == "POST /Mitigations");
        Assert.Equal(rig.Agent.Id, post.Agent);
        Assert.All(Sent(api), s => Assert.Equal(rig.Agent.Id, s.Agent)); // every call of the tool, reads included
        AssertNoGateLoweringOrRiskSave(api);
    }

    [Fact]
    public async Task TestAnUpdatePutsTheMitigationWithTheAgentHeaderAndNothingElse()
    {
        var api = new RefusingRestService(HttpStatusCode.NotFound);
        api.Responder = (method, path) => (method, path) switch
        {
            ("GET", "/Risks/1/Mitigation") => (HttpStatusCode.OK, JsonSerializer.Serialize(Plan, Web)),
            ("PUT", "/Mitigations/21") => (HttpStatusCode.OK, ""),
            _ => Lists(method, path)
        };
        var (rig, prompter) = Rig(api);
        var version = (string?)(await rig.CallAsync("get_risk_mitigation", new JsonObject { ["risk_id"] = 1 })).Data!["version"];

        var answer = await rig.CallAsync("update_risk_mitigation", new JsonObject
        {
            ["risk_id"] = 1, ["version"] = version, ["percent_complete"] = 20 // lowering: S67 D4 allows nothing else
        });

        Assert.False(answer.IsError, answer.Body);
        Assert.Single(prompter.WritePrompts);
        Assert.Equal(rig.Agent.Id, Assert.Single(Sent(api), s => s.Request == "PUT /Mitigations/21").Agent);
        Assert.DoesNotContain(api.Requests, r => r.StartsWith("POST /Mitigations", StringComparison.Ordinal)
                                                 || r.Contains("/Teams", StringComparison.Ordinal));
        AssertNoGateLoweringOrRiskSave(api);
    }

    [Fact]
    public async Task TestAReviewRequestPostsOnlyRequestReviewWithTheAgentHeader()
    {
        var api = new RefusingRestService(HttpStatusCode.NotFound);
        api.Responder = (method, path) => (method, path) switch
        {
            ("POST", "/Risks/1/RequestReview") => (HttpStatusCode.OK, "{\"flagged\":true}"),
            _ => Lists(method, path)
        };
        var (rig, prompter) = Rig(api);
        var version = (string?)(await rig.CallAsync("get_risk", new JsonObject { ["risk_id"] = 1 })).Data!["version"];

        var answer = await rig.CallAsync("request_risk_review", new JsonObject
        {
            ["risk_id"] = 1, ["version"] = version, ["reason"] = "A new phishing campaign targets payroll staff."
        });

        Assert.False(answer.IsError, answer.Body);
        Assert.Single(prompter.WritePrompts);
        Assert.Equal(rig.Agent.Id, Assert.Single(Sent(api), s => s.Request == "POST /Risks/1/RequestReview").Agent);
        Assert.All(Sent(api), s => Assert.Equal(rig.Agent.Id, s.Agent));
        AssertNoGateLoweringOrRiskSave(api);
    }

    [Fact]
    public async Task TestADeclarationPutsOnlyTheFlagWithTheAgentHeaderAndNeverWithdrawsOrReDerives()
    {
        var state = new RiskFlagsStateDto
        {
            RiskId = 1,
            Flags = RiskFlagCatalogue.Flags.Select(d => new RiskFlagStateDto { Code = d.Code, Number = d.Number, Name = d.Name }).ToList(),
            NoLegitimateAcceptance = new RiskFlagStateDto { Code = RiskFlagCode.NoLegitimateAcceptance },
            GateA = new GateAEvaluationDto()
        };
        var api = new RefusingRestService(HttpStatusCode.NotFound);
        api.Responder = (method, path) => (method, path) switch
        {
            ("GET", "/RiskFlags/Risks/1") => (HttpStatusCode.OK, JsonSerializer.Serialize(state, Web)),
            ("PUT", "/RiskFlags/Risks/1/Flags/6") => (HttpStatusCode.OK, JsonSerializer.Serialize(state, Web)),
            _ => Lists(method, path)
        };
        var (rig, prompter) = Rig(api);
        var read = await rig.CallAsync("get_risk_flags", new JsonObject { ["risk_id"] = 1 });
        Assert.False(read.IsError, read.Body);

        var answer = await rig.CallAsync("declare_risk_flag", new JsonObject
        {
            ["risk_id"] = 1, ["flags_version"] = (string?)read.Data!["flags_version"], ["flag"] = 6,
            ["reason"] = "Payroll runs on one server with no failover."
        });

        Assert.False(answer.IsError, answer.Body);
        Assert.Single(prompter.WritePrompts);
        Assert.Equal(rig.Agent.Id, Assert.Single(Sent(api), s => s.Request == "PUT /RiskFlags/Risks/1/Flags/6").Agent);
        AssertNoGateLoweringOrRiskSave(api);
    }

    [Fact]
    public async Task TestARetractionPostsOnlyTheFlagsWithdrawalWithTheAgentHeaderAndAGateConditionSendsNothing()
    {
        // M108 (T663): the flags no gate rests on, by the route the screen uses; a Gate A condition never reaches the server.
        static string State(bool declared) => JsonSerializer.Serialize(new RiskFlagsStateDto
        {
            RiskId = 1,
            Flags = RiskFlagCatalogue.Flags.Select(d => new RiskFlagStateDto
            {
                Code = d.Code, Number = d.Number, Name = d.Name, Declared = declared && (int)d.Code is (1 or 6)
            }).ToList(),
            NoLegitimateAcceptance = new RiskFlagStateDto { Code = RiskFlagCode.NoLegitimateAcceptance },
            GateA = new GateAEvaluationDto()
        }, Web);
        var api = new RefusingRestService(HttpStatusCode.NotFound);
        api.Responder = (method, path) => (method, path) switch
        {
            ("GET", "/RiskFlags/Risks/1") => (HttpStatusCode.OK, State(declared: true)),
            ("POST", "/RiskFlags/Risks/1/Flags/6/Withdraw") => (HttpStatusCode.OK, State(declared: false)),
            _ => Lists(method, path)
        };
        var (rig, prompter) = Rig(api);
        var version = (string?)(await rig.CallAsync("get_risk_flags", new JsonObject { ["risk_id"] = 1 })).Data!["flags_version"];
        JsonObject Arguments(int flag) => new()
        {
            ["risk_id"] = 1, ["flags_version"] = version, ["flag"] = flag, ["reason"] = "A failover server now takes over."
        };
        var read = api.Requests.Count;

        var gate = await rig.CallAsync("retract_risk_flag", Arguments(1));
        Assert.Equal(AgentToolErrors.RefusedByRule, gate.Status);
        Assert.Equal(read, api.Requests.Count);
        var answer = await rig.CallAsync("retract_risk_flag", Arguments(6));

        Assert.False(answer.IsError, answer.Body);
        Assert.Single(prompter.WritePrompts);
        var written = Assert.Single(Sent(api), s => !s.Request.StartsWith("GET ", StringComparison.Ordinal));
        Assert.Equal(("POST /RiskFlags/Risks/1/Flags/6/Withdraw", (string?)rig.Agent.Id), written);
    }
}
