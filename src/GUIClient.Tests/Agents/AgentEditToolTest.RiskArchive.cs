using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using GUIClient.Agents.ReadTools;
using Model.DecisionCycle;
using Model.RiskFlags;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M102 (T659, S80 D9): archive_risk asks everything close_risk asks — the same rules before the dialog, the same boxes for open
/// work — and says what stays; reopen_risk_archive takes a live archive entry, never a bare closure; the quarterly review of an
/// archive has no tool.
/// </summary>
public partial class AgentEditToolTest
{
    private const string ArchiveRisk = AgentRiskArchiveTools.ArchiveToolName;
    private const string ReopenArchive = AgentRiskArchiveTools.ReopenToolName;

    [Fact]
    public async Task TestArchiveRiskShowsTheClosingTheJustificationWhatReopensItAndWhatItKeeps()
    {
        var f = new AgentEditFixtures();
        f.Reviews.Add(new MgmtReview { Id = 7, RiskId = 1, Review = 1, SubmissionDate = new DateTime(2026, 1, 3) });
        f.RiskDecisions[1] = new List<RiskDecisionDto> { new() { Id = 51, RiskId = 1 } };
        var (rig, _, prompter) = Approved(f);
        var techniques = f.RiskTechniques[1].Count;

        var answer = await rig.CallAsync(ArchiveRisk, f.ArgumentsFor(ArchiveRisk));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("status", "New", "Closed"), ("close_reason", null, "Superseded"),
            ("archive justification", null, AgentRegisterFake.ReasonText), ("archive reopens on new_regulation", null, "A stricter privacy rule"),
            ("archive keeps reviews", "1", "1"), ("archive keeps acceptances", "0", "0"), ("archive keeps decisions", "1", "1"),
            ("archive keeps finding_links", "0", "0"), ("archive keeps technique_links", techniques.ToString(), techniques.ToString()),
            ("archive keeps correlations", "1", "1")
        }, Rows(prompt));
        Assert.Empty(prompt.Acknowledgements ?? Array.Empty<string>());
        Assert.Equal(AgentRiskArchiveTools.ArchiveSideEffectsKey, prompt.SideEffectsKey);
        var sent = Assert.IsType<RiskArchiveRequest>(f.Register.LastRequest);
        Assert.Equal((2, AgentRegisterFake.ReasonText, ReassessmentTriggerType.NewRegulation),
            (sent.CloseReason!.Value, sent.Justification, Assert.Single(sent.Conditions!).TriggerType!.Value));
        Assert.Equal("Closed", f.Risk.Status);
        Assert.Empty(f.Closures);                         // the archive's route closes it: no second closure
        Assert.Equal(AgentRiskArchiveTools.Archived, (string?)answer.Data!["outcome"]);
        Assert.DoesNotContain("archive keeps", answer.Body, StringComparison.Ordinal); // counts are the user's, not a change
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task TestArchiveRiskSharesTheOpenWorkRuleAndBoxesOfCloseRisk(bool mitigation, bool review)
    {
        var f = new AgentEditFixtures();
        if (mitigation) f.Mitigation = new Mitigation { Id = 11, RiskId = 1, MitigationPercent = 40 };
        f.Risk.ReviewRequested = review;
        var (rig, _, prompter) = Approved(f);

        var refused = await rig.CallAsync(ArchiveRisk, f.ArgumentsFor(ArchiveRisk));
        Assert.Equal(AgentToolErrors.OpenWork, refused.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);

        var accepted = await rig.CallAsync(ArchiveRisk, With(f.ArgumentsFor(ArchiveRisk), "accept_open_work", true));

        Assert.False(accepted.IsError, accepted.Body);
        Assert.Equal(new[] { mitigation ? AgentRiskReviewTools.ActiveMitigationAcknowledgementKey : null,
                review ? AgentRiskReviewTools.ReviewRequestedAcknowledgementKey : null }.Where(k => k is not null),
            Assert.Single(prompter.WritePrompts).Acknowledgements);
    }

    [Theory]
    [InlineData("gate_a")]
    [InlineData("countersignature")]
    [InlineData("new_review")]
    public async Task TestArchiveRiskRefusesWithoutADialogWhatTheServerWouldRefuseOfAClosing(string rule)
    {
        foreach (var opensMeanwhile in new[] { false, true })
        {
            var (rig, f, prompter) = Approved();
            void Hold()
            {
                if (rule == "gate_a") f.GateAHolds = true;
                else if (rule == "countersignature")
                    f.Reviews.Add(new MgmtReview { Id = 3, RiskId = 1, Review = 1, RequiresCountersignature = true, SubmissionDate = new DateTime(2026, 4, 1) });
                else
                    f.Reviews.Add(new MgmtReview { Id = 3, RiskId = 1, Review = Model.Risks.ReviewCodes.RequestRiskReview, SubmissionDate = new DateTime(2026, 4, 1) });
            }
            if (!opensMeanwhile) Hold();
            else
                prompter.OnWrite = (_, _) =>
                {
                    Hold();
                    return Task.FromResult(true);
                };

            var answer = await rig.CallAsync(ArchiveRisk, f.ArgumentsFor(ArchiveRisk));

            Assert.Equal(opensMeanwhile ? 1 : 0, prompter.WritePrompts.Count);
            Assert.True(answer.Status == AgentToolErrors.RefusedByRule || opensMeanwhile && answer.Status == AgentToolErrors.Stale, answer.Body);
            AssertNothingWritten(f);
        }
    }

    [Theory]
    [InlineData("version", "\"rev-0000000000000000\"", AgentToolErrors.Stale)]
    [InlineData("close_reason_id", "99", AgentToolErrors.NotFound)]
    [InlineData("justification", "\"Too short\"", AgentToolErrors.Invalid)]
    [InlineData("conditions", "[]", AgentToolErrors.Invalid)]              // at least one thing reopens it
    [InlineData("conditions", "[{\"trigger_type\":\"new_regulation\"},{\"trigger_type\":\"new_regulation\"}]", AgentToolErrors.Invalid)]
    [InlineData("conditions", "[{\"trigger_type\":\"boredom\"}]", AgentToolErrors.Invalid)]
    [InlineData("conditions", "[{\"description\":\"Something new\"}]", AgentToolErrors.Invalid)]
    [InlineData("next_review_due_at", "\"2030-01-01\"", AgentToolErrors.Invalid)] // the review cycle is NetRisk's, never an argument
    [InlineData("risk_id", "3", AgentToolErrors.Invalid)]                  // closed already
    [InlineData("risk_id", "99", AgentToolErrors.NotFound)]
    public async Task TestArchiveRiskRefusesWhatItCannotArchive(string argument, string value, string status)
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(ArchiveRisk);
        arguments[argument] = JsonNode.Parse(value);
        if (value == "3") arguments["version"] = f.RiskVersion(f.ClosedRisk);

        var answer = await rig.CallAsync(ArchiveRisk, arguments);

        Assert.Equal(status, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestArchiveRiskCountsTheReviewsOnlyForAUserWhoMayReadThem()
    {
        var f = new AgentEditFixtures();
        var user = AgentRig.DefaultUser(AgentReadRig.AllCatalogKeys().Where(k => !k.StartsWith("review_", StringComparison.Ordinal)).ToArray());
        var prompter = Approving();

        var answer = await AgentReadRig.OverAllFixtures(user: user, edits: f, prompter: prompter).CallAsync(ArchiveRisk, f.ArgumentsFor(ArchiveRisk));

        Assert.False(answer.IsError, answer.Body);
        Assert.DoesNotContain(Assert.Single(prompter.WritePrompts).Changes, c => c.Field == "archive keeps reviews");
    }

    // ---- reopen_risk_archive -------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Mgmt Reviewed", "Mgmt Reviewed")]
    [InlineData("Mitigation Planned", "Mitigation Planned")]
    [InlineData("Something older", "New")]                                  // RiskArchiveService.Restorable: any other goes back to New
    public async Task TestReopeningShowsTheStatusTheRiskGoesBackToAndKeepsTheEntry(string previous, string restored)
    {
        var (rig, f, prompter) = Approved();
        f.Register.Archives[0].PreviousStatus = previous;

        var answer = await rig.CallAsync(ReopenArchive, f.ArgumentsFor(ReopenArchive));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("status", "Closed", restored), ("archive reopen_reason", null, AgentRegisterFake.ReasonText), ("review_requested", null, "yes")
        }, Rows(prompt));
        Assert.Equal(AgentRiskArchiveTools.ReopenSideEffectsKey, prompt.SideEffectsKey);
        var entry = Assert.Single(f.Register.Archives);                     // the entry stays, as history
        Assert.Equal((RiskArchiveState.Reopened, AgentRegisterFake.ReasonText), (entry.State, entry.ReopenReason));
        Assert.Equal(AgentRiskArchiveTools.Reopened, (string?)answer.Data!["outcome"]);
    }

    [Theory]
    [InlineData("reopened", AgentToolErrors.RefusedByRule)]                 // its archive was already reopened
    [InlineData("never_archived", AgentToolErrors.RefusedByRule)]           // closed by close_risk: that reopening is the user's
    [InlineData("open", AgentToolErrors.RefusedByRule)]
    [InlineData("stale", AgentToolErrors.Stale)]
    [InlineData("short_reason", AgentToolErrors.Invalid)]
    [InlineData("unknown", AgentToolErrors.NotFound)]
    public async Task TestReopeningTakesALiveArchiveEntryAlone(string what, string status)
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(ReopenArchive);
        switch (what)
        {
            case "reopened": f.Register.Archives[0].State = RiskArchiveState.Reopened; break;
            case "never_archived": f.Register.Archives.Clear(); break;
            case "open": arguments["risk_id"] = 1; break;
            case "stale": f.Register.Archives[0].LastReviewedAt = AgentRegisterFake.Day(28); break;
            case "short_reason": arguments["reason"] = "Too short"; break;
            default: arguments["risk_id"] = 99; break;
        }

        var answer = await rig.CallAsync(ReopenArchive, arguments);

        Assert.Equal(status, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestARiskReopenedByAnEventWhileTheDialogWasOpenIsNotReopenedAgain()
    {
        var (rig, f, prompter) = Approved();
        prompter.OnWrite = (_, _) =>
        {
            f.Register.Archives[0].State = RiskArchiveState.Reopened;
            return Task.FromResult(true);
        };

        var answer = await rig.CallAsync(ReopenArchive, f.ArgumentsFor(ReopenArchive));

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestArchivingAndReopeningNeedTheClosePermissionAndAreNotTheThirdLines()
    {
        // S80 D9: the archive is written under close_risk's permission; a user who may only submit risks sees neither tool.
        var submitter = AgentRig.DefaultUser("riskmanagement", "submit_risks");
        var closer = AgentRig.DefaultUser("riskmanagement", "close_risks");
        var auditor = AgentRig.DefaultUser("riskmanagement", "close_risks", ThirdLineAssurance.PermissionKey);

        foreach (var tool in new[] { ArchiveRisk, ReopenArchive })
        {
            Assert.DoesNotContain(tool, await AgentReadRig.OverAllFixtures(user: submitter).ListAsync());
            Assert.DoesNotContain(tool, await AgentReadRig.OverAllFixtures(user: auditor).ListAsync());
            Assert.Contains(tool, await AgentReadRig.OverAllFixtures(user: closer).ListAsync());
        }
        var closeRisk = AgentAllTools.Catalog().Single(t => t.Name == "close_risk").Permission;
        Assert.Equal(closeRisk.Description, AgentAllTools.Catalog().Single(t => t.Name == ArchiveRisk).Permission.Description);
    }
}
