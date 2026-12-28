using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.Agents;
using Model.Exceptions;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M72 (T464, T468): the risk-review tools — update_risk_classification, close_risk and set_risk_response_plan. Each
/// takes values only from NetRisk's own lists, refuses a stale version at prepare and again at the write, shows the user
/// the change by name, and writes nothing on any refusal. None reopens a risk.
/// </summary>
public partial class AgentEditToolTest
{
    private static (AgentReadRig Rig, AgentEditFixtures Fixtures, ScriptedPrompter Prompter) Approved(AgentEditFixtures? fixtures = null)
    {
        var f = fixtures ?? new AgentEditFixtures();
        var prompter = Approving();
        return (AgentReadRig.OverAllFixtures(edits: f, prompter: prompter), f, prompter);
    }

    /// <summary>Risk 1 as a reviewer finds it: category Access, source Process, owner Ana, no manager, entity Payroll.</summary>
    private static AgentEditFixtures Reviewed()
    {
        var f = new AgentEditFixtures();
        (f.Risk.Category, f.Risk.Source, f.Risk.Owner, f.Risk.Manager) = (1, 2, 4, (int?)null);
        return f;
    }

    // ---- update_risk_classification ----------------------------------------------------------------------------------

    [Fact]
    public async Task TestUpdateRiskClassificationWritesInTheFixedOrderAndShowsEveryChangeByName()
    {
        var (rig, f, prompter) = Approved(Reviewed());
        var arguments = new JsonObject
        {
            ["risk_id"] = 1, ["version"] = f.RiskVersion(f.Risk), ["category_id"] = 2, ["source_id"] = 1, ["entity_id"] = 2,
            ["owner_id"] = 5, ["manager_id"] = 4, ["likelihood"] = 4, ["impact"] = 5
        };

        var answer = await rig.CallAsync("update_risk_classification", arguments);

        Assert.False(answer.IsError, answer.Body);
        Received.InOrder(() =>
        {
            f.Risks.SaveRisk(Arg.Is<Risk>(r => r.Id == 1 && r.Category == 2 && r.Source == 1 && r.Owner == 5 && r.Manager == 4
                                                && r.Subject == "Ransomware on payroll" && r.Status == "New"));
            f.Risks.AssociateEntityToRisk(1, 2);
            f.Risks.SaveRiskScoring(Arg.Is<RiskScoring>(s => s.Id == 1 && s.ScoringMethod == 1 && s.ClassicLikelihood == 4
                                                             && s.ClassicImpact == 5 && Math.Abs(s.CalculatedRisk - 20) < 0.001));
        });
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("category", "Access", "Monitoring"), ("source", "Process", "People"), ("owner", "Ana Lima", "Bruno Reis"),
            ("manager", null, "Ana Lima"), ("entity", "Payroll (#1)", "Billing (#2)"), ("likelihood", "2 (Unlikely)", "4 (Likely)"),
            ("impact", "3 (Moderate)", "5 (Extreme)"), ("score", "4.5", "20")
        }, prompt.Changes.Select(c => (c.Field, c.Before, c.After)));
        Assert.Empty(prompt.Acknowledgements ?? Array.Empty<string>());
        Assert.Equal(new[] { "category", "source", "owner", "manager", "entity", "likelihood", "impact", "score" },
            answer.Data!["changed_fields"]!.AsArray().Select(n => (string)n!));
        // The people list is read from the API every time, never from the GUI's process-wide cache.
        await f.Users.Received().GetAllAsync(true);
        await f.Users.DidNotReceive().GetAllAsync(false);
        // T572: the new and the old entity are read by id; the whole entity map is never downloaded for them.
        await f.Entities.Received().GetByIdFromServerAsync(2);
        await f.Entities.Received().GetByIdFromServerAsync(1);
        await f.Entities.DidNotReceive().GetAllFromServerAsync(Arg.Any<bool>());
    }

    public static TheoryData<string, JsonNode?, string> ClassificationRefusals() => new()
    {
        { "category_id", 99, AgentToolErrors.NotFound },     // not on GET /Risks/Categories
        { "source_id", 99, AgentToolErrors.NotFound },       // not on GET /Risks/Sources
        { "owner_id", 9, AgentToolErrors.NotFound },         // not on list_risk_assignees
        { "manager_id", 9, AgentToolErrors.NotFound },
        { "entity_id", 99, AgentToolErrors.NotFound },
        { "likelihood", 6, AgentToolErrors.Invalid },        // not on GET /Risks/Probabilities
        { "impact", 0, AgentToolErrors.Invalid },
        { "likelihood", "3", AgentToolErrors.Invalid },      // not an integer
        { "risk_id", 99, AgentToolErrors.NotFound }
    };

    [Theory]
    [MemberData(nameof(ClassificationRefusals))]
    public async Task TestUpdateRiskClassificationRefusesAValueOutsideNetRisksListsWithoutADialog(string argument, JsonNode? value,
        string status)
    {
        var (rig, f, prompter) = Approved(Reviewed());
        var arguments = new JsonObject { ["risk_id"] = 1, ["version"] = f.RiskVersion(f.Risk), ["category_id"] = 2 };
        arguments[argument] = value?.DeepClone();

        var answer = await rig.CallAsync("update_risk_classification", arguments);

        Assert.Equal(status, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData(3)]    // FAIR-lite
    [InlineData(null)] // no score at all
    public async Task TestUpdateRiskClassificationRefusesALikelihoodOrImpactOnARiskNotScoredClassically(int? method)
    {
        var (rig, f, prompter) = Approved(Reviewed());
        if (method is { } m) f.Scorings[1].ScoringMethod = m;
        else f.Scorings.Remove(1);

        var likelihood = await rig.CallAsync("update_risk_classification",
            new JsonObject { ["risk_id"] = 1, ["version"] = f.RiskVersion(f.Risk), ["likelihood"] = 3 });
        var impact = await rig.CallAsync("update_risk_classification",
            new JsonObject { ["risk_id"] = 1, ["version"] = f.RiskVersion(f.Risk), ["impact"] = 3 });

        Assert.Equal(AgentToolErrors.ScoringMethod, likelihood.Status);
        Assert.Equal(AgentToolErrors.ScoringMethod, impact.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestUpdateRiskClassificationRefusesAScoreNetRiskCannotComputeAndAnEmptyChange()
    {
        var (rig, f, prompter) = Approved(Reviewed());
        f.Risks.GetRiskScore(4, 3).Returns(0f); // RisksRestService answers 0 when the call fails

        var zero = await rig.CallAsync("update_risk_classification",
            new JsonObject { ["risk_id"] = 1, ["version"] = f.RiskVersion(f.Risk), ["likelihood"] = 4 });
        var nothing = await rig.CallAsync("update_risk_classification",
            new JsonObject { ["risk_id"] = 1, ["version"] = f.RiskVersion(f.Risk) });
        var same = await rig.CallAsync("update_risk_classification",
            new JsonObject { ["risk_id"] = 1, ["version"] = f.RiskVersion(f.Risk), ["category_id"] = 1, ["owner_id"] = 4 });

        Assert.Equal(AgentToolErrors.NoAnswer, zero.Status);
        Assert.Equal(AgentToolErrors.Invalid, nothing.Status);
        Assert.Equal("unchanged", (string?)same.Data!["outcome"]); // already so: no dialog, no write
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestUpdateRiskClassificationReportsWhatDidNotLandWhenALaterWriteFails()
    {
        // The server has no transaction across PUT /Risks, PUT …/Entity and PUT …/Scoring: when the entity link fails after
        // the risk was saved, the answer names the fields that did not land and never says "nothing was written".
        var (rig, f, _) = Approved(Reviewed());
        f.Risks.When(r => r.AssociateEntityToRisk(Arg.Any<int>(), Arg.Any<int>()))
            .Do(_ => throw new RestComunicationException("Error adding entity for risk"));

        var answer = await rig.CallAsync("update_risk_classification", new JsonObject
        {
            ["risk_id"] = 1, ["version"] = f.RiskVersion(f.Risk), ["category_id"] = 2, ["entity_id"] = 2, ["likelihood"] = 4
        });

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(McpDispatcher.WrittenPartially, answer.Status);
        Assert.Equal(new[] { "category" }, answer.Structured["changed_fields"]!.AsArray().Select(n => (string)n!));
        Assert.Equal(new[] { "entity", "likelihood", "score" }, answer.Structured["not_written"]!.AsArray().Select(n => (string)n!));
        f.Risks.Received(1).SaveRisk(Arg.Any<Risk>());
        f.Risks.DidNotReceive().SaveRiskScoring(Arg.Any<RiskScoring>());
    }

    [Fact]
    public async Task TestUpdateRiskClassificationWhoseFirstWriteFailsReportsNothingWritten()
    {
        var (rig, f, _) = Approved(Reviewed());
        f.Risks.When(r => r.SaveRisk(Arg.Any<Risk>())).Do(_ => throw new RestComunicationException("Error saving risk"));

        var answer = await rig.CallAsync("update_risk_classification", new JsonObject
        {
            ["risk_id"] = 1, ["version"] = f.RiskVersion(f.Risk), ["category_id"] = 2, ["entity_id"] = 2
        });

        Assert.True(answer.IsError, answer.Body);
        Assert.Equal(AgentToolErrors.ServerError, answer.Status);
        f.Risks.DidNotReceive().AssociateEntityToRisk(Arg.Any<int>(), Arg.Any<int>());
    }

    // ---- close_risk ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestCloseRiskPostsTheClosureWithTheReasonAsItsNoteAndShowsItByName()
    {
        var (rig, f, prompter) = Approved();
        var arguments = With(f.ArgumentsFor("close_risk"), "superseded_by_risk_id", 2);

        var answer = await rig.CallAsync("close_risk", arguments);

        Assert.False(answer.IsError, answer.Body);
        var closure = Assert.Single(f.Closures);
        Assert.Equal((1, 2, "Merged into the payroll fraud risk after the review.", (int?)2),
            (closure.RiskId, closure.CloseReason, closure.Note, closure.SupersededByRiskId));
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("status", "New", "Closed"), ("close_reason", null, "Superseded"),
            ("reason", null, "Merged into the payroll fraud risk after the review."), ("superseded_by", null, "#2 Payroll fraud")
        }, prompt.Changes.Select(c => (c.Field, c.Before, c.After)));
        Assert.Empty(prompt.Acknowledgements ?? Array.Empty<string>());
        await f.Risks.DidNotReceive().ReopenRiskAsync(Arg.Any<int>());
        Assert.DoesNotContain("Merged into", answer.Body); // the agent's text is not echoed
    }

    public static TheoryData<int?, bool, string[]> OpenWork() => new()
    {
        { 40, false, new[] { "AgentAckActiveMitigationMSG" } },
        { null, true, new[] { "AgentAckReviewRequestedMSG" } },
        { 99, true, new[] { "AgentAckActiveMitigationMSG", "AgentAckReviewRequestedMSG" } }
    };

    [Theory]
    [MemberData(nameof(OpenWork))]
    public async Task TestCloseRiskRefusesOpenWorkWithoutAcceptAndAsksForTheAcknowledgementWithIt(int? mitigationPercent,
        bool reviewRequested, string[] acknowledgements)
    {
        var (rig, f, prompter) = Approved();
        if (mitigationPercent is { } percent)
        {
            f.Mitigation = new Mitigation { Id = 11, RiskId = 1, MitigationPercent = percent };
            f.Risk.MitigationId = 11;
        }
        f.Risk.ReviewRequested = reviewRequested;

        var refused = await rig.CallAsync("close_risk", f.ArgumentsFor("close_risk"));
        Assert.Equal(AgentToolErrors.OpenWork, refused.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);

        var accepted = await rig.CallAsync("close_risk", With(f.ArgumentsFor("close_risk"), "accept_open_work", true));

        Assert.False(accepted.IsError, accepted.Body);
        Assert.Equal(acknowledgements, Assert.Single(prompter.WritePrompts).Acknowledgements);
        Assert.Single(f.Closures);
    }

    [Fact]
    public async Task TestCloseRiskTreatsAFinishedMitigationAsNoOpenWork()
    {
        var (rig, f, prompter) = Approved();
        f.Mitigation = new Mitigation { Id = 11, RiskId = 1, MitigationPercent = 100 };
        f.Risk.MitigationId = 11;

        var answer = await rig.CallAsync("close_risk", f.ArgumentsFor("close_risk"));

        Assert.False(answer.IsError, answer.Body);
        Assert.Empty(Assert.Single(prompter.WritePrompts).Acknowledgements ?? Array.Empty<string>());
    }

    [Fact]
    public async Task TestCloseRiskRefusesWhenItCannotTellWhetherTheMitigationIsOpen()
    {
        // The risk names a mitigation the read cannot return (MitigationRestService answers null for any failure): open
        // work cannot be ruled out, so nothing is put to the user.
        var (rig, f, prompter) = Approved();
        f.Risk.MitigationId = 11;

        var answer = await rig.CallAsync("close_risk", f.ArgumentsFor("close_risk"));

        Assert.Equal(AgentToolErrors.NoAnswer, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    /// <summary>
    /// Fails closed: a risk that names no mitigation (legacy rows may lack MitigationId) is not "no open work" when the
    /// mitigation read itself failed (403, 5xx, transport). Only the server's 404 says there is none.
    /// </summary>
    [Fact]
    public async Task TestCloseRiskRefusesWhenTheMitigationReadFailsEvenWithoutAMitigationId()
    {
        var (rig, f, prompter) = Approved();
        f.Risk.MitigationId = null;
        f.MitigationReadFailure = new RestComunicationException("Error getting risk mitigation: the server answered 500");

        var answer = await rig.CallAsync("close_risk", f.ArgumentsFor("close_risk"));

        Assert.Equal(AgentToolErrors.NoAnswer, answer.Status);
        Assert.Contains("could not tell", answer.Body);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestCloseRiskProceedsWhenTheServerSaysThereIsNoMitigation()
    {
        var (rig, f, prompter) = Approved();
        f.Risk.MitigationId = null; // the strict read answers null (404): the risk has none

        var answer = await rig.CallAsync("close_risk", f.ArgumentsFor("close_risk"));

        Assert.False(answer.IsError, answer.Body);
        Assert.Single(prompter.WritePrompts);
        Assert.Single(f.Closures);
    }

    [Theory]
    [InlineData(1, AgentToolErrors.Invalid)]  // itself
    [InlineData(99, AgentToolErrors.NotFound)] // does not exist or is not visible
    [InlineData(3, AgentToolErrors.Invalid)]  // closed
    public async Task TestCloseRiskRefusesASuccessorTheServerWouldRefuse(int successor, string status)
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync("close_risk", With(f.ArgumentsFor("close_risk"), "superseded_by_risk_id", successor));

        Assert.Equal(status, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    public static TheoryData<JsonNode?> RefusedReasons() => new()
    {
        "Too short",                                                     // 9 characters
        new string('a', 1001),                                           // over 1,000
        string.Join("\n", Enumerable.Repeat("line", 21)),                // over 20 lines
        "Closed: see vault:v1:3:c2VjcmV0LWlk for the evidence",          // a credential-like value
        "Closed after review\u0007 bell",                                // a control character
        "Closed after review \u202E reversed",                           // a formatting character
        (JsonNode?)null,                                                 // missing
        12345678901                                                      // not text
    };

    [Theory]
    [MemberData(nameof(RefusedReasons))]
    public async Task TestCloseRiskScreensItsReasonLikeEveryAgentText(JsonNode? reason)
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync("close_risk", With(f.ArgumentsFor("close_risk"), "reason", reason?.DeepClone()));

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestCloseRiskAcceptsTheBoundsOfItsReason()
    {
        var (rig, f, _) = Approved();

        var shortest = await rig.CallAsync("close_risk", With(f.ArgumentsFor("close_risk"), "reason", "Ten chars."));
        var longest = await rig.CallAsync("close_risk", With(f.ArgumentsFor("close_risk"), "reason", new string('a', 1000)));
        var lines = await rig.CallAsync("close_risk",
            With(f.ArgumentsFor("close_risk"), "reason", string.Join("\n", Enumerable.Repeat("line", 20))));

        Assert.All(new[] { shortest, longest, lines }, a => Assert.False(a.IsError, a.Body));
        Assert.Equal(3, f.Closures.Count);
    }

    [Theory]
    [InlineData("new_review")]
    [InlineData("countersignature")]
    [InlineData("gate_a")]
    public async Task TestCloseRiskRefusesWithoutADialogWhatTheServerWouldRefuse(string rule)
    {
        var (rig, f, prompter) = Approved();
        switch (rule)
        {
            case "new_review":
                f.Reviews.Add(new MgmtReview { Id = 1, RiskId = 1, Review = 1, SubmissionDate = new DateTime(2026, 3, 1) });
                f.Reviews.Add(new MgmtReview { Id = 2, RiskId = 1, Review = Model.Risks.ReviewCodes.RequestRiskReview,
                    SubmissionDate = new DateTime(2026, 4, 1) });
                break;
            case "countersignature":
                f.Reviews.Add(new MgmtReview { Id = 3, RiskId = 1, Review = 1, RequiresCountersignature = true,
                    SubmissionDate = new DateTime(2026, 4, 1) });
                break;
            default: f.GateAHolds = true; break;
        }

        var answer = await rig.CallAsync("close_risk", f.ArgumentsFor("close_risk"));

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestCloseRiskReadsTheReviewsOnlyWhenTheUserMayAndLeavesTheRestToTheServer()
    {
        // A user without a review permission cannot read the reviews (RequireMgmtReviewAccess), so the tool does not try;
        // the server still refuses such a closing (the earlier test's case) and that refusal is a clean error.
        var f = new AgentEditFixtures();
        f.Reviews.Add(new MgmtReview { Id = 2, RiskId = 1, Review = Model.Risks.ReviewCodes.RequestRiskReview });
        f.Risks.When(r => r.CloseRisk(Arg.Any<Closure>()))
            .Do(_ => throw new RuleBrokenException("The latest management review asked for another review", "invalid_transition"));
        var user = AgentRig.DefaultUser(AgentReadRig.AllCatalogKeys().Where(k => !k.StartsWith("review_", StringComparison.Ordinal))
            .ToArray());
        var prompter = Approving();
        var rig = AgentReadRig.OverAllFixtures(user: user, edits: f, prompter: prompter);

        var answer = await rig.CallAsync("close_risk", f.ArgumentsFor("close_risk"));

        f.Risks.DidNotReceive().GetRiskMgmtReviews(Arg.Any<int>());
        Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.DoesNotContain("asked for another review", answer.Body); // the server's own sentence is never relayed
        Assert.Equal(2, answer.Structured.Count);
    }

    [Fact]
    public async Task TestCloseRiskRefusesAClosedRiskAndAnUnknownReason()
    {
        var (rig, f, prompter) = Approved();

        var closed = await rig.CallAsync("close_risk", new JsonObject
        {
            ["risk_id"] = 3, ["version"] = f.RiskVersion(f.ClosedRisk), ["close_reason_id"] = 1, ["reason"] = "Closed twice by mistake."
        });
        var reason = await rig.CallAsync("close_risk", With(f.ArgumentsFor("close_risk"), "close_reason_id", 99));

        Assert.Equal(AgentToolErrors.Invalid, closed.Status);
        Assert.Equal(AgentToolErrors.NotFound, reason.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public void TestNoToolReopensAnUnarchivedRiskAndOnlyDeleteRiskDeletesOne()
    {
        // Reopening a closed risk (DELETE /Risks/{id}/Closure) stays human-only. M102 (T659, S80 D9): the one tool named for a
        // reopening takes a live archive entry, never a bare closure (TestReopeningTakesALiveArchiveEntryAlone).
        var names = AgentAllTools.Catalog().Select(t => t.Name).ToList();

        Assert.Equal(new[] { "reopen_risk_archive" }, names.Where(n => n.Contains("reopen", StringComparison.Ordinal)));
        // M79 (T508) delete_entity, M87 (T553) a question and an option of an assessment, M91 (T599) a host and M97 (T627,
        // S80 O1 answered 2026-12-22) a risk, M98 (T629–T631) an incident, a response plan and a plan's task, and M99 (T634)
        // a person's record, T635 a finding no import keeps, M100 (T638, T639) an assessment and a run, M102 (T642) a correlation between two risks, which both
        // stay, M104 (T649) a third party that is not in use, and M105 (T653) a legal requirement nothing cites: each always
        // confirmed with acknowledgement boxes. M108 (T660–T662): a process document, an evidence file and a timeline entry.
        // delete_risk is the only tool that deletes a risk; the other risk tools close it.
        Assert.Equal(new[]
            {
                "delete_assessment", "delete_assessment_evidence", "delete_assessment_option", "delete_assessment_question",
                "delete_assessment_run", "delete_entity", "delete_entity_document", "delete_finding", "delete_host",
                "delete_incident", "delete_incident_timeline_entry", "delete_legal_requirement", "delete_person",
                "delete_response_plan", "delete_response_plan_task", "delete_risk", "delete_risk_correlation", "delete_third_party"
            },
            names.Where(n => n.Contains("delete", StringComparison.Ordinal)).OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal(new[] { "delete_risk", "delete_risk_correlation" },
            names.Where(n => n.Contains("delete", StringComparison.Ordinal) && n.Contains("risk", StringComparison.Ordinal))
                .OrderBy(n => n, StringComparer.Ordinal));
        Assert.Contains("close_risk", names);
    }

    // ---- set_risk_response_plan ------------------------------------------------------------------------------------

    [Fact]
    public async Task TestSetRiskResponsePlanLinksAnExistingPlanByNameAndStatesTheIndexEffect()
    {
        var (rig, f, prompter) = Approved();
        f.Risk.IncidentResponsePlanId = 1;

        var answer = await rig.CallAsync("set_risk_response_plan", f.ArgumentsFor("set_risk_response_plan"));

        Assert.False(answer.IsError, answer.Body);
        await f.Risks.Received(1).AssociateRiskToIncidentResponsePlanAsync(1, 2);
        await f.Risks.DidNotReceive().UnlinkIncidentResponsePlanAsync(Arg.Any<int>());
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(("response_plan", "Ransomware playbook (#1)", "Payroll fraud playbook (#2)"),
            (Assert.Single(prompt.Changes).Field, prompt.Changes[0].Before, prompt.Changes[0].After));
        Assert.Equal("AgentRiskPlanSideEffectsMSG", prompt.SideEffectsKey);
    }

    [Fact]
    public async Task TestSetRiskResponsePlanClearsTheLinkThroughTheUnlinkRoute()
    {
        var (rig, f, prompter) = Approved();
        f.Risk.IncidentResponsePlanId = 1;

        var answer = await rig.CallAsync("set_risk_response_plan",
            new JsonObject { ["risk_id"] = 1, ["version"] = f.RiskVersion(f.Risk), ["clear"] = true });

        Assert.False(answer.IsError, answer.Body);
        await f.Risks.Received(1).UnlinkIncidentResponsePlanAsync(1);
        await f.Risks.DidNotReceive().AssociateRiskToIncidentResponsePlanAsync(Arg.Any<int>(), Arg.Any<int>());
        var change = Assert.Single(Assert.Single(prompter.WritePrompts).Changes);
        Assert.Equal(("Ransomware playbook (#1)", "(none)"), (change.Before, change.After));
    }

    [Fact]
    public async Task TestSetRiskResponsePlanRefusesAPlanItCannotReadExactlyLikeOneThatDoesNotExist()
    {
        // Plan 8 exists but the server refuses it to this user; plan 99 does not exist. The agent cannot tell them apart.
        var (rig, f, prompter) = Approved();

        var unreadable = await rig.CallAsync("set_risk_response_plan", With(f.ArgumentsFor("set_risk_response_plan"), "plan_id", 8));
        var missing = await rig.CallAsync("set_risk_response_plan", With(f.ArgumentsFor("set_risk_response_plan"), "plan_id", 99));

        Assert.Equal(AgentToolErrors.NotFound, unreadable.Status);
        Assert.Equal(missing.Structured.ToJsonString(), unreadable.Structured.ToJsonString());
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    public static TheoryData<string> PlanArgumentMixes() => new()
    {
        "{\"plan_id\":2,\"clear\":true}", "{}", "{\"clear\":false}", "{\"clear\":\"yes\"}"
    };

    [Theory]
    [MemberData(nameof(PlanArgumentMixes))]
    public async Task TestSetRiskResponsePlanTakesExactlyOneOfAPlanOrClear(string mix)
    {
        var (rig, f, prompter) = Approved();
        var arguments = JsonNode.Parse(mix)!.AsObject();
        arguments["risk_id"] = 1;
        arguments["version"] = f.RiskVersion(f.Risk);

        var answer = await rig.CallAsync("set_risk_response_plan", arguments);

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestSetRiskResponsePlanToTheCurrentPlanIsUnchanged()
    {
        var (rig, f, prompter) = Approved();
        f.Risk.IncidentResponsePlanId = 2;

        var answer = await rig.CallAsync("set_risk_response_plan", f.ArgumentsFor("set_risk_response_plan"));

        Assert.Equal("unchanged", (string?)answer.Data!["outcome"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- the dialog's words resolve in every shipped culture ------------------------------------------------------

    [Theory]
    [InlineData("Localization.resx")]
    [InlineData("Localization.en-US.resx")]
    [InlineData("Localization.pt-BR.resx")]
    public void TestEveryAcknowledgementAndSideEffectKeyOfTheReviewToolsResolvesIn(string file)
    {
        // A key that resolves nowhere renders as its own name: a box the user would tick without being told what.
        var values = System.Xml.Linq.XDocument.Load(GUIClient.Tests.Resources.EntityConfigurationSchema.ResourcePath(file)).Root!
            .Elements("data").ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");

        foreach (var key in GUIClient.Agents.EditTools.AgentRiskReviewTools.AcknowledgementKeys
                     .Append(GUIClient.Agents.EditTools.AgentRiskReviewTools.PlanSideEffectsKey))
            Assert.False(string.IsNullOrWhiteSpace(values.GetValueOrDefault(key)), $"{file} does not declare {key}");
    }

    [Fact]
    public async Task TestEveryAcknowledgementACloseCanAskForIsADeclaredKey()
    {
        // The keys the tool hands the dialog are exactly the declared ones the test above resolves, never another.
        var f = new AgentEditFixtures();
        f.Mitigation = new Mitigation { Id = 11, RiskId = 1, MitigationPercent = 10 };
        f.Risk.MitigationId = 11;
        f.Risk.ReviewRequested = true;
        var (rig, _, prompter) = Approved(f);

        await rig.CallAsync("close_risk", With(f.ArgumentsFor("close_risk"), "accept_open_work", true));

        Assert.Equal(GUIClient.Agents.EditTools.AgentRiskReviewTools.AcknowledgementKeys,
            Assert.Single(prompter.WritePrompts).Acknowledgements);
    }

    // ---- every review tool -----------------------------------------------------------------------------------------

    public static TheoryData<string> ReviewTools() => new() { "update_risk_classification", "close_risk", "set_risk_response_plan" };

    [Theory]
    [MemberData(nameof(ReviewTools))]
    public async Task TestEachReviewToolRefusesAStaleVersionAtPrepareAndAtWrite(string tool)
    {
        // At prepare: someone changed the risk after the agent read it. No dialog, nothing written.
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(tool);
        f.Risk.Notes = "Changed by someone else";

        var atPrepare = await rig.CallAsync(tool, arguments);

        Assert.Equal(AgentToolErrors.Stale, atPrepare.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);

        // At the write: someone changed the risk while the dialog was open. The dialog was shown; nothing is written.
        var g = new AgentEditFixtures();
        var waiting = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                g.RiskEntities[1] = 2; // someone moved the risk to another entity meanwhile
                return Task.FromResult(true);
            }
        };
        var atWrite = await AgentReadRig.OverAllFixtures(edits: g, prompter: waiting).CallAsync(tool, g.ArgumentsFor(tool));

        Assert.Single(waiting.WritePrompts);
        Assert.Equal(AgentToolErrors.Stale, atWrite.Status);
        Assert.Contains("changed after your change was prepared", (string?)atWrite.Structured["message"]);
        AssertNothingWritten(g);
    }

    [Theory]
    [MemberData(nameof(ReviewTools))]
    public async Task TestEachReviewToolAlwaysAsksAndADenialWritesNothing(string tool)
    {
        var f = new AgentEditFixtures();
        var prompter = new ScriptedPrompter(); // denies
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var answer = await rig.CallAsync(tool);

        Assert.Equal(AgentToolErrors.WriteDenied, answer.Status);
        Assert.Equal(tool, Assert.Single(prompter.WritePrompts).ToolName);
        AssertNothingWritten(f);
    }
}
