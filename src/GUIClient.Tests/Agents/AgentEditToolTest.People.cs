using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Xml.Linq;
using DAL.Entities;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using GUIClient.Agents.ReadTools;
using GUIClient.Tests.Resources;
using Model.Entities;
using Model.Exceptions;
using Model.IncidentResponsePlan;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M99 (T632–T634, S80): search_people, get_person, update_person and delete_person over the person's record — the
/// entity of type person — never a login account. The fixture person Ana (3) holds plan tasks 11, 12 and 21; the spare
/// person Rui (95) under the Finance unit (4) holds nothing. Contact values go in, never out; refusals name ids only.
/// </summary>
public partial class AgentEditToolTest
{
    private const string SearchPeople = AgentPersonTools.SearchToolName;
    private const string GetPerson = AgentPersonTools.GetToolName;
    private const string UpdatePerson = AgentPersonTools.UpdateToolName;
    private const string DeletePerson = AgentPersonTools.DeleteToolName;

    private static JsonObject PersonDeletion(Entity person, int count) => new()
    {
        ["person_id"] = person.Id, ["version"] = AgentVersions.Entity(person), ["expected_dependant_count"] = count
    };

    private static EntitiesProperty Email(int personId, string value) =>
        new() { Id = personId * 10 + 1, Type = "email", Name = "email-" + personId, Value = value };

    // ---- search_people and get_person (T632) ----------------------------------------------------------------------------

    [Fact]
    public async Task TestSearchPeopleListsPeopleOnlyByNameOrUnitAndNeverAContactValue()
    {
        var f = new AgentEditFixtures();
        f.SparePerson().EntitiesProperties.Add(Email(95, "rui.costa@example.org"));

        var all = await ReadsOver(f).CallAsync(SearchPeople, new JsonObject());
        var byName = await ReadsOver(f).CallAsync(SearchPeople, new JsonObject { ["query"] = "RUI" });
        var byUnit = await ReadsOver(f).CallAsync(SearchPeople, new JsonObject { ["parent_id"] = 4 });

        Assert.False(all.IsError, all.Body);
        Assert.Equal(new[] { 3, 95 }, all.Data!["items"]!.AsArray().Select(n => (int)n!["id"]!)); // not 1, 2, 4 or 5
        Assert.Equal(new[] { 95 }, byName.Data!["items"]!.AsArray().Select(n => (int)n!["id"]!));
        Assert.Equal(new[] { 95 }, byUnit.Data!["items"]!.AsArray().Select(n => (int)n!["id"]!));
        Assert.Equal(("Rui Costa", 4), ((string?)byUnit.Data!["items"]![0]!["name"], (int)byUnit.Data!["items"]![0]!["parent_id"]!));
        foreach (var answer in new[] { all, byName, byUnit })
        {
            Assert.DoesNotContain("@example", answer.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("Payroll", answer.Body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task TestGetPersonReturnsTheNameAndCountsEveryOtherFieldAsWithheld()
    {
        var f = new AgentEditFixtures();
        f.Person.EntitiesProperties.Add(new EntitiesProperty { Id = 32, Type = "phoneNumber", Name = "phoneNumber-3", Value = "+1 555 0100" });
        // A field another entity type may show (description is on the safe list) is still withheld on a person's record.
        f.Person.EntitiesProperties.Add(new EntitiesProperty { Id = 33, Type = "description", Name = "description-3", Value = "Leads the night shift" });

        var answer = await ReadsOver(f).CallAsync(GetPerson, new JsonObject { ["person_id"] = 3 });

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal((3, "Ana"), ((int)answer.Data!["id"]!, (string?)answer.Data["name"]));
        Assert.Equal(3, (int)answer.Data["withheld_fields"]!);
        Assert.Equal(3, (int)answer.Structured["withheld_personal_fields"]!);
        Assert.DoesNotContain("night shift", answer.Body, StringComparison.Ordinal);
        Assert.Equal(AgentVersions.Entity(f.Person), (string?)answer.Data["version"]);
        Assert.DoesNotContain("ana@example.test", answer.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("555 0100", answer.Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1)]   // an application
    [InlineData(4)]   // a unit
    [InlineData(999)] // nothing
    public async Task TestGetPersonAnswersNotFoundForAnythingButAPerson(int id)
    {
        var f = new AgentEditFixtures();

        var answer = await ReadsOver(f).CallAsync(GetPerson, new JsonObject { ["person_id"] = id });

        Assert.Equal(AgentToolErrors.NotFound, answer.Status);
        Assert.DoesNotContain("Payroll", answer.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Finance", answer.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestGetPersonListsWhatRefusesTheDeletionOnlyForWhoMayDeleteAndFailingReadsDropIt()
    {
        var f = new AgentEditFixtures();

        var read = await ReadsOver(f).CallAsync(GetPerson, new JsonObject { ["person_id"] = 3 });
        var thirdLine = await ReadsOver(f, ThirdLineUser()).CallAsync(GetPerson, new JsonObject { ["person_id"] = 3 });
        var lacking = await ReadsOver(f, Lacking("incident_management")).CallAsync(GetPerson, new JsonObject { ["person_id"] = 3 });
        f.Plans.GetAllAsync().Returns(Task.FromResult<List<IncidentResponsePlan>>(null!));
        var failing = await ReadsOver(f).CallAsync(GetPerson, new JsonObject { ["person_id"] = 3 });

        Assert.False(read.IsError, read.Body);
        Assert.Equal(1, (int)read.Data!["total_dependants"]!); // the e-mail, erased with the record
        var dependants = read.Data["dependants"]!;
        Assert.True((bool)dependants["deletion_refused"]!);
        Assert.Equal(new[] { (1, 11), (1, 12), (2, 21) },
            dependants["assigned_tasks"]!.AsArray().Select(t => ((int)t!["plan_id"]!, (int)t["task_id"]!)));
        Assert.Empty(dependants["incident_ids"]!.AsArray());
        foreach (var answer in new[] { thirdLine, lacking, failing })
        {
            Assert.False(answer.IsError, answer.Body); // the person still reads
            Assert.Null(answer.Data!["total_dependants"]);
            Assert.Null(answer.Data!["dependants"]);
        }
    }

    [Fact]
    public async Task TestGetPersonCountsWhatDeletePersonErasesAndTheVersionAndCountAreTheOnesItTakes()
    {
        var f = new AgentEditFixtures();
        f.SparePerson().EntitiesProperties.Add(Email(95, "rui.costa@example.org"));

        var read = await ReadsOver(f).CallAsync(GetPerson, new JsonObject { ["person_id"] = 95 });
        Assert.False(read.IsError, read.Body);
        Assert.False((bool)read.Data!["dependants"]!["deletion_refused"]!);

        var (rig, _, prompter) = Approved(f);
        var deleted = await rig.CallAsync(DeletePerson, new JsonObject
        {
            ["person_id"] = 95, ["version"] = (string?)read.Data["version"],
            ["expected_dependant_count"] = (int)read.Data["total_dependants"]!
        });

        Assert.False(deleted.IsError, deleted.Body);
        Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[] { 95 }, f.DeletedEntities);
    }

    [Fact]
    public async Task TestAPersonUnderAWithheldEntityIsWithheldFromGetPerson()
    {
        var world = new ClassifiedWorld();
        world.Entities.Add(AgentDataClassExclusionTest.Entity(51, "person", ClassifiedWorld.Marker + " person", 20));

        var answer = await world.Rig().CallAsync(GetPerson, new JsonObject { ["person_id"] = 51 });

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
    }

    // ---- update_person (T633) -------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestUpdatePersonWritesTheNameAndContactThroughTheScreensSaveAndAnswersFieldNamesOnly()
    {
        var (rig, f, prompter) = Approved();
        var saves = SaveLikeTheServer(f);
        var arguments = With(With(f.ArgumentsFor(UpdatePerson), "email", "ana.ribeiro@example.org"), "phone_number", "+1 (555) 0100");

        var answer = await rig.CallAsync(UpdatePerson, arguments);

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("updated", (string?)answer.Data!["outcome"]);
        Assert.Equal(new[] { "name", "email", "phoneNumber" }, answer.Data["changed_fields"]!.AsArray().Select(n => (string)n!));
        Assert.Equal(AgentVersions.Entity(f.Person), (string?)answer.Data["version"]); // the read-back
        foreach (var value in new[] { "ana@example.test", "ana.ribeiro@example.org", "(555) 0100" })
            Assert.DoesNotContain(value, answer.Body, StringComparison.Ordinal);

        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[]
        {
            new AgentFieldChange("name", "Ana", "Ana Ribeiro"),
            new AgentFieldChange("email", "ana@example.test", "ana.ribeiro@example.org"),
            new AgentFieldChange("phoneNumber", null, "+1 (555) 0100")
        }, prompt.Changes);
        Assert.Equal(AgentPersonTools.UpdateSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(new AgentItemRef(AgentItemKinds.Entity, 3), prompt.Item);

        var (sent, agent) = Assert.Single(saves);
        Assert.Equal(rig.Agent.Id, agent);
        Assert.Equal((3, "person", "Active"), (sent.Id, sent.DefinitionName, sent.Status));
        Assert.Equal(new[]
        {
            (30, "name-3", "name", "Ana Ribeiro"), (31, "email-3", "email", "ana.ribeiro@example.org"),
            (0, "phoneNumber-3", "phoneNumber", "+1 (555) 0100")
        }, sent.EntitiesProperties.Select(p => (p.Id, p.Name, p.Type, p.Value)));
        Assert.Empty(f.Users.ReceivedCalls());
    }

    [Fact]
    public async Task TestUpdatePersonAlwaysWritesAContactValueEvenTheOneStoredButSkipsAnUnchangedName()
    {
        // "unchanged" for a contact value would tell the agent what NetRisk holds.
        var (rig, f, prompter) = Approved();
        var saves = SaveLikeTheServer(f);
        var arguments = new JsonObject { ["person_id"] = 3, ["version"] = AgentVersions.Entity(f.Person), ["email"] = "ana@example.test" };

        var same = await rig.CallAsync(UpdatePerson, arguments);
        var name = await rig.CallAsync(UpdatePerson, new JsonObject
        {
            ["person_id"] = 3, ["version"] = AgentVersions.Entity(f.Person), ["name"] = "Ana"
        });

        Assert.False(same.IsError, same.Body);
        Assert.Equal("updated", (string?)same.Data!["outcome"]);
        Assert.Equal(new AgentFieldChange("email", "ana@example.test", "ana@example.test"), Assert.Single(prompter.WritePrompts[0].Changes));
        Assert.Single(saves);
        Assert.False(name.IsError, name.Body);
        Assert.Equal("unchanged", (string?)name.Data!["outcome"]);
        Assert.Single(saves);
    }

    [Theory]
    [InlineData("email", "not-an-address")]
    [InlineData("email", "someone@localhost")]
    [InlineData("email", "")]
    [InlineData("phone_number", "call-me-later")]
    [InlineData("phone_number", "99")]
    [InlineData("phone_number", "+1+5550100")]
    [InlineData("phone_number", "123456789012345678901")]
    [InlineData("phone_number", "")]
    [InlineData("name", "Ana\nRibeiro")]
    [InlineData("name", "")]
    public async Task TestUpdatePersonRefusesAnInvalidOrEmptyValueWithoutRepeatingIt(string argument, string value)
    {
        var (rig, f, prompter) = Approved();
        var arguments = new JsonObject { ["person_id"] = 3, ["version"] = AgentVersions.Entity(f.Person), [argument] = value };

        var answer = await rig.CallAsync(UpdatePerson, arguments);

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        if (value.Length > 0) Assert.DoesNotContain(value, (string?)answer.Structured["message"], StringComparison.Ordinal);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestUpdatePersonRefusesNothingToChangeAnythingButAPersonAndAStaleVersion()
    {
        var (rig, f, prompter) = Approved();

        var nothing = await rig.CallAsync(UpdatePerson, new JsonObject { ["person_id"] = 3, ["version"] = AgentVersions.Entity(f.Person) });
        var application = await rig.CallAsync(UpdatePerson, new JsonObject
        {
            ["person_id"] = 1, ["version"] = AgentVersions.Entity(f.Entity), ["name"] = "Ana Ribeiro"
        });
        var missing = await rig.CallAsync(UpdatePerson, With(f.ArgumentsFor(UpdatePerson), "person_id", 999));
        var arguments = f.ArgumentsFor(UpdatePerson);
        f.Person.Updated = new DateTime(2026, 12, 1);
        var stale = await rig.CallAsync(UpdatePerson, arguments);

        Assert.Equal(AgentToolErrors.Invalid, nothing.Status);
        Assert.Equal(AgentToolErrors.NotFound, application.Status);
        Assert.Equal(AgentToolErrors.NotFound, missing.Status);
        Assert.Equal(AgentToolErrors.Stale, stale.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("no person type")]
    [InlineData("no phone field")]
    [InlineData("two e-mails")]
    [InlineData("withheld name")]
    public async Task TestUpdatePersonRefusesWhatTheScreenCannotShowOrTheAgentCannotRead(string world)
    {
        var (rig, f, prompter) = Approved();
        switch (world)
        {
            case "no person type": f.Configuration.Definitions.Remove("person"); break;
            case "no phone field": f.Configuration.Definitions["person"].Properties.Remove("phoneNumber"); break;
            case "two e-mails": f.Person.EntitiesProperties.Add(new EntitiesProperty { Id = 33, Type = "email", Name = "email-3b", Value = "a@example.test" }); break;
            case "withheld name": f.Person.EntitiesProperties.First(p => p.Type == "name").Value = "vault:v1:people/ana"; break;
        }
        var arguments = new JsonObject { ["person_id"] = 3, ["version"] = AgentVersions.Entity(f.Person) };
        arguments[world == "withheld name" ? "name" : world == "two e-mails" ? "email" : "phone_number"] =
            world == "withheld name" ? "Ana Ribeiro" : world == "two e-mails" ? "ana.ribeiro@example.org" : "+1 555 0100";

        var answer = await rig.CallAsync(UpdatePerson, arguments);

        Assert.Equal(world switch
        {
            "two e-mails" => AgentToolErrors.Invalid,
            "withheld name" => AgentToolErrors.Refused,
            _ => AgentToolErrors.RefusedByRule
        }, answer.Status);
        Assert.DoesNotContain("vault:v1", answer.Body, StringComparison.Ordinal);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("declined")]
    [InlineData("changed")]
    [InlineData("deleted")]
    public async Task TestUpdatePersonDeclinedOrChangedWhileTheDialogWasOpenWritesNothing(string what)
    {
        var f = new AgentEditFixtures();
        var prompter = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                if (what == "changed") f.Person.Updated = new DateTime(2026, 12, 1);
                if (what == "deleted") f.EntityMap.Remove(f.Person);
                return Task.FromResult(what != "declined");
            }
        };
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var answer = await rig.CallAsync(UpdatePerson, f.ArgumentsFor(UpdatePerson));

        Assert.True(answer.IsError, answer.Body);
        if (what == "changed") Assert.Equal(AgentToolErrors.Stale, answer.Status);
        if (what == "deleted") Assert.Equal(AgentToolErrors.NotFound, answer.Status);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestUpdatePersonNeedsEntitiesManageAndNotTheThirdLine()
    {
        foreach (var user in new[] { Lacking(EntityPermissions.Manage), ThirdLineUser() })
        {
            var f = new AgentEditFixtures();
            var prompter = Approving();
            var rig = AgentReadRig.OverAllFixtures(user: user, edits: f, prompter: prompter);

            var answer = await rig.CallAsync(UpdatePerson, f.ArgumentsFor(UpdatePerson));

            Assert.Equal("forbidden", answer.Status);
            Assert.DoesNotContain(UpdatePerson, await rig.ListAsync());
            Assert.Empty(prompter.WritePrompts);
            AssertNothingWritten(f);
        }
    }

    // ---- delete_person (T634) -------------------------------------------------------------------------------------------

    /// <summary>
    /// T658 (S80 O4): deleting a person's entity leaves the values the record held in <c>audit_logs</c> until the audit
    /// retention pass removes them (docs/features/entity-history.md §5), so neither the dialog nor the tool may claim that
    /// the personal data is erased or that no copy is kept: the user would approve an erasure that does not happen.
    /// </summary>
    [Theory]
    [InlineData("Localization.resx", "audit trail keeps", "five years by default", new[] { "no copy", "erases", "erasing" })]
    [InlineData("Localization.en-US.resx", "audit trail keeps", "five years by default", new[] { "no copy", "erases", "erasing" })]
    [InlineData("Localization.pt-BR.resx", "trilha de auditoria guarda", "cinco anos por padrão",
        new[] { "não guarda cópia", "apaga dados", "apagá-los" })]
    public void TestDeletePersonsDialogSaysTheAuditTrailKeepsTheValuesAndClaimsNoErasureIn(string file, string keeps,
        string period, string[] claims)
    {
        var texts = XDocument.Load(EntityConfigurationSchema.ResourcePath(file)).Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string)d.Element("value")!, StringComparer.Ordinal);

        foreach (var key in AgentPersonTools.DialogKeys.Where(k => k.Contains("Delete", StringComparison.Ordinal)))
            foreach (var claim in claims)
                Assert.DoesNotContain(claim, texts[key], StringComparison.OrdinalIgnoreCase);
        // Both the line every deletion shows and the box the user ticks say what stays, and for how long.
        foreach (var key in new[] { AgentPersonTools.DeleteSideEffectsKey, AgentPersonTools.AckDeletePersonalDataKey })
        {
            Assert.Contains(keeps, texts[key], StringComparison.Ordinal);
            Assert.Contains(period, texts[key], StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TestDeletePersonTellsTheAgentWhatStaysAndClaimsNoErasure()
    {
        var tools = AgentAllTools.Catalog().Where(t => t.Name is "delete_person" or "get_person").ToList();
        Assert.Equal(2, tools.Count);

        foreach (var tool in tools)
            Assert.DoesNotContain("erase", tool.Description + tool.InputSchema().ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("audit trail keeps", tools.Single(t => t.Name == DeletePerson).Description, StringComparison.Ordinal);
        Assert.DoesNotContain("erase", AgentPersonTools.PersonalFieldsField, StringComparison.OrdinalIgnoreCase); // the dialog's row
    }

    [Fact]
    public async Task TestDeletePersonListsTheRecordAsksBothBoxesAndDeletesThroughTheEntitiesScreensCall()
    {
        var f = new AgentEditFixtures();
        var person = f.SparePerson();
        person.EntitiesProperties.Add(Email(95, "rui.costa@example.org"));
        var (rig, _, prompter) = Approved(f);

        var answer = await rig.CallAsync(DeletePerson, PersonDeletion(person, 1));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("deleted", (string?)answer.Data!["outcome"]);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("name", "Rui Costa", null), (AgentEntityTools.ParentField, "organizationUnit “Finance” (#4)", null),
            (AgentPersonTools.PersonalFieldsField, "1", "0")
        }, prompt.Changes.Select(c => (c.Field, c.Before, c.After)));
        Assert.Equal(new[] { AgentPersonTools.AckDeletePermanentKey, AgentPersonTools.AckDeletePersonalDataKey }, prompt.Acknowledgements);
        Assert.Equal(AgentPersonTools.DeleteSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(new AgentItemRef(AgentItemKinds.Entity, 95), prompt.Item);
        await f.Entities.Received(1).DeleteAsync(95);
        Assert.Equal(new[] { 95 }, f.DeletedEntities);
        Assert.Empty(f.Users.ReceivedCalls()); // never a login account (D5)
        foreach (var personal in new[] { "Rui Costa", "rui.costa@example.org", "Finance" })
            Assert.DoesNotContain(personal, answer.Body, StringComparison.Ordinal); // names to the user only
    }

    [Theory]
    [InlineData(1)]   // an application
    [InlineData(4)]   // a unit
    [InlineData(999)] // nothing
    public async Task TestDeletePersonAnswersNotFoundForAnythingButAPersonAndDeletesNothing(int id)
    {
        var (rig, f, prompter) = Approved();
        var target = f.EntityMap.FirstOrDefault(e => e.Id == id);

        var answer = await rig.CallAsync(DeletePerson, new JsonObject
        {
            ["person_id"] = id, ["version"] = AgentVersions.Entity(target ?? f.Entity), ["expected_dependant_count"] = 0
        });

        Assert.Equal(AgentToolErrors.NotFound, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
        Assert.Empty(f.Users.ReceivedCalls());
    }

    [Theory]
    [InlineData("child", "entity #96 under the record")]
    [InlineData("named", "entity #4 naming the person")]
    [InlineData("task", "response plan task #21 assigned")]
    [InlineData("reported", "incident #1 reported by or impacting")]
    [InlineData("impacted", "incident #1 reported by or impacting")]
    [InlineData("approved", "response plan #2 approved")]
    [InlineData("plan tested", "response plan #1 approved")]
    [InlineData("exercised", "response plan #3 approved")]
    [InlineData("reviewed", "response plan #2 approved")]
    [InlineData("task tested", "response plan #1 approved")]
    [InlineData("executed", "response plan #2 approved")]
    public async Task TestDeletePersonWhoStillHoldsRecordsIsRefusedNamingIdsOnlyBeforeTheUserIsAsked(string held, string expected)
    {
        var (rig, f, prompter) = Approved();
        var person = f.SparePerson();
        switch (held)
        {
            case "child": f.AddEntity(96, "person", "Child record", 95); break;
            case "named": f.Finance.EntitiesProperties.Add(new EntitiesProperty { Id = 41, Type = "responsible", Name = "responsible-4-95", Value = "95" }); break;
            case "task": f.TaskOf(21).AssignedToId = 95; break;
            case "reported": f.Incident.ReportEntityId = 95; break;
            case "impacted": f.Incident.ImpactedEntityId = 95; break;
            case "approved": f.PlanOf(2).ApprovedById = 95; break;
            case "plan tested": f.PlanOf(1).LastTestedById = 95; break;
            case "exercised": f.PlanOf(3).LastExercisedById = 95; break;
            case "reviewed": f.PlanOf(2).LastReviewedById = 95; break;
            case "task tested": f.TaskOf(12).LastTestedById = 95; break;
            case "executed": f.PlanExecutions[2] = new List<IncidentResponsePlanExecution> { new() { Id = 5, PlanId = 2, Status = 47, ExecutedById = 95 } }; break;
        }

        var answer = await rig.CallAsync(DeletePerson, PersonDeletion(person, 0));

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        var message = (string?)answer.Structured["message"];
        Assert.Contains(expected, message, StringComparison.Ordinal);
        Assert.DoesNotContain("Rui Costa", answer.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Finance", answer.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("playbook", answer.Body, StringComparison.Ordinal);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestDeletePersonRefusesAPersonAssignedResponsePlanTasksListingEveryTask()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(DeletePerson, PersonDeletion(f.Person, 1));

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Contains("response plan tasks #11, #12, #21 assigned", (string?)answer.Structured["message"], StringComparison.Ordinal);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestDeletePersonRefusesAStaleVersionAndAnyOtherOrMissingCount()
    {
        var (rig, f, prompter) = Approved();
        var arguments = PersonDeletion(f.SparePerson(), 0);

        var other = await rig.CallAsync(DeletePerson, With(arguments, "expected_dependant_count", 1));
        var missing = await rig.CallAsync(DeletePerson,
            new JsonObject { ["person_id"] = 95, ["version"] = AgentVersions.Entity(f.SparePerson()) });
        f.SparePerson().Updated = new DateTime(2026, 12, 1);
        var stale = await rig.CallAsync(DeletePerson, arguments);

        Assert.Equal(AgentToolErrors.Stale, other.Status);
        Assert.Equal(AgentToolErrors.Invalid, missing.Status);
        Assert.Equal(AgentToolErrors.Stale, stale.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("person")]
    [InlineData("field added")]
    [InlineData("task assigned")]
    [InlineData("named")]
    [InlineData("incident")]
    [InlineData("deleted")]
    public async Task TestDeletePersonRefusesWhenThePersonOrWhatTheyHoldChangedWhileTheDialogWasOpen(string change)
    {
        var f = new AgentEditFixtures();
        var person = f.SparePerson();
        var prompter = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                switch (change)
                {
                    case "person": person.Updated = new DateTime(2026, 12, 1); break;
                    // A contact value is not in the version: the erased-field count catches it.
                    case "field added": person.EntitiesProperties.Add(Email(95, "rui.costa@example.org")); break;
                    case "task assigned": f.TaskOf(11).AssignedToId = 95; break;
                    case "named": f.Finance.EntitiesProperties.Add(new EntitiesProperty { Id = 41, Type = "responsible", Name = "responsible-4-95", Value = "95" }); break;
                    case "incident": f.Incident.ImpactedEntityId = 95; break;
                    case "deleted": f.EntityMap.Remove(person); break;
                }
                return Task.FromResult(true);
            }
        };
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var answer = await rig.CallAsync(DeletePerson, PersonDeletion(person, 0));

        Assert.Equal(change == "deleted" ? AgentToolErrors.NotFound : AgentToolErrors.Stale, answer.Status);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("declined")]
    [InlineData("incidents")]
    [InlineData("plans")]
    [InlineData("tasks")]
    [InlineData("executions")]
    [InlineData("configuration")]
    [InlineData("entities")]
    public async Task TestDeletePersonDeclinedOrUnreadableDeletesNothing(string what)
    {
        // "Could not tell" is never "none": a failed read fails the call before the user is asked.
        var f = new AgentEditFixtures();
        var prompter = what == "declined" ? Declining() : Approving();
        switch (what)
        {
            case "incidents": f.Incidents.GetAllAsync().Returns(Task.FromResult<List<Incident>>(null!)); break;
            case "plans":
                f.Plans.GetAllAsync().Returns<Task<List<IncidentResponsePlan>>>(_ =>
                    throw new RestComunicationException("Error listing incident response plans"));
                break;
            case "tasks": f.Plans.GetTasksByPlanIdAsync(2).Returns(Task.FromResult<List<IncidentResponsePlanTask>>(null!)); break;
            case "executions":
                f.Plans.GetExecutionsByPlanIdAsync(1).Returns(Task.FromResult<List<IncidentResponsePlanExecution>>(null!));
                break;
            case "configuration": f.Entities.GetEntitiesConfigurationAsync().Returns(Task.FromResult<EntitiesConfiguration>(null!)); break;
            case "entities": f.Entities.GetAllFromServerAsync(Arg.Any<bool>()).Returns(Task.FromResult<List<Entity>>(null!)); break;
        }
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var answer = await rig.CallAsync(DeletePerson, f.ArgumentsFor(DeletePerson));

        Assert.True(answer.IsError, answer.Body);
        Assert.Equal(what == "declined" ? 1 : 0, prompter.WritePrompts.Count);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestDeletePersonTheServerRefusesAfterTheApprovalIsReportedAndTheRecordStays()
    {
        // A restricting key the tool does not read (a task execution's executor) fails the DELETE whole.
        var (rig, f, prompter) = Approved();
        f.FailingEntityDeletes.Add(AgentEditFixtures.SparePersonId);

        var answer = await rig.CallAsync(DeletePerson, f.ArgumentsFor(DeletePerson));

        Assert.Equal(AgentToolErrors.ServerError, answer.Status);
        Assert.Single(prompter.WritePrompts);
        Assert.Contains(f.EntityMap, e => e.Id == AgentEditFixtures.SparePersonId);
    }

    [Fact]
    public async Task TestDeletePersonNeedsEntitiesManageIncidentManagementAndResponsePlansAndNotTheThirdLine()
    {
        foreach (var user in new[]
                 {
                     Lacking(EntityPermissions.Manage), Lacking("incident_management"),
                     Lacking(AgentReadToolCatalog.ResponsePlansPermission), ThirdLineUser()
                 })
        {
            var f = new AgentEditFixtures();
            var prompter = Approving();
            var rig = AgentReadRig.OverAllFixtures(user: user, edits: f, prompter: prompter);

            var answer = await rig.CallAsync(DeletePerson, f.ArgumentsFor(DeletePerson));

            Assert.Equal("forbidden", answer.Status);
            Assert.DoesNotContain(DeletePerson, await rig.ListAsync());
            Assert.Empty(prompter.WritePrompts);
            AssertNothingWritten(f);
        }
    }

    [Fact]
    public async Task TestDeletePersonNamedOnAWithheldEntityIsWithheldBeforeAnythingIsCountedOrAsked()
    {
        // T362: a unit under the withheld clinic application names the visible person 52 as responsible.
        var world = new ClassifiedWorld();
        var person = AgentDataClassExclusionTest.Entity(52, "person", "Rui Costa", 10);
        world.Entities.Add(person);
        world.Entities.Add(AgentDataClassExclusionTest.Entity(53, "organizationUnit", ClassifiedWorld.Marker + " unit", 20,
            ("responsible", "52")));
        var prompter = Approving();

        var answer = await world.Rig(prompter).CallAsync(DeletePerson, PersonDeletion(person, 0));

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("#53", answer.Body, StringComparison.Ordinal);
        Assert.Empty(prompter.WritePrompts);
        world.AssertNothingWritten();
    }

    // ---- shared -----------------------------------------------------------------------------------------------------------

    [Fact]
    public void TestThePersonWriteToolsTakeExactlyTheirArgumentsAndRules()
    {
        var catalog = new AgentEditFixtures().Catalog();
        var expected = new (string Tool, string[] Arguments, string[] Required, string Rule)[]
        {
            (UpdatePerson, new[] { "email", "name", "person_id", "phone_number", "version" }, new[] { "person_id", "version" },
                "permission entities_manage and not the third line"),
            (DeletePerson, new[] { "expected_dependant_count", "person_id", "version" },
                new[] { "expected_dependant_count", "person_id", "version" },
                "permission entities_manage and permission incident_management and permission incident-response-plans and " +
                "not the third line")
        };

        foreach (var (name, arguments, required, rule) in expected)
        {
            var tool = Assert.IsAssignableFrom<IAgentEditTool>(catalog.Single(t => t.Name == name));
            var schema = tool.InputSchema();
            Assert.Equal(arguments, schema["properties"]!.AsObject().Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal));
            Assert.Equal(required, schema["required"]!.AsArray().Select(n => (string)n!).OrderBy(k => k, StringComparer.Ordinal));
            Assert.Equal(rule, tool.Permission.Description);
            Assert.Equal(rule, AgentToolInventory.Reviewed[name].Permission);
            Assert.True(tool.AlwaysConfirms && AgentToolInventory.Reviewed[name].AlwaysConfirms, name);
            Assert.False(tool.CreatesItems || tool.CountsTowardsWriteBudget, name);
        }
    }

    [Fact]
    public async Task TestDeletePersonRunsInsideTheAgentsHeaderScope()
    {
        // T358: every write carries the agent's id (X-NetRisk-Agent), so the server log attributes it.
        var (rig, f, _) = Approved();

        var answer = await rig.CallAsync(DeletePerson, f.ArgumentsFor(DeletePerson));

        Assert.False(answer.IsError, answer.Body);
        var write = Assert.Single(f.WriteScopes);
        Assert.Equal((nameof(ClientServices.Interfaces.IEntitiesService.DeleteAsync), rig.Agent.Id), (write.Call, write.Agent));
    }

    [Fact]
    public async Task TestNoPersonToolEverReachesALoginAccount()
    {
        // D5: users, roles and access stay with role administration; a person's record is not linked to a user.
        var (rig, f, _) = Approved();
        SaveLikeTheServer(f);

        foreach (var (tool, arguments) in new[]
                 {
                     (SearchPeople, new JsonObject()), (GetPerson, new JsonObject { ["person_id"] = 3 }),
                     (UpdatePerson, f.ArgumentsFor(UpdatePerson)), (DeletePerson, f.ArgumentsFor(DeletePerson))
                 })
        {
            var answer = tool is SearchPeople or GetPerson
                ? await ReadsOver(f).CallAsync(tool, arguments)
                : await rig.CallAsync(tool, arguments);
            Assert.False(answer.IsError, tool + ": " + answer.Body);
        }

        Assert.Empty(f.Users.ReceivedCalls());
    }

    [Theory]
    [InlineData("Localization.resx")]
    [InlineData("Localization.en-US.resx")]
    [InlineData("Localization.pt-BR.resx")]
    public void TestEveryPersonDialogKeyResolvesIn(string file)
    {
        var values = System.Xml.Linq.XDocument.Load(GUIClient.Tests.Resources.EntityConfigurationSchema.ResourcePath(file)).Root!
            .Elements("data").ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");

        foreach (var key in AgentPersonTools.DialogKeys)
            Assert.False(string.IsNullOrWhiteSpace(values.GetValueOrDefault(key)), $"{file} does not declare {key}");
    }

    [Theory]
    [InlineData("name@example.org", true)]
    [InlineData("first.last+tag@mail.example.co", true)]
    [InlineData("name@example", false)]
    [InlineData("name example.org", false)]
    [InlineData("@example.org", false)]
    public void TestTheEmailShapeIsAnAddressOnOneLine(string value, bool valid) =>
        Assert.Equal(valid, AgentPersonTools.IsEmail(value));

    [Theory]
    [InlineData("+55 11 5555-0100", true)]
    [InlineData("(11) 5555.0100", true)]
    [InlineData("555", true)]
    [InlineData("55", false)]
    [InlineData("+1+555", false)]
    [InlineData("555 0100 ext 2", false)]
    [InlineData("123456789012345678901", false)]
    public void TestThePhoneShapeIsDigitsAndSeparators(string value, bool valid) =>
        Assert.Equal(valid, AgentPersonTools.IsPhone(value));
}
