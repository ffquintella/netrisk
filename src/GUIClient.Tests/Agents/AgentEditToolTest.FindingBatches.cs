using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using GUIClient.Agents.ReadTools;
using Model.Exceptions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NSubstitute.Extensions;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// T667, T668 (S80): the finding batches — status, fix team, note — and the risk-link batches. Every item is checked before
/// the user is asked and one bad item refuses the whole call with its position; one approval lists every item; the writes
/// go in order and stop at the first failure, the answer naming each item by position with ids only.
/// </summary>
public partial class AgentEditToolTest
{
    private const string StatusBatch = AgentFindingBatchTools.StatusToolName;
    private const string AssignmentBatch = AgentFindingBatchTools.AssignmentToolName;
    private const string NoteBatch = AgentFindingBatchTools.NoteToolName;
    private const string LinkBatch = AgentRiskLinkTools.LinkFindingsToolName;
    private const string UnlinkBatch = AgentRiskLinkTools.UnlinkFindingsToolName;

    public static TheoryData<string> FindingBatchTools() => new() { StatusBatch, AssignmentBatch, NoteBatch, LinkBatch, UnlinkBatch };

    private static string ListOf(string tool) => tool is LinkBatch or UnlinkBatch ? "links" : "items";

    private static List<(int Position, int FindingId, string Status)> BatchItems(ToolAnswer answer) =>
        answer.Data!["items"]!.AsArray()
            .Select(i => ((int)i!["position"]!, (int)i["finding_id"]!, (string)i["status"]!)).ToList();

    /// <summary>A third finding (id 3) the fixtures do not hold, read and written like the other two.</summary>
    private static Vulnerability AddThirdFinding(AgentEditFixtures f)
    {
        var third = new Vulnerability { Id = 3, Title = "Open SMB share", Status = 1, LifecycleStatus = FindingStatus.Active, FixTeamId = 2 };
        f.Findings.GetOneAsync(3).Returns(_ => Task.FromResult(third));
        f.Findings.UpdateLifecycleStatusAsync(3, Arg.Any<FindingStatus>(), Arg.Any<string?>(), Arg.Any<int?>())
            .Returns(c => Task.FromResult(new Vulnerability { Id = 3, LifecycleStatus = c.ArgAt<FindingStatus>(1) }));
        return third;
    }

    // ---- update_findings_status --------------------------------------------------------------------------------------

    [Fact]
    public async Task TestUpdateFindingsStatusMovesEveryFindingAfterOneApprovalAndAnswersByPosition()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(StatusBatch, f.ArgumentsFor(StatusBatch));

        Assert.False(answer.IsError, answer.Body);
        Received.InOrder(() =>
        {
            f.Findings.UpdateLifecycleStatusAsync(1, FindingStatus.Verified, "Reproduced on web01", Arg.Any<int?>());
            f.Findings.UpdateLifecycleStatusAsync(2, FindingStatus.Verified, null, Arg.Any<int?>());
        });
        // One dialog, every finding by title and each change before and after; ids name the rows, never the titles.
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new AgentItemRef(AgentItemKinds.Finding, 0), prompt.Item);
        Assert.Equal("2", prompt.ItemLabel);
        Assert.Equal(new List<(string, string?, string?)>
        {
            ("item_1.finding", null, "“OpenSSL " + AgentReadFixtures.Injection + "” (#1)"),
            ("item_1.lifecycle_status", "active", "verified"),
            ("item_1.justification", null, "Reproduced on web01"),
            ("item_2.finding", null, "“Weak TLS on the portal” (#2)"),
            ("item_2.lifecycle_status", "active", "verified")
        }, Rows(prompter));
        Assert.Null(prompt.SideEffectsKey);
        Assert.Equal("updated", (string?)answer.Data!["outcome"]);
        Assert.Equal((2, 2, 0, 0), ((int)answer.Data["requested"]!, (int)answer.Data["written"]!, (int)answer.Data["unchanged"]!,
            (int)answer.Data["not_attempted"]!));
        Assert.Equal(new[] { (1, 1, "updated"), (2, 2, "updated") }, BatchItems(answer));
        Assert.All(answer.Data["items"]!.AsArray(), i => Assert.StartsWith("rev-", (string?)i!["version"]));
        // Ids and statuses only: no title, no justification.
        Assert.DoesNotContain("OpenSSL", answer.Body);
        Assert.DoesNotContain("Weak TLS", answer.Body);
        Assert.DoesNotContain("Reproduced", answer.Body);
        // Presence: each finding under its own fields, never the dialog's item rows.
        Assert.Equal(new[] { "lifecycle_status", "justification" },
            rig.Rig.Presence.Unacknowledged(new AgentItemRef(AgentItemKinds.Finding, 1))!.Fields);
        Assert.Equal(new[] { "lifecycle_status" }, rig.Rig.Presence.Unacknowledged(new AgentItemRef(AgentItemKinds.Finding, 2))!.Fields);
        // The audit line: counts and ids only.
        Assert.Contains(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolEdited
                                                    && e.Detail.Contains("2 of 2 finding(s) written (1,2), outcome updated"));
    }

    [Fact]
    public async Task TestAFindingAlreadyInTheStateIsListedUnchangedAndOnlyTheOthersAreWritten()
    {
        var (rig, f, prompter) = Approved();
        f.SecondFinding.LifecycleStatus = FindingStatus.Verified;

        var answer = await rig.CallAsync(StatusBatch, f.ArgumentsFor(StatusBatch));

        Assert.False(answer.IsError, answer.Body);
        await f.Findings.Received(1).UpdateLifecycleStatusAsync(1, FindingStatus.Verified, Arg.Any<string?>(), Arg.Any<int?>());
        await f.Findings.DidNotReceive().UpdateLifecycleStatusAsync(2, Arg.Any<FindingStatus>(), Arg.Any<string?>(), Arg.Any<int?>());
        // The user sees the unchanged finding too, marked as nothing written.
        Assert.Contains(("item_2.lifecycle_status", (string?)null, (string?)(AgentFindingBatchTools.NothingWritten + " — verified")), Rows(prompter));
        Assert.Equal("updated", (string?)answer.Data!["outcome"]);
        Assert.Equal(new[] { (1, 1, "updated"), (2, 2, "unchanged") }, BatchItems(answer));
        Assert.Equal(AgentVersions.Finding(f.SecondFinding), (string?)answer.Data["items"]![1]!["version"]);
        Assert.Null(rig.Rig.Presence.Unacknowledged(new AgentItemRef(AgentItemKinds.Finding, 2)));
    }

    [Fact]
    public async Task TestABatchWithNothingToWriteIsAnsweredUnchangedWithoutADialog()
    {
        var (rig, f, prompter) = Approved();
        f.Finding.LifecycleStatus = FindingStatus.Verified;
        f.SecondFinding.LifecycleStatus = FindingStatus.Verified;

        var answer = await rig.CallAsync(StatusBatch, f.ArgumentsFor(StatusBatch));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("unchanged", (string?)answer.Data!["outcome"]);
        Assert.Equal(new[] { (1, 1, "unchanged"), (2, 2, "unchanged") }, BatchItems(answer));
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- update_findings_assignment and add_findings_note ------------------------------------------------------------

    [Fact]
    public async Task TestUpdateFindingsAssignmentSendsEachWholeFindingWithOnlyItsTeamChanged()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(AssignmentBatch, f.ArgumentsFor(AssignmentBatch));

        Assert.False(answer.IsError, answer.Body);
        Received.InOrder(() =>
        {
            f.Findings.UpdateAsync(Arg.Is<Vulnerability>(v => v.Id == 1 && v.FixTeamId == 3 && v.Title.StartsWith("OpenSSL")));
            f.Findings.UpdateAsync(Arg.Is<Vulnerability>(v => v.Id == 2 && v.FixTeamId == 2 && v.Title == "Weak TLS on the portal"));
        });
        Assert.Equal(new List<(string, string?, string?)>
        {
            ("item_1.finding", null, "“OpenSSL " + AgentReadFixtures.Injection + "” (#1)"),
            ("item_1.fix_team", "Blue (#2)", "Red (#3)"),
            ("item_2.finding", null, "“Weak TLS on the portal” (#2)"),
            ("item_2.fix_team", "Red (#3)", "Blue (#2)")
        }, Rows(prompter));
        Assert.Equal(new[] { (1, 1, "updated"), (2, 2, "updated") }, BatchItems(answer));
        Assert.DoesNotContain("Blue", answer.Body);
        Assert.DoesNotContain("Red", answer.Body);
        Assert.Equal(new[] { "fix_team" }, rig.Rig.Presence.Unacknowledged(new AgentItemRef(AgentItemKinds.Finding, 2))!.Fields);
    }

    [Fact]
    public async Task TestATeamNetRiskDoesNotListRefusesTheWholeAssignmentBatch()
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.FindingBatch((1, new JsonObject { ["fix_team_id"] = 3 }), (2, new JsonObject { ["fix_team_id"] = 99 }));

        var answer = await rig.CallAsync(AssignmentBatch, arguments);

        Assert.Equal(AgentToolErrors.NotFound, answer.Status);
        Assert.StartsWith("Item 2 of 'items': NetRisk has no team", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAddFindingsNoteAppendsOneNotePerFindingAndNeverEchoesIt()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(NoteBatch, f.ArgumentsFor(NoteBatch));

        Assert.False(answer.IsError, answer.Body);
        Received.InOrder(() =>
        {
            f.Findings.AddActionAsync(1, Arg.Any<int>(), Arg.Is<NrAction>(a => a.Message == "Patched in staging" && a.ObjectType == "Vulnerability"));
            f.Findings.AddActionAsync(2, Arg.Any<int>(), Arg.Is<NrAction>(a => a.Message == "Certificate renewed"));
        });
        await f.Findings.DidNotReceive().UpdateAsync(Arg.Any<Vulnerability>()); // an append: the findings are not saved back
        Assert.Contains(("item_2.note", (string?)null, (string?)"Certificate renewed"), Rows(prompter));
        Assert.Equal("created", (string?)answer.Data!["outcome"]);
        Assert.Equal(new[] { (1, 1, "created"), (2, 2, "created") }, BatchItems(answer));
        Assert.All(answer.Data["items"]!.AsArray(), i => Assert.Null((string?)i!["version"]));
        Assert.DoesNotContain("Patched", answer.Body);
        Assert.DoesNotContain("Certificate", answer.Body);
    }

    [Fact]
    public async Task TestAnOverLongNoteInABatchIsRefusedByPositionNeverCut()
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(NoteBatch);
        arguments["items"]![1]!["note"] = new string('x', AgentEditLimits.ActionNoteLength + 1);

        var answer = await rig.CallAsync(NoteBatch, arguments);

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        Assert.StartsWith("Item 2 of 'items':", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- link_risks_to_findings and unlink_risks_from_findings -------------------------------------------------------

    [Fact]
    public async Task TestLinkRisksToFindingsLinksOneRiskToManyFindingsAfterOneApproval()
    {
        var (rig, f, prompter) = Approved();
        f.LinkOpenRiskToTheFinding(); // finding 1's other risk stays

        var answer = await rig.CallAsync(LinkBatch, f.ArgumentsFor(LinkBatch));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { "LINK finding 1 risk 1", "LINK finding 2 risk 1" }, f.LinkWrites);
        await f.Findings.DidNotReceive().AssociateRisksAsync(Arg.Any<int>(), Arg.Any<List<int>>()); // never the replace-all route
        Assert.Equal(new[] { 1, 2 }, f.Finding.Risks.Select(r => r.Id).OrderBy(id => id));
        Assert.Equal(new[] { 1 }, f.SecondFinding.Risks.Select(r => r.Id));
        Assert.Equal(new List<(string, string?, string?)>
        {
            ("item_1.finding", null, "“OpenSSL " + AgentReadFixtures.Injection + "” (#1)"),
            ("item_1.linked risk #1", null, "“Ransomware on payroll” (#1)"),
            ("item_2.finding", null, "“Weak TLS on the portal” (#2)"),
            ("item_2.linked risk #1", null, "“Ransomware on payroll” (#1)")
        }, Rows(prompter));
        Assert.Equal(AgentRiskLinkTools.LinkFindingSideEffectsKey, prompter.WritePrompts[0].SideEffectsKey);
        Assert.Equal("linked", (string?)answer.Data!["outcome"]);
        Assert.Equal(new[] { (1, 1, 1, "linked"), (2, 2, 1, "linked") }, answer.Data["items"]!.AsArray()
            .Select(i => ((int)i!["position"]!, (int)i["finding_id"]!, (int)i["risk_id"]!, (string)i["status"]!)));
        Assert.DoesNotContain("Ransomware", answer.Body);
        Assert.DoesNotContain("Weak TLS", answer.Body);
        // S76 D10: a finding editor opened before the link must not save its risk list over it.
        Assert.Equal(new[] { "linked risk #1" }, rig.Rig.Presence.Unacknowledged(new AgentItemRef(AgentItemKinds.Finding, 2))!.Fields);
        Assert.NotNull(rig.Rig.Presence.ChangedSince(new AgentItemRef(AgentItemKinds.Finding, 1), DateTimeOffset.MinValue));
    }

    [Fact]
    public async Task TestSeveralRisksLinkedToOneFindingAreAllNamedOnThatFinding()
    {
        var (rig, f, _) = Approved();

        var answer = await rig.CallAsync(LinkBatch, AgentEditFixtures.LinkBatch((1, 1), (1, 2)));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { "LINK finding 1 risk 1", "LINK finding 1 risk 2" }, f.LinkWrites);
        Assert.Equal(new[] { "linked risk #1", "linked risk #2" },
            rig.Rig.Presence.Unacknowledged(new AgentItemRef(AgentItemKinds.Finding, 1))!.Fields);
    }

    [Fact]
    public async Task TestAPairAlreadyLinkedIsListedAndOnlyTheOthersAreLinked()
    {
        var (rig, f, prompter) = Approved();
        f.Finding.Risks.Add(f.Risk);

        var answer = await rig.CallAsync(LinkBatch, f.ArgumentsFor(LinkBatch));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { "LINK finding 2 risk 1" }, f.LinkWrites);
        Assert.Contains(("item_1.linked risk #1", (string?)null,
            (string?)(AgentRiskLinkTools.AlreadyLinkedRow + " — “Ransomware on payroll” (#1)")), Rows(prompter));
        Assert.Equal(new[] { (1, 1, "already_linked"), (2, 2, "linked") }, BatchItems(answer));
        Assert.Equal(1, (int)answer.Data!["unchanged"]!);
    }

    [Fact]
    public async Task TestEveryPairAlreadyLinkedIsAnsweredWithoutADialog()
    {
        var (rig, f, prompter) = Approved();
        f.Finding.Risks.Add(f.Risk);
        f.SecondFinding.Risks.Add(f.Risk);

        var answer = await rig.CallAsync(LinkBatch, f.ArgumentsFor(LinkBatch));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("already_linked", (string?)answer.Data!["outcome"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestUnlinkRisksFromFindingsRemovesOnlyThoseLinksAndListsAPairThatIsNotLinked()
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(UnlinkBatch);
        f.Finding.Risks.Add(f.Risk);                       // another risk of finding 1 stays
        arguments["links"]!.AsArray().Add(new JsonObject { ["finding_id"] = 2, ["risk_id"] = 1 }); // never linked

        var answer = await rig.CallAsync(UnlinkBatch, arguments);

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { "UNLINK finding 1 risk 2", "UNLINK finding 2 risk 2" }, f.LinkWrites);
        Assert.Equal(new[] { 1 }, f.Finding.Risks.Select(r => r.Id));
        Assert.Empty(f.SecondFinding.Risks);
        Assert.Contains(("item_1.unlinked risk #2", (string?)"“Payroll fraud” (#2)", (string?)null), Rows(prompter));
        Assert.Contains(("item_3.unlinked risk #1", (string?)null,
            (string?)(AgentRiskLinkTools.NotLinkedRow + " — “Ransomware on payroll” (#1)")), Rows(prompter));
        Assert.Equal(AgentRiskLinkTools.UnlinkFindingSideEffectsKey, prompter.WritePrompts[0].SideEffectsKey);
        Assert.Equal("unlinked", (string?)answer.Data!["outcome"]);
        Assert.Equal(new[] { (1, 1, "unlinked"), (2, 2, "unlinked"), (3, 2, "not_linked") }, BatchItems(answer));
    }

    [Fact]
    public async Task TestARiskTheUserCannotSeeGetsOneAnswerInABatchWhetherMissingOrRefusedByTheServer()
    {
        // S76 D7: a risk missing from the user's register and one the server refuses at the write get byte-identical answers.
        var (missingRig, missing, prompter) = Approved();
        var notThere = await missingRig.CallAsync(LinkBatch, AgentEditFixtures.LinkBatch((1, 1), (2, 99)));
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(missing);

        var (refusingRig, refusing, _) = Approved();
        refusing.Risks.GetAllRisksAsync(Arg.Any<bool>()).Returns(_ => Task.FromResult(new List<Risk>
        {
            refusing.Risk, refusing.OpenRisk, new() { Id = 99, Subject = "Visible here, refused there", Status = "New" }
        }));
        // Configure(): setting up over the fixture's callback must not run it (it would link the pair here).
        refusing.Findings.Configure().LinkRiskAsync(2, 99).ThrowsAsync(new InvalidParameterException("riskId", "server text"));
        refusing.Finding.Risks.Add(refusing.Risk); // pair 1 already linked: the refused write is the first one
        var refused = await refusingRig.CallAsync(LinkBatch, AgentEditFixtures.LinkBatch((1, 1), (2, 99)));

        Assert.Equal(AgentToolErrors.NotFound, notThere.Status);
        Assert.Equal(notThere.Body, refused.Body);
        Assert.Equal("Item 2 of 'links': NetRisk has no risk #99 visible to this user. Nothing was written.",
            (string?)notThere.Structured["message"]);
        Assert.DoesNotContain("server text", refused.Body);
    }

    [Fact]
    public async Task TestARiskRenamedWhileTheBatchDialogWasOpenIsStaleAndNothingIsLinked()
    {
        var f = new AgentEditFixtures();
        var prompter = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                f.Risk.Subject = "Renamed by someone else";
                return Task.FromResult(true);
            }
        };

        var answer = await AgentReadRig.OverAllFixtures(edits: f, prompter: prompter).CallAsync(LinkBatch, f.ArgumentsFor(LinkBatch));

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        AssertNothingWritten(f);
    }

    // ---- every batch: the guards before the dialog -------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(FindingBatchTools))]
    public async Task TestAnEmptyBatchIsRefused(string tool)
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(tool, new JsonObject { [ListOf(tool)] = new JsonArray() });

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        Assert.Contains("must hold 1 to 50 items", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [MemberData(nameof(FindingBatchTools))]
    public async Task TestABatchOverTheLimitIsRefusedAndTheSchemaSaysSo(string tool)
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(tool);
        var list = arguments[ListOf(tool)]!.AsArray();
        var template = list[0]!;
        while (list.Count <= AgentFindingBatchTools.MaxItemsPerCall) list.Add(template.DeepClone());

        var answer = await rig.CallAsync(tool, arguments);

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        Assert.Contains("must hold 1 to 50 items", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
        var schema = f.Catalog().Single(t => t.Name == tool).InputSchema()["properties"]![ListOf(tool)]!;
        Assert.Equal((1, 50), ((int)schema["minItems"]!, (int)schema["maxItems"]!));
    }

    [Theory]
    [MemberData(nameof(FindingBatchTools))]
    public async Task TestAFindingOrPairNamedTwiceIsRefusedWithBothPositions(string tool)
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(tool);
        var list = arguments[ListOf(tool)]!.AsArray();
        list.Add(list[0]!.DeepClone());

        var answer = await rig.CallAsync(tool, arguments);

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.StartsWith("Items 1 and 3 both name finding #1", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData(StatusBatch)]
    [InlineData(AssignmentBatch)]
    public async Task TestOneStaleVersionRefusesTheWholeBatch(string tool)
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(tool);
        f.SecondFinding.Comments = "Changed by the user"; // after the agent read it

        var answer = await rig.CallAsync(tool, arguments);

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        Assert.StartsWith("Item 2 of 'items': This item changed since you read it", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f); // finding 1 was current, and is not written either
    }

    [Theory]
    [InlineData(StatusBatch)]
    [InlineData(AssignmentBatch)]
    public async Task TestAMissingOrForgedVersionInOneItemIsRefused(string tool)
    {
        var (rig, f, prompter) = Approved();
        var missing = f.ArgumentsFor(tool);
        missing["items"]![1]!.AsObject().Remove("version");
        var forged = f.ArgumentsFor(tool);
        forged["items"]![1]!["version"] = "anything";

        var missingAnswer = await rig.CallAsync(tool, missing);
        var forgedAnswer = await rig.CallAsync(tool, forged);

        Assert.Equal((AgentToolErrors.Invalid, AgentToolErrors.Invalid), (missingAnswer.Status, forgedAnswer.Status));
        Assert.StartsWith("Item 2 of 'items':", (string?)forgedAnswer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [MemberData(nameof(FindingBatchTools))]
    public async Task TestAMissingFindingRefusesTheWholeBatchByPosition(string tool)
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(tool);
        arguments[ListOf(tool)]![1]!["finding_id"] = 99;
        f.Findings.GetOneAsync(99).ThrowsAsync(new RestComunicationException("Error getting vulnerability",
            new HttpRequestException("Not found", null, HttpStatusCode.NotFound)));

        var answer = await rig.CallAsync(tool, arguments);

        Assert.Equal(AgentToolErrors.NotFound, answer.Status);
        Assert.Equal($"Item 2 of '{ListOf(tool)}': NetRisk has no such item, or it is not visible to this user.",
            (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [MemberData(nameof(FindingBatchTools))]
    public async Task TestAFindingTheServerRefusesThisUserRefusesTheWholeBatchWithoutItsText(string tool)
    {
        // Each item is read with the user's own permissions: one the server will not show this user is never written, and
        // its answer is the single tool's, by position — no server text, nothing about the finding.
        var (rig, f, prompter) = Approved();
        f.Findings.GetOneAsync(2).ThrowsAsync(new RestComunicationException("server text",
            new HttpRequestException("server text", null, HttpStatusCode.Forbidden)));

        var answer = await rig.CallAsync(tool, f.ArgumentsFor(tool));

        Assert.Equal(AgentToolErrors.Refused, answer.Status);
        Assert.StartsWith($"Item 2 of '{ListOf(tool)}': The NetRisk server refused this request", (string?)answer.Structured["message"]);
        Assert.DoesNotContain("server text", answer.Body);
        Assert.DoesNotContain("Weak TLS", answer.Body);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- every batch: the approval and the writes --------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(FindingBatchTools))]
    public async Task TestABatchTheUserDeclinesWritesNothing(string tool)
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
    [MemberData(nameof(FindingBatchTools))]
    public async Task TestABatchWaitsForTheUserEvenWhenTheLeaseDoesNotAsk(string tool)
    {
        // Always confirmed: with no approval queue nobody can be asked, so nothing is written.
        var (rig, f) = Rig();

        var answer = await rig.CallAsync(tool, f.ArgumentsFor(tool));

        Assert.Equal(AgentToolErrors.NotConfirmed, answer.Status);
        AssertNothingWritten(f);
    }

    [Theory]
    [MemberData(nameof(FindingBatchTools))]
    public async Task TestAFindingGoneWhileTheDialogWasOpenStopsTheBatchBeforeAnyWrite(string tool)
    {
        // Every finding is read again after the approval: one deleted (or moved out of reach) meanwhile stops the whole
        // batch before the first write, the findings before it included.
        var f = new AgentEditFixtures();
        var prompter = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                f.Findings.GetOneAsync(2).ThrowsAsync(new RestComunicationException("gone",
                    new HttpRequestException("gone", null, HttpStatusCode.NotFound)));
                return Task.FromResult(true);
            }
        };

        var answer = await AgentReadRig.OverAllFixtures(edits: f, prompter: prompter).CallAsync(tool, f.ArgumentsFor(tool));

        Assert.True(answer.IsError, answer.Body);
        Assert.Equal(AgentToolErrors.NotFound, answer.Status);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAWriteThatFailsMidwayStopsTheBatchAndSaysWhatLanded()
    {
        var (rig, f, _) = Approved();
        var third = AddThirdFinding(f);
        f.Findings.UpdateLifecycleStatusAsync(2, Arg.Any<FindingStatus>(), Arg.Any<string?>(), Arg.Any<int?>())
            .ThrowsAsync(new RestComunicationException("server text", new HttpRequestException("server text", null,
                HttpStatusCode.InternalServerError)));
        var arguments = f.FindingBatch((1, new JsonObject { ["status"] = "verified" }), (2, new JsonObject { ["status"] = "verified" }));
        arguments["items"]!.AsArray().Add(new JsonObject
        {
            ["finding_id"] = 3, ["status"] = "verified",
            ["version"] = AgentVersions.Finding(third)
        });

        var answer = await rig.CallAsync(StatusBatch, arguments);

        // Never "nothing was written": finding 1 landed and stands; finding 3 was not attempted.
        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("updated_partially", (string?)answer.Data!["outcome"]);
        Assert.Equal(new[] { (1, 1, "updated"), (2, 2, "failed"), (3, 3, "not_attempted") }, BatchItems(answer));
        Assert.Equal((1, 1), ((int)answer.Data["written"]!, (int)answer.Data["not_attempted"]!));
        Assert.Equal(AgentToolErrors.ServerError, (string?)answer.Data["failed_status"]);
        Assert.StartsWith("Item 2 of 'items' failed (server_error).", (string?)answer.Data["message"]);
        Assert.DoesNotContain("server text", answer.Body);
        await f.Findings.DidNotReceive().UpdateLifecycleStatusAsync(3, Arg.Any<FindingStatus>(), Arg.Any<string?>(), Arg.Any<int?>());
        // Only what landed is recorded for the screens.
        Assert.NotNull(rig.Rig.Presence.Unacknowledged(new AgentItemRef(AgentItemKinds.Finding, 1)));
        Assert.Null(rig.Rig.Presence.Unacknowledged(new AgentItemRef(AgentItemKinds.Finding, 2)));
        Assert.Null(rig.Rig.Presence.Unacknowledged(new AgentItemRef(AgentItemKinds.Finding, 3)));
    }

    [Fact]
    public async Task TestALinkWriteThatFailsMidwayStopsTheBatchAndSaysWhatLanded()
    {
        var (rig, f, _) = Approved();
        f.Findings.Configure().LinkRiskAsync(2, 1).ThrowsAsync(new RestComunicationException("server text",
            new HttpRequestException("server text", null, HttpStatusCode.InternalServerError)));

        var answer = await rig.CallAsync(LinkBatch, AgentEditFixtures.LinkBatch((1, 1), (2, 1), (2, 2)));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("linked_partially", (string?)answer.Data!["outcome"]);
        Assert.Equal(new[] { (1, 1, "linked"), (2, 2, "failed"), (3, 2, "not_attempted") }, BatchItems(answer));
        Assert.Equal(new[] { "LINK finding 1 risk 1" }, f.LinkWrites);
        Assert.DoesNotContain("server text", answer.Body);
    }

    [Fact]
    public async Task TestAFirstWriteThatFailsIsTheItemsRefusalWithNothingWritten()
    {
        var (rig, f, _) = Approved();
        f.Findings.UpdateLifecycleStatusAsync(1, Arg.Any<FindingStatus>(), Arg.Any<string?>(), Arg.Any<int?>())
            .ThrowsAsync(new RestComunicationException("server text", new HttpRequestException("server text", null,
                HttpStatusCode.Forbidden)));

        var answer = await rig.CallAsync(StatusBatch, f.ArgumentsFor(StatusBatch));

        Assert.True(answer.IsError, answer.Body);
        Assert.Equal(AgentToolErrors.Refused, answer.Status);
        Assert.StartsWith("Item 1 of 'items':", (string?)answer.Structured["message"]);
        await f.Findings.DidNotReceive().UpdateLifecycleStatusAsync(2, Arg.Any<FindingStatus>(), Arg.Any<string?>(), Arg.Any<int?>());
        Assert.Null(rig.Rig.Presence.Unacknowledged(new AgentItemRef(AgentItemKinds.Finding, 1)));
    }

    [Theory]
    [MemberData(nameof(FindingBatchTools))]
    public async Task TestABatchRunsInsideTheAgentsHeaderScope(string tool)
    {
        // T358: every write carries the agent's id (X-NetRisk-Agent), so the server log attributes it.
        var (rig, f, _) = Approved();
        var calls = new List<string?>();
        f.Findings.When(x => x.UpdateLifecycleStatusAsync(Arg.Any<int>(), Arg.Any<FindingStatus>(), Arg.Any<string?>(), Arg.Any<int?>()))
            .Do(_ => calls.Add(ClientServices.Http.AgentCallContext.Current));
        f.Findings.When(x => x.UpdateAsync(Arg.Any<Vulnerability>())).Do(_ => calls.Add(ClientServices.Http.AgentCallContext.Current));
        f.Findings.When(x => x.AddActionAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<NrAction>()))
            .Do(_ => calls.Add(ClientServices.Http.AgentCallContext.Current));

        var answer = await rig.CallAsync(tool, f.ArgumentsFor(tool));

        Assert.False(answer.IsError, answer.Body);
        var scopes = f.WriteScopes.Select(w => w.Agent).Concat(calls).ToList();
        Assert.Equal(2, scopes.Count);
        Assert.All(scopes, agent => Assert.Equal(rig.Agent.Id, agent));
    }

    [Theory]
    [MemberData(nameof(FindingBatchTools))]
    public void TestEveryBatchMirrorsItsSingleToolsPermissionAndAlwaysConfirms(string tool)
    {
        var catalog = new AgentEditFixtures().Catalog().OfType<IAgentEditTool>().ToList();
        var single = tool switch
        {
            StatusBatch => "update_finding_status",
            AssignmentBatch => "update_finding_assignment",
            NoteBatch => "add_finding_note",
            LinkBatch => AgentRiskLinkTools.LinkFindingToolName,
            _ => AgentRiskLinkTools.UnlinkFindingToolName
        };
        var batch = catalog.Single(t => t.Name == tool);

        Assert.Equal(catalog.Single(t => t.Name == single).Permission.Description, batch.Permission.Description);
        Assert.True(batch.AlwaysConfirms);
        Assert.False(batch.CreatesItems);
        Assert.False(batch.CountsTowardsWriteBudget);
    }

    [Theory]
    [InlineData("Localization.resx")]
    [InlineData("Localization.en-US.resx")]
    [InlineData("Localization.pt-BR.resx")]
    public void TestTheBatchDialogLineResolvesIn(string file)
    {
        // A key that resolves nowhere renders as its own name; the batch line takes the kind and the number of items.
        var values = System.Xml.Linq.XDocument.Load(GUIClient.Tests.Resources.EntityConfigurationSchema.ResourcePath(file)).Root!
            .Elements("data").ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");

        var line = values.GetValueOrDefault("AgentWriteBatchItemsMSG");
        Assert.False(string.IsNullOrWhiteSpace(line), $"{file} does not declare AgentWriteBatchItemsMSG");
        Assert.Contains("{0}", line);
        Assert.Contains("{1}", line);
    }
}
