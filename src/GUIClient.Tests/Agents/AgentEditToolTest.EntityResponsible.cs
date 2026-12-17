using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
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
/// T573 (S75): <c>assign_entity_responsible</c> and <c>unassign_entity_responsible</c>, the Entities screen's multi-valued
/// <c>responsible</c> saved through its <c>PUT /Entities/{id}</c> by the engine T559 shares. Ids in and out, names to the user
/// only, every write confirmed and outside the budget. The fixture unit is Finance (4); Ana (3) is the fixture person.
/// </summary>
public partial class AgentEditToolTest
{
    private const string Assign = AgentEntityResponsibleTools.AssignToolName;
    private const string Unassign = AgentEntityResponsibleTools.UnassignToolName;

    private static JsonObject ResponsibleArguments(AgentEditFixtures f, int entityId, params int[] people) => new()
    {
        ["entity_id"] = entityId,
        ["version"] = f.EntityMap.FirstOrDefault(e => e.Id == entityId) is { } e ? AgentVersions.Entity(e) : "rev-0000000000000000",
        ["person_ids"] = new JsonArray(people.Select(p => (JsonNode?)p).ToArray())
    };

    /// <summary>Makes <paramref name="people"/> responsible for <paramref name="entity"/>, as the screen saves a multi-select.</summary>
    private static void Responsible(Entity entity, params int[] people)
    {
        foreach (var person in people)
            entity.EntitiesProperties.Add(new EntitiesProperty
            {
                Id = entity.Id * 100 + person, Type = "responsible", Name = $"responsible-{entity.Id}-{person}", Value = person.ToString()
            });
    }

    /// <summary>The configuration 2.10 shape of a type that gives a responsible: a name and the multi-valued person field.</summary>
    private static EntityDefinition ResponsibleDefinition() => new()
    {
        Properties = new Dictionary<string, EntityType>
        {
            ["name"] = new() { Type = "String", Nullable = false, DefaultValue = "", MaxSize = 250 },
            ["responsible"] = new() { Type = "Definition(person)", Multiple = true, Nullable = true, DefaultValue = "", MaxSize = 250 }
        }
    };

    // ---- assign_entity_responsible: what lands ---------------------------------------------------------------------------

    [Fact]
    public async Task TestAssignEntityResponsibleAddsThePersonThroughTheScreensPutAndKeepsEveryOtherProperty()
    {
        var (rig, f, prompter) = EntityRig();
        f.AddEntity(6, "person", "Bruno Reis", null);
        Responsible(f.Finance, 6); // a co-responsible person: sent back as stored
        var saves = SaveLikeTheServer(f);
        var before = Rows(f.Finance);
        var started = rig.Rig.Time.GetUtcNow();

        var answer = await rig.CallAsync(Assign, ResponsibleArguments(f, 4, 3));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("assigned", (string?)answer.Data!["outcome"]);
        Assert.Equal((AgentItemKinds.Entity, 4, "responsible"),
            ((string?)answer.Data["item_type"], (int)answer.Data["item_id"]!, (string?)answer.Data["property"]));
        Assert.Equal(AgentVersions.Entity(f.Finance), (string?)answer.Data["version"]); // the read-back, after the write
        var person = Assert.Single(answer.Data["people"]!.AsArray());
        Assert.Equal((3, "assigned"), ((int)person!["person_id"]!, (string?)person["status"]));
        foreach (var personal in new[] { "Ana", "Bruno", "Finance", "ana@example.test" })
            Assert.DoesNotContain(personal, answer.Body, StringComparison.Ordinal); // ids only (S75 D11)

        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new AgentItemRef(AgentItemKinds.Entity, 4), prompt.Item);
        Assert.False(prompt.NewItem);
        Assert.Equal(AgentEntityResponsibleTools.AssignSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(new[]
        {
            new AgentFieldChange("responsible now", "“Bruno Reis” (#6)", "“Bruno Reis” (#6)"),
            new AgentFieldChange("assigned responsible #3", null, "“Ana” (#3)")
        }, prompt.Changes);

        // EntityFormViewModel.ExecuteSaveAsync: every stored row as it was, plus one row for the person, named as the screen
        // names a multi-select value; the parent and the status as stored.
        var (sent, agent) = Assert.Single(saves);
        Assert.Equal((4, "organizationUnit", "active", (int?)null), (sent.Id, sent.DefinitionName, sent.Status, sent.Parent));
        Assert.Equal(before.Append(("responsible", "3")), sent.EntitiesProperties.Select(p => (p.Type, p.Value)));
        Assert.Equal("responsible-4-3", sent.EntitiesProperties.Last().Name);
        Assert.Equal(rig.Agent.Id, agent); // T358: the user's session, attributed to the agent

        Assert.Equal(new[] { "assigned responsible #3" },
            rig.Rig.Presence.ChangedSince(new AgentItemRef(AgentItemKinds.Entity, 4), started.AddSeconds(-1))!.Fields);
        Assert.Contains(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolEdited
                                                   && e.Detail == Assign + ": entity 4 responsible: assigned 3");
        Assert.DoesNotContain(rig.Rig.Audit.Events, e => e.Detail.Contains("Ana", StringComparison.Ordinal)
                                                         || e.Detail.Contains("Bruno", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TestAssignEntityResponsibleShowsAnAlreadyResponsiblePersonAndWritesOnlyTheNewOne()
    {
        var (rig, f, prompter) = EntityRig();
        f.AddEntity(6, "person", "Bruno Reis", null);
        Responsible(f.Finance, 3);
        var saves = SaveLikeTheServer(f);

        var answer = await rig.CallAsync(Assign, ResponsibleArguments(f, 4, 3, 6));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("assigned", (string?)answer.Data!["outcome"]);
        Assert.Equal(new[] { (3, "already_responsible"), (6, "assigned") }, answer.Data["people"]!.AsArray()
            .Select(i => ((int)i!["person_id"]!, (string?)i["status"])));
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[] { "responsible now", "already responsible #3", "assigned responsible #6" },
            prompt.Changes.Select(c => c.Field));
        Assert.Equal(("“Ana” (#3)", "“Ana” (#3)"), (prompt.Changes[1].Before, prompt.Changes[1].After)); // no change
        var (sent, _) = Assert.Single(saves);
        Assert.Equal(new[] { "3", "6" }, sent.EntitiesProperties.Where(p => p.Type == "responsible").Select(p => p.Value));
        Assert.Contains(rig.Rig.Audit.Events, e => e.Detail == Assign + ": entity 4 responsible: assigned 6; already responsible 3");
    }

    [Fact]
    public async Task TestAssignEntityResponsibleAlreadyResponsibleIsAnsweredOnlyAfterTheUserApprovesAndWritesNothing()
    {
        // Approved: the user saw that nothing would change; only then is the agent told already_responsible.
        var (rig, f, prompter) = EntityRig();
        Responsible(f.Finance, 3);
        var version = AgentVersions.Entity(f.Finance);

        var answer = await rig.CallAsync(Assign, ResponsibleArguments(f, 4, 3));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("already_responsible", (string?)answer.Data!["outcome"]);
        Assert.Equal(version, (string?)answer.Data["version"]);
        Assert.Equal("already_responsible", (string?)answer.Data["people"]![0]!["status"]);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentEntityResponsibleTools.AlreadyResponsibleSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(new[] { "responsible now", "already responsible #3" }, prompt.Changes.Select(c => c.Field));
        AssertNothingWritten(f);
        Assert.Contains(rig.Rig.Audit.Events, e => e.Detail == Assign + ": entity 4 responsible: nothing written, already responsible 3");

        // Declined: the same call answers write_denied — status and message only, nothing about the person.
        var (declinedRig, g, declinedPrompter) = EntityRig(_ => false);
        Responsible(g.Finance, 3);
        var declined = await declinedRig.CallAsync(Assign, ResponsibleArguments(g, 4, 3));
        Assert.Equal(AgentToolErrors.WriteDenied, declined.Status);
        Assert.Equal(2, declined.Structured.Count);
        Assert.DoesNotContain("already", declined.Body);
        Assert.Single(declinedPrompter.WritePrompts);
        AssertNothingWritten(g);
    }

    // ---- unassign_entity_responsible ----------------------------------------------------------------------------------------

    [Fact]
    public async Task TestUnassignEntityResponsibleRemovesOnlyThatPersonAndKeepsEveryOtherProperty()
    {
        var (rig, f, prompter) = EntityRig();
        f.AddEntity(6, "person", "Bruno Reis", null);
        Responsible(f.Finance, 3, 6);
        var saves = SaveLikeTheServer(f);
        var before = Rows(f.Finance);

        var answer = await rig.CallAsync(Unassign, ResponsibleArguments(f, 4, 3));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("unassigned", (string?)answer.Data!["outcome"]);
        Assert.Equal((3, "unassigned"), ((int)answer.Data["people"]![0]!["person_id"]!, (string?)answer.Data["people"]![0]!["status"]));
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentEntityResponsibleTools.UnassignSideEffectsKey, prompt.SideEffectsKey); // Bruno stays responsible
        Assert.Equal(new[]
        {
            new AgentFieldChange("responsible now", "“Ana” (#3); “Bruno Reis” (#6)", "“Ana” (#3); “Bruno Reis” (#6)"),
            new AgentFieldChange("unassigned responsible #3", "“Ana” (#3)", null)
        }, prompt.Changes);
        var (sent, agent) = Assert.Single(saves);
        Assert.Equal(before.Where(r => r != ("responsible", "3")), sent.EntitiesProperties.Select(p => (p.Type, p.Value)));
        Assert.Equal(rig.Agent.Id, agent);
        // Only the reference goes: the person's record stays, and no deleting client call is made.
        f.Entities.DidNotReceive().DeleteAsync(Arg.Any<int>());
        Assert.Contains(f.EntityMap, e => e.Id == 3);
        Assert.Contains(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolEdited
                                                   && e.Detail == Unassign + ": entity 4 responsible: unassigned 3");
    }

    [Fact]
    public async Task TestUnassignEntityResponsibleSaysWhenNobodyWouldRemainResponsible()
    {
        var (rig, f, prompter) = EntityRig();
        Responsible(f.Finance, 3);
        var saves = SaveLikeTheServer(f);

        var answer = await rig.CallAsync(Unassign, ResponsibleArguments(f, 4, 3));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(AgentEntityResponsibleTools.UnassignLeavesNobodySideEffectsKey, Assert.Single(prompter.WritePrompts).SideEffectsKey);
        Assert.DoesNotContain(Assert.Single(saves).Sent.EntitiesProperties, p => p.Type == "responsible");
    }

    [Fact]
    public async Task TestUnassignEntityResponsibleRefusesTheLastOneBeforeAskingWhenTheConfigurationRequiresAResponsible()
    {
        // T573 review: EntitiesService.ValidatePropertyList refuses a PUT that leaves a non-nullable property without a
        // value, so removing the last responsible is refused before the user is asked, not after the approval.
        var (rig, f, prompter) = EntityRig();
        f.Configuration.Definitions["organizationUnit"].Properties["responsible"].Nullable = false;
        f.AddEntity(6, "person", "Bruno Reis", null);
        Responsible(f.Finance, 3, 6);
        SaveLikeTheServer(f);

        var everyone = await rig.CallAsync(Unassign, ResponsibleArguments(f, 4, 3, 6));

        Assert.Equal(AgentToolErrors.RefusedByRule, everyone.Status);
        Assert.Contains("would be left empty", (string?)everyone.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);

        // Someone stays responsible: the same required property is still filled, so the removal is asked and written.
        var one = await rig.CallAsync(Unassign, ResponsibleArguments(f, 4, 3));
        Assert.False(one.IsError, one.Body);
        Assert.Single(prompter.WritePrompts);
    }

    // ---- the configuration decides --------------------------------------------------------------------------------------

    [Theory]
    [InlineData("organizationUnit")]
    [InlineData("subOrganizationUnit")]
    [InlineData("organizationData")]
    [InlineData("organizationDataGroup")]
    [InlineData("application")]
    public async Task TestAssignEntityResponsibleFollowsTheConfigurationForEachTypeThatDeclaresResponsible(string type)
    {
        // Configuration 2.10 gives these five types a multi-valued Definition(person) 'responsible': each is accepted, read
        // from the configuration the server answers, never from a list in the client.
        var (rig, f, _) = EntityRig();
        f.Configuration.Definitions[type] = ResponsibleDefinition();
        f.AddEntity(80, type, "Unit of " + type, null);
        var saves = SaveLikeTheServer(f);

        var answer = await rig.CallAsync(Assign, ResponsibleArguments(f, 80, 3));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(("responsible", "3"), Assert.Single(saves).Sent.EntitiesProperties
            .Where(p => p.Type == "responsible").Select(p => (p.Type, p.Value)).Single());
    }

    public static TheoryData<string, string> TypesWithoutResponsible()
    {
        var data = new TheoryData<string, string>();
        foreach (var tool in new[] { Assign, Unassign })
        foreach (var type in new[] { "businessProcess", "subProcess", "activity", "itService", "team" })
            data.Add(tool, type);
        return data;
    }

    [Theory]
    [MemberData(nameof(TypesWithoutResponsible))]
    public async Task TestTheResponsibleToolsRefuseATypeWithoutResponsible(string tool, string type)
    {
        // A process has no responsible in 2.10 (S75 O3); an IT service's person is technicalOwner, a team's leader and
        // members: none of them is 'responsible', so none is written.
        var (rig, f, prompter) = EntityRig();
        var person = new EntityType { Type = "Definition(person)", Nullable = true, DefaultValue = "", MaxSize = 250 };
        f.Configuration.Definitions["subProcess"] = new EntityDefinition
        {
            Properties = new Dictionary<string, EntityType> { ["name"] = new() { Type = "String", Nullable = false, MaxSize = 250 } }
        };
        f.Configuration.Definitions["itService"] = new EntityDefinition
        {
            Properties = new Dictionary<string, EntityType>
            {
                ["name"] = new() { Type = "String", Nullable = false, MaxSize = 250 },
                ["technicalOwner"] = new() { Type = "Definition(person)", Nullable = false, DefaultValue = "", MaxSize = 250 }
            }
        };
        f.Configuration.Definitions["team"] = new EntityDefinition
        {
            Properties = new Dictionary<string, EntityType>
            {
                ["name"] = new() { Type = "String", Nullable = false, MaxSize = 250 },
                ["leader"] = person,
                ["members"] = new() { Type = "Definition(person)", Multiple = true, Nullable = true, DefaultValue = "", MaxSize = 250 }
            }
        };
        var entityId = 5;
        if (type != "businessProcess")
        {
            var entity = f.AddEntity(81, type, "A " + type, null);
            entity.EntitiesProperties.Add(new EntitiesProperty { Id = 811, Type = "isActive", Name = "isActive-81", Value = "True" });
            entityId = 81;
        }

        var answer = await rig.CallAsync(tool, ResponsibleArguments(f, entityId, 3));

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Contains($"gives a {type} no responsible", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("single")]
    [InlineData("team_typed")]
    [InlineData("unreviewed")]
    [InlineData("members_only")]
    public async Task TestTheResponsibleToolsNeverGuessWhichFieldHoldsTheResponsible(string shape)
    {
        // A single-valued responsible, one that references teams, a person field off the reviewed lists (get_entity would
        // withhold it, the version would not cover it), or only a team's 'members': all refused, nothing guessed.
        var (rig, f, prompter) = EntityRig();
        var unit = f.Configuration.Definitions["organizationUnit"].Properties;
        var many = new EntityType { Type = "Definition(person)", Multiple = true, Nullable = true, MaxSize = 250 };
        switch (shape)
        {
            case "single":
                unit["responsible"].Multiple = false;
                break;
            case "team_typed":
                unit["responsible"].Type = "Definition(team)";
                break;
            case "unreviewed":
                unit.Remove("responsible");
                unit["coResponsible"] = many;
                break;
            default:
                unit.Remove("responsible");
                unit["members"] = many;
                break;
        }

        foreach (var tool in new[] { Assign, Unassign })
        {
            var answer = await rig.CallAsync(tool, ResponsibleArguments(f, 4, 3));
            Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        }
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- refused before the user is asked, nothing written --------------------------------------------------------------

    /// <summary>(tool, entity, person_ids as JSON, status): each guard, at the entity's current version.</summary>
    public static TheoryData<string, int, string, string> ResponsibleRefusals() => new()
    {
        { Assign, 3, "[3]", AgentToolErrors.Refused },          // a person's record as the entity
        { Unassign, 3, "[3]", AgentToolErrors.Refused },
        { Assign, 999, "[3]", AgentToolErrors.NotFound },       // no such entity
        { Assign, 4, "[999]", AgentToolErrors.NotFound },       // no such person
        { Assign, 4, "[2]", AgentToolErrors.NotFound },         // an application: not a person, the same answer
        { Assign, 4, "[4]", AgentToolErrors.NotFound },         // the unit itself
        { Unassign, 4, "[2]", AgentToolErrors.NotFound },
        { Assign, 4, "[]", AgentToolErrors.Invalid },           // none
        { Assign, 4, "[3,3]", AgentToolErrors.Invalid },        // an id twice
        { Assign, 4, "[\"3\"]", AgentToolErrors.Invalid },      // not an integer
        { Assign, 4, "[0]", AgentToolErrors.Invalid },          // not a positive id
        { Assign, 4, "[100,101,102,103,104,105]", AgentToolErrors.Invalid }, // over 5
        { Unassign, 4, "[3]", AgentToolErrors.Invalid }         // not responsible now
    };

    [Theory]
    [MemberData(nameof(ResponsibleRefusals))]
    public async Task TestTheResponsibleToolsRefuseWhatTheEntitiesScreenWouldNotOfferWithoutADialog(string tool, int entityId,
        string people, string status)
    {
        var (rig, f, prompter) = EntityRig();
        var arguments = ResponsibleArguments(f, entityId);
        arguments["person_ids"] = JsonNode.Parse(people);

        var answer = await rig.CallAsync(tool, arguments);

        Assert.True(answer.IsError, answer.Body);
        Assert.Equal(status, answer.Status);
        Assert.Contains("Nothing was written", (string?)answer.Structured["message"]);
        Assert.Equal(2, answer.Structured.Count);               // the uniform refusal: status and message only
        Assert.DoesNotContain("Ana", answer.Body, StringComparison.Ordinal);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData(Assign)]
    [InlineData(Unassign)]
    public async Task TestTheResponsibleToolsAnswerANonPersonAndAMissingIdWithTheSameSentence(string tool)
    {
        // No oracle by type (the M78 AssigneeAsync precedent): an id that is an application and an id NetRisk does not have
        // get byte-identical answers, so the agent learns nothing about what an id that is not a person is.
        var (missingRig, missing, _) = EntityRig();
        var (applicationRig, application, _) = EntityRig();
        application.AddEntity(77, "application", "Ledger", null);

        var none = await missingRig.CallAsync(tool, ResponsibleArguments(missing, 4, 77));
        var other = await applicationRig.CallAsync(tool, ResponsibleArguments(application, 4, 77));

        Assert.Equal(AgentToolErrors.NotFound, none.Status);
        Assert.Equal("NetRisk has no person #77 visible to this user. Nothing was written.", (string?)none.Structured["message"]);
        Assert.Equal(none.Body, other.Body);

        // Nor through the classification: a withheld application answers not_found, as a missing id does — never withheld.
        var world = new ClassifiedWorld();
        var arguments = world.EditArguments(tool, excluded: false);
        arguments["person_ids"] = new JsonArray(20);
        var withheld = await world.Rig(Approving()).CallAsync(tool, arguments);
        Assert.Equal(AgentToolErrors.NotFound, withheld.Status);
        Assert.DoesNotContain(ClassifiedWorld.Marker, withheld.Body, StringComparison.Ordinal);
        world.AssertNothingWritten();
    }

    [Theory]
    [InlineData("missing_required")]
    [InlineData("several_single_values")]
    public async Task TestTheResponsibleToolsRefuseAnEntityTheServerWouldNotSaveWithoutADialog(string problem)
    {
        var (rig, f, prompter) = EntityRig();
        if (problem == "missing_required")
            f.Finance.EntitiesProperties.Remove(f.Finance.EntitiesProperties.Single(p => p.Type == "name"));
        else
            f.Finance.EntitiesProperties.Add(new EntitiesProperty { Id = 49, Type = "name", Name = "name-4b", Value = "Treasury" });

        var answer = await rig.CallAsync(Assign, ResponsibleArguments(f, 4, 3));

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Contains("NetRisk would refuse to save this entity", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData(Assign)]
    [InlineData(Unassign)]
    public async Task TestTheResponsibleToolsRefuseAMissingAStaleAndAForgedVersion(string tool)
    {
        var (rig, f, prompter) = EntityRig();
        var arguments = f.ArgumentsFor(tool);
        var missing = await rig.CallAsync(tool, With(arguments, "version", null));
        var forged = await rig.CallAsync(tool, With(arguments, "version", "anything"));
        f.Finance.Updated = f.Finance.Updated.AddMinutes(1); // someone saved the unit after the agent read it

        var stale = await rig.CallAsync(tool, arguments);

        Assert.Equal(AgentToolErrors.Invalid, missing.Status);
        Assert.Equal(AgentToolErrors.Invalid, forged.Status);
        Assert.Equal(AgentToolErrors.Stale, stale.Status);
        Assert.Contains("Read it again with get_entity", (string?)stale.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- what the user saw is what is written ----------------------------------------------------------------------------

    [Fact]
    public async Task TestAssignEntityResponsibleRefusesAPersonRenamedWhileTheDialogWasOpen()
    {
        // The dialog named "Ana"; renamed meanwhile, the user approved someone who no longer reads so.
        var f = new AgentEditFixtures();
        var (rig, _, prompter) = EntityRig(_ =>
        {
            f.Person.EntitiesProperties.Single(p => p.Type == "name").Value = "Ana Souza";
            return true;
        }, f);

        var answer = await rig.CallAsync(Assign, ResponsibleArguments(f, 4, 3));

        Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAssignEntityResponsibleRefusesAPersonDeletedWhileTheDialogWasOpen()
    {
        var f = new AgentEditFixtures();
        var (rig, _, prompter) = EntityRig(_ =>
        {
            f.EntityMap.Remove(f.Person);
            return true;
        }, f);

        var answer = await rig.CallAsync(Assign, ResponsibleArguments(f, 4, 3));

        Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAssignEntityResponsibleWithheldWhenThePersonWasClassifiedWhileTheDialogWasOpen()
    {
        // A person filed under the portal application, whose level (12) is made sensitive while the dialog is open: the
        // person's own version does not move, so only a fresh classification view after the approval sees it.
        var world = new ClassifiedWorld();
        var arguments = world.EditArguments(Assign, excluded: false);
        world.Entities.Add(AgentDataClassExclusionTest.Entity(52, "person", "Carla Dias", 22));
        arguments["person_ids"] = new JsonArray(52);
        var prompter = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                world.Entities[world.Entities.FindIndex(e => e.Id == 12)] =
                    AgentDataClassExclusionTest.Entity(12, "securityClassificationLevel", "Internal", 10, ("sensitive", "True"));
                return Task.FromResult(true);
            }
        };

        var answer = await world.Rig(prompter).CallAsync(Assign, arguments);

        Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain("Carla", answer.Body, StringComparison.Ordinal);
        world.AssertNothingWritten();
    }

    // ---- the approval gate --------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(Assign)]
    [InlineData(Unassign)]
    public async Task TestTheResponsibleToolsDeclinedWriteNothing(string tool)
    {
        var (rig, f, prompter) = EntityRig(_ => false);

        var answer = await rig.CallAsync(tool);

        Assert.Equal(AgentToolErrors.WriteDenied, answer.Status);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
        Assert.Contains(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.WriteDeclined && e.Detail.StartsWith(tool + ":"));
    }

    [Theory]
    [InlineData(Assign)]
    [InlineData(Unassign)]
    public async Task TestTheResponsibleToolsNotConfirmedInTimeWriteNothing(string tool)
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
        var arguments = f.ArgumentsFor(tool);
        arguments["agent_key"] = key;

        var response = await rig.SendAsync(AgentRig.Post(AgentRig.ToolCall(1, tool, arguments.ToJsonString())));

        var result = JsonNode.Parse(response.Body)!["result"]!["structuredContent"]!.AsObject();
        Assert.Equal(AgentToolErrors.NotConfirmed, (string?)result["status"]);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData(Assign)]
    [InlineData(Unassign)]
    public async Task TestTheResponsibleToolsWaitForTheUserEvenWhenTheLeaseDoesNotAsk(string tool)
    {
        // Regression guard for the approval gate: a lease without confirm-each-write and no approval queue running —
        // nobody can be asked, so nothing is written. A tool registered without AlwaysConfirms would write here.
        var (rig, f) = Rig();

        var answer = await rig.CallAsync(tool);

        Assert.Equal(AgentToolErrors.NotConfirmed, answer.Status);
        AssertNothingWritten(f);

        // And with the queue running under that same lease, the user is asked before anything is written.
        var g = new AgentEditFixtures();
        var prompter = Approving();
        var asking = new AgentRig(prompter: prompter, tools: AgentAllTools.Catalog(g), user: AgentReadRig.Everything());
        var (agent, key) = asking.RegisterApproved();
        asking.Grant(agent, 1, AgentAccessMode.ReadWrite, confirmEachWrite: false);
        asking.Approvals.Start();
        var arguments = g.ArgumentsFor(tool);
        arguments["agent_key"] = key;
        var response = await asking.SendAsync(AgentRig.Post(AgentRig.ToolCall(1, tool, arguments.ToJsonString())));
        Assert.DoesNotContain("\"isError\":true", response.Body);
        Assert.Single(prompter.WritePrompts);
        await g.Entities.Received(1).SaveEntityAsync(Arg.Any<EntityDto>());
    }

    [Theory]
    [InlineData(Assign)]
    [InlineData(Unassign)]
    public void TestTheRegistryRefusesAResponsibleToolWithoutTheApprovalGate(string name)
    {
        // The inventory pins AlwaysConfirms by name (M72 D1): the same tool composed without it is refused wherever it is
        // composed, so it can never run under a lease that does not confirm each write.
        var real = new AgentEditFixtures().Catalog().OfType<IAgentEditTool>().Single(t => t.Name == name);
        Assert.True(real.AlwaysConfirms && !real.CreatesItems && !real.CountsTowardsWriteBudget);
        Assert.True(AgentToolInventory.Reviewed[name].AlwaysConfirms);
        var quiet = new AgentEditTool(name, real.Description, real.Permission, real.InputSchema(),
            (_, _, _) => throw new InvalidOperationException("never prepared here"), alwaysConfirms: false,
            resultType: typeof(AgentEntityResponsibleResult));

        var error = Assert.Throws<ArgumentException>(() =>
            new AgentToolRegistry(new IAgentTool[] { quiet }, McpDispatcher.BootstrapToolNames));
        Assert.Contains("confirm", error.Message);
    }

    [Theory]
    [InlineData("none", Assign, "access_expired")]
    [InlineData("read", Assign, "read_only")]
    [InlineData("none", Unassign, "access_expired")]
    [InlineData("read", Unassign, "read_only")]
    public async Task TestTheResponsibleToolsWithoutAReadWriteLeaseAreRefusedBeforeAnyRead(string lease, string tool, string status)
    {
        var (rig, f) = RigUnder(lease);

        var answer = await rig.CallAsync(tool);

        Assert.True(answer.IsError);
        Assert.Equal(status, answer.Status);
        Assert.Contains("mode read_write", (string?)answer.Structured["message"]);
        Assert.Empty(f.Entities.ReceivedCalls()); // refused before the tool's first read of the entity map
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAnAssignmentSpendsNoWriteBudgetAndStillAsksOnceTheBudgetIsUsedUp()
    {
        // A lease without confirm-each-write: 19 notes go through unasked; the assignment asks (always) and spends nothing,
        // so the next note is the 20th write and still goes unasked; the 21st asks; an unassignment after that still asks.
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
        await Call(Assign);
        Assert.Single(prompter.WritePrompts);
        await Call("add_finding_note");                  // the 20th write: still within the budget
        Assert.Single(prompter.WritePrompts);
        await Call("add_finding_note");                  // the 21st: past the budget, asks
        Assert.Equal(2, prompter.WritePrompts.Count);
        await Call(Unassign);
        Assert.Equal(3, prompter.WritePrompts.Count);
    }

    // ---- a person by name only ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestTheResponsibleDialogShowsThePersonByNameOnlyAndNeverContactOrLinkData()
    {
        // A person who has left (linkStatus left) is named as on the screen (S75 O6, the default: nothing beyond the name is
        // read); her e-mail, phone and employment link appear nowhere — dialog, answer, refusal or audit.
        var (rig, f, prompter) = EntityRig();
        var secrets = new[] { ("phoneNumber", "+55 21 98888-7777"), ("linkType", "employee-ZQX"), ("linkStatus", "left-ZQX"),
            ("leftAt", "2026-06-30T00:00:00Z") };
        foreach (var (type, value) in secrets)
            f.Person.EntitiesProperties.Add(new EntitiesProperty { Id = 300 + f.Person.EntitiesProperties.Count, Type = type, Name = type + "-3", Value = value });
        var hidden = secrets.Select(s => s.Item2).Append("ana@example.test").Append("ZQX").ToArray();
        SaveLikeTheServer(f);

        var assigned = await rig.CallAsync(Assign, ResponsibleArguments(f, 4, 3));
        var refused = await rig.CallAsync(Assign, ResponsibleArguments(f, 4, 3, 3)); // a refusal names no one either
        var unassigned = await rig.CallAsync(Unassign, ResponsibleArguments(f, 4, 3));

        Assert.Equal("assigned", (string?)assigned.Data!["outcome"]);
        Assert.Equal("unassigned", (string?)unassigned.Data!["outcome"]);
        Assert.Equal(AgentToolErrors.Invalid, refused.Status);
        Assert.Equal("“Ana” (#3)", prompter.WritePrompts[0].Changes.Single(c => c.Field == "assigned responsible #3").After);
        var shown = prompter.WritePrompts.SelectMany(p => p.Changes.SelectMany(c => new[] { c.Field, c.Before ?? "", c.After ?? "" })
            .Append(p.ItemLabel)).ToList();
        var everything = shown.Concat(new[] { assigned.Body, refused.Body, unassigned.Body })
            .Concat(rig.Rig.Audit.Events.Select(e => e.Detail)).ToList();
        foreach (var value in hidden)
            Assert.DoesNotContain(everything, text => text.Contains(value, StringComparison.Ordinal));
        foreach (var answer in new[] { assigned, refused, unassigned })
            Assert.DoesNotContain("Ana", answer.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestTheResponsibleDialogNamesTheParentOnlyForHomonyms()
    {
        // Two people called Bruno Reis (one spelled with other spacing and case) under different units: each is shown with
        // the unit its record sits under; Carla, whose name nobody shares, by name and id only.
        var (rig, f, prompter) = EntityRig();
        f.AddEntity(8, "organizationUnit", "Legal", null);
        f.AddEntity(6, "person", "Bruno Reis", 4);
        f.AddEntity(7, "person", "bruno  REIS", 8);
        f.AddEntity(9, "person", "Carla Dias", 8);
        Responsible(f.Finance, 7);

        var answer = await rig.CallAsync(Assign, ResponsibleArguments(f, 4, 6, 9));

        Assert.False(answer.IsError, answer.Body);
        var changes = Assert.Single(prompter.WritePrompts).Changes;
        Assert.Equal("“bruno REIS” (#7) — under “Legal”", changes.Single(c => c.Field == "responsible now").Before);
        Assert.Equal("“Bruno Reis” (#6) — under “Finance”", changes.Single(c => c.Field == "assigned responsible #6").After);
        Assert.Equal("“Carla Dias” (#9)", changes.Single(c => c.Field == "assigned responsible #9").After);
        Assert.DoesNotContain("Legal", answer.Body, StringComparison.Ordinal);
    }

    // ---- the surface ----------------------------------------------------------------------------------------------------

    [Fact]
    public void TestTheResponsibleToolsTakeExactlyTheirArgumentsAndMirrorTheScreensRoutes()
    {
        foreach (var name in new[] { Assign, Unassign })
        {
            var tool = Assert.IsAssignableFrom<IAgentEditTool>(new AgentEditFixtures().Catalog().Single(t => t.Name == name));
            var schema = tool.InputSchema();
            Assert.Equal(new[] { "entity_id", "person_ids", "version" },
                schema["properties"]!.AsObject().Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal));
            Assert.Equal(new[] { "entity_id", "person_ids", "version" },
                schema["required"]!.AsArray().Select(r => (string)r!).OrderBy(k => k, StringComparer.Ordinal));
            var ids = schema["properties"]!["person_ids"]!.AsObject();
            Assert.Equal((1, 5, true, "integer", 1), ((int)ids["minItems"]!, (int)ids["maxItems"]!, (bool)ids["uniqueItems"]!,
                (string?)ids["items"]!["type"], (int)ids["items"]!["minimum"]!));
            Assert.Equal(AgentEditLimits.VersionLength, (int)schema["properties"]!["version"]!["maxLength"]!);
            // PUT /Entities/{id}: entities_manage; never the third line (ThirdLineReadOnlyRequirement).
            Assert.Equal("permission entities_manage and not the third line", tool.Permission.Description);
            Assert.Equal(typeof(AgentEntityResponsibleResult), tool.ResultType);
            Assert.True(tool.AlwaysConfirms && !tool.CreatesItems && !tool.CountsTowardsWriteBudget, name);
            Assert.Contains("approves every change on screen", tool.Description);
        }
    }

    [Theory]
    [InlineData("Localization.resx")]
    [InlineData("Localization.en-US.resx")]
    [InlineData("Localization.pt-BR.resx")]
    public void TestEverySideEffectKeyOfTheResponsibleToolsResolvesIn(string file)
    {
        // A key that resolves nowhere renders as its own name: a dialog that would not say what the change does.
        var values = System.Xml.Linq.XDocument.Load(GUIClient.Tests.Resources.EntityConfigurationSchema.ResourcePath(file)).Root!
            .Elements("data").ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");

        foreach (var key in AgentEntityResponsibleTools.SideEffectKeys)
            Assert.False(string.IsNullOrWhiteSpace(values.GetValueOrDefault(key)), $"{file} does not declare {key}");
    }
}
