using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using GUIClient.Agents.ReadTools;
using Model.Exceptions;
using Model.ExploitationSignals;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M99 (T635, S80): delete_finding on the deletion contract — a finding an import keeps refused before the user is asked and
/// again after the approval; its linked risks listed by name for the user (capped, with the total) and never named to the
/// agent; everything read again after the approval; and "deleted" said only of a finding NetRisk no longer has. The withheld
/// cases are in <see cref="AgentDataClassExclusionTest"/>.
/// </summary>
public partial class AgentEditToolTest
{
    private const string DeleteFinding = AgentFindingDeletionTools.DeleteToolName;

    /// <summary>Finding 2 on a host, with two linked risks, a note, two history entries, a fix request and a technique.</summary>
    private static AgentEditFixtures LoadedFinding()
    {
        var f = new AgentEditFixtures();
        (f.SecondFinding.HostId, f.SecondFinding.Host) = (7, new Host { Id = 7, HostName = "web07" });
        f.Risk.Subject = "Portal \u201Coutage\u201D\nrisk";
        f.SecondFinding.Risks = new List<Risk> { f.OpenRisk, f.Risk };
        f.SecondFinding.Actions = new List<NrAction> { new() { Id = 41, Message = "Seen again" } };
        f.FindingHistory[2] = new List<FindingStatusHistory>
        {
            new() { Id = 51, VulnerabilityId = 2, ToStatus = FindingStatus.Verified }, new() { Id = 52, VulnerabilityId = 2, ToStatus = FindingStatus.Active }
        };
        f.FindingFixRequests[2] = new List<FixRequest> { new() { Id = 61, VulnerabilityId = 2, Identifier = "fix-61" } };
        f.FindingTechniques[2] = new List<AttackTechniqueDto> { new() { Id = 71, TechniqueId = "T1190" } };
        return f;
    }

    [Fact]
    public async Task TestDeleteFindingListsItsLinkedRisksAndWhatGoesAsksBothBoxesAndDeletesThroughTheScreensRoute()
    {
        var f = LoadedFinding();
        var (rig, _, prompter) = Approved(f);

        var answer = await rig.CallAsync(DeleteFinding, f.ArgumentsFor(DeleteFinding));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            (AgentFindingDeletionTools.TitleField, "Weak TLS on the portal", null),
            (AgentFindingDeletionTools.LifecycleField, "active", null),
            (AgentFindingDeletionTools.HostField, "\u201Cweb07\u201D (#7)", null),
            (AgentFindingDeletionTools.RiskLinksField, "2", "0"),
            // One clean line inside its quotes: a risk's subject cannot forge a row, nor close its quotes.
            ("unlinked risk #1", "\u201CPortal 'outage' risk\u201D", null),
            ("unlinked risk #2", "\u201C" + f.OpenRisk.Subject + "\u201D", null),
            (AgentFindingDeletionTools.NotesField, "1", "0"), (AgentFindingDeletionTools.HistoryField, "2", "0"),
            (AgentFindingDeletionTools.FixRequestsField, "1", "0"), (AgentFindingDeletionTools.TechniquesField, "1", "0")
        }, prompt.Changes.Select(c => (c.Field, c.Before, c.After)));
        Assert.Equal(new[] { AgentFindingDeletionTools.AckPermanentKey, AgentFindingDeletionTools.AckRiskLinksKey }, prompt.Acknowledgements);
        Assert.Equal(AgentFindingDeletionTools.SideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(new AgentItemRef(AgentItemKinds.Finding, 2), prompt.Item);
        await f.Findings.Received(1).DeleteAsync(2);
        f.Findings.DidNotReceive().Delete(Arg.Any<Vulnerability>());
        Assert.Equal(new[] { 2 }, f.DeletedFindings);
        Assert.Equal("deleted", (string?)answer.Data!["outcome"]);
        foreach (var name in new[] { "Weak TLS", "outage", f.OpenRisk.Subject, "web07" }) // names to the user only (D3)
            Assert.DoesNotContain(name, answer.Body, StringComparison.Ordinal);
        Assert.Contains(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolDeleted);
    }

    [Fact]
    public async Task TestDeleteFindingWithNoLinkedRiskAsksOnlyThePermanenceBox()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(DeleteFinding, f.ArgumentsFor(DeleteFinding));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[] { AgentFindingDeletionTools.AckPermanentKey }, prompt.Acknowledgements);
        Assert.DoesNotContain(prompt.Changes, c => c.Field.StartsWith(AgentRiskLinkTools.UnlinkedFieldPrefix, StringComparison.Ordinal));
        Assert.Equal(new[] { 2 }, f.DeletedFindings);
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(3, "3")]
    public async Task TestDeleteFindingNamesAtMostTheCapOfLinkedRisksAndShowsTheTotalAndTheRest(int beyond, string? notListed)
    {
        var f = new AgentEditFixtures();
        var linked = AgentFindingDeletionTools.MaxListedRisks + beyond;
        f.SecondFinding.Risks = Enumerable.Range(100, linked).Select(i => new Risk { Id = i, Subject = "Risk " + i, Status = "New" }).ToList();
        var (rig, _, prompter) = Approved(f);

        var answer = await rig.CallAsync(DeleteFinding, f.ArgumentsFor(DeleteFinding));

        Assert.False(answer.IsError, answer.Body);
        var changes = Assert.Single(prompter.WritePrompts).Changes;
        Assert.Equal(linked.ToString(), changes.Single(c => c.Field == AgentFindingDeletionTools.RiskLinksField).Before);
        Assert.Equal(AgentFindingDeletionTools.MaxListedRisks,
            changes.Count(c => c.Field.StartsWith(AgentRiskLinkTools.UnlinkedFieldPrefix, StringComparison.Ordinal)));
        Assert.Equal(notListed, changes.SingleOrDefault(c => c.Field == AgentFindingDeletionTools.RiskLinksNotListedField)?.Before);
    }

    // ---- a finding an import keeps -------------------------------------------------------------------------------------

    /// <summary>Each marker an importer leaves, alone; and an assessment's finding an import has matched since.</summary>
    private static void MarkImported(Vulnerability finding, string marker)
    {
        switch (marker)
        {
            case "last import": finding.LastImportId = 3; break;
            case "dedup key": finding.DedupKey = "0123abcd"; break;
            case "source": finding.ImportSource = "scanner-a"; break;
            case "hash": finding.ImportHash = "0123abcd"; break;
            case "another spelling": finding.ImportSource = "Assessment"; break;
            case "assessment claimed": (finding.ImportSource, finding.LastImportId) = ("assessment", 3); break;
            case "assessment matched": (finding.ImportSource, finding.DedupKey) = ("assessment", "0123abcd"); break;
            default: throw new ArgumentOutOfRangeException(nameof(marker), marker, null);
        }
    }

    [Theory]
    [InlineData("last import")]
    [InlineData("dedup key")]
    [InlineData("source")]
    [InlineData("hash")]
    [InlineData("another spelling")]
    [InlineData("assessment claimed")]
    [InlineData("assessment matched")]
    public async Task TestDeleteFindingAnImportKeepsIsRefusedBeforeTheUserIsAsked(string marker)
    {
        var (rig, f, prompter) = Approved();
        MarkImported(f.SecondFinding, marker);

        var answer = await rig.CallAsync(DeleteFinding, f.ArgumentsFor(DeleteFinding));

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Contains("recorded by an import", (string?)answer.Structured["message"]);
        Assert.DoesNotContain("Weak TLS", answer.Body, StringComparison.Ordinal);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(" ", "")]
    [InlineData("assessment", "0123abcd")] // a run's submission stamps a source and a hash of its own; no import looks for it
    public async Task TestDeleteFindingTakesOneAPersonOrAnAssessmentMade(string? source, string? hash)
    {
        var (rig, f, prompter) = Approved();
        (f.SecondFinding.ImportSource, f.SecondFinding.ImportHash) = (source, hash);

        var answer = await rig.CallAsync(DeleteFinding, f.ArgumentsFor(DeleteFinding));

        Assert.False(answer.IsError, answer.Body);
        Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[] { 2 }, f.DeletedFindings);
    }

    [Fact]
    public async Task TestDeleteFindingAnImportClaimsWhileTheDialogIsOpenIsRefusedAndNothingIsDeleted()
    {
        // The markers are not in the version, so the version check alone would let it through.
        var f = new AgentEditFixtures();
        var version = AgentVersions.Finding(f.SecondFinding);
        var prompter = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                MarkImported(f.SecondFinding, "last import");
                return Task.FromResult(true);
            }
        };

        var answer = await AgentReadRig.OverAllFixtures(edits: f, prompter: prompter).CallAsync(DeleteFinding, f.ArgumentsFor(DeleteFinding));

        Assert.Equal(version, AgentVersions.Finding(f.SecondFinding));
        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- the contract's guards -----------------------------------------------------------------------------------------

    [Fact]
    public async Task TestDeleteFindingThatDoesNotExistOrIsOutOfTheUsersScopeGetsOneAnswer()
    {
        // The server answers 404 for both; nothing says which. (An answer with no finding in it is no answer: T658.)
        var (rig, f, prompter) = Approved();
        f.Findings.GetOneAsync(Arg.Is<int>(id => id == 98 || id == 99)).Returns<Task<Vulnerability>>(_ => throw new RestComunicationException("Error getting vulnerability",
            new HttpRequestException("Not found", null, HttpStatusCode.NotFound)));

        foreach (var id in new[] { 98, 99 })
        {
            var answer = await rig.CallAsync(DeleteFinding, With(f.ArgumentsFor(DeleteFinding), "finding_id", id));
            Assert.Equal(AgentToolErrors.NotFound, answer.Status);
        }
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestDeleteFindingRefusesAStaleVersionAndAnyOtherOrMissingCount()
    {
        var f = LoadedFinding();
        var (rig, _, prompter) = Approved(f);
        var arguments = f.ArgumentsFor(DeleteFinding);
        Assert.Equal(7, (int)arguments["expected_dependant_count"]!);

        var other = await rig.CallAsync(DeleteFinding, With(arguments, "expected_dependant_count", 6));
        var missing = await rig.CallAsync(DeleteFinding,
            new JsonObject { ["finding_id"] = 2, ["version"] = AgentVersions.Finding(f.SecondFinding) });
        f.SecondFinding.AnalystId = 9;
        var stale = await rig.CallAsync(DeleteFinding, arguments);

        Assert.Equal(AgentToolErrors.Stale, other.Status);
        Assert.Equal(AgentToolErrors.Invalid, missing.Status);
        Assert.Equal(AgentToolErrors.Stale, stale.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("finding")]
    [InlineData("risk linked")]
    [InlineData("risk swapped")]
    [InlineData("note")]
    [InlineData("history")]
    [InlineData("fix request swapped")]
    [InlineData("technique")]
    public async Task TestDeleteFindingRefusesWhenTheFindingOrWhatGoesWithItChangedWhileTheDialogWasOpen(string change)
    {
        var f = LoadedFinding();
        var prompter = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                switch (change)
                {
                    case "finding": f.SecondFinding.LifecycleStatus = FindingStatus.Verified; break;
                    case "risk linked": f.SecondFinding.Risks.Add(f.ClosedRisk); break;
                    case "risk swapped": f.SecondFinding.Risks = new List<Risk> { f.OpenRisk, f.ClosedRisk }; break; // the same count
                    case "note": f.SecondFinding.Actions.Add(new NrAction { Id = 42 }); break;
                    case "history": f.FindingHistory[2].Add(new FindingStatusHistory { Id = 53, VulnerabilityId = 2 }); break;
                    case "fix request swapped": f.FindingFixRequests[2][0] = new FixRequest { Id = 62, VulnerabilityId = 2 }; break;
                    case "technique": f.FindingTechniques[2].Clear(); break;
                }
                return Task.FromResult(true);
            }
        };

        var answer = await AgentReadRig.OverAllFixtures(edits: f, prompter: prompter).CallAsync(DeleteFinding, f.ArgumentsFor(DeleteFinding));

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("declined")]
    [InlineData("history")]
    [InlineData("techniques")]
    [InlineData("fix requests")]
    [InlineData("fix requests of another finding")]
    public async Task TestDeleteFindingDeclinedOrUnreadableDeletesNothing(string what)
    {
        // "Could not tell" is never "none": a failed read fails the call before the user is asked.
        var f = new AgentEditFixtures();
        var prompter = what == "declined" ? Declining() : Approving();
        switch (what)
        {
            case "history": f.Findings.GetStatusHistoryAsync(2).Returns(Task.FromResult<List<FindingStatusHistory>>(null!)); break;
            case "techniques":
                f.Signals.GetVulnerabilityTechniquesAsync(2).Returns<Task<List<AttackTechniqueDto>>>(_ =>
                    throw new RestComunicationException("Error reading techniques"));
                break;
            case "fix requests":
                f.Findings.GetFilteredAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string>(), true)
                    .Returns(Task.FromResult<Tuple<List<Vulnerability>, int, bool>>(null!));
                break;
            case "fix requests of another finding": // a filter the server ignored: another row is not this finding's
                f.Findings.GetFilteredAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string>(), true)
                    .Returns(Task.FromResult(Tuple.Create(new List<Vulnerability> { new() { Id = 1, Title = "Other" } }, 2, true)));
                break;
        }

        var answer = await AgentReadRig.OverAllFixtures(edits: f, prompter: prompter).CallAsync(DeleteFinding, f.ArgumentsFor(DeleteFinding));

        Assert.True(answer.IsError, answer.Body);
        Assert.Equal(what == "declined" ? 1 : 0, prompter.WritePrompts.Count);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestDeleteFindingNeedsTheDeletePermissionAndNotTheThirdLine()
    {
        foreach (var user in new[] { Lacking("vulnerabilities"), Lacking("vulnerabilities_delete"), ThirdLineUser() })
        {
            var f = new AgentEditFixtures();
            var prompter = Approving();
            var rig = AgentReadRig.OverAllFixtures(user: user, edits: f, prompter: prompter);

            var answer = await rig.CallAsync(DeleteFinding, f.ArgumentsFor(DeleteFinding));

            Assert.Equal("forbidden", answer.Status);
            Assert.DoesNotContain(DeleteFinding, await rig.ListAsync());
            Assert.Empty(prompter.WritePrompts);
            AssertNothingWritten(f);
        }
    }

    // ---- the answer is what NetRisk holds, not the status ---------------------------------------------------------------

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, AgentToolErrors.Refused)]
    [InlineData(HttpStatusCode.NotFound, AgentToolErrors.NotFound)]
    public async Task TestDeleteFindingTheServerRefusesAfterTheApprovalIsReportedAsThatRefusal(HttpStatusCode status, string expected)
    {
        var (rig, f, prompter) = Approved();
        f.FindingDeleteFailure = new InvalidHttpRequestException("Error deleting vulnerability", "/Vulnerabilities/2", "DELETE")
            { StatusCode = status };

        var answer = await rig.CallAsync(DeleteFinding, f.ArgumentsFor(DeleteFinding));

        Assert.Equal(expected, answer.Status);
        Assert.Single(prompter.WritePrompts);
        Assert.Empty(f.DeletedFindings);
        Assert.DoesNotContain(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolDeleted);
    }

    [Theory]
    // The answer was lost, or a 500 came back, but the finding is gone: deleted.
    [InlineData("no answer", true, "deleted")]
    [InlineData("500", true, "deleted")]
    // A 500 with the finding still there failed; without an answer, the deletion may still be running.
    [InlineData("500", false, AgentToolErrors.ServerError)]
    [InlineData("no answer", false, AgentAssessmentRunTools.WriteUnconfirmed)]
    // A claimed success that left the finding is not a deletion.
    [InlineData("ok", false, AgentAssessmentRunTools.WriteUnconfirmed)]
    public async Task TestDeleteFindingAnswersWhatNetRiskHoldsAfterwardsAndSendsTheDeletionOnce(string answered, bool lands, string expected)
    {
        var (rig, f, _) = Approved();
        f.FindingDeleteLands = lands;
        f.FindingDeleteFailure = answered switch
        {
            "no answer" => new RestComunicationException("Error deleting vulnerability", new HttpRequestException("timed out")),
            "500" => new RestComunicationException("Error deleting vulnerability",
                new HttpRequestException("failed", null, HttpStatusCode.InternalServerError)),
            _ => null
        };

        var answer = await rig.CallAsync(DeleteFinding, f.ArgumentsFor(DeleteFinding));

        Assert.Equal(expected != "deleted", answer.IsError);
        Assert.Equal(expected, answer.IsError ? answer.Status : (string?)answer.Data!["outcome"]);
        Assert.Equal(expected == "deleted", rig.Rig.Audit.Events.Any(e => e.Kind == AgentAuditKind.ToolDeleted));
        await f.Findings.Received(1).DeleteAsync(2);
    }

    [Theory]
    [InlineData("fails")]
    [InlineData("answers nothing")]
    public async Task TestDeleteFindingWhoseReadBackCannotTellIsUnconfirmedNeverDeleted(string readBack)
    {
        var (rig, f, _) = Approved();
        var sent = false;
        f.Findings.When(s => s.DeleteAsync(2)).Do(_ => sent = true);
        f.FindingDeleteLands = false;
        f.Findings.GetOneAsync(2).Returns(_ => !sent
            ? Task.FromResult(f.SecondFinding)
            : readBack == "fails"
                ? throw new RestComunicationException("Error getting vulnerability", new HttpRequestException("timed out"))
                : Task.FromResult<Vulnerability>(null!));

        var answer = await rig.CallAsync(DeleteFinding, f.ArgumentsFor(DeleteFinding));

        Assert.True(sent);
        Assert.Equal(AgentAssessmentRunTools.WriteUnconfirmed, answer.Status);
        Assert.Contains("do not send it again", (string?)answer.Structured["message"]);
    }

    [Fact]
    public async Task TestDeleteFindingRunsInsideTheAgentsHeaderScope()
    {
        var (rig, f, _) = Approved();

        var answer = await rig.CallAsync(DeleteFinding, f.ArgumentsFor(DeleteFinding));

        Assert.False(answer.IsError, answer.Body);
        var (call, agent) = Assert.Single(f.WriteScopes);
        Assert.Equal(nameof(IVulnerabilitiesService.DeleteAsync), call);
        Assert.NotNull(agent);
    }

    // ---- get_finding ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestGetFindingCountsWhatDeleteFindingRemovesOnlyForWhoMayDeleteAndTheCountIsTheOneItTakes()
    {
        var f = LoadedFinding();
        var read = await ReadsOver(f).CallAsync("get_finding", new JsonObject { ["finding_id"] = 2 });
        var unable = new[]
        {
            await ReadsOver(f, Lacking("vulnerabilities_delete")).CallAsync("get_finding", new JsonObject { ["finding_id"] = 2 }),
            await ReadsOver(f, ThirdLineUser()).CallAsync("get_finding", new JsonObject { ["finding_id"] = 2 })
        };
        var techniques = f.FindingTechniques[2];
        f.Signals.GetVulnerabilityTechniquesAsync(2).Returns(Task.FromResult<List<AttackTechniqueDto>>(null!));
        var failing = await ReadsOver(f).CallAsync("get_finding", new JsonObject { ["finding_id"] = 2 });
        f.Signals.GetVulnerabilityTechniquesAsync(2).Returns(Task.FromResult(techniques));

        Assert.False(read.IsError, read.Body);
        Assert.Equal(7, (int)read.Data!["total_dependants"]!);
        var dependants = read.Data!["dependants"]!;
        Assert.Equal((7, 2, 1, 2, 1, 1), ((int)dependants["total"]!, (int)dependants["risk_links"]!, (int)dependants["notes"]!,
            (int)dependants["lifecycle_history_entries"]!, (int)dependants["fix_requests"]!, (int)dependants["technique_links"]!));
        Assert.False((bool)dependants["kept_by_import"]!);
        foreach (var answer in unable.Append(failing))
        {
            Assert.False(answer.IsError, answer.Body); // the rest of the finding still reads
            Assert.Null(answer.Data!["total_dependants"]);
            Assert.Null(answer.Data!["dependants"]);
        }

        var (rig, _, prompter) = Approved(f);
        var deleted = await rig.CallAsync(DeleteFinding, new JsonObject
        {
            ["finding_id"] = 2, ["version"] = (string?)read.Data!["version"], ["expected_dependant_count"] = (int)read.Data!["total_dependants"]!
        });
        Assert.False(deleted.IsError, deleted.Body);
        Assert.Single(prompter.WritePrompts);
    }

    [Fact]
    public async Task TestGetFindingSaysAnImportKeepsTheFinding()
    {
        var f = new AgentEditFixtures();
        MarkImported(f.SecondFinding, "last import");

        var read = await ReadsOver(f).CallAsync("get_finding", new JsonObject { ["finding_id"] = 2 });

        Assert.True((bool)read.Data!["dependants"]!["kept_by_import"]!);
    }

    [Theory]
    [InlineData("Localization.resx")]
    [InlineData("Localization.en-US.resx")]
    [InlineData("Localization.pt-BR.resx")]
    public void TestEveryFindingDeletionDialogKeyResolvesIn(string file)
    {
        var values = System.Xml.Linq.XDocument.Load(GUIClient.Tests.Resources.EntityConfigurationSchema.ResourcePath(file)).Root!
            .Elements("data").ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");

        Assert.Equal(3, AgentFindingDeletionTools.DialogKeys.Count);
        foreach (var key in AgentFindingDeletionTools.DialogKeys)
            Assert.False(string.IsNullOrWhiteSpace(values.GetValueOrDefault(key)), $"{file} does not declare {key}");
    }
}
