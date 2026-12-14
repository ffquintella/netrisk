using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using GUIClient.Agents.ReadTools;
using Model.DTO;
using Model.Entities;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M79 (T506–T508): the entity structure tools. Each writes through the ClientServices call the Entities screen uses,
/// checks every item before anything is written, asks the user every time, and writes nothing on a refusal; a batch
/// reports exactly what it made, a deletion exactly what it removed.
/// </summary>
public partial class AgentEditToolTest
{
    private static (AgentReadRig Rig, AgentEditFixtures Fixtures, ScriptedPrompter Prompter) EntityRig(
        Func<WritePrompt, bool>? answer = null, AgentEditFixtures? fixtures = null, Model.Authentication.AuthenticatedUserInfo? user = null)
    {
        var f = fixtures ?? new AgentEditFixtures();
        var prompter = new ScriptedPrompter { OnWrite = (p, _) => Task.FromResult(answer?.Invoke(p) ?? true) };
        return (AgentReadRig.OverAllFixtures(user: user, edits: f, prompter: prompter), f, prompter);
    }

    private static JsonObject Item(string definition, string name, int? parentId = null, string? parentRef = null, string? @ref = null)
    {
        var item = new JsonObject { ["definition"] = definition, ["name"] = name };
        if (parentId is { } id) item["parent_id"] = id;
        if (parentRef is not null) item["parent_ref"] = parentRef;
        if (@ref is not null) item["ref"] = @ref;
        return item;
    }

    private static JsonObject Batch(params JsonObject[] items) => new() { ["items"] = new JsonArray(items.Cast<JsonNode?>().ToArray()) };

    // ---- create_entity ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestCreateEntityFilesTheTypeUnderItsParentWithTheScreensRequiredProperties()
    {
        var (rig, f, prompter) = EntityRig();

        var answer = await rig.CallAsync("create_entity");

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("created", (string?)answer.Data!["outcome"]);
        Assert.Equal(100, (int)answer.Data["item_id"]!);
        Assert.StartsWith(AgentItemVersion.Prefix, (string?)answer.Data["version"]);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.True(prompt.NewItem);
        Assert.Equal(AgentEntityTools.CreateSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(new[] { "definition", "name", "parent", "description", "defaults" }, prompt.Changes.Select(c => c.Field));
        Assert.Equal("organizationUnit “Finance” (#4)", prompt.Changes.Single(c => c.Field == "parent").After);
        // EntitiesViewModel.ExecuteAddEntity: the required properties, the parent's id in the reference to its type.
        var sent = Assert.Single(f.CreatedEntities);
        Assert.Equal((4, "businessProcess", "active"), (sent.Parent!.Value, sent.DefinitionName, sent.Status));
        Assert.Equal(new[]
        {
            ("name", "Payroll closing"), ("description", "Closes the monthly payroll"), ("objective", ""), ("isActive", "True"),
            ("organizationUnit", "4")
        }, sent.EntitiesProperties.Select(p => (p.Type, p.Value)));
        Assert.All(sent.EntitiesProperties, p => Assert.Equal(p.Type + "-Payroll closing", p.Name));
        Assert.DoesNotContain(sent.EntitiesProperties, p => p.Type == "criticality"); // risk context stays with the user
    }

    [Fact]
    public async Task TestCreateEntityDeclinedWritesNothing()
    {
        var (rig, f, prompter) = EntityRig(_ => false);

        var answer = await rig.CallAsync("create_entity");

        Assert.Equal(AgentToolErrors.WriteDenied, answer.Status);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("{\"definition\":\"nosuchType\",\"name\":\"X\",\"parent_id\":4}", AgentToolErrors.Invalid)]
    [InlineData("{\"definition\":\"person\",\"name\":\"Ana Lima\"}", AgentToolErrors.Refused)]
    [InlineData("{\"definition\":\"activity\",\"name\":\"X\",\"parent_id\":4}", AgentToolErrors.RefusedByRule)]      // not under a unit
    [InlineData("{\"definition\":\"activity\",\"name\":\"X\"}", AgentToolErrors.RefusedByRule)]                       // not a root type
    [InlineData("{\"definition\":\"application\",\"name\":\"X\",\"parent_id\":3}", AgentToolErrors.Refused)]          // under a person
    [InlineData("{\"definition\":\"businessProcess\",\"name\":\"X\",\"parent_id\":999}", AgentToolErrors.NotFound)]
    [InlineData("{\"definition\":\"businessProcess\",\"name\":\"X\",\"parent_id\":4,\"technology\":\"Java\"}", AgentToolErrors.Invalid)]
    [InlineData("{\"definition\":\"businessProcess\",\"name\":\"Two\\nlines\",\"parent_id\":4}", AgentToolErrors.Invalid)]
    [InlineData("{\"definition\":\"businessProcess\",\"name\":\"X\"}", AgentToolErrors.RefusedByRule)]                // its unit is required
    [InlineData("{\"definition\":\"business process\",\"name\":\"X\",\"parent_id\":4}", AgentToolErrors.Invalid)]
    public async Task TestCreateEntityRefusesWhatTheEntitiesScreenWouldNotOfferWithoutADialog(string arguments, string status)
    {
        var (rig, f, prompter) = EntityRig();

        var answer = await rig.CallAsync("create_entity", JsonNode.Parse(arguments)!.AsObject());

        Assert.True(answer.IsError, answer.Body);
        Assert.Equal(status, answer.Status);
        Assert.Contains("Nothing was written", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestCreateEntityRefusesANameLongerThanTheTypeAllows()
    {
        var (rig, f, prompter) = EntityRig();

        var answer = await rig.CallAsync("create_entity", JsonNode.Parse(
            "{\"definition\":\"businessProcess\",\"parent_id\":4,\"name\":\"" + new string('a', 251) + "\"}")!.AsObject());

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestCreateEntityReportsAnExistingEntityAsAlreadyExistsWithoutADialog()
    {
        var (rig, f, prompter) = EntityRig();
        var existing = f.AddEntity(60, "businessProcess", "Payroll closing", 4);

        var answer = await rig.CallAsync("create_entity");

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("already_exists", (string?)answer.Data!["outcome"]);
        Assert.Equal(60, (int)answer.Data["item_id"]!);
        Assert.Equal(AgentVersions.Entity(existing), (string?)answer.Data["version"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- create_entities ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestCreateEntitiesCreatesTheTreeInOrderUnderOneApprovalAndLinksChildrenToTheirNewParent()
    {
        var (rig, f, prompter) = EntityRig();

        var answer = await rig.CallAsync("create_entities");

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.True(prompt.NewItem);
        Assert.Equal(new[] { "tree", "item_1", "item_2" }, prompt.Changes.Select(c => c.Field));
        Assert.Equal("organizationUnit “Finance” (#4) (exists)\n  1. businessProcess: Payroll closing\n    2. activity: Reconcile accounts",
            prompt.Changes[0].After);
        Assert.Contains("parent: item 1 of this call", prompt.Changes[2].After);
        Assert.Equal(new int?[] { 4, 100 }, f.CreatedEntities.Select(e => e.Parent));
        Assert.Equal(("created", 2, 2, 0, 0), ((string?)answer.Data!["outcome"], (int)answer.Data["requested"]!,
            (int)answer.Data["created"]!, (int)answer.Data["already_existing"]!, (int)answer.Data["not_attempted"]!));
        Assert.Equal(new[] { ("created", 100, "bp"), ("created", 101, (string?)null) }, answer.Data["items"]!.AsArray()
            .Select(i => ((string)i!["status"]!, (int)i["entity_id"]!, (string?)i["ref"])));
        Assert.All(answer.Data["items"]!.AsArray(), i => Assert.StartsWith(AgentItemVersion.Prefix, (string?)i!["version"]));
        Assert.DoesNotContain("Payroll closing", answer.Data.ToJsonString()); // no value the agent sent is echoed
        Assert.Contains(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolEdited && e.Detail.Contains("2 created (100,101)"));
    }

    [Fact]
    public async Task TestCreateEntitiesDeclinedWritesNothing()
    {
        var (rig, f, prompter) = EntityRig(_ => false);

        var answer = await rig.CallAsync("create_entities");

        Assert.Equal(AgentToolErrors.WriteDenied, answer.Status);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestCreateEntitiesSentTwiceCreatesNothingTheSecondTime()
    {
        var (rig, f, prompter) = EntityRig();

        await rig.CallAsync("create_entities");
        var again = await rig.CallAsync("create_entities");

        Assert.False(again.IsError, again.Body);
        Assert.Equal("unchanged", (string?)again.Data!["outcome"]);
        Assert.Equal(new[] { ("already_exists", 100), ("already_exists", 101) },
            again.Data["items"]!.AsArray().Select(i => ((string)i!["status"]!, (int)i["entity_id"]!)));
        Assert.Single(prompter.WritePrompts);       // the second call asked nobody
        Assert.Equal(2, f.CreatedEntities.Count);   // and wrote nothing
    }

    [Fact]
    public async Task TestCreateEntitiesSkipsAnExistingParentAndCreatesTheChildUnderIt()
    {
        var (rig, f, prompter) = EntityRig();
        f.AddEntity(60, "businessProcess", "Payroll closing", 4);

        var answer = await rig.CallAsync("create_entities");

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { ("already_exists", 60), ("created", 100) },
            answer.Data!["items"]!.AsArray().Select(i => ((string)i!["status"]!, (int)i["entity_id"]!)));
        Assert.Equal(60, Assert.Single(f.CreatedEntities).Parent);
        Assert.Equal(new[] { "tree", "item_2" }, Assert.Single(prompter.WritePrompts).Changes.Select(c => c.Field));
        Assert.Contains("already exists (#60), skipped", prompter.WritePrompts[0].Changes[0].After);
    }

    public static TheoryData<string, string> InvalidBatches() => new()
    {
        // The third item is the bad one: nothing of the first two is written either.
        { "unknown_ref", AgentToolErrors.Invalid }, { "child_type_not_allowed", AgentToolErrors.RefusedByRule },
        { "duplicate_ref", AgentToolErrors.Invalid }, { "duplicate_item", AgentToolErrors.Invalid },
        { "both_parents", AgentToolErrors.Invalid }, { "undeclared_field", AgentToolErrors.Invalid },
        { "credential_field", AgentToolErrors.Invalid }, { "ref_after_child", AgentToolErrors.Invalid }
    };

    [Theory]
    [MemberData(nameof(InvalidBatches))]
    public async Task TestCreateEntitiesChecksEveryItemBeforeWritingAnything(string problem, string status)
    {
        var (rig, f, prompter) = EntityRig();
        var first = Item("businessProcess", "Payroll closing", parentId: 4, @ref: "bp");
        var second = Item("activity", "Reconcile accounts", parentRef: "bp");
        var third = problem switch
        {
            "unknown_ref" => Item("activity", "Pay", parentRef: "nope"),
            "child_type_not_allowed" => Item("application", "Pay", parentRef: "bp"),
            "duplicate_ref" => Item("activity", "Pay", parentRef: "bp", @ref: "bp"),
            "duplicate_item" => Item("activity", "Reconcile accounts", parentRef: "bp"),
            "both_parents" => Item("activity", "Pay", parentId: 4, parentRef: "bp"),
            "undeclared_field" => Item("activity", "Pay", parentRef: "bp").Let(o => { o["criticality"] = "5"; return o; }),
            "credential_field" => Item("activity", "Pay", parentRef: "bp").Let(o => { o["api_key"] = "x"; return o; }),
            _ => Item("activity", "Pay", parentRef: "later")
        };

        var answer = await rig.CallAsync("create_entities", Batch(first, second, third));

        Assert.True(answer.IsError, answer.Body);
        Assert.Equal(status, answer.Status);
        Assert.StartsWith("Item 3", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestCreateEntitiesRefusesMoreItemsThanOneApprovalMayList()
    {
        var (rig, f, prompter) = EntityRig();
        var items = Enumerable.Range(1, AgentEntityTools.MaxBatchItems + 1)
            .Select(i => Item("application", "App " + i, parentId: 4)).ToArray();

        var answer = await rig.CallAsync("create_entities", Batch(items));

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestCreateEntitiesStopsAtTheFirstRefusalAndReportsExactlyWhatExists()
    {
        var (rig, f, _) = EntityRig();
        f.FailingCreations.Add("Reconcile accounts");
        var arguments = Batch(Item("businessProcess", "Payroll closing", parentId: 4, @ref: "bp"),
            Item("activity", "Reconcile accounts", parentRef: "bp"), Item("activity", "Pay staff", parentRef: "bp"));

        var answer = await rig.CallAsync("create_entities", arguments);

        Assert.False(answer.IsError, answer.Body);  // something was written: never "nothing happened"
        Assert.Equal("created_partially", (string?)answer.Data!["outcome"]);
        Assert.Equal(AgentToolErrors.Refused, (string?)answer.Data["failed_status"]);
        Assert.Equal((1, 1), ((int)answer.Data["created"]!, (int)answer.Data["not_attempted"]!));
        Assert.Equal(new[] { "created", "failed", "not_attempted" },
            answer.Data["items"]!.AsArray().Select(i => (string)i!["status"]!));
        Assert.Equal(100, (int)answer.Data["items"]![0]!["entity_id"]!);
        Assert.Equal(2, f.CreatedEntities.Count);   // the third was never sent
        Assert.Empty(f.DeletedEntities);            // and nothing was undone
    }

    [Fact]
    public async Task TestCreateEntitiesWhoseFirstCreationIsRefusedIsACleanErrorWithNothingWritten()
    {
        var (rig, f, _) = EntityRig();
        f.FailingCreations.Add("Payroll closing");

        var answer = await rig.CallAsync("create_entities");

        Assert.True(answer.IsError);
        Assert.Equal(AgentToolErrors.Refused, answer.Status);
        Assert.Single(f.CreatedEntities);           // the one refused attempt
        Assert.DoesNotContain(f.EntityMap, e => e.Id >= 100); // nothing new in the map
    }

    // ---- move_entity ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestMoveEntityKeepsEveryPropertyAndChangesOnlyTheParent()
    {
        var (rig, f, prompter) = EntityRig();

        var answer = await rig.CallAsync("move_entity");

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentEntityTools.MoveSideEffectsKey, prompt.SideEffectsKey);
        var parent = Assert.Single(prompt.Changes);
        Assert.Equal(("parent", (string?)null, "organizationUnit “Finance” (#4)"), (parent.Field, parent.Before, parent.After));
        await f.Entities.Received(1).SaveEntityAsync(Arg.Is<EntityDto>(d => d.Id == 2 && d.Parent == 4
            && d.DefinitionName == "application" && d.EntitiesProperties.Count == 1 && d.EntitiesProperties[0].Value == "Billing"));
    }

    [Fact]
    public async Task TestMoveEntityAsksEvenUnderALeaseThatDoesNotConfirmEachWrite()
    {
        var (rig, f, prompter) = EntityRig(_ => false);

        var answer = await rig.CallAsync("move_entity");

        Assert.Equal(AgentToolErrors.WriteDenied, answer.Status);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("stale", AgentToolErrors.Stale)]
    [InlineData("cycle", AgentToolErrors.RefusedByRule)]
    [InlineData("type", AgentToolErrors.RefusedByRule)]
    [InlineData("person", AgentToolErrors.Refused)]
    [InlineData("missing_parent", AgentToolErrors.NotFound)]
    public async Task TestMoveEntityRefusesWithoutADialog(string problem, string status)
    {
        var (rig, f, prompter) = EntityRig();
        var module = f.AddEntity(61, "applicationModule", "Billing API", 2);
        var arguments = f.ArgumentsFor("move_entity");
        switch (problem)
        {
            case "stale": arguments["version"] = AgentVersions.Entity(f.Entity); break;
            case "cycle":
                // A configuration that would allow it: the server's cycle rule still refuses, and so does the tool first.
                f.Configuration.Definitions["applicationModule"].AllowedChildren = new() { "application" };
                arguments["parent_id"] = module.Id;
                break;
            case "type": arguments["parent_id"] = 1; break;                // an application under an application
            case "person": arguments = new JsonObject { ["entity_id"] = 3, ["version"] = AgentVersions.Entity(f.Person), ["parent_id"] = 4 }; break;
            default: arguments["parent_id"] = 999; break;
        }

        var answer = await rig.CallAsync("move_entity", arguments);

        Assert.True(answer.IsError, answer.Body);
        Assert.Equal(status, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- delete_entity -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestDeleteEntityAsksEveryTimeWithItsPermanenceToAcknowledgeAndThenDeletes()
    {
        var (rig, f, prompter) = EntityRig();

        var answer = await rig.CallAsync("delete_entity");

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(("deleted", 2), ((string?)answer.Data!["outcome"], (int)answer.Data["item_id"]!));
        Assert.Null(answer.Data["version"]);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentEntityTools.DeleteSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(new[] { AgentEntityTools.AckDeletePermanentKey }, prompt.Acknowledgements);
        Assert.Equal(new[] { "entity_2", "risks_filed_under" }, prompt.Changes.Select(c => c.Field));
        Assert.Equal("application “Billing” (#2), under no parent (root)", prompt.Changes[0].Before);
        Assert.Equal(new[] { 2 }, f.DeletedEntities);
        Assert.Contains(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolDeleted && e.Detail.StartsWith("delete_entity: entity 2 deleted"));
        // T358: the deletion went out under this agent's id, so the server's log and audit trail name the agent.
        Assert.Equal(new[] { (nameof(IEntitiesService.DeleteAsync), (string?)rig.Agent.Id) }, f.WriteScopes);
    }

    [Fact]
    public async Task TestDeleteEntityDeclinedDeletesNothing()
    {
        var (rig, f, prompter) = EntityRig(_ => false);

        var answer = await rig.CallAsync("delete_entity");

        Assert.Equal(AgentToolErrors.WriteDenied, answer.Status);
        Assert.Single(prompter.WritePrompts);
        Assert.Empty(f.DeletedEntities);
        Assert.Contains(f.EntityMap, e => e.Id == 2);
    }

    [Fact]
    public async Task TestDeleteEntityWithDescendantsIsRefusedWithoutCascade()
    {
        var (rig, f, prompter) = EntityRig();
        f.AddEntity(61, "applicationModule", "Billing API", 2);

        var answer = await rig.CallAsync("delete_entity");

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Contains("cascade=true", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestDeleteEntityCascadeListsEveryDescendantAndDeletesThemDeepestFirst()
    {
        var (rig, f, prompter) = EntityRig();
        f.AddEntity(61, "applicationModule", "Billing API", 2);
        f.AddEntity(62, "applicationModule", "Billing UI", 2);
        f.AddEntity(63, "applicationModule", "Billing UI widgets", 62);
        var arguments = f.ArgumentsFor("delete_entity");
        arguments["cascade"] = true;

        var answer = await rig.CallAsync("delete_entity", arguments);

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[] { "entity_2", "entity_61", "entity_62", "entity_63", "risks_filed_under" }, prompt.Changes.Select(c => c.Field));
        Assert.Equal("    applicationModule “Billing UI widgets” (#63)", prompt.Changes[3].Before);
        Assert.Equal(new[] { AgentEntityTools.AckDeletePermanentKey, AgentEntityTools.AckDeleteDescendantsKey }, prompt.Acknowledgements);
        Assert.Equal(new[] { 63, 61, 62, 2 }, f.DeletedEntities);
    }

    [Fact]
    public async Task TestDeleteEntityCascadeLeavesAPersonsRecordToTheUser()
    {
        var (rig, f, prompter) = EntityRig();
        f.AddEntity(61, "person", "Bruno Reis", 2);
        var arguments = f.ArgumentsFor("delete_entity");
        arguments["cascade"] = true;

        var answer = await rig.CallAsync("delete_entity", arguments);

        Assert.Equal(AgentToolErrors.Refused, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestDeleteEntityRefusesAPersonsRecordAndAStaleVersion()
    {
        var (rig, f, prompter) = EntityRig();

        var person = await rig.CallAsync("delete_entity", new JsonObject { ["entity_id"] = 3, ["version"] = AgentVersions.Entity(f.Person) });
        var stale = await rig.CallAsync("delete_entity", new JsonObject { ["entity_id"] = 2, ["version"] = AgentVersions.Entity(f.Entity) });

        Assert.Equal(AgentToolErrors.Refused, person.Status);
        Assert.Equal(AgentToolErrors.Stale, stale.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestDeleteEntityRefusesMoreEntitiesThanOneApprovalMayList()
    {
        var (rig, f, prompter) = EntityRig();
        for (var i = 0; i < AgentEntityTools.MaxDeletedEntities; i++) f.AddEntity(200 + i, "applicationModule", "Module " + i, 2);
        var arguments = f.ArgumentsFor("delete_entity");
        arguments["cascade"] = true;

        var answer = await rig.CallAsync("delete_entity", arguments);

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestDeleteEntityStopsAtAFailedDeletionAndNamesExactlyWhatRemains()
    {
        var (rig, f, _) = EntityRig();
        f.AddEntity(61, "applicationModule", "Billing API", 2);
        f.AddEntity(62, "applicationModule", "Billing UI", 2);
        f.FailingEntityDeletes.Add(62);
        var arguments = f.ArgumentsFor("delete_entity");
        arguments["cascade"] = true;

        var answer = await rig.CallAsync("delete_entity", arguments);

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(McpDispatcher.WrittenPartially, answer.Status);
        Assert.Equal(new[] { "entity_61" }, answer.Structured["changed_fields"]!.AsArray().Select(n => (string)n!));
        Assert.Equal(new[] { "entity_62", "entity_2", "risks_filed_under" },
            answer.Structured["not_written"]!.AsArray().Select(n => (string)n!));
        Assert.Equal(new[] { 61, 62 }, f.DeletedEntities);   // the entity itself was never sent
    }

    [Fact]
    public async Task TestDeleteEntityNeverDeletesAChildAddedWhileTheDialogWasOpen()
    {
        AgentEditFixtures? fixtures = null;
        var (rig, f, _) = EntityRig(_ =>
        {
            fixtures!.AddEntity(64, "applicationModule", "Added meanwhile", 2);
            return true;
        });
        fixtures = f;
        f.AddEntity(61, "applicationModule", "Billing API", 2);
        var arguments = f.ArgumentsFor("delete_entity");
        arguments["cascade"] = true;

        var answer = await rig.CallAsync("delete_entity", arguments);

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        Assert.Empty(f.DeletedEntities);
    }

    [Fact]
    public async Task TestDeleteEntityCountsTheRisksFiledUnderTheSubtreeAndAsksToAcknowledgeThem()
    {
        var (rig, f, prompter) = EntityRig();
        f.Risk.EntityId = 2;

        await rig.CallAsync("delete_entity");

        var prompt = Assert.Single(prompter.WritePrompts);
        var risks = prompt.Changes.Single(c => c.Field == AgentEntityTools.RisksFiledUnderField);
        Assert.Equal(("1", "0 (the risks stay, without an entity)"), (risks.Before, risks.After));
        Assert.Contains(AgentEntityTools.AckDeleteRisksKey, prompt.Acknowledgements!);
    }

    [Fact]
    public async Task TestDeleteEntityDoesNotReadRisksForAUserWhoCannotReadThem()
    {
        var user = AgentRig.DefaultUser("entities_manage");
        var (rig, f, prompter) = EntityRig(user: user);

        var answer = await rig.CallAsync("delete_entity");

        Assert.False(answer.IsError, answer.Body);
        Assert.StartsWith("not counted", prompter.WritePrompts.Single().Changes.Single(c => c.Field == "risks_filed_under").Before);
        await f.Risks.DidNotReceive().GetAllRisksAsync(Arg.Any<bool>());
    }

    // ---- M79 review: what the user saw is what is written --------------------------------------------------------------

    [Fact]
    public async Task TestDeleteEntityRefusesADescendantRenamedWhileTheDialogWasOpen()
    {
        AgentEditFixtures? fixtures = null;
        var (rig, f, _) = EntityRig(_ =>
        {
            fixtures!.EntityOf(61).EntitiesProperties.Single(p => p.Type == "name").Value = "Renamed meanwhile";
            fixtures.EntityOf(61).Updated = new DateTime(2026, 12, 2);
            return true;
        });
        fixtures = f;
        f.AddEntity(61, "applicationModule", "Billing API", 2);
        var arguments = f.ArgumentsFor("delete_entity");
        arguments["cascade"] = true;

        var answer = await rig.CallAsync("delete_entity", arguments);

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        Assert.Empty(f.DeletedEntities);
    }

    [Fact]
    public async Task TestMoveEntityRefusesAParentRenamedWhileTheDialogWasOpen()
    {
        AgentEditFixtures? fixtures = null;
        var (rig, f, _) = EntityRig(_ =>
        {
            fixtures!.Finance.EntitiesProperties.Single(p => p.Type == "name").Value = "Treasury";
            return true;
        });
        fixtures = f;

        var answer = await rig.CallAsync("move_entity");

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestDeleteEntityATimeOutMidwayIsReportedAsWrittenPartially()
    {
        var (rig, f, _) = EntityRig();
        f.AddEntity(61, "applicationModule", "Billing API", 2);
        f.AddEntity(62, "applicationModule", "Billing UI", 2);
        f.TimingOutEntityDeletes.Add(62);
        var arguments = f.ArgumentsFor("delete_entity");
        arguments["cascade"] = true;

        var answer = await rig.CallAsync("delete_entity", arguments);

        // One entity is gone: never "the server could not be reached, try again".
        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(McpDispatcher.WrittenPartially, answer.Status);
        Assert.Equal(new[] { "entity_61" }, answer.Structured["changed_fields"]!.AsArray().Select(n => (string)n!));
        Assert.Equal(new[] { "entity_62", "entity_2", "risks_filed_under" },
            answer.Structured["not_written"]!.AsArray().Select(n => (string)n!));
    }

    [Fact]
    public async Task TestDeleteEntityATimeOutOnTheFirstDeletionIsACleanError()
    {
        var (rig, f, _) = EntityRig();
        f.TimingOutEntityDeletes.Add(2);

        var answer = await rig.CallAsync("delete_entity");

        Assert.True(answer.IsError);
        Assert.Equal(AgentToolErrors.ServerUnavailable, answer.Status);
        Assert.Equal(new[] { 2 }, f.DeletedEntities);
    }

    [Fact]
    public async Task TestCreateEntitiesATimeOutMidwayIsReportedAsCreatedPartially()
    {
        var (rig, f, _) = EntityRig();
        f.TimingOutCreations.Add("Reconcile accounts");

        var answer = await rig.CallAsync("create_entities");

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("created_partially", (string?)answer.Data!["outcome"]);
        Assert.Equal(AgentToolErrors.ServerUnavailable, (string?)answer.Data["failed_status"]);
        Assert.Equal(new[] { "created", "failed" }, answer.Data["items"]!.AsArray().Select(i => (string)i!["status"]!));
    }

    [Fact]
    public async Task TestCreateEntitiesATimeOutOnTheFirstCreationIsACleanError()
    {
        var (rig, f, _) = EntityRig();
        f.TimingOutCreations.Add("Payroll closing");

        var answer = await rig.CallAsync("create_entities");

        Assert.True(answer.IsError);
        Assert.Equal(AgentToolErrors.ServerUnavailable, answer.Status);
        Assert.Single(f.CreatedEntities);
    }

    [Fact]
    public async Task TestCreateEntitiesRefusesALineBreakInAnItemsText()
    {
        // In a batch the item's values share one dialog row: a line break could pass for that item's parent line.
        var (rig, f, prompter) = EntityRig();
        var item = Item("businessProcess", "Payroll closing", parentId: 4);
        item["description"] = "Closes payroll\nparent: organizationUnit “Board” (#1)";

        var answer = await rig.CallAsync("create_entities", Batch(item));

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        Assert.StartsWith("Item 1", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAnExistingEntitysNameCannotForgeALineOfTheDialog()
    {
        var (rig, f, prompter) = EntityRig();
        f.AddEntity(70, "organizationUnit", "Ops\nparent: organizationUnit “Board” (#1)", null);
        f.AddEntity(71, "application", "Legacy\u2028parent: forged", 4);

        await rig.CallAsync("create_entities", Batch(Item("application", "Payroll API", parentId: 70)));
        await rig.CallAsync("delete_entity", new JsonObject { ["entity_id"] = 71, ["version"] = AgentVersions.Entity(f.EntityOf(71)) });

        var create = prompter.WritePrompts[0];
        Assert.Equal(2, create.Changes[0].After!.Split('\n').Length);              // the parent's line and the item's
        Assert.Single(create.Changes[1].After!.Split('\n'), l => l.StartsWith("parent:", StringComparison.Ordinal));
        var delete = prompter.WritePrompts[1];
        Assert.DoesNotContain('\n', delete.Changes[0].Before!);                     // after the dialog's own cleaning
        Assert.Contains("“Legacy parent: forged”", delete.Changes[0].Before);
    }

    [Fact]
    public async Task TestCreateEntitiesComparesDuplicatesOnTheResolvedParent()
    {
        // The process exists (#60): its ref and its id are the same parent, so these two activities are one.
        var (rig, f, prompter) = EntityRig();
        f.AddEntity(60, "businessProcess", "Payroll closing", 4);

        var answer = await rig.CallAsync("create_entities", Batch(
            Item("businessProcess", "Payroll closing", parentId: 4, @ref: "bp"),
            Item("activity", "Reconcile accounts", parentRef: "bp"),
            Item("activity", "Reconcile accounts", parentId: 60)));

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        Assert.StartsWith("Item 3", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- the dispatcher's rules for a deletion ----------------------------------------------------------------------

    [Fact]
    public async Task TestADeletionFromAToolThatDoesNotAlwaysConfirmIsRefusedBeforeADialog()
    {
        var prompter = Approving();
        var tool = new StubEditTool { Deletes = true };
        var rig = new AgentRig(prompter: prompter, tools: new IAgentTool[] { tool });
        var (agent, key) = rig.RegisterApproved();
        rig.Grant(agent, 1, AgentAccessMode.ReadWrite, confirmEachWrite: true);
        rig.Approvals.Start();

        var response = await rig.SendAsync(AgentRig.Post(AgentRig.ToolCall(1, "edit_item", $"{{\"agent_key\":\"{key}\"}}")));

        Assert.Contains(AgentToolErrors.ToolFailed, response.Body);
        Assert.Equal(0, tool.Applied);
        Assert.Empty(prompter.WritePrompts);
    }

    [Fact]
    public async Task TestEveryEntityCreationOfABatchCarriesTheAgentsId()
    {
        var (rig, f, _) = EntityRig();

        await rig.CallAsync("create_entities");

        Assert.Equal(2, f.WriteScopes.Count);
        Assert.All(f.WriteScopes, w => Assert.Equal((nameof(IEntitiesService.CreateEntityAsync), (string?)rig.Agent.Id), w));
    }
}
