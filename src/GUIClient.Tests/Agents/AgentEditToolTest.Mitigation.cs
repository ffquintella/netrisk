using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DAL.Entities;
using GUIClient.Agents;
using GUIClient.Agents.ReadTools;
using Model.DTO;
using Model.Exceptions;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M77 (T498, S67): plan_risk_mitigation and update_risk_mitigation. Each writes only a mitigation's descriptive and
/// planning fields, through the ClientServices calls the mitigation screen uses; refuses a stale version at prepare and at
/// the write, a closed risk, a value outside NetRisk's lists, completing a mitigation and any undeclared argument; shows the
/// user every field by name, including the status NetRisk itself sets; and writes nothing on any refusal.
/// </summary>
public partial class AgentEditToolTest
{
    // ---- plan_risk_mitigation ----------------------------------------------------------------------------------------

    [Fact]
    public async Task TestPlanRiskMitigationCreatesThePlanAsTheScreenDoesAndShowsEveryFieldByName()
    {
        var (rig, f, prompter) = Approved();
        var arguments = With(f.ArgumentsFor("plan_risk_mitigation"), "security_requirements", "MFA for every payroll login");

        var answer = await rig.CallAsync("plan_risk_mitigation", arguments);

        Assert.False(answer.IsError, answer.Body);
        var sent = Assert.Single(f.CreatedMitigations);
        Assert.Equal((1, 1, 2, 1, new DateOnly(2027, 3, 31), 0), (sent.RiskId, sent.PlanningStrategy, sent.MitigationEffort,
            sent.MitigationCost, sent.PlanningDate, sent.MitigationPercent));
        // The screen's defaults: the signed-in user owns and submits it; texts not sent are empty, never null.
        Assert.Equal((AgentRig.UserId, AgentRig.UserId), (sent.MitigationOwner, sent.SubmittedBy));
        Assert.Equal(("Enforce MFA on the payroll portal", "MFA for every payroll login", ""),
            (sent.CurrentSolution, sent.SecurityRequirements, sent.SecurityRecommendations));
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("mitigation_strategy", null, "Mitigate"), ("mitigation_effort", null, "Considerable"), ("mitigation_cost", null, "Low"),
            ("planning_date", null, "2027-03-31"), ("percent_complete", null, "0%"),
            ("mitigation_owner", null, $"#{AgentRig.UserId} (Ana Analyst)"),
            ("current_solution", null, "Enforce MFA on the payroll portal"),
            ("security_requirements", null, "MFA for every payroll login"),
            ("status", "New", "Mitigation Planned") // what MitigationsService.Create does to the risk: shown, not chosen
        }, prompt.Changes.Select(c => (c.Field, c.Before, c.After)));
        Assert.Equal(new AgentItemRef(AgentItemKinds.Risk, 1), prompt.Item);
        Assert.Equal("created", (string?)answer.Data!["outcome"]);
        Assert.Equal("risk", (string?)answer.Data["item_type"]);
        Assert.Equal(f.RiskVersion(f.Risk), (string?)answer.Data["version"]); // the risk's new version: status and link moved
        Assert.DoesNotContain("Enforce MFA", answer.Body);                    // the agent's text is not echoed
        // Only the creation: no risk save, no team or file call, no status written by the agent.
        f.Risks.DidNotReceive().SaveRisk(Arg.Any<Risk>());
        f.Mitigations.DidNotReceive().AssociateMitigationToTeam(Arg.Any<int>(), Arg.Any<int>());
        f.Mitigations.DidNotReceive().Save(Arg.Any<MitigationDto>());
    }

    [Fact]
    public async Task TestPlanRiskMitigationRefusesARiskThatAlreadyHasOneAndPointsToTheUpdate()
    {
        var (rig, f, prompter) = Approved();
        f.Mitigation = new Mitigation { Id = 11, RiskId = 1, MitigationPercent = 30 };

        var answer = await rig.CallAsync("plan_risk_mitigation", f.ArgumentsFor("plan_risk_mitigation"));

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        Assert.Contains("update_risk_mitigation", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("Closed")]
    [InlineData("Accepted")] // a status NetRisk's register does not know: never moved to Mitigation Planned by an agent
    [InlineData(null)]
    public async Task TestPlanRiskMitigationNeverReopensOrMovesARiskOutOfAStatusItDoesNotPlanFrom(string? status)
    {
        // MitigationsService.Create sets the risk to Mitigation Planned whatever it was, with no state-machine check: on a
        // closed risk that would reopen it without RequireCloseRisk. The tool refuses before the user is asked.
        var (rig, f, prompter) = Approved();
        f.Risk.Status = status!;

        var answer = await rig.CallAsync("plan_risk_mitigation", f.ArgumentsFor("plan_risk_mitigation"));

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData(true)]  // the read fails (a 403 or a 5xx): could not tell
    [InlineData(false)] // the risk names a mitigation the server then says does not exist
    public async Task TestPlanRiskMitigationFailsClosedWhenItCannotTellWhetherOneExists(bool readFails)
    {
        var (rig, f, prompter) = Approved();
        if (readFails) f.MitigationReadFailure = new RestComunicationException("Error getting risk mitigation");
        else f.Risk.MitigationId = 9;

        var answer = await rig.CallAsync("plan_risk_mitigation", f.ArgumentsFor("plan_risk_mitigation"));

        Assert.Equal(AgentToolErrors.NoAnswer, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    public static TheoryData<string, JsonNode?, string> MitigationRefusals() => new()
    {
        { "strategy_id", 99, AgentToolErrors.NotFound },        // not on GET /Mitigations/Strategies
        { "effort_id", 99, AgentToolErrors.NotFound },          // not on GET /Mitigations/Efforts
        { "cost_id", 99, AgentToolErrors.NotFound },            // not on GET /Mitigations/Costs
        { "planning_date", "31/03/2027", AgentToolErrors.Invalid },
        { "planning_date", "2027-02-30", AgentToolErrors.Invalid },
        { "planning_date", "1999-12-31", AgentToolErrors.Invalid },
        { "planning_date", null, AgentToolErrors.Invalid },     // required on a plan
        { "percent_complete", 1, AgentToolErrors.Invalid },     // any progress at all: S67 D4 (residual and appetite)
        { "percent_complete", 99, AgentToolErrors.Invalid },
        { "percent_complete", 100, AgentToolErrors.Invalid },
        { "percent_complete", -1, AgentToolErrors.Invalid },
        { "percent_complete", 101, AgentToolErrors.Invalid },
        { "strategy_id", null, AgentToolErrors.Invalid },       // required on a plan
        { "current_solution", "bell\u0007", AgentToolErrors.Invalid },
        { "current_solution", new string('a', AgentEditLimits.TextLength + 1), AgentToolErrors.Invalid },
        { "security_requirements", string.Join("\n", Enumerable.Repeat("line", AgentEditLimits.MaxLines + 1)), AgentToolErrors.Invalid },
        { "security_recommendations", "password=hunter2", AgentToolErrors.Invalid }
    };

    [Theory]
    [MemberData(nameof(MitigationRefusals))]
    public async Task TestPlanRiskMitigationRefusesAValueOutsideNetRisksListsOrBoundsWithoutADialog(string argument, JsonNode? value,
        string status)
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync("plan_risk_mitigation", With(f.ArgumentsFor("plan_risk_mitigation"), argument, value?.DeepClone()));

        Assert.Equal(status, answer.Status);
        Assert.DoesNotContain("hunter2", answer.Body);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestPlanRiskMitigationRefusesAStaleRiskVersionAtPrepareAndAPlanMadeWhileTheDialogWasOpen()
    {
        // At prepare: the risk changed after the agent read it.
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor("plan_risk_mitigation");
        f.Risk.Notes = "Changed by someone else";
        var stale = await rig.CallAsync("plan_risk_mitigation", arguments);
        Assert.Equal(AgentToolErrors.Stale, stale.Status);
        Assert.Empty(prompter.WritePrompts);

        // At the write: someone planned one while the dialog was open, on a legacy row whose risk does not name it — the
        // risk's version did not move, the strict re-read still stops it.
        var g = new AgentEditFixtures();
        var late = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                g.Mitigation = new Mitigation { Id = 12, RiskId = 1 };
                return Task.FromResult(true);
            }
        };
        var answer = await AgentReadRig.OverAllFixtures(edits: g, prompter: late).CallAsync("plan_risk_mitigation");

        Assert.Single(late.WritePrompts);
        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        Assert.Contains("Nothing was written", (string?)answer.Structured["message"]);
        AssertNothingWritten(f);
        AssertNothingWritten(g);
    }

    [Fact]
    public async Task TestPlanRiskMitigationRefusesARiskClosedWhileTheDialogWasOpen()
    {
        // The risk is closed by someone else while the user looks at the plan: creating it now would reopen the risk
        // (MitigationsService.Create sets Mitigation Planned), so the write stops on the moved risk version.
        var f = new AgentEditFixtures();
        var late = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                f.Risk.Status = "Closed";
                return Task.FromResult(true);
            }
        };

        var answer = await AgentReadRig.OverAllFixtures(edits: f, prompter: late).CallAsync("plan_risk_mitigation");

        Assert.Single(late.WritePrompts);
        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        Assert.Contains("Nothing was written", (string?)answer.Structured["message"]);
        Assert.Equal("Closed", f.Risk.Status);
        AssertNothingWritten(f);
    }

    // ---- S67 D4: progress feeds the residual the risk appetite gates read, so an agent never raises it ----------------

    [Theory]
    [InlineData(1)]
    [InlineData(50)]
    [InlineData(99)]
    [InlineData(100)]
    public async Task TestPlanRiskMitigationNeverRecordsProgressBecauseItLowersTheResidualTheAppetiteGatesRead(int percent)
    {
        // Residual = inherent x (1 - progress) (MitigationPercentResidualStrategy), and the appetite's ceiling and
        // dual-approval threshold route an acceptance on the residual (RiskWorkflowService, RiskAcceptancesService): a plan
        // at 99% could turn a refused acceptance into an allowed one with no second approver. A plan starts at 0.
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync("plan_risk_mitigation", With(f.ArgumentsFor("plan_risk_mitigation"), "percent_complete", percent));

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        var message = (string?)answer.Structured["message"];
        Assert.Contains("residual", message);
        Assert.Contains("appetite", message);
        Assert.Contains("desktop", message);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestPlanRiskMitigationAcceptsAnExplicitZeroProgress()
    {
        var (rig, f, _) = Approved();

        var answer = await rig.CallAsync("plan_risk_mitigation", With(f.ArgumentsFor("plan_risk_mitigation"), "percent_complete", 0));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(0, Assert.Single(f.CreatedMitigations).MitigationPercent);
    }

    [Theory]
    [InlineData(40, 41, "refused")]   // the smallest raise
    [InlineData(40, 60, "refused")]
    [InlineData(40, 100, "refused")]  // completing it
    [InlineData(40, 40, "unchanged")] // keeping it
    [InlineData(40, 39, "written")]   // lowering it only adds open work and raises the residual
    [InlineData(40, 0, "written")]
    [InlineData(100, 100, "unchanged")]
    [InlineData(100, 99, "written")]
    [InlineData(0, 1, "refused")]
    public async Task TestUpdateRiskMitigationMayKeepOrLowerProgressButNeverRaiseIt(int current, int sent, string expected)
    {
        var (rig, f, prompter) = Approved();
        f.OpenRiskMitigation.MitigationPercent = current;

        var answer = await rig.CallAsync("update_risk_mitigation", new JsonObject
        {
            ["risk_id"] = 2, ["version"] = AgentVersions.Mitigation(f.OpenRiskMitigation), ["percent_complete"] = sent
        });

        switch (expected)
        {
            case "refused":
                Assert.Equal(AgentToolErrors.Invalid, answer.Status);
                Assert.Contains("residual", (string?)answer.Structured["message"]);
                Assert.Contains("appetite", (string?)answer.Structured["message"]);
                Assert.Empty(prompter.WritePrompts);
                AssertNothingWritten(f);
                break;
            case "unchanged":
                Assert.Equal("unchanged", (string?)answer.Data!["outcome"]);
                AssertNothingWritten(f);
                break;
            default:
                Assert.False(answer.IsError, answer.Body);
                Assert.Equal(sent, Assert.Single(f.SavedMitigations).MitigationPercent);
                break;
        }
    }

    // ---- update_risk_mitigation --------------------------------------------------------------------------------------

    [Fact]
    public async Task TestUpdateRiskMitigationChangesOnlyTheNamedFieldsAndKeepsEveryOther()
    {
        var (rig, f, prompter) = Approved();
        var m = f.OpenRiskMitigation;
        var kept = (m.Id, m.RiskId, m.SubmissionDate, m.MitigationEffort, m.MitigationCost, m.MitigationOwner, m.SubmittedBy,
            m.SecurityRequirements);
        var arguments = new JsonObject
        {
            ["risk_id"] = 2, ["version"] = AgentVersions.Mitigation(m), ["strategy_id"] = 2, ["planning_date"] = "2027-06-30",
            ["percent_complete"] = 25, ["security_recommendations"] = "Review the reconciliation monthly"
        };

        var answer = await rig.CallAsync("update_risk_mitigation", arguments);

        Assert.False(answer.IsError, answer.Body);
        var saved = Assert.Single(f.SavedMitigations);
        // The owner and the submitter are kept (the screen restamps the submitter; an agent changes no person field).
        Assert.Equal(kept, (saved.Id, saved.RiskId, saved.SubmissionDate, saved.MitigationEffort, saved.MitigationCost,
            saved.MitigationOwner, saved.SubmittedBy, saved.SecurityRequirements));
        Assert.Equal((2, new DateOnly(2027, 6, 30), 25, "Review the reconciliation monthly"),
            (saved.PlanningStrategy, saved.PlanningDate, saved.MitigationPercent, saved.SecurityRecommendations));
        Assert.StartsWith("Manual reconciliation", saved.CurrentSolution);
        Assert.True(saved.LastUpdate > new DateTime(2026, 3, 2));
        Assert.Equal(new (string, string?, string?)[]
        {
            ("mitigation_strategy", "Mitigate", "Transfer"), ("planning_date", "2027-01-31", "2027-06-30"),
            ("percent_complete", "40%", "25%"), ("security_recommendations", "", "Review the reconciliation monthly")
        }, Assert.Single(prompter.WritePrompts).Changes.Select(c => (c.Field, c.Before, c.After)));
        Assert.Equal(AgentVersions.Mitigation(f.OpenRiskMitigation), (string?)answer.Data!["version"]);
        // Nothing of the risk, its status or the mitigation's teams is written.
        f.Risks.DidNotReceive().SaveRisk(Arg.Any<Risk>());
        f.Mitigations.DidNotReceive().Create(Arg.Any<MitigationDto>());
        f.Mitigations.DidNotReceive().DeleteTeamsAssociations(Arg.Any<int>());
        f.Mitigations.DidNotReceive().AssociateMitigationToTeam(Arg.Any<int>(), Arg.Any<int>());
        Assert.Equal("New", f.OpenRisk.Status);
    }

    [Fact]
    public async Task TestUpdateRiskMitigationRefusesARiskWithoutOneAndPointsToThePlan()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync("update_risk_mitigation", new JsonObject
        {
            ["risk_id"] = 1, ["version"] = AgentVersions.Mitigation(f.OpenRiskMitigation), ["current_solution"] = "Patch"
        });

        Assert.Equal(AgentToolErrors.NotFound, answer.Status);
        Assert.Contains("plan_risk_mitigation", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestUpdateRiskMitigationRefusesAStaleVersionAtPrepareAndAtTheWrite()
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor("update_risk_mitigation");
        f.OpenRiskMitigation.MitigationPercent = 50; // someone recorded progress after the agent read it
        var stale = await rig.CallAsync("update_risk_mitigation", arguments);
        Assert.Equal(AgentToolErrors.Stale, stale.Status);
        Assert.Contains("get_risk_mitigation", (string?)stale.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);

        var g = new AgentEditFixtures();
        var late = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                g.OpenRiskMitigation.PlanningDate = new DateOnly(2027, 12, 31);
                return Task.FromResult(true);
            }
        };
        var answer = await AgentReadRig.OverAllFixtures(edits: g, prompter: late).CallAsync("update_risk_mitigation");
        Assert.Single(late.WritePrompts);
        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        AssertNothingWritten(f);
        AssertNothingWritten(g);
    }

    [Fact]
    public async Task TestUpdateRiskMitigationNeverCompletesAMitigationNorChangesAClosedRisksPlan()
    {
        var (rig, f, prompter) = Approved();
        var complete = await rig.CallAsync("update_risk_mitigation",
            With(f.ArgumentsFor("update_risk_mitigation"), "percent_complete", 100));
        Assert.Equal(AgentToolErrors.Invalid, complete.Status);

        f.OpenRisk.Status = "Closed";
        var closed = await rig.CallAsync("update_risk_mitigation", f.ArgumentsFor("update_risk_mitigation"));
        Assert.Equal(AgentToolErrors.Invalid, closed.Status);
        Assert.Contains("closed", (string?)closed.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);

        // Closed while the dialog was open: stopped at the write.
        var g = new AgentEditFixtures();
        var late = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                g.OpenRisk.Status = "Closed";
                return Task.FromResult(true);
            }
        };
        var answer = await AgentReadRig.OverAllFixtures(edits: g, prompter: late).CallAsync("update_risk_mitigation");
        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        AssertNothingWritten(g);
    }

    [Fact]
    public async Task TestUpdateRiskMitigationWithNothingToChangeIsRefusedAndAnUnchangedValueWritesNothing()
    {
        var (rig, f, prompter) = Approved();
        var nothing = await rig.CallAsync("update_risk_mitigation", new JsonObject
        {
            ["risk_id"] = 2, ["version"] = AgentVersions.Mitigation(f.OpenRiskMitigation)
        });
        var same = await rig.CallAsync("update_risk_mitigation", new JsonObject
        {
            ["risk_id"] = 2, ["version"] = AgentVersions.Mitigation(f.OpenRiskMitigation), ["percent_complete"] = 40,
            ["strategy_id"] = 1
        });

        Assert.Equal(AgentToolErrors.Invalid, nothing.Status);
        Assert.False(same.IsError, same.Body);
        Assert.Equal("unchanged", (string?)same.Data!["outcome"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("plan_risk_mitigation", "owner_id")]
    [InlineData("plan_risk_mitigation", "mitigation_owner")]
    [InlineData("plan_risk_mitigation", "status")]
    [InlineData("plan_risk_mitigation", "submitted_by")]
    [InlineData("plan_risk_mitigation", "team_id")]
    [InlineData("update_risk_mitigation", "owner_id")]
    [InlineData("update_risk_mitigation", "risk_status")]
    [InlineData("update_risk_mitigation", "mitigation_percent")]
    [InlineData("update_risk_mitigation", "team_id")]
    [InlineData("update_risk_mitigation", "move_to_risk_id")]
    public async Task TestTheMitigationToolsRefuseAnyUndeclaredArgumentWithoutEchoingIt(string tool, string name)
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(tool, With(f.ArgumentsFor(tool), name, 5));

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        Assert.DoesNotContain(name, (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestGetRiskMitigationHandsOutTheVersionUpdateRiskMitigationAccepts()
    {
        var f = new AgentEditFixtures();
        var reads = new AgentReadFixtures();
        var tools = AgentReadToolCatalog.Create(reads.Services() with { Risks = f.Risks, Mitigations = f.Mitigations },
            Array.Empty<IAgentTool>()).Concat(f.Catalog()).ToList();
        var prompter = Approving();
        var rig = AgentReadRig.OverTools(tools, AgentClassificationOptions.Off, AgentReadRig.Everything(), prompter: prompter);

        var read = await rig.CallAsync("get_risk_mitigation", new JsonObject { ["risk_id"] = 2 });
        var version = (string?)read.Data!["version"];
        Assert.Equal(AgentVersions.Mitigation(f.OpenRiskMitigation), version);
        var write = await rig.CallAsync("update_risk_mitigation", With(f.ArgumentsFor("update_risk_mitigation"), "version", version));

        Assert.False(write.IsError, write.Body);
        Assert.Single(f.SavedMitigations);
        Assert.NotEqual(version, (string?)write.Data!["version"]); // the record moved
    }

    [Theory]
    [InlineData("plan_risk_mitigation")]
    [InlineData("update_risk_mitigation")]
    public async Task TestEachMitigationWriteRunsInsideTheAgentsHeaderScope(string tool)
    {
        // The X-NetRisk-Agent header is added to every request made inside AgentCallContext (AgentContextHandler); the write
        // call itself ran inside it, naming this agent — so the server logs and audits it as made through an agent.
        var (rig, f, _) = Approved();

        var answer = await rig.CallAsync(tool, f.ArgumentsFor(tool));

        Assert.False(answer.IsError, answer.Body);
        var (_, agent) = Assert.Single(f.WriteScopes);
        Assert.Equal(rig.Agent.Id, agent);
        Assert.Null(ClientServices.Http.AgentCallContext.Current);
    }

    [Theory]
    [InlineData("plan_risk_mitigation", "third-line")]
    [InlineData("plan_risk_mitigation", "plan_mitigations")]
    [InlineData("update_risk_mitigation", "third-line")]
    public async Task TestAMitigationWriteWithoutItsRouteRuleOrByTheThirdLineIsForbiddenAndWritesNothing(string tool, string lacking)
    {
        var f = new AgentEditFixtures();
        var user = AgentRig.DefaultUser(lacking == "third-line"
            ? AgentReadRig.AllCatalogKeys().Append(Model.DecisionCycle.ThirdLineAssurance.PermissionKey).ToArray()
            : AgentReadRig.AllCatalogKeys().Where(k => k != lacking).ToArray());
        var prompter = Approving();
        var rig = AgentReadRig.OverAllFixtures(user: user, edits: f, prompter: prompter);

        var answer = await rig.CallAsync(tool, f.ArgumentsFor(tool));

        Assert.Equal("forbidden", answer.Status);
        Assert.Empty(prompter.WritePrompts);
        Assert.Empty(f.Mitigations.ReceivedCalls());
        AssertNothingWritten(f);
    }
}
