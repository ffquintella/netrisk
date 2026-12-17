using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using GUIClient.Agents.ReadTools;
using Model.Exceptions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M89 (T576–T579, S76, docs/features/agent-risk-link-tools.md): a risk's entity (set_risk_entity, unlink_risk_from_entity)
/// and its links to an assessment run, a run answer and a finding. Ids in and out, names to the user only; what the
/// dialog showed checked again after the approval; an existing link answered with no dialog; every refusal writes nothing.
/// </summary>
public partial class AgentEditToolTest
{
    private const string SetEntity = AgentRiskEntityTools.SetToolName;
    private const string UnlinkEntity = AgentRiskEntityTools.UnlinkToolName;

    public static TheoryData<string> RiskLinkTools() => new()
    {
        SetEntity, UnlinkEntity, AgentRiskLinkTools.LinkRunToolName, AgentRiskLinkTools.UnlinkRunToolName,
        AgentRiskLinkTools.LinkAnswerToolName, AgentRiskLinkTools.UnlinkAnswerToolName, AgentRiskLinkTools.LinkFindingToolName,
        AgentRiskLinkTools.UnlinkFindingToolName
    };

    public static TheoryData<string> PairLinkTools() => new()
    {
        AgentRiskLinkTools.LinkRunToolName, AgentRiskLinkTools.UnlinkRunToolName, AgentRiskLinkTools.LinkAnswerToolName,
        AgentRiskLinkTools.UnlinkAnswerToolName, AgentRiskLinkTools.LinkFindingToolName, AgentRiskLinkTools.UnlinkFindingToolName
    };

    private static List<(string Field, string? Before, string? After)> Rows(ScriptedPrompter prompter) =>
        Assert.Single(prompter.WritePrompts).Changes.Select(c => (c.Field, c.Before, c.After)).ToList();

    /// <summary>The association as the server keeps it: PUT /Risks/{id}/Entity replaces it.</summary>
    private static void AssociateLikeTheServer(AgentEditFixtures f) =>
        f.Risks.When(r => r.AssociateEntityToRisk(Arg.Any<int>(), Arg.Any<int>()))
            .Do(c => f.RiskEntities[c.ArgAt<int>(0)] = c.ArgAt<int>(1));

    // ---- set_risk_entity (T576) -----------------------------------------------------------------------------------------

    [Fact]
    public async Task TestSetRiskEntityFilesTheRiskUnderTheEntityInBothFieldsScopeFirst()
    {
        var (rig, f, prompter) = Approved();
        AssociateLikeTheServer(f);

        var answer = await rig.CallAsync(SetEntity, f.ArgumentsFor(SetEntity));

        Assert.False(answer.IsError, answer.Body);
        // The user sees both fields, each entity by name; the scope had none, the association was Payroll.
        Assert.Equal(new List<(string, string?, string?)>
        {
            (AgentRiskEntityTools.ScopeEntityField, null, "Billing (#2)"),
            (AgentRiskEntityTools.EntityField, "Payroll (#1)", "Billing (#2)")
        }, Rows(prompter));
        Assert.Equal(AgentRiskEntityTools.SetSideEffectsKey, prompter.WritePrompts[0].SideEffectsKey);
        // S76 D2: the scope first (PUT /Risks/{id}, the whole record with only entity_id changed), then the association.
        Received.InOrder(() =>
        {
            f.Risks.SaveRisk(Arg.Is<Risk>(r => r.Id == 1 && r.EntityId == 2 && r.Subject == "Ransomware on payroll"));
            f.Risks.AssociateEntityToRisk(1, 2);
        });
        Assert.Equal(new[] { "scope_entity", "entity" }, answer.Data!["changed_fields"]!.AsArray().Select(n => (string)n!));
        Assert.Equal(f.RiskVersion(f.Risk), (string?)answer.Data["version"]); // the new version, so a chain needs no re-read
        // Names are the user's: the agent gets field names and the version only.
        Assert.DoesNotContain("Billing", answer.Body);
        Assert.DoesNotContain("Payroll", answer.Body);
    }

    [Fact]
    public async Task TestSetRiskEntityWritesOnlyTheFieldThatDiffers()
    {
        var (rig, f, prompter) = Approved();
        f.Risk.EntityId = 2; // filed under Billing already; the association still says Payroll

        var answer = await rig.CallAsync(SetEntity, f.ArgumentsFor(SetEntity));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { AgentRiskEntityTools.EntityField }, Rows(prompter).Select(r => r.Field));
        f.Risks.DidNotReceive().SaveRisk(Arg.Any<Risk>());
        f.Risks.Received(1).AssociateEntityToRisk(1, 2);
    }

    [Fact]
    public async Task TestSetRiskEntityAlreadyFiledThereIsUnchangedWithNoDialog()
    {
        var (rig, f, prompter) = Approved();
        (f.Risk.EntityId, f.RiskEntities[1]) = (2, 2);

        var answer = await rig.CallAsync(SetEntity, f.ArgumentsFor(SetEntity));

        Assert.Equal("unchanged", (string?)answer.Data!["outcome"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    public static TheoryData<string, string> SetRiskEntityRefusals() => new()
    {
        { "missing_entity", AgentToolErrors.NotFound },
        { "person", AgentToolErrors.Refused },
        { "missing_risk", AgentToolErrors.NotFound },
        { "stale", AgentToolErrors.Stale },
        { "no_version", AgentToolErrors.Invalid },
        { "forged_version", AgentToolErrors.Invalid },
        { "no_entity", AgentToolErrors.Invalid },
        { "undeclared", AgentToolErrors.Invalid }
    };

    [Theory]
    [MemberData(nameof(SetRiskEntityRefusals))]
    public async Task TestSetRiskEntityRefusesBeforeTheDialogAndWritesNothing(string refusal, string status)
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(SetEntity);
        switch (refusal)
        {
            case "missing_entity": arguments["entity_id"] = 99; break;
            case "person": arguments["entity_id"] = 3; break; // a person's record (S76 D11)
            case "missing_risk": arguments["risk_id"] = 99; break;
            case "stale": f.Risk.Notes = "Changed by the user"; break;
            case "no_version": arguments.Remove("version"); break;
            case "forged_version": arguments["version"] = "anything"; break;
            case "no_entity": arguments.Remove("entity_id"); break; // never read as "clear" (S76 D2)
            case "undeclared": arguments["clear"] = true; break;
        }

        var answer = await rig.CallAsync(SetEntity, arguments);

        Assert.True(answer.IsError, answer.Body);
        Assert.Equal(status, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestSetRiskEntityAssociationFailingAfterTheScopeLandedIsWrittenPartially()
    {
        var (rig, f, _) = Approved();
        f.Risks.When(r => r.AssociateEntityToRisk(Arg.Any<int>(), Arg.Any<int>()))
            .Do(_ => throw new RestComunicationException("Error adding entity for risk"));

        var answer = await rig.CallAsync(SetEntity, f.ArgumentsFor(SetEntity));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(McpDispatcher.WrittenPartially, answer.Status);
        Assert.Equal(new[] { "scope_entity" }, answer.Structured["changed_fields"]!.AsArray().Select(n => (string)n!));
        Assert.Equal(new[] { "entity" }, answer.Structured["not_written"]!.AsArray().Select(n => (string)n!));
    }

    [Fact]
    public async Task TestSetRiskEntityRefusedByTheServerWritesNothingElse()
    {
        // S76 D15: the write guard refuses an entity outside the user's scope with a 403; the association is not tried.
        var (rig, f, _) = Approved();
        f.Risks.When(r => r.SaveRisk(Arg.Any<Risk>())).Do(_ => throw new RestComunicationException("Error saving risk",
            new HttpRequestException("Forbidden", null, HttpStatusCode.Forbidden)));

        var answer = await rig.CallAsync(SetEntity, f.ArgumentsFor(SetEntity));

        Assert.True(answer.IsError, answer.Body);
        Assert.Equal(AgentToolErrors.Refused, answer.Status);
        f.Risks.DidNotReceive().AssociateEntityToRisk(Arg.Any<int>(), Arg.Any<int>());
    }

    [Fact]
    public async Task TestSetRiskEntityRefusesAnEntityRenamedWhileTheDialogWasOpen()
    {
        var f = new AgentEditFixtures();
        var prompter = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                f.Billing.Updated = new DateTime(2026, 12, 1); // the entity the user saw by name was saved meanwhile
                return Task.FromResult(true);
            }
        };
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var answer = await rig.CallAsync(SetEntity, f.ArgumentsFor(SetEntity));

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        AssertNothingWritten(f);
    }

    // ---- unlink_risk_from_entity (T576) -----------------------------------------------------------------------------------

    [Fact]
    public async Task TestUnlinkRiskFromEntityRemovesTheAssociationOnlyAndKeepsTheScope()
    {
        var (rig, f, prompter) = Approved();
        f.Risk.EntityId = 1; // filed under Payroll too: that stays (S76 D2)

        var answer = await rig.CallAsync(UnlinkEntity, f.ArgumentsFor(UnlinkEntity));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new List<(string, string?, string?)> { (AgentRiskEntityTools.EntityField, "Payroll (#1)", null) }, Rows(prompter));
        Assert.Equal(AgentRiskEntityTools.UnlinkSideEffectsKey, prompter.WritePrompts[0].SideEffectsKey);
        await f.Risks.Received(1).RemoveEntityFromRiskAsync(1, 1);
        f.Risks.DidNotReceive().SaveRisk(Arg.Any<Risk>());
        Assert.Equal(1, f.Risk.EntityId);
        Assert.Equal(f.RiskVersion(f.Risk), (string?)answer.Data!["version"]);
        Assert.DoesNotContain("Payroll", answer.Body);
    }

    [Fact]
    public async Task TestUnlinkRiskFromEntityWithNoAssociationIsUnchangedWithNoDialog()
    {
        var (rig, f, prompter) = Approved();
        f.RiskEntities.Remove(1);

        var answer = await rig.CallAsync(UnlinkEntity, f.ArgumentsFor(UnlinkEntity));

        Assert.Equal("unchanged", (string?)answer.Data!["outcome"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestUnlinkRiskFromEntityRefusesAStaleVersionAndAnAssociationMovedWhileTheDialogWasOpen()
    {
        var (rig, f, prompter) = Approved();
        var stale = f.ArgumentsFor(UnlinkEntity);
        f.RiskEntities[1] = 2; // someone filed it elsewhere after the agent read it
        Assert.Equal(AgentToolErrors.Stale, (await rig.CallAsync(UnlinkEntity, stale)).Status);
        Assert.Empty(prompter.WritePrompts);

        var g = new AgentEditFixtures();
        var moving = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                g.RiskEntities[1] = 2; // the association the dialog showed is no longer the one there
                return Task.FromResult(true);
            }
        };
        var answer = await AgentReadRig.OverAllFixtures(edits: g, prompter: moving).CallAsync(UnlinkEntity, g.ArgumentsFor(UnlinkEntity));

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        AssertNothingWritten(f);
        AssertNothingWritten(g);
    }

    // ---- run and answer links (T577) ----------------------------------------------------------------------------------

    [Fact]
    public async Task TestLinkRiskToAssessmentRunLinksByIdsAndShowsTheRiskBySubject()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(AgentRiskLinkTools.LinkRunToolName, f.ArgumentsFor(AgentRiskLinkTools.LinkRunToolName));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { "LINK run 1 risk 1" }, f.LinkWrites);
        Assert.Equal(new List<(string, string?, string?)> { ("linked risk #1", null, "“Ransomware on payroll” (#1)") },
            Rows(prompter));
        Assert.Equal(new AgentItemRef(AgentItemKinds.AssessmentRun, 1), prompter.WritePrompts[0].Item);
        Assert.Equal(AgentRiskLinkTools.LinkAssessmentSideEffectsKey, prompter.WritePrompts[0].SideEffectsKey);
        AssertLinkAnswer(answer, "linked", "assessment_run", 1, null, 1);
        // The link is not the run's record: presence names it, and an open run dialog's copy is not made stale.
        var run = new AgentItemRef(AgentItemKinds.AssessmentRun, 1);
        Assert.Equal(new[] { "linked risk #1" }, rig.Rig.Presence.Unacknowledged(run)!.Fields);
        Assert.Null(rig.Rig.Presence.ChangedSince(run, DateTimeOffset.MinValue));
        // The local audit: ids only, never the subject.
        var audit = Assert.Single(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolEdited);
        Assert.EndsWith("assessment_run 1: linked risk #1", audit.Detail);
        Assert.DoesNotContain("Ransomware", audit.Detail);
    }

    [Fact]
    public async Task TestUnlinkRiskFromAssessmentRunRemovesOnlyThatLink()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(AgentRiskLinkTools.UnlinkRunToolName, f.ArgumentsFor(AgentRiskLinkTools.UnlinkRunToolName));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { "UNLINK run 1 risk 2" }, f.LinkWrites);
        Assert.Equal(new List<(string, string?, string?)> { ("unlinked risk #2", "“Payroll fraud” (#2)", null) }, Rows(prompter));
        AssertLinkAnswer(answer, "unlinked", "assessment_run", 1, null, 2);
        Assert.Contains((1, (int?)AgentEditFixtures.LinkedAnswerId, 2), f.RiskLinks); // the answer's link to it stays
    }

    [Fact]
    public async Task TestLinkRiskToAssessmentAnswerLinksTheRunsAnswerToTheQuestion()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(AgentRiskLinkTools.LinkAnswerToolName, f.ArgumentsFor(AgentRiskLinkTools.LinkAnswerToolName));

        Assert.False(answer.IsError, answer.Body);
        // S76 D8: the agent names the question; the tool sends the run's answer row for it.
        Assert.Equal(new[] { $"LINK answer {AgentEditFixtures.LinkedAnswerId} risk 1" }, f.LinkWrites);
        Assert.Equal("question #2 linked risk #1", Rows(prompter).Single().Field);
        Assert.Equal("#1, question #2 “MFA?”", prompter.WritePrompts[0].ItemLabel);
        AssertLinkAnswer(answer, "linked", "assessment_run", 1, 2, 1);
        Assert.DoesNotContain(AgentEditFixtures.LinkedAnswerId.ToString(), answer.Body); // the row id stays inside the tool
    }

    [Fact]
    public async Task TestUnlinkRiskFromAssessmentAnswerRemovesOnlyThatLink()
    {
        var (rig, f, _) = Approved();

        var answer = await rig.CallAsync(AgentRiskLinkTools.UnlinkAnswerToolName,
            f.ArgumentsFor(AgentRiskLinkTools.UnlinkAnswerToolName));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { $"UNLINK answer {AgentEditFixtures.LinkedAnswerId} risk 2" }, f.LinkWrites);
        AssertLinkAnswer(answer, "unlinked", "assessment_run", 1, 2, 2);
        Assert.Contains((1, (int?)null, 2), f.RiskLinks); // the run's own link to it stays
    }

    [Fact]
    public async Task TestAnAnswerLinkNeedsASavedAnswerAndIsRefusedWithoutADialog()
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(AgentRiskLinkTools.LinkAnswerToolName);
        arguments["question_id"] = 1; // run 1 has no saved answer to question 1

        var answer = await rig.CallAsync(AgentRiskLinkTools.LinkAnswerToolName, arguments);

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        Assert.Contains("no saved answer to question #1", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- finding links (T578) -----------------------------------------------------------------------------------------

    [Fact]
    public async Task TestLinkRiskToFindingLinksOnePairAndMakesAnOpenFindingEditorStale()
    {
        var (rig, f, prompter) = Approved();
        f.LinkOpenRiskToTheFinding(); // another risk is linked already: it stays

        var answer = await rig.CallAsync(AgentRiskLinkTools.LinkFindingToolName, f.ArgumentsFor(AgentRiskLinkTools.LinkFindingToolName));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { "LINK finding 1 risk 1" }, f.LinkWrites);
        await f.Findings.DidNotReceive().AssociateRisksAsync(Arg.Any<int>(), Arg.Any<List<int>>()); // never the replace-all route
        Assert.Equal(new[] { 1, 2 }, f.Finding.Risks.Select(r => r.Id).OrderBy(id => id));
        Assert.Equal(new List<(string, string?, string?)> { ("linked risk #1", null, "“Ransomware on payroll” (#1)") },
            Rows(prompter));
        Assert.Equal(AgentRiskLinkTools.LinkFindingSideEffectsKey, prompter.WritePrompts[0].SideEffectsKey);
        AssertLinkAnswer(answer, "linked", "finding", 1, null, 1);
        Assert.DoesNotContain("OpenSSL", answer.Body);
        // S76 D10: the finding editor re-sends its whole risk list, so a copy read before this link must not save over it.
        Assert.NotNull(rig.Rig.Presence.ChangedSince(new AgentItemRef(AgentItemKinds.Finding, 1), DateTimeOffset.MinValue));
    }

    [Fact]
    public async Task TestUnlinkRiskFromFindingRemovesOnlyThatLink()
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(AgentRiskLinkTools.UnlinkFindingToolName);
        f.Finding.Risks.Add(f.Risk);

        var answer = await rig.CallAsync(AgentRiskLinkTools.UnlinkFindingToolName, arguments);

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { "UNLINK finding 1 risk 2" }, f.LinkWrites);
        Assert.Equal(new[] { 1 }, f.Finding.Risks.Select(r => r.Id));
        Assert.Equal(AgentRiskLinkTools.UnlinkFindingSideEffectsKey, prompter.WritePrompts[0].SideEffectsKey);
        AssertLinkAnswer(answer, "unlinked", "finding", 1, null, 2);
    }

    // ---- every pair tool ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(AgentRiskLinkTools.LinkRunToolName, "assessment_run", null)]
    [InlineData(AgentRiskLinkTools.LinkAnswerToolName, "assessment_run", 2)]
    [InlineData(AgentRiskLinkTools.LinkFindingToolName, "finding", null)]
    public async Task TestALinkThatExistsIsAnsweredAlreadyLinkedWithNoDialogAndNothingWritten(string tool, string itemType,
        int? questionId)
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(tool);
        arguments["risk_id"] = 2; // linked to run 1, to its answer to question 2, and (below) to finding 1
        f.LinkOpenRiskToTheFinding();

        var answer = await rig.CallAsync(tool, arguments);

        Assert.False(answer.IsError, answer.Body);
        AssertLinkAnswer(answer, "already_linked", itemType, 1, questionId, 2);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData(AgentRiskLinkTools.UnlinkRunToolName)]
    [InlineData(AgentRiskLinkTools.UnlinkAnswerToolName)]
    [InlineData(AgentRiskLinkTools.UnlinkFindingToolName)]
    public async Task TestUnlinkingAPairThatIsNotLinkedIsRefusedWithoutADialog(string tool)
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(tool);
        arguments["risk_id"] = 1; // linked to none of them

        var answer = await rig.CallAsync(tool, arguments);

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        Assert.Contains("is not linked", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [MemberData(nameof(PairLinkTools))]
    public async Task TestARiskTheUserCannotSeeGetsOneAnswerWhetherMissingOrRefusedByTheServer(string tool)
    {
        // S76 D7 (S72 D2, D6): a risk missing from the user's register — nonexistent or outside the scope — and one the server
        // refuses at the write (400 riskId, 409 risk_outside_scope) get byte-identical answers, and nothing lands.
        var (missingRig, missing, prompter) = Approved();
        var arguments = missing.ArgumentsFor(tool);
        arguments["risk_id"] = 99;
        var notThere = await missingRig.CallAsync(tool, arguments);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(missing);

        var (refusingRig, refusing, _) = Approved();
        var refusal = new InvalidParameterException("riskId", "server text");
        refusing.Assessments.LinkRunRiskAsync(Arg.Any<int>(), Arg.Any<int>()).ThrowsAsync(refusal);
        refusing.Assessments.LinkAnswerRiskAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>()).ThrowsAsync(refusal);
        refusing.Assessments.UnlinkRunRiskAsync(Arg.Any<int>(), Arg.Any<int>())
            .ThrowsAsync(new RuleBrokenException("server text", "risk_outside_scope"));
        refusing.Assessments.UnlinkAnswerRiskAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
            .ThrowsAsync(new RuleBrokenException("server text", "risk_outside_scope"));
        refusing.Findings.LinkRiskAsync(Arg.Any<int>(), Arg.Any<int>()).ThrowsAsync(refusal);
        refusing.Findings.UnlinkRiskAsync(Arg.Any<int>(), Arg.Any<int>()).ThrowsAsync(refusal);
        var refusedArguments = refusing.ArgumentsFor(tool);
        refusedArguments["risk_id"] = 99;
        refusing.Risks.GetAllRisksAsync(Arg.Any<bool>()).Returns(_ => Task.FromResult(new List<Risk>
        {
            refusing.Risk, refusing.OpenRisk, new() { Id = 99, Subject = "Visible here, refused there", Status = "New" }
        }));
        if (tool is AgentRiskLinkTools.UnlinkRunToolName) refusing.RiskLinks.Add((1, null, 99));
        if (tool is AgentRiskLinkTools.UnlinkAnswerToolName) refusing.RiskLinks.Add((1, AgentEditFixtures.LinkedAnswerId, 99));
        if (tool is AgentRiskLinkTools.UnlinkFindingToolName) refusing.Finding.Risks.Add(new Risk { Id = 99 });
        var refused = await refusingRig.CallAsync(tool, refusedArguments);

        Assert.Equal(AgentToolErrors.NotFound, notThere.Status);
        Assert.Equal(notThere.Body, refused.Body);
        Assert.Equal("NetRisk has no risk #99 visible to this user. Nothing was written.", (string?)notThere.Structured["message"]);
        Assert.DoesNotContain("server text", refused.Body);
    }

    [Theory]
    [MemberData(nameof(PairLinkTools))]
    public async Task TestALinkChangedByAnotherUserWhileTheDialogWasOpenIsStale(string tool)
    {
        // S76 D5: no version argument, so what the dialog showed is compared after the approval — here, the pair itself.
        var f = new AgentEditFixtures();
        var arguments = f.ArgumentsFor(tool);
        var riskId = (int)arguments["risk_id"]!;
        var prompter = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                switch (tool)
                {
                    case AgentRiskLinkTools.LinkRunToolName: f.RiskLinks.Add((1, null, riskId)); break;
                    case AgentRiskLinkTools.UnlinkRunToolName: f.RiskLinks.Remove((1, null, riskId)); break;
                    case AgentRiskLinkTools.LinkAnswerToolName: f.RiskLinks.Add((1, AgentEditFixtures.LinkedAnswerId, riskId)); break;
                    case AgentRiskLinkTools.UnlinkAnswerToolName: f.RiskLinks.Remove((1, AgentEditFixtures.LinkedAnswerId, riskId)); break;
                    case AgentRiskLinkTools.LinkFindingToolName: f.Finding.Risks.Add(f.Risk); break;
                    default: f.Finding.Risks.Clear(); break;
                }
                return Task.FromResult(true);
            }
        };

        var answer = await AgentReadRig.OverAllFixtures(edits: f, prompter: prompter).CallAsync(tool, arguments);

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        AssertNothingWritten(f);
    }

    [Theory]
    [MemberData(nameof(PairLinkTools))]
    public async Task TestARiskRenamedWhileTheDialogWasOpenIsStale(string tool)
    {
        // The dialog showed the risk by subject: a rename meanwhile means the user approved another label.
        var f = new AgentEditFixtures();
        var arguments = f.ArgumentsFor(tool);
        var renamed = (int)arguments["risk_id"]! == 1 ? f.Risk : f.OpenRisk;
        var prompter = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                renamed.Subject = "Renamed by someone else";
                return Task.FromResult(true);
            }
        };

        var answer = await AgentReadRig.OverAllFixtures(edits: f, prompter: prompter).CallAsync(tool, arguments);

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData(AgentRiskLinkTools.LinkRunToolName, "run_id")]
    [InlineData(AgentRiskLinkTools.LinkAnswerToolName, "run_id")]
    [InlineData(AgentRiskLinkTools.LinkFindingToolName, "finding_id")]
    public async Task TestAMissingRunOrFindingIsNotFoundWithoutADialog(string tool, string argument)
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(tool);
        arguments[argument] = 99;
        if (argument == "finding_id")
            f.Findings.GetOneAsync(99).ThrowsAsync(new RestComunicationException("Error getting vulnerability",
                new HttpRequestException("Not found", null, HttpStatusCode.NotFound)));

        var answer = await rig.CallAsync(tool, arguments);

        Assert.Equal(AgentToolErrors.NotFound, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- the approval gate --------------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(RiskLinkTools))]
    public async Task TestARiskLinkToolDeclinedWritesNothing(string tool)
    {
        var f = new AgentEditFixtures();
        var prompter = new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(false) };
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var answer = await rig.CallAsync(tool, f.ArgumentsFor(tool));

        Assert.Equal(AgentToolErrors.WriteDenied, answer.Status);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [MemberData(nameof(RiskLinkTools))]
    public async Task TestARiskLinkToolWaitsForTheUserEvenWhenTheLeaseDoesNotAsk(string tool)
    {
        // A lease without confirm-each-write and no approval queue: nobody can be asked, so nothing is written (S76 D9).
        var (rig, f) = Rig();

        var answer = await rig.CallAsync(tool, f.ArgumentsFor(tool));

        Assert.Equal(AgentToolErrors.NotConfirmed, answer.Status);
        AssertNothingWritten(f);
    }

    [Theory]
    [MemberData(nameof(RiskLinkTools))]
    public async Task TestARiskLinkToolRunsInsideTheAgentsHeaderScope(string tool)
    {
        // T358: every write carries the agent's id (X-NetRisk-Agent), so the server log attributes it.
        var (rig, f, _) = Approved();
        var calls = new List<string?>();
        f.Risks.When(r => r.SaveRisk(Arg.Any<Risk>())).Do(_ => calls.Add(ClientServices.Http.AgentCallContext.Current));
        f.Risks.When(r => r.AssociateEntityToRisk(Arg.Any<int>(), Arg.Any<int>()))
            .Do(_ => calls.Add(ClientServices.Http.AgentCallContext.Current));

        var answer = await rig.CallAsync(tool, f.ArgumentsFor(tool));

        Assert.False(answer.IsError, answer.Body);
        var scopes = f.WriteScopes.Select(w => w.Agent).Concat(calls).ToList();
        Assert.NotEmpty(scopes);
        Assert.All(scopes, agent => Assert.Equal(rig.Agent.Id, agent));
    }

    [Theory]
    [InlineData("Localization.resx")]
    [InlineData("Localization.en-US.resx")]
    [InlineData("Localization.pt-BR.resx")]
    public void TestEverySideEffectKeyOfTheRiskLinkToolsResolvesIn(string file)
    {
        // A key that resolves nowhere renders as its own name: a dialog that would not say what the change does.
        var values = System.Xml.Linq.XDocument.Load(GUIClient.Tests.Resources.EntityConfigurationSchema.ResourcePath(file)).Root!
            .Elements("data").ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");

        foreach (var key in AgentRiskEntityTools.SideEffectKeys.Concat(AgentRiskLinkTools.SideEffectKeys))
            Assert.False(string.IsNullOrWhiteSpace(values.GetValueOrDefault(key)), $"{file} does not declare {key}");
    }

    // ---- the reads the writes rely on (T579) --------------------------------------------------------------------------

    [Fact]
    public async Task TestGetFindingListsTheLinkedRiskIdsAndSearchFindingsTheRunEachCameFrom()
    {
        var reads = new AgentReadFixtures();
        var findings = Substitute.For<IVulnerabilitiesService>();
        var finding = new Vulnerability
        {
            Id = 7, Title = "Weak TLS", Status = 1, AssessmentRunId = 40,
            Risks = new List<Risk> { new() { Id = 12, Subject = "Not echoed" }, new() { Id = 5, Subject = "Not echoed" } }
        };
        findings.GetOneAsync(7).Returns(finding);
        findings.GetFilteredAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string>(), Arg.Any<bool>())
            .Returns(Tuple.Create(new List<Vulnerability> { finding }, 1, true));
        var rig = AgentReadRig.OverTools(AgentReadToolCatalog.Create(reads.Services() with { Findings = findings },
            Array.Empty<IAgentTool>()));

        var detail = await rig.CallAsync("get_finding", new JsonObject { ["finding_id"] = 7 });
        var search = await rig.CallAsync("search_findings", new JsonObject { ["filter"] = "assessmentRunId==40" });

        Assert.Equal(new[] { 5, 12 }, detail.Data!["risk_ids"]!["items"]!.AsArray().Select(n => (int)n!));
        Assert.Equal(2, (int)detail.Data["risk_ids"]!["total"]!);
        Assert.DoesNotContain("Not echoed", detail.Body);
        Assert.Equal(40, (int)search.Data!["items"]![0]!["assessment_run_id"]!);
        await findings.Received(1).GetFilteredAsync(Arg.Any<int>(), Arg.Any<int>(), "assessmentRunId==40", Arg.Any<bool>());
    }

    private static void AssertLinkAnswer(ToolAnswer answer, string outcome, string itemType, int itemId, int? questionId, int riskId)
    {
        var data = answer.Data!.AsObject();
        Assert.Equal(new[] { "item_id", "item_type", "outcome", "question_id", "risk_id" },
            data.Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal((outcome, itemType, itemId, questionId, riskId),
            ((string)data["outcome"]!, (string)data["item_type"]!, (int)data["item_id"]!, (int?)data["question_id"], (int)data["risk_id"]!));
    }
}
