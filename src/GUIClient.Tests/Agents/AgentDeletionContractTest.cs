using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using GUIClient.Agents.ReadTools;
using JetBrains.Annotations;
using Model.DTO;
using Model.Exceptions;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// T625 (S80 D1, D3): the deletion contract every agent delete tool is built on, proved once over a stand-in kind so a
/// later delete tool only supplies its adapter — id, version and expected count required; always confirmed, outside the
/// budget; the item and what goes with it listed, the permanence box first; a refusal asks nobody and reads no more than
/// it must; everything read and classified again after the approval; ids to the agent, names to the user only. The last
/// tests pin that <c>delete_host</c>, now an adapter, says and asks exactly what it did before (no behaviour change).
/// </summary>
[TestSubject(typeof(AgentDeletionContract))]
public class AgentDeletionContractTest
{
    private const string Tool = "delete_widget";
    private const string Permanent = "AgentAckDeleteWidgetPermanentMSG";
    private const string PartsBox = "AgentAckDeleteWidgetPartsMSG";
    private const string SideEffects = "AgentDeleteWidgetSideEffectsMSG";

    private sealed record Widget(int Id, string Name, int Revision, bool Imported = false);

    private sealed record Parts(int Total, int Open, int Notes = 0, int? Entity = null);

    /// <summary>The stand-in kind's store: one widget (#4) with two parts, none open, and three notes.</summary>
    private sealed class Store
    {
        public Dictionary<int, Widget> Widgets { get; } = new() { [4] = new Widget(4, "Widget four", 1) };
        public Parts Parts { get; set; } = new(2, 0);
        public int Notes { get; set; } = 3;
        public int PartReads { get; set; }
        public int NoteReads { get; set; }
        public List<int> Deleted { get; } = new();

        /// <summary>T658: what the DELETE answers, whether it lands all the same, and what the read after it fails with.</summary>
        public Exception? DeleteAnswer { get; set; }
        public bool DeleteLands { get; set; } = true;
        public Exception? ReadBackFailure { get; set; }

        public Widget Read(int id)
        {
            if (Deleted.Count > 0 && ReadBackFailure is { } failure) throw failure;
            return Widgets.TryGetValue(id, out var w) ? w : throw AgentToolErrors.NotFoundError("widget");
        }

        /// <summary>The DELETE as sent: recorded, landed or not, and answered.</summary>
        public Task Delete(int id)
        {
            Deleted.Add(id);
            if (DeleteLands) Widgets.Remove(id);
            return DeleteAnswer is { } answer ? Task.FromException(answer) : Task.CompletedTask;
        }

        public string VersionOf(int id) => Version(Widgets[id]);
    }

    private static string Version(Widget w) => AgentItemVersion.Of(new AgentItemRef("widget", w.Id), w.Name, w.Revision);

    private static AgentDeletionKind<Widget, Parts> Kind(Store store,
        Func<Parts, IEnumerable<AgentFieldChange>>? dependantRows = null) => new()
    {
        ToolName = Tool, Description = "Delete one widget.", Permission = AgentToolPermission.AnyOf(StubTool.StubPermission),
        ItemKind = "widget", Noun = "widget", IdArgument = "widget_id", ReadTool = "get_widget",
        ReadAsync = (id, _) => Task.FromResult(store.Read(id)),
        Links = _ => AgentItemLinks.Nothing, Version = Version, Label = w => w.Name,
        RefuseItem = w => w.Imported
            ? new AgentToolException(AgentToolErrors.RefusedByRule, "An import keeps this widget. Nothing was written.")
            : null,
        ExpectedCountArgument = "expected_part_count", CountedNoun = "part", CountField = "total_parts",
        ReadDependantsAsync = (_, _, _) =>
        {
            store.PartReads++;
            return Task.FromResult(store.Parts with { Notes = 0 });
        },
        DependantLinks = p => p.Entity is { } entity ? [AgentItemLinks.ForEntity(entity)] : [],
        Count = p => p.Total,
        RefuseDependants = p => p.Open > 0
            ? new AgentToolException(AgentToolErrors.RefusedByRule, "Open parts stay with the user. Nothing was written.")
            : null,
        ListAsync = (_, _, p, _) =>
        {
            store.NoteReads++;
            return Task.FromResult(p with { Notes = store.Notes });
        },
        ItemRows = w => [AgentDeletionContract.Going("name", w.Name)],
        DependantRows = dependantRows ?? (p =>
            [AgentDeletionContract.Deleted("parts_deleted", p.Total), AgentDeletionContract.Deleted("notes_deleted", p.Notes)]),
        PermanentAcknowledgementKey = Permanent,
        DependantAcknowledgements = p => p.Total > 0 ? [PartsBox] : [],
        SideEffectsKey = SideEffects,
        DeleteAsync = (id, _) => store.Delete(id)
    };

    private static AgentReadRig Rig(Store store, ScriptedPrompter prompter, AgentClassificationOptions? classification = null,
        Func<Parts, IEnumerable<AgentFieldChange>>? dependantRows = null) =>
        AgentReadRig.OverTools(new[] { AgentDeletionContract.Tool(Kind(store, dependantRows)) },
            classification ?? AgentClassificationOptions.Off, AgentRig.DefaultUser(), prompter: prompter);

    private static ScriptedPrompter Approving(Action? meanwhile = null) => new()
    {
        OnWrite = (_, _) =>
        {
            meanwhile?.Invoke();
            return Task.FromResult(true);
        }
    };

    private static JsonObject Arguments(Store store, int expected = 2) => new()
    {
        ["widget_id"] = 4, ["version"] = store.VersionOf(4), ["expected_part_count"] = expected
    };

    [Fact]
    public void TestTheToolTakesTheIdTheVersionAndTheExpectedCountAndAlwaysConfirmsOutsideTheBudget()
    {
        var tool = Assert.IsAssignableFrom<IAgentEditTool>(AgentDeletionContract.Tool(Kind(new Store())));

        Assert.True(tool.RequiresEdit && tool.AlwaysConfirms);
        Assert.False(tool.CreatesItems);
        Assert.False(tool.CountsTowardsWriteBudget);
        var schema = tool.InputSchema();
        Assert.Equal(new[] { "expected_part_count", "version", "widget_id" },
            schema["properties"]!.AsObject().Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal(new[] { "expected_part_count", "version", "widget_id" },
            schema["required"]!.AsArray().Select(n => (string)n!).OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal("Required: the widget's total_parts from get_widget, every one of which is deleted with it.",
            (string?)schema["properties"]!["expected_part_count"]!["description"]);
    }

    [Fact]
    public async Task TestAnApprovedDeletionListsTheItemAndWhatGoesWithItAsksThePermanenceBoxFirstAndDeletesOnce()
    {
        var store = new Store();
        var prompter = Approving();
        var rig = Rig(store, prompter);

        var answer = await rig.CallAsync(Tool, Arguments(store));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal("Widget four", prompt.ItemLabel);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("name", "Widget four", null), ("parts_deleted", "2", "0"), ("notes_deleted", "3", "0")
        }, prompt.Changes.Select(c => (c.Field, c.Before, c.After)));
        Assert.Equal(new[] { Permanent, PartsBox }, prompt.Acknowledgements);
        Assert.Equal(SideEffects, prompt.SideEffectsKey);
        Assert.Equal(new[] { 4 }, store.Deleted);
        // D3: the agent gets the outcome, the id and the field names; the name went to the dialog only.
        Assert.Equal(AgentDeletionContract.Outcome, (string?)answer.Data!["outcome"]);
        Assert.Equal(4, (int)answer.Data["item_id"]!);
        Assert.DoesNotContain("Widget four", answer.Body, StringComparison.Ordinal);
        var deleted = Assert.Single(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolDeleted);
        Assert.DoesNotContain("Widget four", deleted.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestADeletionWithNothingCountedAsksOnlyThePermanenceBox()
    {
        var store = new Store { Parts = new Parts(0, 0) };
        var prompter = Approving();

        var answer = await Rig(store, prompter).CallAsync(Tool, Arguments(store, expected: 0));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { Permanent }, Assert.Single(prompter.WritePrompts).Acknowledgements);
    }

    [Theory]
    [InlineData("no_count", AgentToolErrors.Invalid)]
    [InlineData("missing", AgentToolErrors.NotFound)]
    [InlineData("stale_version", AgentToolErrors.Stale)]
    [InlineData("item_rule", AgentToolErrors.RefusedByRule)]
    [InlineData("count", AgentToolErrors.Stale)]
    [InlineData("dependant_rule", AgentToolErrors.RefusedByRule)]
    public async Task TestARefusedDeletionAsksNobodyDeletesNothingAndReadsNoMoreThanItMust(string refusal, string status)
    {
        var store = new Store();
        var arguments = Arguments(store);
        switch (refusal)
        {
            case "no_count": arguments.Remove("expected_part_count"); break;
            case "missing": arguments["widget_id"] = 99; break;
            case "stale_version": store.Widgets[4] = store.Widgets[4] with { Revision = 2 }; break;
            case "item_rule": store.Widgets[4] = store.Widgets[4] with { Imported = true }; arguments["version"] = store.VersionOf(4); break;
            case "count": arguments["expected_part_count"] = 5; break;
            case "dependant_rule": store.Parts = store.Parts with { Open = 1 }; break;
        }
        var prompter = Approving();

        var answer = await Rig(store, prompter).CallAsync(Tool, arguments);

        Assert.Equal(status, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        Assert.Empty(store.Deleted);
        // Nothing about what goes with the item is read before the item passed its checks, and nothing beyond the count
        // is read for a call the count or a rule refuses.
        Assert.Equal(refusal is "count" or "dependant_rule" ? 1 : 0, store.PartReads);
        Assert.Equal(0, store.NoteReads);
    }

    [Theory]
    [InlineData("item", AgentToolErrors.Stale)]
    [InlineData("counted", AgentToolErrors.Stale)]
    [InlineData("rule", AgentToolErrors.Stale)]
    [InlineData("listed", AgentToolErrors.Stale)]
    [InlineData("gone", AgentToolErrors.NotFound)]
    [InlineData("imported", AgentToolErrors.RefusedByRule)]
    public async Task TestADeletionReadsEverythingAgainAfterTheApprovalAndRefusesWhatChanged(string change, string status)
    {
        var store = new Store();
        var prompter = Approving(() =>
        {
            switch (change)
            {
                case "item": store.Widgets[4] = store.Widgets[4] with { Name = "Widget four, renamed" }; break;
                case "counted": store.Parts = store.Parts with { Total = 3 }; break;
                case "rule": store.Parts = store.Parts with { Open = 1 }; break;
                case "listed": store.Notes = 4; break;
                case "gone": store.Widgets.Remove(4); break;
                // The item's own rule is not part of its version: an import claims the item while the dialog is open.
                case "imported": store.Widgets[4] = store.Widgets[4] with { Imported = true }; break;
            }
        });

        var answer = await Rig(store, prompter).CallAsync(Tool, Arguments(store));

        Assert.Equal(status, answer.Status);
        Assert.Single(prompter.WritePrompts);
        Assert.Empty(store.Deleted);
        // The item first: a changed or vanished item stops the write before what goes with it is read again.
        var again = change is "item" or "gone" or "imported" ? 0 : 1;
        Assert.Equal(1 + again, store.PartReads);
        Assert.Equal(1 + again, store.NoteReads);
    }

    [Fact]
    public async Task TestADeclinedDeletionDeletesNothing()
    {
        var store = new Store();
        var prompter = new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(false) };

        var answer = await Rig(store, prompter).CallAsync(Tool, Arguments(store));

        Assert.True(answer.IsError);
        Assert.Single(prompter.WritePrompts);
        Assert.Empty(store.Deleted);
        Assert.True(store.Widgets.ContainsKey(4));
    }

    [Fact]
    public async Task TestAKindThatCannotNameWhatGoesWithTheItemNeverReachesTheUser()
    {
        // S80 D1: a tool that cannot name its dependants does not ship — the contract will not show a bare deletion.
        var store = new Store();
        var prompter = Approving();

        var answer = await Rig(store, prompter, dependantRows: _ => []).CallAsync(Tool, Arguments(store));

        Assert.Equal(AgentToolErrors.ToolFailed, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        Assert.Empty(store.Deleted);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    public async Task TestADependantTheUserMayNotSeeIsNeitherCountedNorNamedNorDeleted(int expected)
    {
        // T362: a withheld dependant is refused as withheld before the count is compared, so a wrong count cannot probe it.
        var store = new Store { Parts = new Parts(2, 0, Entity: 7) };
        var prompter = Approving();

        var answer = await Rig(store, prompter, AgentClassificationOptions.Unconfigured).CallAsync(Tool, Arguments(store, expected));

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        Assert.Empty(store.Deleted);
        Assert.Equal(0, store.NoteReads);
    }

    [Fact]
    public async Task TestADependantThatBecameWithheldWhileTheDialogWasOpenIsNotDeleted()
    {
        // After the approval the dependants are classified again under a fresh view, before they are compared.
        var store = new Store();
        var prompter = Approving(() => store.Parts = store.Parts with { Entity = 7 });

        var answer = await Rig(store, prompter, AgentClassificationOptions.Unconfigured).CallAsync(Tool, Arguments(store));

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.Single(prompter.WritePrompts);
        Assert.Empty(store.Deleted);
    }

    // ---- T658: the answer is what NetRisk holds afterwards, not what the DELETE said --------------------------------------

    private static Exception Lost() => new RestComunicationException("Error deleting", new HttpRequestException("timed out"));

    private static Exception Answered(HttpStatusCode status) =>
        new RestComunicationException("Error deleting", new HttpRequestException("server text", null, status));

    [Theory]
    // The deletion landed, whatever came back: it is reported and audited as one.
    [InlineData("ok", true, null)]
    [InlineData("lost", true, null)]
    [InlineData("500", true, null)]
    // It did not: a 500 is that failure, and anything else cannot tell — never "nothing changed", never "deleted".
    [InlineData("500", false, AgentToolErrors.ServerError)]
    [InlineData("lost", false, AgentAssessmentRunTools.WriteUnconfirmed)]
    [InlineData("ok", false, AgentAssessmentRunTools.WriteUnconfirmed)]
    // A clear refusal is reported as one.
    [InlineData("403", false, AgentToolErrors.Refused)]
    [InlineData("404", false, AgentToolErrors.NotFound)]
    [InlineData("400", false, AgentToolErrors.Invalid)]
    [InlineData("409", false, AgentToolErrors.RefusedByRule)]
    [InlineData("rule", false, AgentToolErrors.RefusedByRule)]
    public async Task TestADeletionAnswersWhatNetRiskHoldsAfterwardsAndIsAuditedWhenTheItemIsGone(string answered, bool lands,
        string? refusal)
    {
        var store = new Store
        {
            DeleteLands = lands,
            DeleteAnswer = answered switch
            {
                "ok" => null,
                "lost" => Lost(),
                "rule" => new RuleBrokenException("server text", "a_rule"),
                _ => Answered((HttpStatusCode)int.Parse(answered, System.Globalization.CultureInfo.InvariantCulture))
            }
        };
        var rig = Rig(store, Approving());

        var answer = await rig.CallAsync(Tool, Arguments(store));

        Assert.Equal(new[] { 4 }, store.Deleted); // sent once, never repeated
        Assert.Equal(refusal is not null, answer.IsError);
        if (refusal is null) Assert.Equal(AgentDeletionContract.Outcome, (string?)answer.Data!["outcome"]);
        else Assert.Equal(refusal, answer.Status);
        Assert.Equal(refusal is null ? 1 : 0, rig.Rig.Audit.Events.Count(e => e.Kind == AgentAuditKind.ToolDeleted));
        Assert.DoesNotContain("server text", answer.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestADeletionWhoseReadBackFailsCannotTellAndSaysWhatToReadInstead()
    {
        var store = new Store { DeleteAnswer = Lost(), ReadBackFailure = Lost() };
        var rig = Rig(store, Approving());

        var answer = await rig.CallAsync(Tool, Arguments(store));

        Assert.Equal(AgentAssessmentRunTools.WriteUnconfirmed, answer.Status);
        var message = (string?)answer.Structured["message"];
        Assert.Contains("do not send it again", message, StringComparison.Ordinal);
        Assert.Contains("get_widget", message, StringComparison.Ordinal);
        Assert.DoesNotContain(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolDeleted);
    }

    /// <summary>The delete tools with a write path of their own: an entity tree (T508) and an assessment's structure (T552).</summary>
    private static readonly string[] OffTheContract = ["delete_entity", "delete_assessment_question", "delete_assessment_option"];

    /// <summary>Every tool of the catalogue that deletes on this contract, with its answer lost: landed, and not.</summary>
    public static TheoryData<string, bool> DeleteToolsLosingTheirAnswer()
    {
        var data = new TheoryData<string, bool>();
        foreach (var tool in new AgentEditFixtures().Catalog().Select(t => t.Name).Where(n =>
                     n.StartsWith("delete_", StringComparison.Ordinal) && !OffTheContract.Contains(n)))
        {
            data.Add(tool, true);
            data.Add(tool, false);
        }
        return data;
    }

    [Fact]
    public void TestTheLostAnswerTheoryCoversTheDeletersThatReportedAnOutage() =>
        Assert.Superset(new HashSet<string>
        {
            "delete_risk", "delete_incident", "delete_response_plan", "delete_response_plan_task", "delete_person",
            "delete_assessment", "delete_assessment_run", "delete_host", "delete_finding",
            // M108 (T660–T662): the sub-records, on the same contract.
            "delete_entity_document", "delete_assessment_evidence", "delete_incident_timeline_entry"
        }, DeleteToolsLosingTheirAnswer().Select(row => row.Data.Item1).ToHashSet());

    [Theory]
    [MemberData(nameof(DeleteToolsLosingTheirAnswer))]
    public async Task TestADeleteToolThatLosesItsAnswerReportsAndAuditsTheDeletionOnlyWhenTheItemIsGone(string tool, bool lands)
    {
        var f = new AgentEditFixtures();
        var arguments = f.ArgumentsFor(tool);
        f.LoseEveryDeleteAnswer(lands);
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: Approving());

        var answer = await rig.CallAsync(tool, arguments);

        var audited = rig.Rig.Audit.Events.Count(e => e.Kind == AgentAuditKind.ToolDeleted);
        if (lands)
        {
            Assert.False(answer.IsError, answer.Body);
            Assert.Equal(AgentDeletionContract.Outcome, (string?)answer.Data!["outcome"]);
            Assert.Equal(1, audited);
        }
        else
        {
            Assert.Equal(AgentAssessmentRunTools.WriteUnconfirmed, answer.Status);
            Assert.Equal(0, audited);
        }
    }

    // ---- T631: an item reached through its parent (a response plan's task) -----------------------------------------------

    /// <summary>The stand-in kind with widget 4 reached through board 7 only, every read and the delete recorded.</summary>
    private static AgentDeletionKind<Widget, Parts> InBoard(Store store, List<string> calls) => new()
    {
        ToolName = Tool, Description = "Delete one widget of a board.", Permission = AgentToolPermission.AnyOf(StubTool.StubPermission),
        ItemKind = "board", Noun = "widget", IdArgument = "widget_id", ReadTool = "list_board_widgets",
        ParentIdArgument = "board_id", ParentNoun = "board", ChildKind = "widget",
        ReadInParentAsync = (board, id, _) =>
        {
            calls.Add($"read {board}/{id}");
            return Task.FromResult(board == 7 && store.Widgets.TryGetValue(id, out var w)
                ? w
                : throw AgentToolErrors.NotFoundError("widget of this board"));
        },
        Links = _ => AgentItemLinks.Nothing, Version = Version, Label = w => w.Name,
        ExpectedCountArgument = "expected_part_count", CountedNoun = "part", CountField = "total_parts",
        ReadDependantsAsync = (_, _, _) => Task.FromResult(store.Parts),
        Count = p => p.Total,
        ItemRows = w => [AgentDeletionContract.Going("name", w.Name)],
        DependantRows = p => [AgentDeletionContract.Deleted("parts_deleted", p.Total)],
        PermanentAcknowledgementKey = Permanent,
        DeleteInParentAsync = (board, id, _) =>
        {
            calls.Add($"delete {board}/{id}");
            return store.Delete(id);
        }
    };

    [Fact]
    public async Task TestAnItemReachedThroughItsParentTakesTheParentFirstReadsAndDeletesThroughItAndIsShownAsTheParents()
    {
        var store = new Store();
        var calls = new List<string>();
        var prompter = Approving();
        var tool = AgentDeletionContract.Tool(InBoard(store, calls));
        var rig = AgentReadRig.OverTools(new[] { tool }, AgentClassificationOptions.Off, AgentRig.DefaultUser(), prompter: prompter);

        var schema = Assert.IsAssignableFrom<IAgentEditTool>(tool).InputSchema();
        var answer = await rig.CallAsync(Tool, new JsonObject
        {
            ["board_id"] = 7, ["widget_id"] = 4, ["version"] = store.VersionOf(4), ["expected_part_count"] = 2
        });

        Assert.Equal(new[] { "board_id", "widget_id", "version", "expected_part_count" },
            schema["properties"]!.AsObject().Select(p => p.Key));
        Assert.Equal(new[] { "board_id", "expected_part_count", "version", "widget_id" },
            schema["required"]!.AsArray().Select(n => (string)n!).OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal("The board the widget belongs to.", (string?)schema["properties"]!["board_id"]!["description"]);
        Assert.False(answer.IsError, answer.Body);
        // Read before the dialog and again after it, deleted once, then read a last time — every call through the parent.
        Assert.Equal(new[] { "read 7/4", "read 7/4", "delete 7/4", "read 7/4" }, calls);
        Assert.Equal(new AgentItemRef("board", 7), Assert.Single(prompter.WritePrompts).Item);
        // Shown as its parent's, as its other tools are; the answer and the audit name the widget that went too (T658).
        Assert.Equal(("board", 7), ((string?)answer.Data!["item_type"], (int)answer.Data["item_id"]!));
        Assert.Equal(("widget", 4), ((string?)answer.Data["child_type"], (int)answer.Data["child_id"]!));
        foreach (var kind in new[] { AgentAuditKind.WriteConfirmed, AgentAuditKind.ToolDeleted })
            Assert.Contains("board 7 widget 4", Assert.Single(rig.Rig.Audit.Events, e => e.Kind == kind).Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("declined", AgentToolErrors.WriteDenied, AgentAuditKind.WriteDeclined)]
    [InlineData("refused", AgentToolErrors.Refused, AgentAuditKind.ToolFailed)]
    [InlineData("lost", AgentAssessmentRunTools.WriteUnconfirmed, AgentAuditKind.ToolFailed)]
    public async Task TestADeletionThatDidNotLandNamesTheItemOfTheParentItWasAbout(string what, string status, AgentAuditKind audited)
    {
        var store = new Store { DeleteLands = false, DeleteAnswer = what == "refused" ? Answered(HttpStatusCode.Forbidden) : Lost() };
        var prompter = new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(what != "declined") };
        var rig = AgentReadRig.OverTools(new[] { AgentDeletionContract.Tool(InBoard(store, new List<string>())) },
            AgentClassificationOptions.Off, AgentRig.DefaultUser(), prompter: prompter);

        var answer = await rig.CallAsync(Tool, new JsonObject
        {
            ["board_id"] = 7, ["widget_id"] = 4, ["version"] = store.VersionOf(4), ["expected_part_count"] = 2
        });

        Assert.Equal(status, answer.Status);
        Assert.Contains("board 7 widget 4", Assert.Single(rig.Rig.Audit.Events, e => e.Kind == audited).Detail, StringComparison.Ordinal);
        if (what == "declined") return;
        Assert.Equal(("board", 7), ((string?)answer.Structured["item_type"], (int)answer.Structured["item_id"]!));
        Assert.Equal(("widget", 4), ((string?)answer.Structured["child_type"], (int)answer.Structured["child_id"]!));
    }

    [Fact]
    public async Task TestAnItemItsOwnIdReachesNamesNoChild()
    {
        var store = new Store();
        var rig = Rig(store, Approving());

        var answer = await rig.CallAsync(Tool, Arguments(store));

        Assert.DoesNotContain(answer.Data!.AsObject(), p => p.Key.StartsWith("child_", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TestAnItemOfAnotherParentIsNotFoundAndNothingIsDeleted()
    {
        var store = new Store();
        var calls = new List<string>();
        var prompter = Approving();
        var rig = AgentReadRig.OverTools(new[] { AgentDeletionContract.Tool(InBoard(store, calls)) },
            AgentClassificationOptions.Off, AgentRig.DefaultUser(), prompter: prompter);

        var other = await rig.CallAsync(Tool, new JsonObject
        {
            ["board_id"] = 8, ["widget_id"] = 4, ["version"] = store.VersionOf(4), ["expected_part_count"] = 2
        });
        var missing = await rig.CallAsync(Tool, new JsonObject
        {
            ["widget_id"] = 4, ["version"] = store.VersionOf(4), ["expected_part_count"] = 2
        });

        Assert.Equal(AgentToolErrors.NotFound, other.Status);
        Assert.Equal(AgentToolErrors.Invalid, missing.Status); // the parent id is required
        Assert.Empty(prompter.WritePrompts);
        Assert.Empty(store.Deleted);
        Assert.DoesNotContain(calls, c => c.StartsWith("delete", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("parent without its delete")]
    [InlineData("parent and an own read")]
    [InlineData("parent without its noun")]
    [InlineData("parent without the item's kind")]
    [InlineData("an item's kind without a parent")]
    [InlineData("no read at all")]
    [InlineData("reason without its delete")]
    [InlineData("reason and a plain delete")]
    [InlineData("a delete with a reason nobody asks for")]
    [InlineData("reason under a parent")]
    public void TestAHalfDeclaredKindNeverBecomesATool(string flaw)
    {
        var store = new Store();
        var calls = new List<string>();
        var parented = InBoard(store, calls);
        var plain = Kind(store);
        AgentDeletionKind<Widget, Parts> kind = flaw switch
        {
            "parent without its delete" => Rebuilt(parented, deleteInParent: null),
            "parent and an own read" => Rebuilt(parented, read: plain.ReadAsync),
            "parent without its noun" => Rebuilt(parented, parentNoun: null),
            "parent without the item's kind" => Rebuilt(parented, childKind: null),
            "an item's kind without a parent" => Rebuilt(plain, childKind: "widget"),
            "reason without its delete" => Rebuilt(plain, reasonMax: 100, delete: null),
            "reason and a plain delete" => Rebuilt(plain, reasonMax: 100, deleteWithReason: (_, _, _) => Task.CompletedTask),
            "a delete with a reason nobody asks for" => Rebuilt(plain, deleteWithReason: (_, _, _) => Task.CompletedTask),
            "reason under a parent" => Rebuilt(parented, reasonMax: 100, deleteWithReason: (_, _, _) => Task.CompletedTask),
            _ => Rebuilt(plain, read: null)
        };

        Assert.Throws<InvalidOperationException>(() => AgentDeletionContract.Tool(kind));
    }

    /// <summary>A copy of <paramref name="k"/> with its read, its parent's noun, one of its deletes or its reason replaced.</summary>
    private static AgentDeletionKind<Widget, Parts> Rebuilt(AgentDeletionKind<Widget, Parts> k,
        Optional<Func<int, System.Threading.CancellationToken, Task<Widget>>?> read = default,
        Optional<string?> parentNoun = default, Optional<string?> childKind = default,
        Optional<Func<int, int, System.Threading.CancellationToken, Task>?> deleteInParent = default,
        Optional<Func<int, System.Threading.CancellationToken, Task>?> delete = default, int? reasonMax = null,
        Func<int, string, System.Threading.CancellationToken, Task>? deleteWithReason = null) => new()
    {
        ToolName = k.ToolName, Description = k.Description, Permission = k.Permission, ItemKind = k.ItemKind, Noun = k.Noun,
        IdArgument = k.IdArgument, ReadTool = k.ReadTool, ReadAsync = read.Or(k.ReadAsync),
        ParentIdArgument = k.ParentIdArgument, ParentNoun = parentNoun.Or(k.ParentNoun), ChildKind = childKind.Or(k.ChildKind),
        ReadInParentAsync = k.ReadInParentAsync,
        DeleteInParentAsync = deleteInParent.Or(k.DeleteInParentAsync), Links = k.Links, Version = k.Version, Label = k.Label,
        ExpectedCountArgument = k.ExpectedCountArgument, CountedNoun = k.CountedNoun, CountField = k.CountField,
        ReadDependantsAsync = k.ReadDependantsAsync, Count = k.Count, ItemRows = k.ItemRows, DependantRows = k.DependantRows,
        DependantAcknowledgements = k.DependantAcknowledgements, SideEffectsKey = k.SideEffectsKey,
        PermanentAcknowledgementKey = k.PermanentAcknowledgementKey, DeleteAsync = delete.Or(k.DeleteAsync),
        ReasonMaxLength = reasonMax, DeleteWithReasonAsync = deleteWithReason
    };

    /// <summary>A value given or left as it was (null is a value: it removes the delegate).</summary>
    private readonly record struct Optional<T>(T Value, bool IsSet)
    {
        public static implicit operator Optional<T>(T value) => new(value, true);

        public T Or(T current) => IsSet ? Value : current;
    }

    // ---- M108 (T660–T662): a longer path, a withheld parent, and who the user is to the item -----------------------------------

    /// <summary>The stand-in kind with widget 4 reached through board 7 and its shelf 3, every read and the delete recorded.</summary>
    private static AgentDeletionKind<Widget, Parts> OnShelf(Store store, List<string> calls,
        Func<Widget, Model.Authentication.AuthenticatedUserInfo?, AgentToolException?>? refuseForUser = null,
        AgentItemLinks? parentLinks = null, bool movesVersion = true, bool guardsInFlight = false, string? flaw = null)
    {
        var inBoard = InBoard(store, calls);
        return new AgentDeletionKind<Widget, Parts>
        {
            ToolName = Tool, Description = inBoard.Description, Permission = inBoard.Permission, ItemKind = "board", Noun = "widget",
            IdArgument = "widget_id", ReadTool = "list_shelf_widgets",
            ParentIdArgument = flaw == "a path without a parent" ? null : "board_id",
            ParentNoun = flaw == "a path without a parent" ? null : "board", ChildKind = flaw == "a path without a parent" ? null : "widget",
            PathArguments = flaw == "path reads without the arguments" ? [] : [("shelf_id", "The shelf the widget is on.")],
            ReadInParentAsync = flaw == "a path and the shorter read" ? inBoard.ReadInParentAsync : null,
            ReadAtPathAsync = flaw == "a path without its read" ? null : (path, _) =>
            {
                calls.Add($"read {path.Parent}/{path["shelf_id"]}/{path.Id}");
                return Task.FromResult(path.Parent == 7 && path["shelf_id"] == 3 && store.Widgets.TryGetValue(path.Id, out var w)
                    ? w
                    : throw AgentToolErrors.NotFoundError("widget on this shelf"));
            },
            DeleteAtPathAsync = flaw == "a path without its delete" ? null : (path, _) =>
            {
                calls.Add($"delete {path.Parent}/{path["shelf_id"]}/{path.Id}");
                return store.Delete(path.Id);
            },
            ReadParentLinksAsync = parentLinks is null ? null : (path, _) =>
            {
                calls.Add($"parent {path.Parent}");
                return Task.FromResult(parentLinks);
            },
            Links = _ => AgentItemLinks.Nothing, Version = Version, Label = w => w.Name,
            RefuseForUser = refuseForUser ?? ((_, _) => null),
            ExpectedCountArgument = "expected_part_count", CountedNoun = "part", CountField = "total_parts",
            ReadDependantsAsync = (_, _, _) => Task.FromResult(store.Parts), Count = p => p.Total,
            ItemRows = w => [AgentDeletionContract.Going("name", w.Name)],
            DependantRows = p => [AgentDeletionContract.OneFewer("parts", p.Total)],
            PermanentAcknowledgementKey = Permanent, MovesVersion = movesVersion, GuardsInFlight = guardsInFlight
        };
    }

    private static JsonObject ShelfArguments(Store store) => new()
    {
        ["board_id"] = 7, ["shelf_id"] = 3, ["widget_id"] = 4, ["version"] = store.VersionOf(4), ["expected_part_count"] = 2
    };

    private static AgentReadRig ShelfRig(AgentDeletionKind<Widget, Parts> kind, ScriptedPrompter prompter,
        AgentClassificationOptions? classification = null) =>
        AgentReadRig.OverTools(new[] { AgentDeletionContract.Tool(kind) }, classification ?? AgentClassificationOptions.Off,
            AgentRig.DefaultUser(), prompter: prompter);

    [Fact]
    public async Task TestAnItemWithALongerPathTakesEveryIdOfItAndReadsAndDeletesThroughAllOfThem()
    {
        var store = new Store();
        var calls = new List<string>();
        var prompter = Approving();
        var kind = OnShelf(store, calls);
        var rig = ShelfRig(kind, prompter);

        var schema = AgentDeletionContract.Schema(kind);
        var answer = await rig.CallAsync(Tool, ShelfArguments(store));

        Assert.Equal(new[] { "board_id", "shelf_id", "widget_id", "version", "expected_part_count" },
            schema["properties"]!.AsObject().Select(p => p.Key));
        Assert.Equal(5, schema["required"]!.AsArray().Count);
        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { "read 7/3/4", "read 7/3/4", "delete 7/3/4", "read 7/3/4" }, calls);
        Assert.Equal(("parts", "2", "1"), Assert.Single(prompter.WritePrompts).Changes.Select(c => (c.Field, c.Before, c.After)).Last());
        Assert.Equal(("board", 7, "widget", 4), ((string?)answer.Data!["item_type"], (int)answer.Data["item_id"]!,
            (string?)answer.Data["child_type"], (int)answer.Data["child_id"]!));
    }

    [Theory]
    [InlineData("shelf_id", 9, AgentToolErrors.NotFound)]
    [InlineData("shelf_id", null, AgentToolErrors.Invalid)]
    [InlineData("shelf_id", 0, AgentToolErrors.Invalid)]
    public async Task TestAWrongOrMissingIdOfThePathDeletesNothing(string argument, int? value, string status)
    {
        var store = new Store();
        var prompter = Approving();
        var arguments = ShelfArguments(store);
        if (value is { } v) arguments[argument] = v;
        else arguments.Remove(argument);

        var answer = await ShelfRig(OnShelf(store, new List<string>()), prompter).CallAsync(Tool, arguments);

        Assert.Equal(status, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        Assert.Empty(store.Deleted);
    }

    [Fact]
    public async Task TestAWithheldParentIsRefusedBeforeTheItemIsLookedForInIt()
    {
        // T362: withheld for an id the parent holds and for one it does not, with no read of the item to tell them apart.
        var store = new Store();
        var calls = new List<string>();
        var prompter = Approving();
        var rig = ShelfRig(OnShelf(store, calls, parentLinks: AgentItemLinks.ForEntity(7)), prompter, AgentClassificationOptions.Unconfigured);
        var absent = ShelfArguments(store);
        absent["widget_id"] = 99;

        var held = await rig.CallAsync(Tool, ShelfArguments(store));
        var missing = await rig.CallAsync(Tool, absent);

        Assert.Equal(AgentToolErrors.Withheld, held.Status);
        Assert.Equal(held.Body, missing.Body);
        Assert.Equal(new[] { "parent 7", "parent 7" }, calls);
        Assert.Empty(prompter.WritePrompts);
        Assert.Empty(store.Deleted);
    }

    [Fact]
    public async Task TestARuleOnTheUserIsToldBeforeTheDialogAndCheckedAgainAfterIt()
    {
        AgentToolException? Rule(Widget w, Model.Authentication.AuthenticatedUserInfo? user) =>
            w.Imported && user?.UserId == AgentRig.UserId ? new AgentToolException(AgentToolErrors.Refused, "Not yours.") : null;
        var store = new Store();
        store.Widgets[4] = store.Widgets[4] with { Imported = true };
        var before = Approving();
        var refused = await ShelfRig(OnShelf(store, new List<string>(), Rule), before).CallAsync(Tool, ShelfArguments(store));

        var other = new Store();
        var during = Approving(() => other.Widgets[4] = other.Widgets[4] with { Imported = true }); // not part of the version
        var late = await ShelfRig(OnShelf(other, new List<string>(), Rule), during).CallAsync(Tool, ShelfArguments(other));

        Assert.Equal(AgentToolErrors.Refused, refused.Status);
        Assert.Empty(before.WritePrompts);
        Assert.Equal(AgentToolErrors.Refused, late.Status);
        Assert.Single(during.WritePrompts);
        Assert.Empty(store.Deleted);
        Assert.Empty(other.Deleted);
    }

    [Theory]
    [InlineData(true, false, true, true)]
    [InlineData(false, false, false, false)]
    [InlineData(false, true, true, false)]
    public async Task TestAKindSaysWhetherItsParentsCopyGoesStaleAndIsHeldBackWhileItLands(bool movesVersion, bool guards, bool heldBack,
        bool stale)
    {
        var store = new Store();
        var prompter = Approving();
        AgentReadRig? rig = null;
        AgentItemChange? inFlight = null;
        var board = new AgentItemRef("board", 7);
        var calls = new List<string>();
        var kind = OnShelf(store, calls, movesVersion: movesVersion, guardsInFlight: guards, refuseForUser: (_, _) =>
        {
            inFlight ??= rig!.Rig.Presence.WriteInFlight(board); // read again after the approval, while the write is applied
            return null;
        });
        rig = ShelfRig(kind, prompter);
        var before = rig.Rig.Time.GetUtcNow().AddSeconds(-1);
        var guard = new AgentSaveGuard(rig.Rig.Presence, board, before);

        Assert.False((await rig.CallAsync(Tool, ShelfArguments(store))).IsError);

        Assert.Equal(heldBack, inFlight is not null);
        Assert.Equal(stale, guard.Conflict() is not null);
        Assert.NotNull(rig.Rig.Presence.Unacknowledged(board)); // named and highlighted either way
    }

    [Theory]
    [InlineData("a path without its read")]
    [InlineData("a path without its delete")]
    [InlineData("a path and the shorter read")]
    [InlineData("path reads without the arguments")]
    [InlineData("a path without a parent")]
    public void TestAHalfDeclaredPathNeverBecomesATool(string flaw)
    {
        var store = new Store();
        AgentDeletionContract.Tool(OnShelf(store, new List<string>())); // whole: a tool

        Assert.Throws<InvalidOperationException>(() => AgentDeletionContract.Tool(OnShelf(store, new List<string>(), flaw: flaw)));
    }

    [Fact]
    public void TestAParentsLinksNeedAParent()
    {
        var store = new Store();
        var plain = Kind(store);
        var kind = new AgentDeletionKind<Widget, Parts>
        {
            ToolName = Tool, Description = plain.Description, Permission = plain.Permission, ItemKind = plain.ItemKind, Noun = plain.Noun,
            IdArgument = plain.IdArgument, ReadTool = plain.ReadTool, ReadAsync = plain.ReadAsync, DeleteAsync = plain.DeleteAsync,
            Links = plain.Links, Version = plain.Version, Label = plain.Label, ExpectedCountArgument = plain.ExpectedCountArgument,
            CountedNoun = plain.CountedNoun, CountField = plain.CountField, ReadDependantsAsync = plain.ReadDependantsAsync,
            Count = plain.Count, ItemRows = plain.ItemRows, DependantRows = plain.DependantRows, PermanentAcknowledgementKey = Permanent,
            ReadParentLinksAsync = (_, _) => Task.FromResult(AgentItemLinks.Nothing)
        };

        Assert.Throws<InvalidOperationException>(() => AgentDeletionContract.Tool(kind));
    }

    // ---- M105 (T654): a deletion the screen records a reason for ------------------------------------------------------------

    private const string Reason = "Replaced by the newer widget.";

    /// <summary>The test's kind, deleted with a reason of at most 40 characters; every reason that reaches the delete is recorded.</summary>
    private static AgentDeletionKind<Widget, Parts> Reasoned(Store store, List<string> reasons)
    {
        var plain = Kind(store);
        return Rebuilt(plain, delete: null, reasonMax: 40, deleteWithReason: (id, reason, ct) =>
        {
            reasons.Add(reason);
            return plain.DeleteAsync!(id, ct);
        });
    }

    [Fact]
    public async Task TestAReasonIsRequiredShownLastAndPassedToTheDeleteTheUserApproved()
    {
        var store = new Store();
        var reasons = new List<string>();
        var prompter = Approving();
        var tool = AgentDeletionContract.Tool(Reasoned(store, reasons));
        var rig = AgentReadRig.OverTools(new[] { tool }, AgentClassificationOptions.Off, AgentRig.DefaultUser(), prompter: prompter);
        var arguments = Arguments(store);
        arguments["reason"] = Reason;

        var answer = await rig.CallAsync(Tool, arguments);

        Assert.False(answer.IsError, answer.Body);
        var schema = tool.InputSchema();
        Assert.Equal(new[] { "widget_id", "version", "expected_part_count", "reason" }, schema["required"]!.AsArray().Select(n => (string)n!));
        Assert.Equal(40, (int)schema["properties"]!["reason"]!["maxLength"]!);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(("reason", null, Reason), (prompt.Changes[^1].Field, prompt.Changes[^1].Before, prompt.Changes[^1].After));
        Assert.Equal(new[] { Permanent, PartsBox }, prompt.Acknowledgements); // the boxes stay what they were
        Assert.Equal(new[] { Reason }, reasons);
        Assert.Equal(new[] { 4 }, store.Deleted);
        Assert.DoesNotContain(Reason, answer.Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Too short")]
    [InlineData("A reason that is longer than the forty characters the route keeps")]
    public async Task TestAMissingShortOrLongReasonIsRefusedBeforeAnythingIsRead(string? reason)
    {
        var store = new Store();
        var reasons = new List<string>();
        var prompter = Approving();
        var rig = AgentReadRig.OverTools(new[] { AgentDeletionContract.Tool(Reasoned(store, reasons)) }, AgentClassificationOptions.Off,
            AgentRig.DefaultUser(), prompter: prompter);
        var arguments = Arguments(store);
        arguments["widget_id"] = 99; // not found, had it been read
        if (reason is not null) arguments["reason"] = reason;

        var answer = await rig.CallAsync(Tool, arguments);

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        Assert.Empty(reasons);
        Assert.Empty(store.Deleted);
    }

    [Fact]
    public async Task TestAKindWithoutAReasonTakesNone()
    {
        var store = new Store();
        var prompter = Approving();
        var arguments = Arguments(store);
        arguments["reason"] = Reason;

        var answer = await Rig(store, prompter).CallAsync(Tool, arguments);

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        Assert.Empty(store.Deleted);
    }

    // ---- delete_host on the contract: what it says and asks is what it said and asked before (T625, no behaviour change) ----

    [Fact]
    public void TestDeleteHostKeepsTheSchemaItHadBeforeTheContract()
    {
        // The schema delete_host declared before T625, written out the way AgentHostTools wrote it.
        var before = AgentSchema.Object(AgentSchema.Id("host_id", "The host to delete."),
            (AgentEditArgs.VersionArgument, new JsonObject
            {
                ["type"] = "string", ["maxLength"] = AgentEditLimits.VersionLength,
                ["description"] = "The host's 'version' from get_host. A stale version is refused: read again."
            }, true),
            AgentSchema.Int("expected_finding_count", 0, int.MaxValue,
                "Required: the host's total_findings from get_host, every one of which is deleted with it.") with { Item3 = true });

        var tool = new AgentEditFixtures().Catalog().Single(t => t.Name == AgentHostTools.DeleteToolName);

        Assert.Equal(before.ToJsonString(), tool.InputSchema().ToJsonString());
    }

    [Theory]
    [InlineData("no_count", AgentToolErrors.Invalid,
        "Argument 'expected_finding_count' is required: pass get_host's total_findings. Nothing was written.")]
    [InlineData("count", AgentToolErrors.Stale,
        "The host's finding count is not expected_finding_count. Nothing was written. Read it again with get_host " +
        "(total_findings) and retry only if the deletion still applies.")]
    [InlineData("open", AgentToolErrors.RefusedByRule,
        "This host has 1 open finding(s), which NetRisk would delete with it. Nothing was written. Open findings stay " +
        "with the user: they close them, or delete the host on the Hosts screen.")]
    [InlineData("import", AgentToolErrors.RefusedByRule,
        "This host was recorded by an import, which would register it again at its next run. Nothing was written. The " +
        "user can delete it on the Hosts screen.")]
    public async Task TestDeleteHostRefusesWithTheWordsItUsedBeforeTheContract(string refusal, string status, string message)
    {
        var f = new AgentEditFixtures();
        var arguments = f.ArgumentsFor(AgentHostTools.DeleteToolName);
        switch (refusal)
        {
            case "no_count": arguments.Remove("expected_finding_count"); break;
            case "count": f.HostSummaries[2] = new HostVulnerabilitySummaryDto { HostId = 2, Total = 4 }; break;
            case "open":
                f.HostSummaries[2] = new HostVulnerabilitySummaryDto { HostId = 2, Total = 1, Open = new SeverityCountsDto { High = 1 } };
                arguments["expected_finding_count"] = 1;
                break;
            case "import": f.ManualHost.Source = "scan"; break;
        }
        var prompter = Approving();

        var answer = await AgentReadRig.OverAllFixtures(edits: f, prompter: prompter).CallAsync(AgentHostTools.DeleteToolName, arguments);

        Assert.Equal(status, answer.Status);
        Assert.Equal(message, (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
    }
}
