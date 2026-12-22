using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using GUIClient.Agents.ReadTools;
using JetBrains.Annotations;
using Model.DTO;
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

        public string VersionOf(int id) => Version(Widgets[id]);
    }

    private static string Version(Widget w) => AgentItemVersion.Of(new AgentItemRef("widget", w.Id), w.Name, w.Revision);

    private static AgentDeletionKind<Widget, Parts> Kind(Store store,
        Func<Parts, IEnumerable<AgentFieldChange>>? dependantRows = null) => new()
    {
        ToolName = Tool, Description = "Delete one widget.", Permission = AgentToolPermission.AnyOf(StubTool.StubPermission),
        ItemKind = "widget", Noun = "widget", IdArgument = "widget_id", ReadTool = "get_widget",
        ReadAsync = (id, _) => Task.FromResult(store.Widgets.TryGetValue(id, out var w) ? w : throw AgentToolErrors.NotFoundError("widget")),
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
        DeleteAsync = (id, _) =>
        {
            store.Deleted.Add(id);
            store.Widgets.Remove(id);
            return Task.CompletedTask;
        }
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

    // ---- T631: an item reached through its parent (a response plan's task) -----------------------------------------------

    /// <summary>The stand-in kind with widget 4 reached through board 7 only, every read and the delete recorded.</summary>
    private static AgentDeletionKind<Widget, Parts> InBoard(Store store, List<string> calls) => new()
    {
        ToolName = Tool, Description = "Delete one widget of a board.", Permission = AgentToolPermission.AnyOf(StubTool.StubPermission),
        ItemKind = "board", Noun = "widget", IdArgument = "widget_id", ReadTool = "list_board_widgets",
        ParentIdArgument = "board_id", ParentNoun = "board",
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
            store.Deleted.Add(id);
            return Task.CompletedTask;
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
        // Read before the dialog and again after it, then deleted once — every call through the parent.
        Assert.Equal(new[] { "read 7/4", "read 7/4", "delete 7/4" }, calls);
        Assert.Equal(new AgentItemRef("board", 7), Assert.Single(prompter.WritePrompts).Item);
        Assert.Equal(7, (int)answer.Data!["item_id"]!); // shown, logged and audited as its parent's, as its other tools are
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
    [InlineData("no read at all")]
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
            _ => Rebuilt(plain, read: null)
        };

        Assert.Throws<InvalidOperationException>(() => AgentDeletionContract.Tool(kind));
    }

    /// <summary>A copy of <paramref name="k"/> with its read, its parent's noun or its delete through the parent replaced.</summary>
    private static AgentDeletionKind<Widget, Parts> Rebuilt(AgentDeletionKind<Widget, Parts> k,
        Optional<Func<int, System.Threading.CancellationToken, Task<Widget>>?> read = default,
        Optional<string?> parentNoun = default,
        Optional<Func<int, int, System.Threading.CancellationToken, Task>?> deleteInParent = default) => new()
    {
        ToolName = k.ToolName, Description = k.Description, Permission = k.Permission, ItemKind = k.ItemKind, Noun = k.Noun,
        IdArgument = k.IdArgument, ReadTool = k.ReadTool, ReadAsync = read.Or(k.ReadAsync),
        ParentIdArgument = k.ParentIdArgument, ParentNoun = parentNoun.Or(k.ParentNoun), ReadInParentAsync = k.ReadInParentAsync,
        DeleteInParentAsync = deleteInParent.Or(k.DeleteInParentAsync), Links = k.Links, Version = k.Version, Label = k.Label,
        ExpectedCountArgument = k.ExpectedCountArgument, CountedNoun = k.CountedNoun, CountField = k.CountField,
        ReadDependantsAsync = k.ReadDependantsAsync, Count = k.Count, ItemRows = k.ItemRows, DependantRows = k.DependantRows,
        PermanentAcknowledgementKey = k.PermanentAcknowledgementKey, DeleteAsync = k.DeleteAsync
    };

    /// <summary>A value given or left as it was (null is a value: it removes the delegate).</summary>
    private readonly record struct Optional<T>(T Value, bool IsSet)
    {
        public static implicit operator Optional<T>(T value) => new(value, true);

        public T Or(T current) => IsSet ? Value : current;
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
