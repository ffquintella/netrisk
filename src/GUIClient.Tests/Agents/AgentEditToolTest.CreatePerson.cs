using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using GUIClient.Agents.ReadTools;
using Model.Entities;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// T575 (S75 amendment): <c>create_person</c> registers a person's record by name only, under a unit, through the
/// Entities screen's own <c>POST /Entities</c>; always approved on screen, idempotent on name and parent, people of the same
/// name listed for the user only, ids and versions to the agent. The fixture unit is Finance (4); Ana (3) is a person.
/// </summary>
public partial class AgentEditToolTest
{
    private const string CreatePerson = AgentEntityTools.CreatePersonToolName;

    private static JsonObject PersonArguments(string name, int parentId = 4) => new() { ["name"] = name, ["parent_id"] = parentId };

    /// <summary>What every create_person answer names as written, whoever else is registered under the name.</summary>
    private static readonly string[] PersonFields = { "definition", "name", "parent", "defaults", AgentEntityTools.SameNameField };

    // ---- what lands --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestCreatePersonRegistersTheNameOnlyUnderTheUnitThroughTheScreensPost()
    {
        var (rig, f, prompter) = EntityRig();

        var answer = await rig.CallAsync(CreatePerson);

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(("created", AgentItemKinds.Entity, 100), ((string?)answer.Data!["outcome"], (string?)answer.Data["item_type"],
            (int)answer.Data["item_id"]!));
        Assert.StartsWith(AgentItemVersion.Prefix, (string?)answer.Data["version"]);
        Assert.Equal(PersonFields, answer.Data["changed_fields"]!.AsArray().Select(n => (string)n!));
        foreach (var personal in new[] { "Carla", "Dias", "Finance" })
            Assert.DoesNotContain(personal, answer.Body, StringComparison.Ordinal); // ids and versions only

        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.True(prompt.NewItem);
        Assert.Equal(AgentEntityTools.CreatePersonSideEffectsKey, prompt.SideEffectsKey);
        Assert.True(prompt.Acknowledgements is null || prompt.Acknowledgements.Count == 0);
        Assert.Equal(new[]
        {
            new AgentFieldChange("definition", null, "person"),
            new AgentFieldChange("name", null, "Carla Dias"),
            new AgentFieldChange("parent", null, "organizationUnit “Finance” (#4)"),
            new AgentFieldChange("defaults", null, "status: active"),
            new AgentFieldChange(AgentEntityTools.SameNameField, null, AgentEntityTools.NoSameName)
        }, prompt.Changes);

        // EntitiesViewModel.ExecuteAddEntity: a person under the unit, the name and nothing else.
        var sent = Assert.Single(f.CreatedEntities);
        Assert.Equal((0, "person", "active", (int?)4), (sent.Id, sent.DefinitionName, sent.Status, sent.Parent));
        var row = Assert.Single(sent.EntitiesProperties);
        Assert.Equal(("name", "Carla Dias", "name-Carla Dias"), (row.Type, row.Value, row.Name));
        // T358: the user's session, attributed to the agent (X-NetRisk-Agent).
        Assert.Equal(new[] { (nameof(IEntitiesService.CreateEntityAsync), (string?)rig.Agent.Id) }, f.WriteScopes);
        Assert.Contains(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolEdited
                                                   && e.Detail.StartsWith(CreatePerson + ": entity 100 fields", StringComparison.Ordinal));
        Assert.DoesNotContain(rig.Rig.Audit.Events, e => e.Detail.Contains("Carla", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TestCreatePersonStoresTheNameComposedWithSingleSpaces()
    {
        // A decomposed accent (NFD) and a double space: what is shown is what is stored, composed, one space each.
        var (rig, f, prompter) = EntityRig();

        var answer = await rig.CallAsync(CreatePerson, PersonArguments("Jose\u0301   Lima"));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("José Lima", prompter.WritePrompts.Single().Changes.Single(c => c.Field == "name").After);
        Assert.Equal("José Lima", Assert.Single(f.CreatedEntities).EntitiesProperties.Single().Value);
    }

    [Theory]
    [InlineData("Maria José da Silva-Souza")]
    [InlineData("D'Ávila")]
    [InlineData("O’Brien Jr.")]
    [InlineData("Nguyễn Văn An")]
    [InlineData("Ðorđe Šimić")]
    [InlineData("Ana Lúcia")]
    public async Task TestCreatePersonTakesTheNamesPeopleHave(string name)
    {
        var (rig, f, _) = EntityRig();

        var answer = await rig.CallAsync(CreatePerson, PersonArguments(name));

        Assert.False(answer.IsError, answer.Body);
        Assert.Single(f.CreatedEntities);
    }

    [Fact]
    public async Task TestCreatePersonFillsTheTypesRequiredPropertiesAsTheScreenDoes()
    {
        // A configuration that makes two more person properties required: the screen's default for each — a neutral value,
        // never the agent's — is sent and shown under defaults; the optional ones stay unsent.
        var (rig, f, prompter) = EntityRig();
        var person = f.Configuration.Definitions["person"];
        person.Properties["linkStatus"] = new EntityType { Type = "Choice", Nullable = false, DefaultValue = "active", MaxSize = 50 };
        person.Properties["email"] = new EntityType { Type = "String", Nullable = false, DefaultValue = "", MaxSize = 250 };
        person.Properties["phoneNumber"] = new EntityType { Type = "String", Nullable = true, DefaultValue = "", MaxSize = 250 };

        var answer = await rig.CallAsync(CreatePerson);

        Assert.False(answer.IsError, answer.Body);
        // In the order the configuration declares them: the fixture's person type declares email (T633) before linkStatus.
        Assert.Equal(new[] { ("name", "Carla Dias"), ("email", ""), ("linkStatus", "active") },
            Assert.Single(f.CreatedEntities).EntitiesProperties.Select(p => (p.Type, p.Value)));
        Assert.Equal("status: active\nemail: (empty)\nlinkStatus: active",
            prompter.WritePrompts.Single().Changes.Single(c => c.Field == "defaults").After);
    }

    [Fact]
    public async Task TestCreatePersonRefusesARequiredPropertyOnlyTheUserCanSet()
    {
        var (rig, f, prompter) = EntityRig();
        f.Configuration.Definitions["person"].Properties["badge"] = new EntityType { Type = "Integer", Nullable = false, MaxSize = -1 };

        var answer = await rig.CallAsync(CreatePerson);

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- the name and nothing else ------------------------------------------------------------------------------------

    [Theory]
    [InlineData("ana.lima@example.test")]                 // an e-mail
    [InlineData("Ana Lima 21 99999-0000")]          // a phone
    [InlineData("Ana Lima 123.456.789-00")]         // a CPF
    [InlineData("Ana Lima, matrícula 4471")]        // a registration number
    [InlineData("Ana\nLima")]                       // a second line
    [InlineData("Ana\tLima")]
    [InlineData("Ana\u2028Lima")]                   // a line separator
    [InlineData("Ana \u202ELima")]                  // a right-to-left override
    [InlineData("Ana\u200B Lima")]                  // a zero-width space
    [InlineData("Ana “Lima”")]                      // quotes the dialog uses
    [InlineData("Ana (#3)")]                        // the dialog's id notation
    [InlineData("Ana; Bruno")]
    [InlineData("https://example.test/ana")]
    [InlineData("a\u0301\u0302\u0303\u0304\u0305")] // marks stacked to overflow the dialog (NFC takes the first)
    [InlineData("Carla Dias\u3164")]                // a Hangul filler that looks like a space: "Carla Dias" with a blank tail
    [InlineData("\u3164")]                          // the same filler alone: a blank name
    [InlineData("Ana\ufe0f Lima")]                  // a variation selector
    [InlineData("Ana\u115f Lima")]                  // Hangul choseong filler
    [InlineData("Ana\u1160 Lima")]                  // Hangul jungseong filler
    [InlineData("Ana\uffa0 Lima")]                  // halfwidth Hangul filler
    [InlineData("Ana\u034f Lima")]                  // combining grapheme joiner
    [InlineData("Ana\u17b4 Lima")]                  // Khmer inherent vowel (invisible)
    [InlineData("\u0301Ana")]                       // a mark on nothing
    [InlineData("- . '")]                           // no letter
    [InlineData("   ")]
    [InlineData("")]
    public async Task TestCreatePersonRefusesANameThatIsNotJustANameWithoutADialog(string name)
    {
        var (rig, f, prompter) = EntityRig();

        var answer = await rig.CallAsync(CreatePerson, PersonArguments(name));

        Assert.True(answer.IsError, answer.Body);
        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        Assert.Contains("Nothing was written", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
        if (name.Trim().Length > 3) Assert.DoesNotContain(name.Trim(), answer.Body, StringComparison.Ordinal); // never echoed
    }

    [Theory]
    [InlineData("email", "ana@example.test")]
    [InlineData("phoneNumber", "+55 21 99999-0000")]
    [InlineData("linkType", "employee")]
    [InlineData("linkStatus", "left")]
    [InlineData("leftAt", "2026-06-30")]
    [InlineData("cpf", "123.456.789-00")]
    [InlineData("description", "Head of research")]
    [InlineData("definition", "organizationUnit")]   // another type never passes through this tool
    [InlineData("status", "inactive")]
    public async Task TestCreatePersonTakesNoArgumentButTheNameAndTheParent(string argument, string value)
    {
        var (rig, f, prompter) = EntityRig();
        var arguments = PersonArguments("Carla Dias");
        arguments[argument] = value;

        var answer = await rig.CallAsync(CreatePerson, arguments);

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        Assert.Empty(f.Entities.ReceivedCalls()); // refused before the entity map is read
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestTheGenericEntityToolsStillRefuseToCreateOrChangeAPerson()
    {
        // ProtectedDefinitions is unchanged: create_entity and create_entities still refuse a person (pointing at
        // create_person), and the record create_person made is not edited, moved or deleted by any other tool.
        var (rig, f, prompter) = EntityRig();
        var single = await rig.CallAsync("create_entity", new JsonObject { ["definition"] = "person", ["name"] = "Carla Dias", ["parent_id"] = 4 });
        var batch = await rig.CallAsync("create_entities", Batch(Item("person", "Carla Dias", parentId: 4)));
        Assert.Equal((AgentToolErrors.Refused, AgentToolErrors.Refused), (single.Status, batch.Status));
        Assert.Contains("create_person", (string?)single.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);

        var created = await rig.CallAsync(CreatePerson);
        var id = (int)created.Data!["item_id"]!;
        var version = (string?)created.Data["version"];
        var edit = await rig.CallAsync("update_entity_fields", new JsonObject { ["entity_id"] = id, ["version"] = version, ["name"] = "Other" });
        var move = await rig.CallAsync("move_entity", new JsonObject { ["entity_id"] = id, ["version"] = version, ["parent_id"] = 4 });
        var delete = await rig.CallAsync("delete_entity", new JsonObject { ["entity_id"] = id, ["version"] = version });

        Assert.Equal(new[] { AgentToolErrors.Refused, AgentToolErrors.Refused, AgentToolErrors.Refused },
            new[] { edit.Status, move.Status, delete.Status });
        Assert.Single(prompter.WritePrompts); // only the creation was put to the user
        Assert.Single(f.CreatedEntities);
        Assert.Empty(f.DeletedEntities);
        await f.Entities.DidNotReceive().SaveEntityAsync(Arg.Any<Model.Entities.EntityDto>());
    }

    // ---- the parent ---------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(999, AgentToolErrors.NotFound)]           // no such entity
    [InlineData(1, AgentToolErrors.RefusedByRule)]        // an application takes no person
    [InlineData(5, AgentToolErrors.RefusedByRule)]        // nor does a process
    [InlineData(3, AgentToolErrors.Refused)]              // a person's record takes no child from an agent
    public async Task TestCreatePersonRefusesAParentTheScreenWouldNotOfferWithoutADialog(int parentId, string status)
    {
        var (rig, f, prompter) = EntityRig();
        f.Configuration.Definitions["person"].AllowedChildren = new List<string> { "person" }; // so only the type rule stops it

        var answer = await rig.CallAsync(CreatePerson, PersonArguments("Carla Dias", parentId));

        Assert.True(answer.IsError, answer.Body);
        Assert.Equal(status, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestCreatePersonRefusesAMissingParentAndAConfigurationWithoutPeople()
    {
        var (rig, f, prompter) = EntityRig();

        var root = await rig.CallAsync(CreatePerson, new JsonObject { ["name"] = "Carla Dias" }); // never at the root
        f.Configuration.Definitions.Remove("person");
        var noType = await rig.CallAsync(CreatePerson);

        Assert.Equal(AgentToolErrors.Invalid, root.Status);
        Assert.Equal(AgentToolErrors.RefusedByRule, noType.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestCreatePersonRefusesAParentUnitWithheldFromAgents()
    {
        // T362: a unit under the clinic application (withheld by inheritance) — the same answer as every tool gives.
        var world = new ClassifiedWorld();
        var prompter = Approving();

        var answer = await world.Rig(prompter).CallAsync(CreatePerson, world.EditArguments(CreatePerson, excluded: true));

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        Assert.Empty(prompter.WritePrompts);
        world.AssertNothingWritten();
    }

    // ---- idempotence and the same name --------------------------------------------------------------------------------

    [Fact]
    public async Task TestCreatePersonReportsTheSamePersonUnderTheSameUnitAsAlreadyExistsWithoutADialog()
    {
        var (rig, f, prompter) = EntityRig();
        var existing = f.AddEntity(60, "person", "Carla  Dias", 4); // stored with a double space: still the same name

        var answer = await rig.CallAsync(CreatePerson);

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(("already_exists", 60), ((string?)answer.Data!["outcome"], (int)answer.Data["item_id"]!));
        Assert.Equal(AgentVersions.Entity(existing), (string?)answer.Data["version"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestCreatePersonSentTwiceCreatesOnlyOnce()
    {
        var (rig, f, prompter) = EntityRig();

        await rig.CallAsync(CreatePerson);
        var again = await rig.CallAsync(CreatePerson);

        Assert.Equal(("already_exists", 100), ((string?)again.Data!["outcome"], (int)again.Data["item_id"]!));
        Assert.Single(prompter.WritePrompts);
        Assert.Single(f.CreatedEntities);
    }

    [Fact]
    public async Task TestCreatePersonRefusesTwoPeopleOfThatNameUnderTheUnitAndAsksTheUser()
    {
        var (rig, f, prompter) = EntityRig();
        f.AddEntity(60, "person", "Carla Dias", 4);
        f.AddEntity(61, "person", "Carla Dias", 4);

        var answer = await rig.CallAsync(CreatePerson);

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        Assert.Contains("ask the user", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestCreatePersonWarnsTheUserOfPeopleOfTheSameNameAndAsksForATick()
    {
        // Spelled with other case, an accent, or a Cyrillic look-alike, under another unit, no unit, or the same unit: each
        // is listed with where its record sits, the warning replaces the plain side-effect line, and Approve waits for a tick.
        var (rig, f, prompter) = EntityRig();
        f.AddEntity(8, "organizationUnit", "Legal", null);
        f.AddEntity(61, "person", "carla DIAS", 8);
        f.AddEntity(62, "person", "Cárla Dias", null);
        f.AddEntity(63, "person", "\u0421arla Dias", 4);    // a Cyrillic capital Es
        f.AddEntity(64, "person", "Carla Diaz", 8);         // another name: not listed

        var answer = await rig.CallAsync(CreatePerson);

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentEntityTools.CreatePersonSameNameSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(new[] { AgentEntityTools.AckCreatePersonSameNameKey }, prompt.Acknowledgements);
        Assert.Equal("“carla DIAS” (#61) — under “Legal”\n“Cárla Dias” (#62)\n“\u0421arla Dias” (#63) — under “Finance”",
            prompt.Changes.Single(c => c.Field == AgentEntityTools.SameNameField).After);
        Assert.Single(f.CreatedEntities); // the user decided: a different person
        Assert.Equal(PersonFields, answer.Data!["changed_fields"]!.AsArray().Select(n => (string)n!));
        Assert.DoesNotContain("Legal", answer.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestTheAgentLearnsNothingAboutPeopleOfTheSameName()
    {
        // The same call in a map with three people of that name and in one with none: byte-identical answers.
        var (plain, _, _) = EntityRig();
        var (crowded, g, _) = EntityRig();
        g.AddEntity(61, "person", "Carla Dias", null);
        g.AddEntity(62, "person", "carla dias", 5);
        g.AddEntity(63, "person", "Cárla Días", null);

        var alone = await plain.CallAsync(CreatePerson);
        var among = await crowded.CallAsync(CreatePerson);

        Assert.False(alone.IsError, alone.Body);
        Assert.Equal(alone.Body, among.Body);
    }

    [Fact]
    public async Task TestTheSameNameRowListsAtMostFiveAndCountsTheRest()
    {
        var (rig, f, prompter) = EntityRig();
        for (var i = 0; i < 7; i++) f.AddEntity(70 + i, "person", "Carla Dias", null);

        await rig.CallAsync(CreatePerson);

        var lines = prompter.WritePrompts.Single().Changes.Single(c => c.Field == AgentEntityTools.SameNameField).After!.Split('\n');
        Assert.Equal(AgentEntityTools.MaxSameNameShown + 1, lines.Length);
        Assert.Equal("… and 2 more", lines[^1]);
    }

    // ---- what the user saw is what is written -------------------------------------------------------------------------

    [Fact]
    public async Task TestCreatePersonRefusesAUnitRenamedWhileTheDialogWasOpen()
    {
        AgentEditFixtures? fixtures = null;
        var (rig, f, _) = EntityRig(_ =>
        {
            fixtures!.Finance.EntitiesProperties.Single(p => p.Type == "name").Value = "Treasury";
            return true;
        });
        fixtures = f;

        var answer = await rig.CallAsync(CreatePerson);

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestCreatePersonRefusesWhenSomeoneOfTheSameNameIsRegisteredWhileTheDialogWasOpen()
    {
        // Elsewhere, the user never saw them listed: nothing is written; the agent sends it again and the user sees them.
        AgentEditFixtures? fixtures = null;
        var (rig, f, _) = EntityRig(_ =>
        {
            fixtures!.AddEntity(65, "person", "Carla Dias", null);
            return true;
        });
        fixtures = f;

        var answer = await rig.CallAsync(CreatePerson);

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestCreatePersonRefusesAUnitThatBecameWithheldWhileTheDialogWasOpen()
    {
        // The unit's security level is made sensitive while the dialog is open: the unit's own version does not move, and a
        // fresh classification view refuses the write.
        var world = new ClassifiedWorld();
        world.Entities.Add(AgentDataClassExclusionTest.Entity(49, "organizationUnit", "Unit 49", 10, ("securityClassification", "12")));
        var prompter = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                world.Entities.First(e => e.Id == 12).EntitiesProperties.Single(p => p.Type == "sensitive").Value = "True";
                return Task.FromResult(true);
            }
        };

        var answer = await world.Rig(prompter).CallAsync(CreatePerson, new JsonObject { ["name"] = "Carla Dias", ["parent_id"] = 49 });

        Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        world.AssertNothingWritten();
    }

    // ---- the approval gate --------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestCreatePersonDeclinedWritesNothing()
    {
        var (rig, f, prompter) = EntityRig(_ => false);

        var answer = await rig.CallAsync(CreatePerson);

        Assert.Equal(AgentToolErrors.WriteDenied, answer.Status);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
        Assert.Contains(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.WriteDeclined && e.Detail.StartsWith(CreatePerson + ":"));
    }

    [Fact]
    public async Task TestCreatePersonNotConfirmedInTimeWritesNothing()
    {
        var f = new AgentEditFixtures();
        var prompter = new ScriptedPrompter
        {
            OnWrite = async (_, token) =>
            {
                await Task.Delay(Timeout.Infinite, token);
                return true;
            }
        };
        var rig = new AgentRig(prompter: prompter, tools: AgentAllTools.Catalog(f), user: AgentReadRig.Everything(),
            writeConfirmationWait: TimeSpan.FromMilliseconds(100));
        var (agent, key) = rig.RegisterApproved();
        rig.Grant(agent, 1, AgentAccessMode.ReadWrite, confirmEachWrite: true);
        rig.Approvals.Start();
        var arguments = f.ArgumentsFor(CreatePerson);
        arguments["agent_key"] = key;

        var response = await rig.SendAsync(AgentRig.Post(AgentRig.ToolCall(1, CreatePerson, arguments.ToJsonString())));

        var result = JsonNode.Parse(response.Body)!["result"]!["structuredContent"]!.AsObject();
        Assert.Equal(AgentToolErrors.NotConfirmed, (string?)result["status"]);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestCreatePersonWaitsForTheUserEvenWhenTheLeaseDoesNotAsk()
    {
        // A lease without confirm-each-write and no approval queue running: nobody can be asked, so nothing is written.
        var (rig, f) = Rig();

        var answer = await rig.CallAsync(CreatePerson);

        Assert.Equal(AgentToolErrors.NotConfirmed, answer.Status);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("none", "access_expired")]
    [InlineData("read", "read_only")]
    public async Task TestCreatePersonWithoutAReadWriteLeaseIsRefusedBeforeAnyRead(string lease, string status)
    {
        var (rig, f) = RigUnder(lease);

        var answer = await rig.CallAsync(CreatePerson);

        Assert.True(answer.IsError);
        Assert.Equal(status, answer.Status);
        Assert.Contains("mode read_write", (string?)answer.Structured["message"]);
        Assert.Empty(f.Entities.ReceivedCalls());
        AssertNothingWritten(f);
    }

    [Fact]
    public void TestTheRegistryRefusesCreatePersonWithoutTheApprovalGate()
    {
        var real = new AgentEditFixtures().Catalog().OfType<IAgentEditTool>().Single(t => t.Name == CreatePerson);
        Assert.True(real.CreatesItems && real.AlwaysConfirms && real.CountsTowardsWriteBudget);
        var quiet = new AgentEditTool(CreatePerson, real.Description, real.Permission, real.InputSchema(),
            (_, _, _) => throw new InvalidOperationException("never prepared here"));

        var error = Assert.Throws<ArgumentException>(() => new AgentToolRegistry(new IAgentTool[] { quiet }, McpDispatcher.BootstrapToolNames));
        Assert.Contains("confirm", error.Message);
    }

    [Fact]
    public async Task TestACreatedPersonSpendsTheWriteBudgetAsEveryCreationDoes()
    {
        // A creation always asks and still counts (T359 #6, the registry's rule): after 19 unasked notes the person is the
        // 20th write, so the next note is past the budget and asks.
        var f = new AgentEditFixtures();
        var prompter = Approving();
        var rig = new AgentRig(prompter: prompter, tools: AgentAllTools.Catalog(f), user: AgentReadRig.Everything());
        var (agent, key) = rig.RegisterApproved();
        rig.Grant(agent, 1, AgentAccessMode.ReadWrite);
        rig.Approvals.Start();
        async Task Call(string tool)
        {
            var arguments = f.ArgumentsFor(tool);
            arguments["agent_key"] = key;
            var response = await rig.SendAsync(AgentRig.Post(AgentRig.ToolCall(1, tool, arguments.ToJsonString())));
            Assert.DoesNotContain("\"isError\":true", response.Body);
        }

        for (var i = 0; i < AgentWriteBudget.WritesWithoutConfirmation - 1; i++) await Call("add_finding_note");
        Assert.Empty(prompter.WritePrompts);
        await Call(CreatePerson);
        Assert.Single(prompter.WritePrompts);
        await Call("add_finding_note");
        Assert.Equal(2, prompter.WritePrompts.Count);
    }

    // ---- the surface --------------------------------------------------------------------------------------------------

    [Fact]
    public void TestCreatePersonTakesExactlyTheNameAndTheParentAndMirrorsTheScreensRoutes()
    {
        var tool = Assert.IsAssignableFrom<IAgentEditTool>(new AgentEditFixtures().Catalog().Single(t => t.Name == CreatePerson));
        var schema = tool.InputSchema();

        Assert.Equal(new[] { "name", "parent_id" }, schema["properties"]!.AsObject().Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal(new[] { "name", "parent_id" }, schema["required"]!.AsArray().Select(r => (string)r!).OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal(("string", AgentEditLimits.TitleLength), ((string?)schema["properties"]!["name"]!["type"],
            (int)schema["properties"]!["name"]!["maxLength"]!));
        Assert.Equal(("integer", 1), ((string?)schema["properties"]!["parent_id"]!["type"], (int)schema["properties"]!["parent_id"]!["minimum"]!));
        // POST /Entities: entities_manage; never the third line (ThirdLineReadOnlyRequirement).
        Assert.Equal("permission entities_manage and not the third line", tool.Permission.Description);
        Assert.Equal(typeof(AgentEditResult), tool.ResultType);
        Assert.Contains("by name only", tool.Description);
        Assert.Contains("approves every new person on screen", tool.Description);
    }

    [Theory]
    [InlineData("Localization.resx")]
    [InlineData("Localization.en-US.resx")]
    [InlineData("Localization.pt-BR.resx")]
    public void TestEveryDialogKeyOfCreatePersonResolvesIn(string file)
    {
        var values = System.Xml.Linq.XDocument.Load(GUIClient.Tests.Resources.EntityConfigurationSchema.ResourcePath(file)).Root!
            .Elements("data").ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");

        foreach (var key in AgentEntityTools.CreatePersonKeys)
            Assert.False(string.IsNullOrWhiteSpace(values.GetValueOrDefault(key)), $"{file} does not declare {key}");
    }
}
