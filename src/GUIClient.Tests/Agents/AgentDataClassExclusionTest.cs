using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using GUIClient.Agents.ReadTools;
using GUIClient.Tools.RiskIndex;
using JetBrains.Annotations;
using Model.Assessments;
using Model.Authentication;
using Model.DataCatalogue;
using Model.DTO;
using Model.Entities;
using Model.RiskFlags;
using Model.RiskIndex;
using SharedServices.DataPolicy;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// T362 (S55, S52): an item whose data class the organisation withholds from agents is never listed, never returned by id
/// and never edited; a search reveals only a count, independent of what a withheld item says; items outside the excluded
/// classes are unaffected; and whatever cannot be classified is withheld — S52 D4, "absent is never compliant".
/// </summary>
[TestSubject(typeof(AgentClassificationScope))]
public class AgentDataClassExclusionTest
{
    /// <summary>
    /// T679 (S81): whether the server has <c>GET /Entities/Skeleton</c>. Every case here runs with it, and again without it in
    /// <see cref="AgentDataClassExclusionOnAnOlderServerTest"/>, over the whole map: the same items, counts and refusals.
    /// </summary>
    protected virtual bool ServesSkeleton => true;

    // ---- excluded items, by every read tool -------------------------------------------------------------------------

    /// <summary>Every read tool asked by id for a withheld item (each a different reason it is withheld).</summary>
    public static TheoryData<string, string> WithheldReads() => new()
    {
        { "get_risk", "{\"risk_id\":2}" },                                   // linked to a sensitive data record
        { "get_risk", "{\"risk_id\":3}" },                                   // flag 5, no entity
        { "get_risk", "{\"risk_id\":4}" },                                   // linked to an uncatalogued data record
        { "get_risk_mitigation", "{\"risk_id\":2}" },
        { "list_risk_reviews", "{\"risk_id\":2}" },
        { "get_finding", "{\"finding_id\":2}" },                             // through its host's application
        { "get_finding", "{\"finding_id\":3}" },                             // under a classified application
        { "get_finding_lifecycle", "{\"finding_id\":2}" },
        { "get_incident", "{\"incident_id\":2}" },
        { "list_assessment_runs", "{\"assessment_id\":2}" },
        { "get_assessment_run_answers", "{\"assessment_id\":1,\"run_id\":2}" },
        { "get_assessment_run_answers", "{\"assessment_id\":2,\"run_id\":3}" }, // a visible run of a withheld assessment
        { "list_assessment_evidence", "{\"assessment_id\":1,\"run_id\":2}" },
        { "get_entity", "{\"entity_id\":20}" },                              // classified at a sensitive level (S46)
        { "get_entity", "{\"entity_id\":21}" },                              // inherited from its parent
        { "get_entity", "{\"entity_id\":30}" },                              // catalogued sensitive personal data (S52)
        { "get_entity", "{\"entity_id\":32}" },                              // not catalogued: fails closed
        { "get_entity_relationships", "{\"entity_id\":20}" },
        { "list_entity_documents", "{\"entity_id\":20}" },                   // M108 (T660): a withheld entity's file names
        { "list_entity_documents", "{\"entity_id\":21}" },
        { "get_host", "{\"host_id\":2}" },
        { "get_risk_overview", "{\"node_ref\":\"e:20\"}" },
        { "list_risk_overview_children", "{\"node_ref\":\"e:20\"}" },
        { "get_risk_techniques", "{\"risk_id\":2}" },                        // M72: a withheld risk's techniques
        { "get_risk_techniques", "{\"risk_id\":3}" },
        { "get_risk_flags", "{\"risk_id\":2}" },                             // M77: a withheld risk's gate state
        { "get_risk_flags", "{\"risk_id\":3}" }
    };

    [Theory]
    [MemberData(nameof(WithheldReads))]
    public async Task TestAnExcludedItemIsNeverReturnedByAnyReadTool(string tool, string arguments)
    {
        var world = new ClassifiedWorld { ServesSkeleton = ServesSkeleton };
        var answer = await world.Rig().CallAsync(tool, JsonNode.Parse(arguments)!.AsObject());

        Assert.True(answer.IsError, answer.Body);
        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
    }

    /// <summary>Every search and list, with the ids it may show and how many it withholds.</summary>
    public static TheoryData<string, string, string, int> Searches() => new()
    {
        { "search_risks", "{}", "1", 4 },
        { "search_findings", "{}", "1", 3 },
        { "search_incidents", "{}", "1", 1 },
        { "list_assessments", "{}", "1", 1 },
        { "list_assessment_runs", "{\"assessment_id\":1}", "1", 1 },
        { "search_entities", "{}", "10,11,12,22,31,33,40,50", 4 },
        // M99 (T632): the one person of this world, visible.
        { "search_people", "{}", "50", 0 },
        { "search_hosts", "{}", "1", 1 },
        { "get_entity_relationships", "{\"entity_id\":10}", "11,12,22,31,33,40", 3 },
        { "list_risk_overview_children", "{}", "e:22,u", 1 }
    };

    [Theory]
    [MemberData(nameof(Searches))]
    public async Task TestEverySearchWithholdsExcludedItemsAndCountsThem(string tool, string arguments, string visible,
        int withheld)
    {
        var world = new ClassifiedWorld { ServesSkeleton = ServesSkeleton };
        var answer = await world.Rig().CallAsync(tool, JsonNode.Parse(arguments)!.AsObject());

        Assert.False(answer.IsError, answer.Body);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        Assert.Equal(withheld, (int)answer.Structured["withheld_classified_items"]!);
        Assert.Equal(visible.Split(','), ListedIds(answer));
    }

    [Theory]
    [InlineData("search_risks", 4)]
    [InlineData("search_incidents", 1)]
    [InlineData("list_assessments", 1)]
    [InlineData("search_entities", 4)]
    public async Task TestASearchCountDoesNotDependOnWhatAWithheldItemSays(string tool, int withheld)
    {
        // The count is taken before the query is matched, so it is the same whatever is asked: text found only in withheld
        // items lists nothing, text found only in a visible one lists it, and neither moves the count.
        var rig = new ClassifiedWorld { ServesSkeleton = ServesSkeleton }.Rig();
        var hidden = await rig.CallAsync(tool, new JsonObject { ["query"] = ClassifiedWorld.Marker });
        var visible = await rig.CallAsync(tool, new JsonObject { ["query"] = "Portal" });

        Assert.False(hidden.IsError, hidden.Body);
        Assert.Empty(ListedIds(hidden));
        Assert.Single(ListedIds(visible));
        Assert.Equal(withheld, (int)hidden.Structured["withheld_classified_items"]!);
        Assert.Equal(withheld, (int)visible.Structured["withheld_classified_items"]!);
    }

    [Fact]
    public async Task TestAVisibleEntityNeverNamesAWithheldOne()
    {
        // Admissions (40) points at the health records (30, withheld) and the public catalogue (31) through 'data'.
        var answer = await new ClassifiedWorld { ServesSkeleton = ServesSkeleton }.Rig().CallAsync("get_entity", new JsonObject { ["entity_id"] = 40 });

        Assert.False(answer.IsError, answer.Body);
        var data = answer.Data!["properties"]!["items"]!.AsArray()
            .Where(p => (string?)p!["name"] == "data").Select(p => (string?)p!["value"]).ToList();
        Assert.Equal(new[] { "31" }, data);
        Assert.Equal(1, (int)answer.Structured["withheld_classified_items"]!);
    }

    [Theory]
    [InlineData("get_risk_overview", "{\"node_ref\":\"e:22\"}")]
    [InlineData("get_risk_overview", "{}")]
    public async Task TestTheOverviewPathNeverNamesAWithheldNode(string tool, string arguments)
    {
        var answer = await new ClassifiedWorld { ServesSkeleton = ServesSkeleton }.Rig().CallAsync(tool, JsonNode.Parse(arguments)!.AsObject());

        Assert.False(answer.IsError, answer.Body);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        Assert.Equal(1, (int)answer.Structured["withheld_classified_items"]!); // e:20 in the breadcrumb
    }

    // ---- excluded items, by every edit tool -------------------------------------------------------------------------

    public static TheoryData<string> EditTools() => AgentEditFixtures.AllTools();

    /// <summary>
    /// Every edit tool that works on an existing item: all but the creating ones (tested below), and update_response_plan —
    /// a response plan has no classification source (T362), so nothing it names can be withheld (M78; its tasks are
    /// withheld with their assignees, below). M105: nor have a legal requirement and an impact report, which belong to no
    /// entity (M101), so deleting the one and changing the other name nothing that can be withheld
    /// (TestTheRegisterToolsWithNothingClassifiedNameNoItemThatIs).
    /// </summary>
    public static TheoryData<string> ExistingItemEditTools()
    {
        var data = new TheoryData<string>();
        foreach (var tool in new AgentEditFixtures().Catalog().OfType<IAgentEditTool>()
                     .Where(t => !t.CreatesItems && t.Name is not ("update_response_plan" or "delete_legal_requirement" or "update_dpia")))
            data.Add(tool.Name);
        return data;
    }

    [Theory]
    [MemberData(nameof(ExistingItemEditTools))]
    public async Task TestNoEditToolTouchesAnExcludedItem(string tool)
    {
        var world = new ClassifiedWorld { ServesSkeleton = ServesSkeleton };
        var answer = await world.Rig().CallAsync(tool, world.EditArguments(tool, excluded: true));

        Assert.True(answer.IsError, answer.Body);
        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        world.AssertNothingWritten();
    }

    // ---- included items are unaffected ------------------------------------------------------------------------------

    public static TheoryData<string, string> VisibleReads() => new()
    {
        { "get_risk", "{\"risk_id\":1}" },
        { "get_risk_mitigation", "{\"risk_id\":1}" },
        { "list_risk_reviews", "{\"risk_id\":1}" },
        { "get_finding", "{\"finding_id\":1}" },
        { "get_finding_lifecycle", "{\"finding_id\":1}" },
        { "get_incident", "{\"incident_id\":1}" },
        { "list_assessment_runs", "{\"assessment_id\":1}" },
        { "get_assessment_run_answers", "{\"assessment_id\":1,\"run_id\":1}" },
        { "list_assessment_evidence", "{\"assessment_id\":1,\"run_id\":1}" },
        { "get_entity", "{\"entity_id\":22}" },
        { "get_entity", "{\"entity_id\":31}" },
        { "get_entity", "{\"entity_id\":33}" },
        { "get_entity_relationships", "{\"entity_id\":22}" },
        { "list_entity_documents", "{\"entity_id\":22}" },                // M108 (T660)
        { "get_person", "{\"person_id\":50}" },                           // M99 (T632)
        { "get_host", "{\"host_id\":1}" },
        { "get_risk_overview", "{\"node_ref\":\"e:22\"}" },
        { "list_risk_overview_children", "{\"node_ref\":\"e:22\"}" },
        { "get_risk_techniques", "{\"risk_id\":1}" },
        { "get_risk_flags", "{\"risk_id\":1}" }
    };

    [Theory]
    [MemberData(nameof(VisibleReads))]
    public async Task TestAnIncludedItemIsReturnedAsBefore(string tool, string arguments)
    {
        var answer = await new ClassifiedWorld { ServesSkeleton = ServesSkeleton }.Rig().CallAsync(tool, JsonNode.Parse(arguments)!.AsObject());

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("ok", answer.Status);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(EditTools))]
    public async Task TestAnEditToolStillWritesAnIncludedItem(string tool)
    {
        // Approved on screen: a creation always asks (T354), and the other tools write the same with or without asking.
        var world = new ClassifiedWorld { ServesSkeleton = ServesSkeleton };
        var answer = await world.Rig(new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) })
            .CallAsync(tool, world.EditArguments(tool, excluded: false));

        Assert.NotEqual(AgentToolErrors.Withheld, answer.Status);
        Assert.Equal("ok", answer.Status);
        Assert.True(world.Writes() > 0, answer.Body);
    }

    // ---- T354: a new item the server files where the policy withholds it --------------------------------------------

    [Theory]
    [InlineData("create_risk")]
    [InlineData("create_incident")]
    public async Task TestACreationTheServerFilesUnderAWithheldEntityReturnsNoIdOrVersion(string tool)
    {
        // A user with a single entity claim gets every new record filed there (AuditableContext, Track 2): here the clinic
        // application, whose security level is sensitive. The client cannot see the claim before it writes.
        var world = new ClassifiedWorld { ServesSkeleton = ServesSkeleton, FileNewItemsUnder = 20 };
        var rig = world.Rig(new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) });

        var answer = await rig.CallAsync(tool, world.EditArguments(tool, excluded: false));

        Assert.False(answer.IsError, answer.Body);                    // it exists: never "nothing was written"
        Assert.Equal(McpDispatcher.CreatedWithheld, answer.Status);
        Assert.Null(answer.Structured["item_id"]);
        Assert.Null(answer.Structured["version"]);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        Assert.True(world.Writes() > 0);
        Assert.Contains(rig.Rig.Activity.Entries(), e => e.Tool == tool && e.Result == McpDispatcher.CreatedWithheld);
    }

    [Theory]
    [InlineData("update_risk_classification", "entity_id", 20)]    // the clinic application: a sensitive security level
    [InlineData("update_risk_classification", "entity_id", 30)]    // catalogued sensitive personal data
    [InlineData("update_risk_classification", "entity_id", 32)]    // an uncatalogued data record: fails closed
    [InlineData("close_risk", "superseded_by_risk_id", 2)]          // a risk on health data
    [InlineData("close_risk", "superseded_by_risk_id", 3)]          // a risk carrying flag 5
    public async Task TestNoReviewToolLinksARiskToAWithheldEntityOrSupersedesWithAWithheldRisk(string tool, string argument,
        int withheld)
    {
        // Risk 1 is visible; linking it to a withheld entity would withhold it (and file it under that data), and naming a
        // withheld risk as its successor would put that risk in front of the agent. Both are refused, before any dialog.
        var world = new ClassifiedWorld { ServesSkeleton = ServesSkeleton };
        var prompter = new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) };
        var arguments = world.EditArguments(tool, excluded: false);
        arguments[argument] = withheld;

        var answer = await world.Rig(prompter).CallAsync(tool, arguments);

        Assert.True(answer.IsError, answer.Body);
        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        Assert.Empty(prompter.WritePrompts);
        world.AssertNothingWritten();
    }

    /// <summary>
    /// T362 at the write: the successor was visible when the user was asked, and became withheld while the dialog was open
    /// (here, re-filed under health data). Nothing is written; the classification is read afresh, not from the call's cache.
    /// </summary>
    [Fact]
    public async Task TestCloseRiskRefusesASuccessorThatBecameWithheldWhileTheDialogWasOpen()
    {
        var world = new ClassifiedWorld { ServesSkeleton = ServesSkeleton };
        var successor = new Risk { Id = 6, Subject = "Portal follow-up", Status = "New", EntityId = 22,
            LastUpdate = new DateTime(2026, 2, 6) };
        world.Risks.Add(successor);
        var prompter = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                successor.EntityId = 30; // the clinic's health records
                return Task.FromResult(true);
            }
        };
        var arguments = world.EditArguments("close_risk", excluded: false);
        arguments["superseded_by_risk_id"] = 6;

        var answer = await world.Rig(prompter).CallAsync("close_risk", arguments);

        Assert.Single(prompter.WritePrompts);
        Assert.True(answer.IsError, answer.Body);
        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        world.AssertNothingWritten();
    }

    /// <summary>M79 review: the portal's security level made sensitive while a dialog is open (no portal version moves).</summary>
    private static ScriptedPrompter ReclassifyingThePortal(ClassifiedWorld world) => new()
    {
        OnWrite = (_, _) =>
        {
            world.Entities.First(e => e.Id == 12).EntitiesProperties.Single(p => p.Type == "sensitive").Value = "True";
            return Task.FromResult(true);
        }
    };

    [Fact]
    public async Task TestDeleteEntityRefusesASubtreeThatBecameWithheldWhileTheDialogWasOpen()
    {
        var world = new ClassifiedWorld { ServesSkeleton = ServesSkeleton };
        world.Entities.Add(Entity(23, "applicationModule", "Portal API", 22));
        var prompter = ReclassifyingThePortal(world);
        var arguments = new JsonObject
        {
            ["entity_id"] = 22, ["version"] = AgentVersions.Entity(world.Entities.First(e => e.Id == 22)), ["cascade"] = true
        };

        var answer = await world.Rig(prompter).CallAsync("delete_entity", arguments);

        Assert.Single(prompter.WritePrompts);
        Assert.True(answer.IsError, answer.Body);
        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        world.AssertNothingWritten();
    }

    /// <summary>
    /// M89 (S76 D5): the portal's risk, run and finding were visible when the user was asked and became withheld while the
    /// dialog was open; the link tools read the classification afresh after the approval and write nothing.
    /// </summary>
    [Theory]
    [InlineData("set_risk_entity")]
    [InlineData("unlink_risk_from_entity")]
    [InlineData("link_risk_to_assessment_run")]
    [InlineData("unlink_risk_from_assessment_run")]
    [InlineData("link_risk_to_assessment_answer")]
    [InlineData("unlink_risk_from_assessment_answer")]
    [InlineData("link_risk_to_finding")]
    [InlineData("unlink_risk_from_finding")]
    public async Task TestARiskLinkToolRefusesAnItemThatBecameWithheldWhileTheDialogWasOpen(string tool)
    {
        var world = new ClassifiedWorld { ServesSkeleton = ServesSkeleton };
        var prompter = ReclassifyingThePortal(world);
        var arguments = world.EditArguments(tool, excluded: false);
        if (!tool.EndsWith("_entity", StringComparison.Ordinal))
        {
            // The pair tools link a risk filed under the public catalogue, which stays visible: only the portal's run or
            // finding becomes withheld, so the item's own fresh check is what refuses.
            var catalogueRisk = new Risk { Id = 6, Subject = "Catalogue risk", Status = "New", EntityId = 31, LastUpdate = new DateTime(2026, 2, 6) };
            world.Risks.Add(catalogueRisk);
            arguments["risk_id"] = 6;
            foreach (var link in world.RunRiskLinks.Where(l => l.Risk == 1).ToList()) world.RunRiskLinks.Add((link.Run, link.Answer, 6));
            if (world.Findings.First(f => f.Id == 1).Risks.Any(r => r.Id == 1)) world.Findings.First(f => f.Id == 1).Risks.Add(catalogueRisk);
        }

        var answer = await world.Rig(prompter).CallAsync(tool, arguments);

        Assert.Single(prompter.WritePrompts);
        Assert.True(answer.IsError, answer.Body);
        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        world.AssertNothingWritten();
    }

    [Theory]
    [InlineData("create_host")]
    [InlineData("update_host")]
    [InlineData("delete_host")]
    public async Task TestAHostToolRefusesAHostOrEntityThatBecameWithheldWhileTheDialogWasOpen(string tool)
    {
        // M91 (T597–T599): the portal (22) — the new host's entity, or the entity of the host changed or deleted — is
        // reclassified while the dialog is open; a fresh classification view at the write refuses it.
        var world = new ClassifiedWorld { ServesSkeleton = ServesSkeleton };
        var prompter = ReclassifyingThePortal(world);

        var answer = await world.Rig(prompter).CallAsync(tool, world.EditArguments(tool, excluded: false));

        Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        world.AssertNothingWritten();
    }

    [Fact]
    public async Task TestDeleteFindingRefusesAFindingThatBecameWithheldWhileTheDialogWasOpen()
    {
        // M99 (T635): the portal (22), the finding's entity, is reclassified while the dialog is open; a fresh classification
        // view at the write refuses it.
        var world = new ClassifiedWorld { ServesSkeleton = ServesSkeleton };
        var prompter = ReclassifyingThePortal(world);

        var answer = await world.Rig(prompter).CallAsync("delete_finding", world.EditArguments("delete_finding", excluded: false));

        Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        world.AssertNothingWritten();
    }

    [Fact]
    public async Task TestCancelMitigationTaskRefusesATaskWhoseRiskBecameWithheldWhileTheDialogWasOpen()
    {
        // T658: the portal (22), the entity of the task's risk, is reclassified while the dialog is open; the task and the risk
        // read as before, so only a fresh classification view at the write refuses it.
        var world = new ClassifiedWorld { ServesSkeleton = ServesSkeleton };
        var prompter = ReclassifyingThePortal(world);

        var answer = await world.Rig(prompter).CallAsync("cancel_mitigation_task",
            world.EditArguments("cancel_mitigation_task", excluded: false));

        Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        world.AssertNothingWritten();
    }

    [Fact]
    public async Task TestDeleteFindingLinkedToAWithheldRiskIsWithheldBeforeItIsCountedOrAsked()
    {
        // M99 (T635, S80 D3): the portal finding is visible, the risk linked to it is not: the dialog would name the risk and
        // the count would reveal it, so the deletion is withheld — whatever count the agent passes, and it names nothing.
        var world = new ClassifiedWorld { ServesSkeleton = ServesSkeleton };
        var finding = world.Findings.First(f => f.Id == 1);
        finding.Risks.Add(world.Risks.First(r => r.Id == 2));
        var prompter = new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) };

        foreach (var count in new[] { 0, 2 })
        {
            var arguments = world.EditArguments("delete_finding", excluded: false);
            arguments["expected_dependant_count"] = count;
            var answer = await world.Rig(prompter).CallAsync("delete_finding", arguments);

            Assert.Equal(AgentToolErrors.Withheld, answer.Status);
            Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        }
        Assert.Empty(prompter.WritePrompts);
        world.AssertNothingWritten();
    }

    [Theory]
    [InlineData("create_finding")]
    [InlineData("update_finding_fields")]
    public async Task TestAFindingToolRefusesAnApplicationThatBecameWithheldWhileTheDialogWasOpen(string tool)
    {
        // M99 (T636): the portal (22) — the new finding's application, or the one of the finding changed — is reclassified while
        // the dialog is open; a fresh classification view at the write refuses it.
        var world = new ClassifiedWorld { ServesSkeleton = ServesSkeleton };
        var prompter = ReclassifyingThePortal(world);

        var answer = await world.Rig(prompter).CallAsync(tool, world.EditArguments(tool, excluded: false));

        Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        world.AssertNothingWritten();
    }

    [Theory]
    [InlineData("create_finding", "host_id", 2)]            // the clinic's host
    [InlineData("create_finding", "entity_id", 20)]         // the clinic application
    [InlineData("update_finding_fields", "host_id", 2)]
    [InlineData("update_finding_fields", "entity_id", 20)]
    public async Task TestNoFindingToolNamesAWithheldHostOrApplication(string tool, string argument, int withheld)
    {
        // M99 (T636, S80 D3): refused before the dialog, and before the search for a duplicate could say what is filed there.
        var world = new ClassifiedWorld { ServesSkeleton = ServesSkeleton };
        var prompter = new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) };
        var arguments = world.EditArguments(tool, excluded: false);
        arguments[argument] = withheld;

        var answer = await world.Rig(prompter).CallAsync(tool, arguments);

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        Assert.Empty(prompter.WritePrompts);
        world.AssertNothingWritten();
        await world.FindingsService.DidNotReceive().GetFilteredAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string>(), Arg.Any<bool>());
    }

    [Fact]
    public async Task TestAFindingTheServerFilesUnderAWithheldEntityReturnsNoIdOrVersion()
    {
        // M99 (T636): a user with one entity claim gets a finding with no application filed there: here the clinic's.
        var world = new ClassifiedWorld { ServesSkeleton = ServesSkeleton, FileNewItemsUnder = 20 };
        var arguments = world.EditArguments("create_finding", excluded: false);
        arguments.Remove("entity_id");

        var answer = await world.Rig(new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) }).CallAsync("create_finding", arguments);

        Assert.False(answer.IsError, answer.Body); // it exists: never "nothing was written"
        Assert.Equal(McpDispatcher.CreatedWithheld, answer.Status);
        Assert.Null(answer.Structured["item_id"]);
        Assert.Null(answer.Structured["version"]);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        Assert.Contains(world.Findings, f => f.Id == 50);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TestCreateFindingSaysNothingOfAWithheldFindingWithTheSameTitle(bool noAnswer)
    {
        // M99 (T636): the module's finding (3, withheld) has the title the agent sends. NetRisk's titles are not unique, so the
        // creation goes on — and with no answer from the server, 3 is not taken for the finding this call made.
        var world = new ClassifiedWorld
        {
            ServesSkeleton = ServesSkeleton, FindingCreationFailure = noAnswer ? new Model.Exceptions.RestComunicationException("Error creating vulnerability",
                new System.Net.Http.HttpRequestException("timed out")) : null
        };
        var prompter = new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) };
        var arguments = world.EditArguments("create_finding", excluded: false);
        arguments.Remove("entity_id");
        arguments["title"] = world.Findings.First(f => f.Id == 3).Title;

        var answer = await world.Rig(prompter).CallAsync("create_finding", arguments);

        Assert.Single(prompter.WritePrompts);
        Assert.Equal(noAnswer ? AgentAssessmentRunTools.WriteUnconfirmed : "ok", answer.Status);
        if (!noAnswer) Assert.Equal(("created", 50), ((string?)answer.Data!["outcome"], (int)answer.Data["item_id"]!));
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("203.0.113.40", null)]
    [InlineData(null, "clinic01.example.com")]
    public async Task TestCreateHostNamesNoWithheldHostThatSharesAnAddress(string? ip, string? fqdn)
    {
        // M91 (T597, S78 D9): the clinic's host (entity 20, withheld) has the address: the answer is withheld, never its id.
        var world = new ClassifiedWorld { ServesSkeleton = ServesSkeleton };
        var clinic = world.Hosts.First(h => h.Id == 2);
        (clinic.Ip, clinic.Fqdn) = ("203.0.113.40", "clinic01.example.com");
        var prompter = new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) };
        var arguments = new JsonObject { ["host_name"] = "portal03", ["ip"] = ip ?? "203.0.113.41" };
        if (fqdn is not null) arguments["fqdn"] = fqdn;

        var answer = await world.Rig(prompter).CallAsync("create_host", arguments);

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain("#2", answer.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        Assert.Empty(prompter.WritePrompts);
        world.AssertNothingWritten();
    }

    [Fact]
    public async Task TestAnAnswerLinkOnAWithheldRunIsWithheldBeforeSayingWhetherTheQuestionIsAnswered()
    {
        // M89 (S76 D7): the run is classified before its answers are read, so "no saved answer" says nothing about a
        // withheld run (question 9 is answered in no run of this world).
        var world = new ClassifiedWorld { ServesSkeleton = ServesSkeleton };
        var arguments = world.EditArguments("link_risk_to_assessment_answer", excluded: true);
        arguments["question_id"] = 9;

        var answer = await world.Rig(new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) })
            .CallAsync("link_risk_to_assessment_answer", arguments);

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        world.AssertNothingWritten();
    }

    [Fact]
    public async Task TestMoveEntityRefusesAParentThatBecameWithheldWhileTheDialogWasOpen()
    {
        var world = new ClassifiedWorld { ServesSkeleton = ServesSkeleton };
        var prompter = ReclassifyingThePortal(world);

        var answer = await world.Rig(prompter).CallAsync("move_entity", world.EditArguments("move_entity", excluded: false));

        Assert.Single(prompter.WritePrompts);
        Assert.True(answer.IsError, answer.Body);
        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        world.AssertNothingWritten();
    }

    [Fact]
    public async Task TestCloseRiskWritesWhenTheSuccessorStaysVisibleThroughTheDialog()
    {
        var world = new ClassifiedWorld { ServesSkeleton = ServesSkeleton };
        world.Risks.Add(new Risk { Id = 6, Subject = "Portal follow-up", Status = "New", EntityId = 22,
            LastUpdate = new DateTime(2026, 2, 6) });
        var prompter = new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) };
        var arguments = world.EditArguments("close_risk", excluded: false);
        arguments["superseded_by_risk_id"] = 6;

        var answer = await world.Rig(prompter).CallAsync("close_risk", arguments);

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(1, world.Writes());
    }

    [Fact]
    public async Task TestAnIncidentTimelineEntryIsNeverAppendedToAWithheldIncident()
    {
        var world = new ClassifiedWorld { ServesSkeleton = ServesSkeleton };
        var answer = await world.Rig(new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) })
            .CallAsync("add_incident_timeline_entry", world.EditArguments("add_incident_timeline_entry", excluded: true));

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        world.AssertNothingWritten();
    }

    /// <summary>
    /// M108 (T660–T662): a withheld parent answers withheld for a record it holds and for one it does not, so its children's
    /// ids cannot be told apart from ids that do not exist.
    /// </summary>
    [Theory]
    [InlineData("delete_entity_document", "document_id")]
    [InlineData("delete_assessment_evidence", "evidence_id")]
    [InlineData("update_incident_timeline_entry", "entry_id")]
    [InlineData("delete_incident_timeline_entry", "entry_id")]
    public async Task TestAWithheldParentNeverTellsWhichRecordsItHolds(string tool, string argument)
    {
        var world = new ClassifiedWorld { ServesSkeleton = ServesSkeleton };
        var prompter = new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) };
        var held = world.EditArguments(tool, excluded: true);
        var absent = (JsonObject)held.DeepClone();
        absent[argument] = 9999;

        var ofHeld = await world.Rig(prompter).CallAsync(tool, held);
        var ofAbsent = await world.Rig(prompter).CallAsync(tool, absent);

        Assert.Equal(AgentToolErrors.Withheld, ofHeld.Status);
        Assert.Equal(ofHeld.Body, ofAbsent.Body);
        Assert.Empty(prompter.WritePrompts);
        world.AssertNothingWritten();
    }

    [Fact]
    public async Task TestWithNothingExcludedEveryItemIsReturned()
    {
        var world = new ClassifiedWorld { ServesSkeleton = ServesSkeleton, Policy = AgentExclusionPolicy.None };
        var rig = world.Rig();

        Assert.Equal("ok", (await rig.CallAsync("get_risk", new JsonObject { ["risk_id"] = 2 })).Status);
        Assert.Equal("ok", (await rig.CallAsync("get_entity", new JsonObject { ["entity_id"] = 32 })).Status);
        var search = await rig.CallAsync("search_risks", new JsonObject());
        Assert.Equal(0, (int)search.Structured["withheld_classified_items"]!);
        Assert.Equal(5, ListedIds(search).Count);
        Assert.Equal(0, world.ClassificationReads); // an inactive policy classifies nothing
    }

    [Fact]
    public async Task TestOnlyTheExcludedClassesAreWithheld()
    {
        // Personal data plus the floor: the contacts record (33) goes, and so does sensitive personal data (30, the floor);
        // the sensitive security level (20) stays, because that class is not excluded now. The uncatalogued record (32)
        // still goes: unknown is every class.
        var world = new ClassifiedWorld { ServesSkeleton = ServesSkeleton, Policy = AgentExclusionPolicy.Of(new[] { AgentDataClass.PersonalData }) };
        var rig = world.Rig();

        Assert.Equal(AgentToolErrors.Withheld, (await rig.CallAsync("get_entity", new JsonObject { ["entity_id"] = 33 })).Status);
        Assert.Equal(AgentToolErrors.Withheld, (await rig.CallAsync("get_entity", new JsonObject { ["entity_id"] = 32 })).Status);
        Assert.Equal(AgentToolErrors.Withheld, (await rig.CallAsync("get_entity", new JsonObject { ["entity_id"] = 30 })).Status);
        Assert.Equal("ok", (await rig.CallAsync("get_entity", new JsonObject { ["entity_id"] = 20 })).Status);
    }

    // ---- fails closed -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestAnUnreadableCatalogueWithholdsEveryDataRecordAndWhatLinksToOne()
    {
        // A user who cannot read GET /DataCatalogue/Records (403, or a skeleton that says so): no data record can be classified.
        var world = new ClassifiedWorld { ServesSkeleton = ServesSkeleton, RefusesCatalogue = true };
        var rig = world.Rig();

        Assert.Equal(AgentToolErrors.Withheld, (await rig.CallAsync("get_entity", new JsonObject { ["entity_id"] = 31 })).Status);
        Assert.Equal(AgentToolErrors.Withheld, (await rig.CallAsync("get_incident", new JsonObject { ["incident_id"] = 1 })).Status);
        Assert.Equal("ok", (await rig.CallAsync("get_entity", new JsonObject { ["entity_id"] = 22 })).Status);
    }

    [Fact]
    public async Task TestAnUnreadableEntityListWithholdsEveryLinkedItem()
    {
        var world = new ClassifiedWorld { ServesSkeleton = ServesSkeleton, FailEntities = true };
        var rig = world.Rig();

        Assert.Equal(AgentToolErrors.Withheld, (await rig.CallAsync("get_host", new JsonObject { ["host_id"] = 1 })).Status);
        Assert.Equal(AgentToolErrors.Withheld, (await rig.CallAsync("get_finding", new JsonObject { ["finding_id"] = 1 })).Status);
        Assert.Equal(AgentToolErrors.Withheld,
            (await rig.CallAsync("update_host_fields", world.EditArguments("update_host_fields", excluded: false))).Status);
        world.AssertNothingWritten();
    }

    [Fact]
    public async Task TestUnreadableRiskFlagsWithholdEveryRisk()
    {
        var world = new ClassifiedWorld { ServesSkeleton = ServesSkeleton };
        world.Flags.GetFlaggedAsync(Arg.Any<RiskFlagCode?>(), Arg.Any<bool?>()).Returns<Task<List<FlaggedRiskDto>>>(_ =>
            throw new HttpRequestException("Server error", null, System.Net.HttpStatusCode.InternalServerError));
        var rig = world.Rig();

        Assert.Equal(AgentToolErrors.Withheld, (await rig.CallAsync("get_risk", new JsonObject { ["risk_id"] = 1 })).Status);
        var search = await rig.CallAsync("search_risks", new JsonObject());
        Assert.Empty(ListedIds(search));
        Assert.Equal(5, (int)search.Structured["withheld_classified_items"]!);
    }

    // ---- T359 review, blocker 1: how the GUI links a risk (and a finding through it) ---------------------------------

    [Theory]
    [InlineData("get_risk", "{\"risk_id\":5}")]
    [InlineData("get_risk_mitigation", "{\"risk_id\":5}")]
    [InlineData("list_risk_reviews", "{\"risk_id\":5}")]
    [InlineData("get_finding", "{\"finding_id\":4}")]
    [InlineData("get_finding_lifecycle", "{\"finding_id\":4}")]
    public async Task TestAnItemLinkedOnlyThroughTheGuiRiskAssociationIsWithheld(string tool, string arguments)
    {
        // Risk 5 has no EntityId: the GUI's "Entity" field wrote risk_to_entity, which reaches the client only as the
        // chain's Legacy link to the health records (30). Finding 4 names no entity or host, only risk 5.
        var answer = await new ClassifiedWorld { ServesSkeleton = ServesSkeleton }.Rig().CallAsync(tool, JsonNode.Parse(arguments)!.AsObject());

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("search_risks", "5")]
    [InlineData("search_findings", "4")]
    public async Task TestASearchDropsAndCountsAnItemLinkedThroughTheGuiRiskAssociation(string tool, string hidden)
    {
        var answer = await new ClassifiedWorld { ServesSkeleton = ServesSkeleton }.Rig().CallAsync(tool, new JsonObject());

        Assert.DoesNotContain(hidden, ListedIds(answer));
        Assert.True((int)answer.Structured["withheld_classified_items"]! >= 1);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("update_risk", "{\"risk_id\":5,\"version\":\"rev-0\",\"notes\":\"x\"}")]
    [InlineData("update_finding_status", "{\"finding_id\":4,\"version\":\"rev-0\",\"status\":\"verified\"}")]
    [InlineData("add_finding_note", "{\"finding_id\":4,\"note\":\"x\"}")]
    public async Task TestNoEditToolTouchesAnItemLinkedThroughTheGuiRiskAssociation(string tool, string arguments)
    {
        var world = new ClassifiedWorld { ServesSkeleton = ServesSkeleton };
        var answer = await world.Rig().CallAsync(tool, JsonNode.Parse(arguments)!.AsObject());

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        world.AssertNothingWritten();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task TestARiskWhoseChainCannotBeReadIsWithheld(bool failChains, bool redactedHost)
    {
        // A chain read refused or failed, or a host link hidden from this user: the risk cannot be classified.
        var world = new ClassifiedWorld { ServesSkeleton = ServesSkeleton, FailChains = failChains };
        if (redactedHost) world.ChainLinks[1] = new[] { new Model.Risks.Chain.RiskChainLinkDto { Id = 9, RiskId = 1, IsRedacted = true, TargetType = "host" } };
        var rig = world.Rig();

        Assert.Equal(AgentToolErrors.Withheld, (await rig.CallAsync("get_risk", new JsonObject { ["risk_id"] = 1 })).Status);
        var search = await rig.CallAsync("search_risks", new JsonObject());
        Assert.DoesNotContain("1", ListedIds(search));
    }

    [Fact]
    public async Task TestADispatcherWithoutAClassificationWithholds()
    {
        // Forgetting to wire the source must not leak: the default is the default policy over a source that answers nothing.
        Assert.Same(AgentClassificationOptions.Unconfigured, new AgentCoworkOptions().Classification);
        Assert.Same(AgentClassificationOptions.Unconfigured,
            new AgentToolCall(null!, null!).ClassificationOptions);

        var world = new ClassifiedWorld { ServesSkeleton = ServesSkeleton };
        var rig = AgentReadRig.OverTools(world.Tools(), AgentClassificationOptions.Unconfigured, AgentReadRig.Everything());
        Assert.Equal(AgentToolErrors.Withheld, (await rig.CallAsync("get_risk", new JsonObject { ["risk_id"] = 1 })).Status);
        Assert.Equal(AgentToolErrors.Withheld, (await rig.CallAsync("get_entity", new JsonObject { ["entity_id"] = 22 })).Status);
        Assert.Equal("ok", (await rig.CallAsync("whoami", new JsonObject())).Status); // nothing to classify
    }

    [Fact]
    public void TestAnUnreadablePolicyWithholdsEveryClass()
    {
        Assert.Same(AgentExclusionPolicy.Default, AgentExclusionPolicy.Parse(null));
        Assert.Equal(AgentDataClasses.All, AgentExclusionPolicy.Parse("sensitive_personal_data,whatever").Excluded);
        // Only "" means "nothing beyond the floor": an empty entry is unreadable (it used to read as "none").
        Assert.Equal(AgentDataClasses.All, AgentExclusionPolicy.Parse(",").Excluded);
        Assert.Equal(AgentDataClasses.All, AgentExclusionPolicy.Parse("personal_data,").Excluded);
        Assert.Equal(AgentDataClasses.All, new AgentClassificationScope(
            new AgentClassificationOptions(UnavailableClassificationSource.Instance, () => throw new FormatException()),
            new AgentWithholding(), entityReads: null).Policy.Excluded);
        var roundTrip = AgentExclusionPolicy.Parse(AgentExclusionPolicy.Default.Serialize());
        Assert.Equal(AgentExclusionPolicy.Default.Excluded, roundTrip.Excluded);
        Assert.Equal(new[] { AgentDataClass.SensitivePersonalData, AgentDataClass.ChildrenData, AgentDataClass.SensitiveClassification },
            AgentExclusionPolicy.Default.Excluded.OrderBy(c => c));
    }

    /// <summary>T359 review #2c: no stored value and no choice in the window goes below the organisation minimum.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("personal_data")]
    [InlineData("sensitive_classification")]
    [InlineData(null)]
    public void TestAStoredPolicyCannotGoBelowTheFloor(string? stored)
    {
        Assert.Equal(new[] { AgentDataClass.SensitivePersonalData, AgentDataClass.ChildrenData }, AgentExclusionPolicy.Floor.OrderBy(c => c));
        Assert.Superset(AgentExclusionPolicy.Floor.ToHashSet(), AgentExclusionPolicy.Parse(stored).Excluded.ToHashSet());
        Assert.Superset(AgentExclusionPolicy.Floor.ToHashSet(), AgentExclusionPolicy.Of(Array.Empty<AgentDataClass>()).Excluded.ToHashSet());
        Assert.Superset(AgentExclusionPolicy.Floor.ToHashSet(),
            AgentExclusionPolicy.Parse(AgentExclusionPolicy.Parse(stored).Serialize()).Excluded.ToHashSet());
    }

    [Fact]
    public async Task TestAnEmptyStoredPolicyStillWithholdsSensitivePersonalData()
    {
        var world = new ClassifiedWorld { ServesSkeleton = ServesSkeleton, Policy = AgentExclusionPolicy.Parse("") };
        var rig = world.Rig();

        Assert.Equal(AgentToolErrors.Withheld, (await rig.CallAsync("get_entity", new JsonObject { ["entity_id"] = 30 })).Status);
        Assert.Equal(AgentToolErrors.Withheld, (await rig.CallAsync("get_risk", new JsonObject { ["risk_id"] = 2 })).Status);
    }

    [Fact]
    public void TestDuplicateCatalogueRowsAreUnitedNotPicked()
    {
        var entities = new List<Entity> { Entity(1, "organizationData", "Records", null) };
        var rows = new List<DataRecordSummaryDto>
        {
            new() { EntityId = 1, Catalogued = true, PersonalData = PersonalDataCategory.NotPersonal, InvolvesMinors = false, LargeVolume = false, StrategicResearch = false },
            new() { EntityId = 1, Catalogued = true, PersonalData = PersonalDataCategory.SensitivePersonal, InvolvesMinors = false, LargeVolume = false, StrategicResearch = false }
        };

        Assert.Contains(AgentDataClass.SensitivePersonalData, AgentEntityClassifier.Classify(entities, rows)[1]);
        rows.Reverse();
        Assert.Contains(AgentDataClass.SensitivePersonalData, AgentEntityClassifier.Classify(entities, rows)[1]);
        rows.Add(new DataRecordSummaryDto { EntityId = 1, Catalogued = false });
        Assert.Equal(AgentDataClasses.All, AgentEntityClassifier.Classify(entities, rows)[1]);
    }

    [Fact]
    public void TestTheClassifierFailsClosedOnWhatItCannotRead()
    {
        var level = Entity(1, "securityClassificationLevel", "Odd", null, ("sensitive", "maybe"));
        var entities = new List<Entity>
        {
            level,
            Entity(2, "application", "Dangling level", null, ("securityClassification", "999")),
            Entity(3, "application", "Odd level", null, ("securityClassification", "1")),
            Entity(4, "organizationData", "Category undeclared", null),
            Entity(5, "organizationData", "Minors undeclared", null),
            Entity(6, "applicationModule", "Orphan", 77),
            Entity(7, "application", "Blank classification", null, ("securityClassification", " "))
        };
        var records = new List<DataRecordSummaryDto>
        {
            new() { EntityId = 4, Catalogued = true, PersonalData = null },
            new() { EntityId = 5, Catalogued = true, PersonalData = PersonalDataCategory.NotPersonal, InvolvesMinors = null,
                LargeVolume = false, StrategicResearch = false }
        };

        var classes = AgentEntityClassifier.Classify(entities, records);

        Assert.Equal(AgentDataClasses.All, classes[2]);
        Assert.Equal(AgentDataClasses.All, classes[3]);
        Assert.Equal(AgentDataClasses.All, classes[4]);
        Assert.Equal(new[] { AgentDataClass.ChildrenData }, classes[5]);
        Assert.Equal(AgentDataClasses.All, classes[6]);
        Assert.Empty(classes[7]);
        Assert.Equal(AgentDataClasses.All, AgentEntityClassifier.Classify(entities, null)[5]); // catalogue unreadable
    }

    // ---- who changes the policy -------------------------------------------------------------------------------------

    [Fact]
    public void TestOnlyTheCatalogueWriterMayChangeThePolicy()
    {
        Assert.False(AgentExclusionPolicyAccess.CanChange(null));
        Assert.False(AgentExclusionPolicyAccess.CanChange(AgentRig.DefaultUser("riskmanagement", "entities_manage")));
        Assert.True(AgentExclusionPolicyAccess.CanChange(AgentRig.DefaultUser("data_catalogue_manage")));
        Assert.False(AgentExclusionPolicyAccess.CanChange(AgentRig.DefaultUser("data_catalogue_manage",
            Model.DecisionCycle.ThirdLineAssurance.PermissionKey)));
        var admin = AgentRig.DefaultUser("riskmanagement");
        admin.IsAdmin = true;
        Assert.Equal(GUIClient.Tools.AdminRoleClaim.IsHeldBy(admin), AgentExclusionPolicyAccess.CanChange(admin));
    }

    [Fact]
    public async Task TestNoAgentCallCanChangeThePolicy()
    {
        // No reviewed tool names the policy, and an argument naming it is never read: the policy is the runtime's.
        // M72 (T464): update_risk_classification — the name the approved spec gives it — changes a risk's own
        // classification (category, source, entity, people, score), not the data-classification policy. M105 (T652):
        // save_data_catalogue_record — the spec's name too — changes what one record says of its data. These are the two names
        // let through, and none of their arguments may name the policy either.
        const string policyWords = "classif|exclu|polic|setting|catalogue";
        var letThrough = new[] { "update_risk_classification", AgentDataCatalogueTools.SaveToolName };
        Assert.DoesNotContain(AgentToolInventory.Reviewed.Keys.Except(letThrough), name =>
            System.Text.RegularExpressions.Regex.IsMatch(name, policyWords));

        var world = new ClassifiedWorld { ServesSkeleton = ServesSkeleton };
        foreach (var tool in letThrough)
        {
            var arguments = world.Tools().Single(t => t.Name == tool).InputSchema()["properties"]!.AsObject();
            Assert.DoesNotContain(arguments.Select(p => p.Key), name => System.Text.RegularExpressions.Regex.IsMatch(name, policyWords));
        }

        // A record's data classes are what the policy withholds by, so the save may only ever add one: saying less would open the
        // record, and the risks linked to it, to agents (each class: TestSaveDataRecordNeverSaysLessThanTheRecordSays).
        var prompter = new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) };
        var lowering = world.EditArguments(AgentDataCatalogueTools.SaveToolName, excluded: false);
        lowering["personal_data"] = "not_personal";
        Assert.Equal(AgentToolErrors.RefusedByRule, (await world.Rig(prompter).CallAsync(AgentDataCatalogueTools.SaveToolName, lowering)).Status);
        Assert.Empty(prompter.WritePrompts);
        world.AssertNothingWritten();

        var rig = world.Rig();
        var answer = await rig.CallAsync("get_risk", new JsonObject
        {
            ["risk_id"] = 2, ["excluded_data_classes"] = new JsonArray(), ["policy"] = "none"
        });
        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.Same(AgentExclusionPolicy.Default, world.Policy);
    }

    [Fact]
    public async Task TestTheActivityPanelShowsAWithheldCallAsSuch()
    {
        var world = new ClassifiedWorld { ServesSkeleton = ServesSkeleton };
        var rig = world.Rig();
        await rig.CallAsync("get_risk", new JsonObject { ["risk_id"] = 2 });

        Assert.Contains(rig.Rig.Activity.Entries(), e => e.Tool == "get_risk" && e.Result == AgentToolErrors.Withheld);
    }

    /// <summary>T361: every class label the Agents window and the access dialog compute exists in every shipped culture.</summary>
    [Theory]
    [InlineData("Localization.resx")]
    [InlineData("Localization.en-US.resx")]
    [InlineData("Localization.pt-BR.resx")]
    public void TestEveryClassLabelResolvesIn(string file)
    {
        var declared = System.Xml.Linq.XDocument.Load(GUIClient.Tests.Resources.EntityConfigurationSchema.ResourcePath(file)).Root!
            .Elements("data").Select(d => d.Attribute("name")?.Value).ToHashSet(StringComparer.Ordinal);

        var missing = AgentDataClasses.All.Select(AgentDataClasses.LabelKey).Where(k => !declared.Contains(k)).ToList();

        Assert.True(missing.Count == 0, $"{file} does not declare: {string.Join(", ", missing)}");
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------

    private static List<string> ListedIds(ToolAnswer answer)
    {
        var data = answer.Data!.AsObject();
        JsonArray items = data["items"] is JsonArray direct ? direct
            : data["children"]?["items"] is JsonArray children ? children
            : data["runs"]?["items"] as JsonArray ?? data["rows"]?["items"] as JsonArray ?? new JsonArray();
        return items.Select(i => i!["id"] is { } id ? id.ToString() : (string)i["node"]!["node_ref"]!).ToList();
    }

    internal static Entity Entity(int id, string definition, string name, int? parent, params (string Type, string Value)[] properties) =>
        new()
        {
            Id = id, DefinitionName = definition, Status = "Active", Parent = parent, Updated = new DateTime(2026, 5, 1),
            EntitiesProperties = new[] { ("name", name) }.Concat(properties)
                .Select((p, i) => new EntitiesProperty { Id = id * 100 + i, Type = p.Item1, Name = p.Item1 + "-" + id, Value = p.Item2 })
                .ToList()
        };
}

/// <summary>T679: every case of <see cref="AgentDataClassExclusionTest"/> against a server without the entity skeleton (S81 D7).</summary>
public class AgentDataClassExclusionOnAnOlderServerTest : AgentDataClassExclusionTest
{
    protected override bool ServesSkeleton => false;
}

/// <summary>
/// A small organisation with every reason an item is withheld: a sensitive security level (S46), catalogued sensitive
/// personal data (S52), an uncatalogued data record, flag 5 on a risk, inheritance from a parent, and a host's entity.
/// Withheld items carry <see cref="Marker"/> in their text; an answer that contains it leaked.
/// </summary>
internal sealed class ClassifiedWorld
{
    public const string Marker = "SECRET";

    public AgentExclusionPolicy Policy { get; set; } = AgentExclusionPolicy.Default;
    public bool FailEntities { get; set; }

    /// <summary>The user may not read the data catalogue: its own read is refused, and the skeleton carries no mark of it.</summary>
    public bool RefusesCatalogue { get; set; }

    /// <summary>T678: whether the server has the entity skeleton; an older one answers 404, which the client reads as null.</summary>
    public bool ServesSkeleton { get; set; } = true;

    /// <summary>What the server answers a skeleton query instead of this world's own skeleton; null for that one.</summary>
    public Func<EntitySkeletonQuery, EntitySkeletonDto?>? SkeletonAnswer { get; set; }

    /// <summary>This world's skeleton as the server says it (<see cref="EntitySkeletonProjection"/>).</summary>
    public EntitySkeletonDto Skeleton(EntitySkeletonQuery query) =>
        EntitySkeletonProjection.Of(Entities, RefusesCatalogue ? null : Records, query);

    /// <summary>T354: the entity the server files a new risk or incident under (the user's single claim), or none.</summary>
    public int? FileNewItemsUnder { get; set; }
    public bool FailChains { get; set; }

    /// <summary>M89 (T576): each risk's associated entity (GET /Risks/{id}/Entity); none unless a test files one.</summary>
    public Dictionary<int, int> RiskAssociations { get; } = new();

    /// <summary>M89 (T577): the runs' risk links — (run, answer row or null for the run's own, risk); none unless a test makes one.</summary>
    public List<(int Run, int? Answer, int Risk)> RunRiskLinks { get; } = new();

    /// <summary>M88, M89: the run viewer's answer rows of every run; none unless a test answers a question.</summary>
    public List<AssessmentRunAnswer> DraftRows { get; } = new();

    /// <summary>Each risk's chain links, as GET /RiskChain/Risks/{id} returns them (the GUI's "Entity" field is a Legacy link).</summary>
    public Dictionary<int, Model.Risks.Chain.RiskChainLinkDto[]> ChainLinks { get; } = new()
    {
        [1] = new[] { Link(1, 22) },
        [5] = new[] { Link(5, 30) }
    };

    private static Model.Risks.Chain.RiskChainLinkDto Link(int riskId, int entityId) => new()
    {
        Id = riskId * 10, RiskId = riskId, EntityId = entityId, TargetType = "organizationData",
        Origin = RiskChainLinkOrigin.Legacy
    };
    public int ClassificationReads;

    public List<Entity> Entities { get; } = new()
    {
        AgentDataClassExclusionTest.Entity(10, "organization", "Org", null),
        AgentDataClassExclusionTest.Entity(11, "securityClassificationLevel", "Restricted", 10, ("sensitive", "True")),
        AgentDataClassExclusionTest.Entity(12, "securityClassificationLevel", "Internal", 10, ("sensitive", "False")),
        AgentDataClassExclusionTest.Entity(20, "application", Marker + " clinic", 10, ("securityClassification", "11")),
        AgentDataClassExclusionTest.Entity(21, "applicationModule", Marker + " module", 20),
        AgentDataClassExclusionTest.Entity(22, "application", "Portal", 10, ("securityClassification", "12")),
        AgentDataClassExclusionTest.Entity(30, "organizationData", Marker + " health records", 10),
        AgentDataClassExclusionTest.Entity(31, "organizationData", "Public catalogue", 10),
        AgentDataClassExclusionTest.Entity(32, "organizationData", Marker + " uncatalogued", 10),
        AgentDataClassExclusionTest.Entity(33, "organizationData", "Contacts", 10),
        AgentDataClassExclusionTest.Entity(40, "businessProcess", "Admissions", 10, ("data", "30"), ("data", "31")),
        // M78: a person a response-plan task may be assigned to.
        AgentDataClassExclusionTest.Entity(50, "person", "Bruno Reis", null, ("email", "bruno@example.test"))
    };

    public List<DataRecordSummaryDto> Records { get; } = new()
    {
        new() { EntityId = 30, Catalogued = true, PersonalData = PersonalDataCategory.SensitivePersonal, InvolvesMinors = false, LargeVolume = false, StrategicResearch = false },
        new() { EntityId = 31, Catalogued = true, PersonalData = PersonalDataCategory.NotPersonal, InvolvesMinors = false, LargeVolume = false, StrategicResearch = false },
        new() { EntityId = 32, Catalogued = false },
        new() { EntityId = 33, Catalogued = true, PersonalData = PersonalDataCategory.Personal, InvolvesMinors = false, LargeVolume = false, StrategicResearch = false }
    };

    public List<Risk> Risks { get; } = new()
    {
        new() { Id = 1, Subject = "Portal outage", Status = "New", EntityId = 22, LastUpdate = new DateTime(2026, 2, 1) },
        new() { Id = 2, Subject = Marker + " risk on health data", Status = "New", EntityId = 30, LastUpdate = new DateTime(2026, 2, 2) },
        new() { Id = 3, Subject = Marker + " flagged risk", Status = "New", LastUpdate = new DateTime(2026, 2, 3) },
        new() { Id = 4, Subject = Marker + " risk on an uncatalogued record", Status = "New", EntityId = 32, LastUpdate = new DateTime(2026, 2, 4) },
        // Linked in the GUI: EntityId stays null, the association lives in risk_to_entity and the chain (ChainLinks[5]).
        new() { Id = 5, Subject = Marker + " risk linked through the Entity field", Status = "New", LastUpdate = new DateTime(2026, 2, 5) }
    };

    public List<Vulnerability> Findings { get; } = new()
    {
        new() { Id = 1, Title = "Portal XSS", EntityId = 22, LifecycleStatus = FindingStatus.Active, FixTeamId = 2 },
        new() { Id = 2, Title = Marker + " clinic host finding", HostId = 2, LifecycleStatus = FindingStatus.Active, FixTeamId = 2 },
        new() { Id = 3, Title = Marker + " module finding", EntityId = 21, LifecycleStatus = FindingStatus.Active, FixTeamId = 2 },
        new() { Id = 4, Title = Marker + " finding linked only to risk 5", LifecycleStatus = FindingStatus.Active, FixTeamId = 2 }
    };

    public List<Host> Hosts { get; } = new()
    {
        new() { Id = 1, HostName = "portal01", EntityId = 22, Comment = "dmz" },
        new() { Id = 2, HostName = Marker + "-clinic01", EntityId = 20, Comment = Marker }
    };

    public List<Incident> Incidents { get; } = new()
    {
        new() { Id = 1, Name = "Portal phishing", Description = "Mail", ImpactedEntityId = 31, ReportDate = new DateTime(2026, 4, 1) },
        new() { Id = 2, Name = Marker + " incident", Description = Marker, EntityId = 30, ReportDate = new DateTime(2026, 4, 2) }
    };

    public List<Assessment> Assessments { get; } = new()
    {
        new() { Id = 1, Name = "Portal review", EntityId = 22 },
        new() { Id = 2, Name = Marker + " assessment", EntityId = 30 }
    };

    public List<AssessmentRun> Runs { get; } = new()
    {
        new() { Id = 1, AssessmentId = 1, EntityId = 22, Comments = "Portal run" },
        new() { Id = 2, AssessmentId = 1, EntityId = 20, Comments = Marker + " run" },
        new() { Id = 3, AssessmentId = 2, EntityId = 22, Comments = Marker + " run of a withheld assessment" }
    };

    public IRisksService RisksService { get; } = Substitute.For<IRisksService>();
    public IMitigationService Mitigations { get; } = Substitute.For<IMitigationService>();
    public IVulnerabilitiesService FindingsService { get; } = Substitute.For<IVulnerabilitiesService>();
    public IIncidentsService IncidentsService { get; } = Substitute.For<IIncidentsService>();
    public IIncidentResponsePlansService Plans { get; } = Substitute.For<IIncidentResponsePlansService>();
    public IAssessmentsService AssessmentsService { get; } = Substitute.For<IAssessmentsService>();
    public IAssessmentEvidenceService Evidence { get; } = Substitute.For<IAssessmentEvidenceService>();
    // M88 (T565): GET /Files/Types for the evidence tool (a PDF row).
    public IFilesService FilesService { get; } = Substitute.For<IFilesService>();
    public IEntitiesService EntitiesService { get; } = Substitute.For<IEntitiesService>();
    public IHostsService HostsService { get; } = Substitute.For<IHostsService>();
    public ITeamsService Teams { get; } = Substitute.For<ITeamsService>();

    /// <summary>T636: the technologies a finding may name, and what a creation fails with (none: it is made).</summary>
    public ITechnologiesService Technologies { get; } = Substitute.For<ITechnologiesService>();
    public Exception? FindingCreationFailure { get; set; }
    public IRiskIndexService RiskIndex { get; } = Substitute.For<IRiskIndexService>();
    public IDataCatalogueService Catalogue { get; } = Substitute.For<IDataCatalogueService>();
    public IRiskFlagsService Flags { get; } = Substitute.For<IRiskFlagsService>();
    public IRiskChainService Chains { get; } = Substitute.For<IRiskChainService>();
    public IUsersService Users { get; } = Substitute.For<IUsersService>();
    public IExploitationSignalsService Signals { get; } = Substitute.For<IExploitationSignalsService>();
    public IRiskGovernanceService Governance { get; } = Substitute.For<IRiskGovernanceService>();

    /// <summary>T521: the documents of a process; every upload is a write.</summary>
    public IAgentEntityDocumentStore DocumentsService { get; } = Substitute.For<IAgentEntityDocumentStore>();

    /// <summary>
    /// M87: the structures of the portal review (assessment 1, visible) and of the withheld assessment 2, whose texts carry
    /// the marker; every structure write lands here.
    /// </summary>
    public AgentStructureFake Structure { get; private set; } = null!;

    /// <summary>M102: the risk-level registers over this world's risks, and every write they were asked for, landed or not.</summary>
    public AgentRegisterFake Register { get; }
    public List<(string Call, string? Agent)> RegisterWrites { get; } = new();

    /// <summary>
    /// M102: arguments of a register tool on a visible item — the portal's risk 1 or a second one (6), an indicator, incident
    /// or archive of the portal's — or on a withheld one: risk 2, or the same row filed under the health records.
    /// </summary>
    private JsonObject? RegisterArguments(string tool, bool excluded)
    {
        if (Risks.All(r => r.Id != 6))
            Risks.Add(new Risk { Id = 6, Subject = "Portal defacement", Status = "New", EntityId = 22, LastUpdate = new DateTime(2026, 2, 6) });
        var other = excluded ? 2 : 6;
        Register.Correlations[0].RiskBId = other;
        var kri = Register.KriOf(1);
        (kri.EntityId, kri.Name) = excluded ? (30, Marker + " indicator") : (22, "Portal errors");
        (Register.Backtest.EntityId, Register.Backtest.IncidentName) = excluded ? (30, Marker + " incident") : (22, "Portal phishing");
        var committee = Register.CommitteeOf(1);
        (committee.EntityId, committee.Name) = excluded ? (30, Marker + " committee") : (22, "Portal committee");
        foreach (var party in Register.Parties)
        {
            (party.EntityId, party.Name) = excluded ? (30, $"{Marker} supplier {party.Id}") : (22, $"Portal supplier {party.Id}");
            foreach (var link in party.Links) (link.EntityId, link.EntityName) = (31, "Public catalogue");
        }
        // M105: a data record of the portal's, personal data, or the health records; the reports cover the same one.
        if (Entities.All(e => e.Id != 34))
        {
            Entities.Add(AgentDataClassExclusionTest.Entity(34, "organizationData", "Portal contacts", 22));
            Records.Add(new() { EntityId = 34, Catalogued = true, PersonalData = PersonalDataCategory.Personal, InvolvesMinors = false, LargeVolume = false, StrategicResearch = false });
        }
        var record = Register.Records[0];
        (record.EntityId, record.Name) = excluded ? (30, Marker + " health records") : (34, "Portal contacts");
        foreach (var link in Register.Dpias.SelectMany(d => d.Links))
            (link.EntityId, link.Kind, link.EntityName) = tool == "link_dpia"
                ? (31, DpiaLinkKind.DataRecord, "Public catalogue")
                : (record.EntityId, DpiaLinkKind.DataRecord, record.Name);
        // M106: a model of the portal's using its data record, or one of the health records'.
        foreach (var model in Register.Models)
        {
            (model.EntityId, model.Name) = excluded ? (30, $"{Marker} model {model.Id}") : (22, $"Portal model {model.Id}");
            foreach (var use in model.Data) (use.EntityId, use.Name) = (record.EntityId, record.Name);
        }
        var subject = excluded ? 2 : 1;
        if (tool == "reopen_risk_archive") (Register.Archives[0].RiskId, Risks.First(r => r.Id == subject).Status) = (subject, "Closed");
        var arguments = tool == "save_data_catalogue_record"
            ? new JsonObject { ["entity_id"] = record.EntityId, ["version"] = Register.RecordVersion(record.EntityId), ["retention_period_months"] = 72 }
            : Register.ArgumentsFor(tool);
        switch (tool)
        {
            case "link_dpia" or "unlink_dpia": arguments!["entity_id"] = record.EntityId; break;
            case "create_legal_requirement" or "update_legal_requirement": // a contract with the portal's or the withheld supplier
                (arguments!["kind"], arguments["third_party_id"]) = ("contract", 2);
                break;
            case "save_risk_correlation": arguments!["risk_a_id"] = other; break;
            case "set_ai_model_data": arguments!["data"] = new JsonArray(AgentRegisterFake.DataUse(record.EntityId, "output")); break;
            case "link_ai_model_risk": arguments!["risk_id"] = 6; break; // a risk of the portal's: only the model decides here
            case "create_kri" or "create_committee" or "create_third_party" or "create_ai_model": arguments!["entity_id"] = excluded ? 20 : 22; break;
            case "link_third_party" or "unlink_third_party": arguments!["entity_id"] = 31; break; // a data record anybody may see
            case "add_committee_member": arguments!["user_id"] = 7; break; // this world's one listed person
            case "link_kri_risk": arguments!["risk_id"] = 6; break;
            case "declare_reassessment_event" or "add_reassessment_event_risks": arguments!["risk_ids"] = new JsonArray(other); break;
            case "assess_incident_backtest": arguments!["risk_ids"] = new JsonArray(1); break;
            case "archive_risk":
                (arguments!["risk_id"], arguments["version"]) = (subject, AgentVersions.Risk(Risks.First(r => r.Id == subject), null, null));
                (arguments["close_reason_id"], arguments["accept_open_work"]) = (1, true);
                break;
        }
        return arguments;
    }

    private void SeedStructure()
    {
        Structure = new AgentStructureFake(AssessmentsService, ownsAssessmentList: false);
        Structure.Assessments[1] = AgentStructureFake.Copy(Assessments[0]);
        Structure.Assessments[2] = AgentStructureFake.Copy(Assessments[1]);
        foreach (var (assessment, offset, text) in new[] { (1, 10, "Portal"), (2, 20, Marker) })
        {
            Structure.Questions.Add(AgentStructureFake.Question(offset, assessment, 1, 0, text + " pentest done?",
                AssessmentAnswerType.MultipleChoice, null, AgentStructureFake.Option(offset * 10, "Sim"),
                AgentStructureFake.Option(offset * 10 + 1, text + " no", 0, "", 1)));
            Structure.Questions.Add(AgentStructureFake.Question(offset + 1, assessment, 1, 1, text + " scope?",
                AssessmentAnswerType.Text, AgentStructureFake.Rule(offset, "equals", "Sim")));
            Structure.Questions.Add(AgentStructureFake.Question(offset + 2, assessment, 1, 2, text + " hosts?", AssessmentAnswerType.Number));
        }
    }

    /// <summary>M87: arguments of a structure tool on assessment 1 (visible) or 2 (withheld), at the version read now.</summary>
    private JsonObject StructureArguments(string tool, bool excluded)
    {
        var id = excluded ? 2 : 1;
        var offset = excluded ? 20 : 10;
        var arguments = new JsonObject { ["assessment_id"] = id, ["version"] = Structure.Version(id) };
        switch (tool)
        {
            case "update_assessment": arguments["name"] = "Renamed review"; break;
            case "create_assessment_questions":
                arguments["questions"] = new JsonArray(new JsonObject { ["text"] = "A new question", ["answer_type"] = "text" });
                break;
            case "update_assessment_question": (arguments["question_id"], arguments["text"]) = (offset + 1, "Which scope now?"); break;
            case "arrange_assessment_questions":
                arguments["pages"] = new JsonArray(new JsonObject
                {
                    ["page_number"] = 1, ["question_ids"] = new JsonArray(offset + 2, offset, offset + 1)
                });
                break;
            case "delete_assessment_question": (arguments["question_id"], arguments["expected_answer_count"]) = (offset + 2, 0); break;
            case "add_assessment_options":
                arguments["question_id"] = offset;
                arguments["options"] = new JsonArray(new JsonObject { ["text"] = "Parcial" });
                break;
            case "update_assessment_option":
                (arguments["question_id"], arguments["option_id"], arguments["text"]) = (offset, offset * 10 + 1, "Não");
                break;
            case "delete_assessment_option":
                (arguments["question_id"], arguments["option_id"], arguments["expected_answer_count"]) = (offset, offset * 10 + 1, 0);
                break;
        }
        return arguments;
    }

    /// <summary>M77: risks the strict mitigation read answers "none" for (404), so plan_risk_mitigation may plan one.</summary>
    public HashSet<int> WithoutMitigation { get; } = new();

    /// <summary>Each risk's mitigation as the server holds it; a withheld risk's text carries the marker.</summary>
    public static Mitigation MitigationFor(int riskId) => new()
    {
        Id = riskId, RiskId = riskId, CurrentSolution = riskId == 1 ? "Patch" : Marker + " mitigation"
    };

    /// <summary>M97 (T628): the one open task of each risk's plan (the plan's id is the risk's); a withheld risk's carries the marker.</summary>
    public static MitigationTask TaskFor(int riskId) => new()
    {
        Id = 100 + riskId, MitigationId = riskId, Title = riskId == 1 ? "Patch the portal" : Marker + " task",
        Status = MitigationTaskStatus.Open
    };

    /// <summary>M72: each risk's technique links; a withheld risk's link name carries the marker.</summary>
    public Dictionary<int, List<Model.ExploitationSignals.AttackTechniqueDto>> TechniqueLinks { get; } = new()
    {
        [1] = new() { new() { Id = 1, TechniqueId = "T1566", TechniqueName = "Phishing" } },
        [2] = new() { new() { Id = 2, TechniqueId = "T1566", TechniqueName = Marker + " phishing of patients" } },
        [3] = new() { new() { Id = 3, TechniqueId = "T1566", TechniqueName = Marker + " flagged" } }
    };

    public ClassifiedWorld()
    {
        SeedStructure();
        Register = new AgentRegisterFake(id => Risks.First(r => r.Id == id), r => AgentVersions.Risk(r, null, null), RegisterWrites);
        // M72: the techniques routes and a loaded catalogue holding both techniques the edit arguments name.
        Signals.GetRiskTechniquesAsync(Arg.Any<int>()).Returns(c => Task.FromResult(
            TechniqueLinks.GetValueOrDefault(c.Arg<int>())?.ToList() ?? new List<Model.ExploitationSignals.AttackTechniqueDto>()));
        Signals.GetAttackCatalogueStatusAsync().Returns(_ => Task.FromResult(
            new Model.ExploitationSignals.AttackCatalogueStatusDto { Loaded = true, Version = "17.1" }));
        Signals.GetAttackTechniqueAsync(Arg.Any<string>()).Returns(c => Task.FromResult(
            new Model.ExploitationSignals.AttackCatalogueTechniqueDto { TechniqueId = c.Arg<string>(), Name = "Technique" }));
        Signals.AddRiskTechniqueAsync(Arg.Any<int>(), Arg.Any<Model.ExploitationSignals.AttackTechniqueRequest>())
            .Returns(c => Task.FromResult(new Model.ExploitationSignals.AttackTechniqueDto
                { Id = 9, TechniqueId = c.ArgAt<Model.ExploitationSignals.AttackTechniqueRequest>(1).TechniqueId }));

        // M72: what the risk-review tools read — the lists, Gate A (not holding), the plans and the people.
        RisksService.GetRiskCloseReasons().Returns(_ => new List<CloseReason> { new() { Value = 1, Name = "Mitigated" } });
        RisksService.GetProbabilitiesAsync().Returns(_ => Task.FromResult<List<Likelihood>?>(new List<Likelihood> { new() { Value = 1, Name = "Rare" } }));
        RisksService.GetImpactsAsync().Returns(_ => Task.FromResult<List<Impact>?>(new List<Impact> { new() { Value = 1, Name = "Minor" } }));
        Flags.GetRiskFlagsAsync(Arg.Any<int>()).Returns(c => Task.FromResult(FlagsOf(c.Arg<int>())));
        // M108 (T663): the declaration retract_risk_flag takes back.
        Flags.WithdrawAsync(Arg.Any<int>(), Arg.Any<RiskFlagCode>(), Arg.Any<string>()).Returns(c =>
        {
            Dependent.Remove(c.ArgAt<int>(0));
            return Task.FromResult(FlagsOf(c.ArgAt<int>(0)));
        });
        // T658: a deletion reads the item back, so each one below lands in the lists it reads: a deleted plan answers 404.
        var gonePlans = new HashSet<int>();
        var goneTasks = new HashSet<int>();
        Plans.GetByIdAsync(Arg.Any<int>(), Arg.Any<bool>()).Returns(c => gonePlans.Contains(c.ArgAt<int>(0))
            ? throw new HttpRequestException("Not found", null, System.Net.HttpStatusCode.NotFound)
            : Task.FromResult(new IncidentResponsePlan { Id = c.ArgAt<int>(0), Name = "Portal playbook" }));
        Plans.DeleteAsync(Arg.Any<int>()).Returns(c =>
        {
            gonePlans.Add(c.Arg<int>());
            return Task.CompletedTask;
        });
        Plans.DeleteTaskAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(c =>
        {
            goneTasks.Add(c.ArgAt<int>(1));
            return Task.CompletedTask;
        });
        // M78: plan 1's tasks — one assigned to a visible person, one to the withheld clinic application — and plan 2, an
        // approved plan with no tasks that may be started for an incident; and the plan, task and incident-link writes.
        Plans.GetTasksByPlanIdAsync(Arg.Any<int>()).Returns(c => Task.FromResult(c.Arg<int>() != 1
            ? new List<IncidentResponsePlanTask>()
            : PlanOneTasks().Where(t => !goneTasks.Contains(t.Id)).ToList()));
        Plans.GetDependenciesAsync(Arg.Any<int>()).Returns(_ => Task.FromResult(new List<Model.IncidentResponsePlan.IrpTaskDependency>()));
        Plans.GetAllApprovedAsync().Returns(_ => Task.FromResult(new List<IncidentResponsePlan>
        {
            new() { Id = 1, Name = "Portal playbook", HasBeenApproved = true }, new() { Id = 2, Name = "Outage playbook", HasBeenApproved = true }
        }));
        // M99 (T634): every plan, which delete_person reads for the people a plan and its tasks name.
        Plans.GetAllAsync().Returns(_ => Task.FromResult(new List<IncidentResponsePlan>
        {
            new() { Id = 1, Name = "Portal playbook", HasBeenApproved = true }, new() { Id = 2, Name = "Outage playbook", HasBeenApproved = true }
        }));
        Plans.CreateAsync(Arg.Any<IncidentResponsePlan>()).Returns(c => Task.FromResult(new IncidentResponsePlan { Id = 60, Name = c.Arg<IncidentResponsePlan>().Name }));
        Plans.UpdateAsync(Arg.Any<IncidentResponsePlan>()).Returns(c => Task.FromResult(c.Arg<IncidentResponsePlan>()));
        Plans.CreateTaskAsync(Arg.Any<IncidentResponsePlanTask>()).Returns(c => Task.FromResult(new IncidentResponsePlanTask { Id = 70, PlanId = 1 }));
        Plans.UpdateTaskAsync(Arg.Any<IncidentResponsePlanTask>()).Returns(c => Task.FromResult(c.Arg<IncidentResponsePlanTask>()));
        Users.GetAllAsync(Arg.Any<bool>()).Returns(_ => Task.FromResult(new List<UserListing> { new() { Id = 7, Name = "Ana Lima" } }));
        RisksService.GetAllRisksAsync(Arg.Any<bool>()).Returns(_ => Task.FromResult(Risks.ToList()));
        Findings.First(f => f.Id == 4).Risks = new List<Risk> { Risks.First(r => r.Id == 5) };
        Chains.GetRiskChainAsync(Arg.Any<int>()).Returns(c =>
        {
            if (FailChains) throw new HttpRequestException("Forbidden", null, System.Net.HttpStatusCode.Forbidden);
            var links = ChainLinks.TryGetValue(c.Arg<int>(), out var l) ? l.ToList() : new List<Model.Risks.Chain.RiskChainLinkDto>();
            return Task.FromResult(new Model.Risks.Chain.RiskChainDto
            {
                RiskId = c.Arg<int>(),
                Levels = new List<Model.Risks.Chain.RiskChainLevelDto> { new() { Links = links } }
            });
        });
        RisksService.GetRiskMgmtReviews(Arg.Any<int>()).Returns(c => new List<MgmtReview>
        {
            new() { Id = 1, RiskId = c.Arg<int>(), Comments = c.Arg<int>() == 1 ? "Reviewed" : Marker + " review" }
        });
        Mitigations.GetByRiskIdAsync(Arg.Any<int>()).Returns(c => Task.FromResult<Mitigation?>(new Mitigation
        {
            Id = c.Arg<int>(), RiskId = c.Arg<int>(), CurrentSolution = c.Arg<int>() == 1 ? "Patch" : Marker + " mitigation"
        }));
        Mitigations.GetByRiskIdOrThrowAsync(Arg.Any<int>()).Returns(c => Task.FromResult<Mitigation?>(
            WithoutMitigation.Contains(c.Arg<int>()) ? null : MitigationFor(c.Arg<int>())));
        // M97 (T627, T628): what goes with a risk — its plan's one task, no acceptance or decision, the findings linked to
        // it — and the two writes (DELETE /Risks/{id}, PUT /MitigationTasks/{id}), each answering as the server does.
        Governance.GetTasksByRiskAsync(Arg.Any<int>()).Returns(c => Task.FromResult(new List<MitigationTask> { TaskFor(c.Arg<int>()) }));
        Governance.GetAcceptancesAsync(Arg.Any<int>()).Returns(_ => Task.FromResult(new List<RiskAcceptance>()));
        Flags.GetDecisionsAsync(Arg.Any<int>()).Returns(_ => Task.FromResult(new List<RiskDecisionDto>()));
        RisksService.GetVulnerabilitiesAsync(Arg.Any<int>()).Returns(c => Task.FromResult(
            Findings.Where(f => (f.Risks ?? new List<Risk>()).Any(r => r.Id == c.Arg<int>())).ToList()));
        RisksService.DeleteRiskAsync(Arg.Any<int>()).Returns(c =>
        {
            Risks.RemoveAll(r => r.Id == c.Arg<int>());
            return Task.CompletedTask;
        });
        Governance.UpdateTaskAsync(Arg.Any<Model.Governance.MitigationTaskRequest>()).Returns(c => Task.FromResult(
            TaskFor(c.Arg<Model.Governance.MitigationTaskRequest>().MitigationId)));
        // M77: the lists the mitigation tools take ids from, and the creation.
        Mitigations.GetStrategiesAsync().Returns(_ => Task.FromResult<List<PlanningStrategy>?>(new List<PlanningStrategy> { new() { Value = 1, Name = "Mitigate" } }));
        Mitigations.GetEffortsAsync().Returns(_ => Task.FromResult<List<MitigationEffort>?>(new List<MitigationEffort> { new() { Value = 1, Name = "Minor" } }));
        Mitigations.GetCostsAsync().Returns(_ => Task.FromResult<List<MitigationCost>?>(new List<MitigationCost> { new() { Value = 1, Name = "Low" } }));
        Mitigations.Create(Arg.Any<MitigationDto>()).Returns(c => new Mitigation { Id = 60, RiskId = c.Arg<MitigationDto>().RiskId });

        FindingsService.GetFilteredAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string>(), Arg.Any<bool>())
            .Returns(_ => Task.FromResult(Tuple.Create(Findings.ToList(), Findings.Count, true)));
        // T635: a finding that is gone answers 404, which is what delete_finding reads back.
        FindingsService.GetOneAsync(Arg.Any<int>()).Returns(c => Task.FromResult(Findings.FirstOrDefault(f => f.Id == c.Arg<int>())
            ?? throw new System.Net.Http.HttpRequestException("Not found", null, System.Net.HttpStatusCode.NotFound)));
        FindingsService.DeleteAsync(Arg.Any<int>()).Returns(c =>
        {
            Findings.RemoveAll(f => f.Id == c.Arg<int>());
            return Task.CompletedTask;
        });
        // T636: a finding with no entity is filed under the user's only claim, as a risk is.
        FindingsService.CreateFindingAsync(Arg.Any<Vulnerability>()).Returns(c =>
        {
            if (FindingCreationFailure is { } failure) return Task.FromException<Vulnerability>(failure);
            var created = AgentEditFixtures.CopyOf(c.Arg<Vulnerability>());
            (created.Id, created.EntityId) = (50, created.EntityId ?? FileNewItemsUnder);
            Findings.Add(created);
            return Task.FromResult(created);
        });
        FindingsService.UpdateFindingAsync(Arg.Any<Vulnerability>()).Returns(Task.CompletedTask);
        Technologies.GetAllAsync().Returns(_ => Task.FromResult(new List<Technology> { new() { Value = 1, Name = "Not Specified" } }));
        Signals.GetVulnerabilityTechniquesAsync(Arg.Any<int>()).Returns(_ => Task.FromResult(new List<Model.ExploitationSignals.AttackTechniqueDto>()));
        FindingsService.GetStatusHistoryAsync(Arg.Any<int>()).Returns(c => Task.FromResult(new List<FindingStatusHistory>
        {
            new() { Id = 1, VulnerabilityId = c.Arg<int>(), ToStatus = FindingStatus.Verified, Justification = c.Arg<int>() == 1 ? "ok" : Marker }
        }));
        FindingsService.UpdateLifecycleStatusAsync(Arg.Any<int>(), Arg.Any<FindingStatus>(), Arg.Any<string?>(), Arg.Any<int?>())
            .Returns(c => Task.FromResult(new Vulnerability { Id = c.ArgAt<int>(0), LifecycleStatus = c.ArgAt<FindingStatus>(1) }));
        FindingsService.AddActionAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<NrAction>()).Returns(c => Task.FromResult(c.ArgAt<NrAction>(2)));
        Teams.GetAllAsync().Returns(_ => Task.FromResult(new List<Team> { new() { Value = 2, Name = "Blue" }, new() { Value = 3, Name = "Red" } }));

        IncidentsService.GetAllAsync().Returns(_ => Task.FromResult(Incidents.ToList()));
        IncidentsService.DeleteAsync(Arg.Any<int>()).Returns(c =>
        {
            Incidents.RemoveAll(i => i.Id == c.Arg<int>());
            return Task.CompletedTask;
        });
        IncidentsService.GetIncidentResponsPlanIdsByIdAsync(Arg.Any<int>()).Returns(_ => Task.FromResult(new List<int>()));
        IncidentsService.UpdateAsync(Arg.Any<Incident>()).Returns(c => Task.FromResult(c.Arg<Incident>()));
        // M98 (T629–T631): no attachment and no execution anywhere, so a visible incident, plan or task can be deleted.
        IncidentsService.GetAttachmentsAsync(Arg.Any<int>()).Returns(_ => Task.FromResult(new List<Model.DTO.FileListing>()));
        Plans.GetAttachmentsAsync(Arg.Any<int>()).Returns(_ => Task.FromResult(new List<Model.DTO.FileListing>()));
        Plans.GetTaskAttachmentsAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(_ => Task.FromResult(new List<Model.DTO.FileListing>()));
        Plans.GetExecutionsByPlanIdAsync(Arg.Any<int>()).Returns(_ => Task.FromResult(new List<IncidentResponsePlanExecution>()));

        // T354: the create tools and the incident timeline.
        RisksService.GetRiskCategoriesAsync().Returns(_ => Task.FromResult(new List<Category> { new() { Value = 1, Name = "Access" } }));
        RisksService.GetRiskSourcesAsync().Returns(_ => Task.FromResult<List<Source>?>(new List<Source> { new() { Value = 1, Name = "People" } }));
        RisksService.GetRiskScore(1, 1).Returns(1.5f);
        RisksService.CreateRisk(Arg.Any<Risk>()).Returns(c =>
        {
            var created = new Risk { Id = 50, Subject = c.Arg<Risk>().Subject, Status = "New", EntityId = FileNewItemsUnder,
                LastUpdate = new DateTime(2026, 11, 17) };
            Risks.Add(created);
            return created;
        });
        RisksService.CreateRiskScoring(Arg.Any<RiskScoring>()).Returns(c => c.Arg<RiskScoring>());
        IncidentsService.GetNextSequenceAsync(Arg.Any<int>()).Returns(_ => Task.FromResult(3));
        IncidentsService.CreateAsync(Arg.Any<Incident>()).Returns(c =>
        {
            var created = new Incident { Id = 50, Name = c.Arg<Incident>().Name, Description = c.Arg<Incident>().Description,
                EntityId = FileNewItemsUnder, ReportDate = new DateTime(2026, 11, 17) };
            Incidents.Add(created);
            return Task.FromResult(created);
        });
        IncidentsService.AddTimelineEntryAsync(Arg.Any<int>(), Arg.Any<string>())
            .Returns(c => Task.FromResult(new IncidentTimelineEntryDto { Id = 1, IncidentId = c.ArgAt<int>(0) }));
        // M108 (T662): each incident's recorded timeline: one entry of the signed-in user.
        IncidentsService.GetTimelineAsync(Arg.Any<int>()).Returns(c => Task.FromResult(
            Timeline.Where(e => e.IncidentId == c.Arg<int>()).ToList()));
        IncidentsService.UpdateTimelineEntryAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string>()).Returns(c => Task.FromResult(
            new IncidentTimelineEntryDto { Id = c.ArgAt<int>(1), IncidentId = c.ArgAt<int>(0), UserId = AgentRig.UserId, Text = c.ArgAt<string>(2) }));
        IncidentsService.DeleteTimelineEntryAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(c =>
        {
            Timeline.RemoveAll(e => e.Id == c.ArgAt<int>(1));
            return Task.CompletedTask;
        });

        // M100 (T637): and every assessment create_assessment made through the structure fake, as the server lists it.
        AssessmentsService.GetAssessmentsAsync().Returns(_ => Task.FromResult<List<Assessment>?>(Assessments
            .Concat(Structure.Assessments.Values.Where(a => Assessments.All(x => x.Id != a.Id)).Select(AgentStructureFake.Copy))
            .ToList()));
        AssessmentsService.GetAssessmentRuns(Arg.Any<int>()).Returns(c => Runs.Where(r => r.AssessmentId == c.Arg<int>()).ToList());
        AssessmentsService.DeleteRunAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(c =>
        {
            Runs.RemoveAll(r => r.Id == c.ArgAt<int>(1));
            return Task.CompletedTask;
        });
        AssessmentsService.GetAssessmentRunAnsers(Arg.Any<int>(), Arg.Any<int>()).Returns(c => c.ArgAt<int>(1) == 1
            ? new List<AssessmentRunsAnswer>()
            : new List<AssessmentRunsAnswer> { new() { Id = 9, QuestionId = 2, Question = new AssessmentQuestion { Question = Marker } } });
        AssessmentsService.GetAssessmentQuestions(Arg.Any<int>()).Returns(new List<AssessmentQuestion> { new() { Id = 1, AssessmentId = 1, Question = "Backups?" } });
        AssessmentsService.GetAssessmentAnswers(Arg.Any<int>()).Returns(new List<AssessmentAnswer> { new() { Id = 1, AssessmentId = 1, QuestionId = 1, Answer = "Yes" } });
        AssessmentsService.CreateRunAnswer(Arg.Any<int>(), Arg.Any<AssessmentRunsAnswerDto>()).Returns(new AssessmentRunsAnswer { Id = 10 });
        // M88 (T562, T563): the run viewer's answer rows (none yet), its answer save and the run creation.
        AssessmentsService.GetDraftAnswersAsync(Arg.Any<int>())
            .Returns(c => Task.FromResult<List<AssessmentRunAnswer>?>(DraftRows.Where(a => a.AssessmentRunId == c.Arg<int>()).ToList()));
        // M89 (T576, T577): a risk's associated entity and the runs' risk links, as the server reads them.
        RisksService.GetEntityIdFromRisk(Arg.Any<int>())
            .Returns(c => RiskAssociations.TryGetValue(c.Arg<int>(), out var entity) ? entity : (int?)null);
        AssessmentsService.GetRunRiskLinksAsync(Arg.Any<int>()).Returns(c => Task.FromResult<Model.Assessments.AssessmentRunRiskLinks?>(
            new Model.Assessments.AssessmentRunRiskLinks
            {
                RunId = c.Arg<int>(),
                Run = new Model.Assessments.AssessmentRiskLinkList
                {
                    Risks = RunRiskLinks.Where(l => l.Run == c.Arg<int>() && l.Answer is null)
                        .Select(l => new Model.Assessments.AssessmentLinkedRisk { RiskId = l.Risk }).ToList()
                },
                Answers = RunRiskLinks.Where(l => l.Run == c.Arg<int>() && l.Answer is not null).GroupBy(l => l.Answer!.Value)
                    .Select(g => new Model.Assessments.AssessmentAnswerRiskLinks
                    {
                        AnswerId = g.Key, Risks = g.Select(l => new Model.Assessments.AssessmentLinkedRisk { RiskId = l.Risk }).ToList()
                    }).ToList()
            }));
        AssessmentsService.SaveRunAnswerAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<int?>())
            .Returns(c => Task.FromResult(new AssessmentRunAnswer { Id = 11, AssessmentRunId = c.ArgAt<int>(0), AssessmentQuestionId = c.ArgAt<int>(1) }));
        // M88 (T568): a submission closes the run and raises nothing (its only option scores 0).
        AssessmentsService.SubmitRunAsync(Arg.Any<int>(), Arg.Any<IReadOnlyCollection<int>?>()).Returns(c =>
        {
            var submitted = Runs.First(r => r.Id == c.ArgAt<int>(0));
            (submitted.Status, submitted.AnalystId) = (1, AgentRig.UserId);
            return Task.FromResult(new Model.Assessments.AssessmentRunSubmission { RunId = submitted.Id });
        });
        AssessmentsService.CreateAssessmentRunAsync(Arg.Any<AssessmentRunDto>()).Returns(c =>
        {
            var created = new AssessmentRun
            {
                Id = 60, AssessmentId = c.Arg<AssessmentRunDto>().AssessmentId, EntityId = c.Arg<AssessmentRunDto>().EntityId,
                HostId = c.Arg<AssessmentRunDto>().HostId, AnalystId = AgentRig.UserId
            };
            Runs.Add(created);
            return Task.FromResult(created);
        });
        AssessmentsService.When(a => a.UpdateAssessmentRun(Arg.Any<AssessmentRunDto>()))
            .Do(c => Runs.First(r => r.Id == c.Arg<AssessmentRunDto>().Id).Comments = c.Arg<AssessmentRunDto>().Comments);
        Evidence.GetRunEvidenceAsync(Arg.Any<int>()).Returns(c => Task.FromResult(new[] { EvidenceOf(c.Arg<int>()) }
            .Where(e => !GoneEvidence.Contains(e.UniqueName)).ToList()));
        // M108 (T661): an evidence file deleted, through the tools' narrow store.
        Evidence.DeleteEvidenceAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string>()).Returns(c =>
        {
            GoneEvidence.Add(c.ArgAt<string>(2));
            return Task.CompletedTask;
        });
        // M88 (T564, T565): the comment save, the evidence upload of bytes and the file types the evidence tool asks for.
        Evidence.SaveCommentAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string?>())
            .Returns(c => Task.FromResult(new AssessmentRunAnswer { Id = 12, AssessmentRunId = c.ArgAt<int>(0), AssessmentQuestionId = c.ArgAt<int>(1) }));
        Evidence.UploadEvidenceAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string>(), Arg.Any<byte[]>())
            .Returns(c => Task.FromResult(new AssessmentAnswerEvidence { QuestionId = c.ArgAt<int>(1), Name = c.ArgAt<string>(2), UniqueName = "ev-1" }));
        FilesService.GetAllowedTypesAsync().Returns(_ => Task.FromResult(new List<FileType> { new() { Value = 19, Name = "application/pdf" } }));

        EntitiesService.GetAllFromServerAsync(Arg.Any<bool>()).Returns(_ => Task.FromResult(Entities.ToList()));
        // S55 as amended: the cached list a read tool takes; this world's "cache" always holds the world as it is now.
        EntitiesService.GetAllAsync(Arg.Any<string?>(), Arg.Any<bool>()).Returns(c => Task.FromResult(Entities
            .Where(e => c.ArgAt<string?>(0) is not { } type || e.DefinitionName == type).ToList()));
        EntitiesService.GetByIdFromServerAsync(Arg.Any<int>()).Returns(c => Entities.FirstOrDefault(e => e.Id == c.Arg<int>()));
        EntitiesService.GetSkeletonFromServerAsync(Arg.Any<EntitySkeletonQuery>()).Returns(c =>
            SkeletonAnswer is { } answer ? answer(c.Arg<EntitySkeletonQuery>())
            : ServesSkeleton ? Skeleton(c.Arg<EntitySkeletonQuery>()) : null);
        EntitiesService.SaveEntityAsync(Arg.Any<EntityDto>()).Returns(c => Task.FromResult<Entity?>(Entities.First(e => e.Id == c.Arg<EntityDto>().Id)));
        // M79: the types this world's entities have, the creation (filed where it was asked) and the deletion.
        EntitiesService.GetEntitiesConfigurationAsync().Returns(_ => Task.FromResult(EntityConfiguration()));
        EntitiesService.CreateEntityAsync(Arg.Any<EntityDto>()).Returns(c =>
        {
            var sent = c.Arg<EntityDto>();
            var created = AgentDataClassExclusionTest.Entity(70 + Entities.Count, sent.DefinitionName,
                sent.EntitiesProperties.First(p => p.Type == "name").Value, sent.Parent);
            Entities.Add(created);
            return Task.FromResult<Entity?>(created);
        });
        DocumentsService.ListAsync(Arg.Any<int>()).Returns(c => Task.FromResult(
            AttachedDocuments.Where(d => d.EntityId == c.Arg<int>()).ToList()));
        DocumentsService.DeleteAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(c =>
        {
            AttachedDocuments.RemoveAll(d => d.Id == c.ArgAt<int>(1));
            return Task.CompletedTask;
        });
        DocumentsService.UploadAsync(Arg.Any<int>(), Arg.Any<string>(), Arg.Any<byte[]>()).Returns(c => Task.FromResult(
            new EntityDocument { Name = c.ArgAt<string>(1), UniqueName = "doc-1", Size = c.ArgAt<byte[]>(2).Length, EntityId = c.ArgAt<int>(0) }));
        EntitiesService.DeleteAsync(Arg.Any<int>()).Returns(c =>
        {
            Entities.RemoveAll(e => e.Id == c.Arg<int>());
            return Task.CompletedTask;
        });

        HostsService.GetFilteredAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<string?>())
            .Returns(c => (HostsFor(c.ArgAt<string?>(2)), Hosts.Count));
        HostsService.DeleteHostAsync(Arg.Any<int>()).Returns(c =>
        {
            Hosts.RemoveAll(h => h.Id == c.Arg<int>());
            return Task.CompletedTask;
        });
        HostsService.GetAllHostServiceAsync(Arg.Any<int>()).Returns(_ => Task.FromResult(new List<HostsService>()));
        HostsService.GetVulnerabilitySummaryAsync(Arg.Any<int>()).Returns(_ => Task.FromResult(new HostVulnerabilitySummaryDto()));
        // M91 (T597): the server files a host with no entity under the user's only claim, as it does a risk.
        HostsService.Create(Arg.Any<Host>()).Returns(c =>
        {
            var sent = c.Arg<Host>();
            var created = new Host
            {
                Id = 50, HostName = sent.HostName, Ip = sent.Ip, Source = sent.Source, Status = sent.Status,
                EntityId = sent.EntityId ?? FileNewItemsUnder
            };
            Hosts.Add(created);
            return Task.FromResult<Host?>(created);
        });

        RiskIndex.GetOverviewAsync(Arg.Any<string?>(), Arg.Any<DateOnly?>(), Arg.Any<CancellationToken>())
            .Returns(c => Task.FromResult(Overview(c.ArgAt<string?>(0))));
        RiskIndex.GetNodesAsync(Arg.Any<string?>(), Arg.Any<RiskIndexDimension>(), Arg.Any<string?>(), Arg.Any<DateOnly?>(),
                Arg.Any<CancellationToken>())
            .Returns(c => Task.FromResult(new RiskIndexNodeChildrenDto(Node(c.ArgAt<string?>(0)), RiskIndexDimension.Unit,
                Array.Empty<RiskIndexComparabilityGroupDto>(),
                new[] { Row("e:22", "Portal"), Row("e:20", Marker + " clinic"), Row("u", "Unassigned") }, 0)));

        Catalogue.GetRecordsAsync(Arg.Any<bool>()).Returns(_ =>
        {
            Interlocked.Increment(ref ClassificationReads);
            if (RefusesCatalogue) throw new HttpRequestException("Forbidden", null, System.Net.HttpStatusCode.Forbidden);
            return Task.FromResult(Records.ToList());
        });
        Flags.GetFlaggedAsync(Arg.Any<RiskFlagCode?>(), Arg.Any<bool?>()).Returns(_ =>
        {
            Interlocked.Increment(ref ClassificationReads);
            return Task.FromResult(new List<FlaggedRiskDto>
            {
                new() { RiskId = 3, Subject = Marker, Flags = new List<RiskFlagCode> { RiskFlagCode.SensitiveData } }
            });
        });
    }

    /// <summary>M79: every type of this world, the organisation and the applications taking the children the tools add.</summary>
    private static EntitiesConfiguration EntityConfiguration()
    {
        EntityDefinition Type(params string[] children) => new()
        {
            AllowedChildren = children.ToList(),
            Properties = new Dictionary<string, EntityType> { ["name"] = new() { Type = "String", Nullable = false, MaxSize = 250 } }
        };
        // T559: a process's application links, multi-valued as in the real configuration.
        var process = Type();
        process.Properties["applications"] = new EntityType
        {
            Type = "Definition(application)", Multiple = true, Nullable = true, MaxSize = 250
        };
        // T573: an organisation unit's responsible people, multi-valued as in configuration 2.10. T575: and its people.
        var unit = Type("person");
        unit.Properties["responsible"] = new EntityType { Type = "Definition(person)", Multiple = true, Nullable = true, MaxSize = 250 };
        return new EntitiesConfiguration
        {
            Version = "1.0",
            Definitions = new Dictionary<string, EntityDefinition>
            {
                ["organizationUnit"] = unit,
                ["organization"] = Type("application", "organizationData", "businessProcess", "securityClassificationLevel"),
                ["securityClassificationLevel"] = Type(), ["application"] = Type("applicationModule", "organizationData"),
                ["applicationModule"] = Type(), ["organizationData"] = Type(), ["businessProcess"] = process, ["person"] = Type()
            }
        };
    }

    private List<Host> HostsFor(string? filter)
    {
        if (filter is null || !filter.StartsWith("id==", StringComparison.Ordinal)) return Hosts.ToList();
        var ids = filter["id==".Length..].Split('|').Select(int.Parse).ToHashSet();
        return Hosts.Where(h => ids.Contains(h.Id)).ToList();
    }

    private static RiskIndexNodeRef Node(string? key) =>
        new(key ?? "org", key == "e:20" ? Marker + " clinic" : key == "e:22" ? "Portal" : "Organization", key is null ? "org" : "entity");

    private static RiskIndexNodeRowDto Row(string key, string label) => new(new RiskIndexNodeRef(key, label, "entity"), 40, "high",
        RiskIndexDisplayState.Point, RiskIndexProvenance.Official, 1, 0.9, 3, 0, false, "g", null, null, null);

    private static RiskIndexOverviewDto Overview(string? key) => new(Node(key),
        new[] { new RiskIndexNodeRef("org", "Organization", "org"), new RiskIndexNodeRef("e:20", Marker + " clinic", "entity"), Node(key) },
        new DateOnly(2026, 11, 1), new DateTime(2026, 11, 1), RiskIndexProvenance.Official, null!, RiskIndexMode.Full, null,
        Array.Empty<RiskIndexCategoryDto>(), Array.Empty<RiskIndexSealDto>(), Array.Empty<RiskIndexChipDto>(), null!, 1,
        Array.Empty<RiskIndexBandDto>(), Array.Empty<RiskIndexNodeRef>());

    /// <summary>The production source over this world's services; <see cref="FailEntities"/> breaks its entity read.</summary>
    public IAgentClassificationSource Source() => new WorldSource(this);

    public AgentClassificationOptions Classification() => new(Source(), () => Policy);

    public IReadOnlyList<IAgentTool> Tools() =>
        AgentReadToolCatalog.Create(
                new AgentReadServices(RisksService, Mitigations, FindingsService, IncidentsService, Plans, AssessmentsService,
                    Evidence, EntitiesService, HostsService, Users, Signals, Flags) { Documents = DocumentsService },
                new RiskOverviewAgentTools(RiskIndex).Tools)
            .Concat(AgentEditToolCatalog.Create(new AgentEditServices(RisksService, FindingsService, Teams, IncidentsService,
                AssessmentsService, EntitiesService, HostsService, Mitigations, Plans, Users, Flags, Signals, Governance)
            {
                Documents = DocumentsService, Intake = AgentTestIntake.Shared,
                AssessmentEvidence = new AgentAssessmentEvidenceStore(Evidence, FilesService), Workspace = Register.Services(),
                Technologies = Technologies
            }))
            .ToList();

    public AgentReadRig Rig(ScriptedPrompter? prompter = null) =>
        AgentReadRig.OverTools(Tools(), Classification(), AgentReadRig.Everything(), prompter: prompter);

    public JsonObject EditArguments(string tool, bool excluded)
    {
        var risk = Risks.First(r => r.Id == (excluded ? 2 : 1));
        var finding = Findings.First(f => f.Id == (excluded ? 2 : 1));
        var incident = Incidents.First(i => i.Id == (excluded ? 2 : 1));
        var run = Runs.First(r => r.Id == (excluded ? 2 : 1));
        var entity = Entities.First(e => e.Id == (excluded ? 20 : 22));
        var host = Hosts.First(h => h.Id == (excluded ? 2 : 1));
        return tool switch
        {
            "update_risk" => new JsonObject { ["risk_id"] = risk.Id, ["version"] = AgentVersions.Risk(risk, null, null), ["notes"] = "New notes" },
            "update_finding_status" => new JsonObject { ["finding_id"] = finding.Id, ["version"] = AgentVersions.Finding(finding), ["status"] = "verified" },
            "update_finding_assignment" => new JsonObject { ["finding_id"] = finding.Id, ["version"] = AgentVersions.Finding(finding), ["fix_team_id"] = 3 },
            "add_finding_note" => new JsonObject { ["finding_id"] = finding.Id, ["note"] = "Checked" },
            "update_incident" => new JsonObject { ["incident_id"] = incident.Id, ["version"] = AgentVersions.Incident(incident), ["notes"] = "More" },
            "answer_assessment_question" => new JsonObject { ["assessment_id"] = 1, ["run_id"] = run.Id, ["question_id"] = 1, ["answer_id"] = 1 },
            "comment_assessment_run" => new JsonObject { ["assessment_id"] = 1, ["run_id"] = run.Id, ["version"] = AgentVersions.AssessmentRun(run), ["comments"] = "Reviewed" },
            // M88 (T564, T565): question 1 of the portal's run, or of the withheld clinic application's run.
            "answer_assessment_questions" => new JsonObject
            {
                ["assessment_id"] = 1, ["run_id"] = run.Id, ["version"] = RunAnswersVersion(run),
                ["answers"] = new JsonArray(new JsonObject { ["question_id"] = 1, ["option_id"] = 1 })
            },
            "attach_assessment_evidence" => new JsonObject
            {
                ["assessment_id"] = 1, ["run_id"] = run.Id, ["question_id"] = 1, ["file"] = AgentTestIntake.FileName
            },
            // M88 (T568): the same runs, submitted.
            "submit_assessment_run" => new JsonObject { ["assessment_id"] = 1, ["run_id"] = run.Id, ["version"] = RunAnswersVersion(run) },
            // M88 (T563): a run of the portal review on the withheld clinic application, or on the public catalogue (the
            // portal itself already has an open run).
            "create_assessment_run" => new JsonObject { ["assessment_id"] = 1, ["entity_id"] = excluded ? 20 : 31 },
            "update_entity_fields" => new JsonObject { ["entity_id"] = entity.Id, ["version"] = AgentVersions.Entity(entity), ["description"] = "New" },
            "update_host_fields" => new JsonObject { ["host_id"] = host.Id, ["version"] = AgentVersions.Host(host), ["comment"] = "New" },
            // M91 (T597–T599): a host under the portal (22) or the withheld clinic application (20); the portal's host or
            // the clinic's, renamed or deleted.
            "create_host" => new JsonObject { ["host_name"] = "portal02", ["ip"] = "203.0.113.30", ["entity_id"] = excluded ? 20 : 22 },
            "update_host" => new JsonObject { ["host_id"] = host.Id, ["version"] = AgentVersions.Host(host), ["status"] = "active" },
            "delete_host" => new JsonObject
            {
                ["host_id"] = host.Id, ["version"] = AgentVersions.Host(host), ["expected_finding_count"] = 0
            },
            // M97 (T627, T628): risk 1 (visible) or 2 (withheld) deleted — with its review, its plan, its plan's task and its
            // technique link — or its plan's open task cancelled.
            "delete_risk" => new JsonObject
            {
                ["risk_id"] = risk.Id, ["version"] = AgentVersions.Risk(risk, null, null), ["expected_dependant_count"] = 4
            },
            "cancel_mitigation_task" => new JsonObject
            {
                ["risk_id"] = risk.Id, ["task_id"] = TaskFor(risk.Id).Id, ["version"] = AgentVersions.MitigationTask(TaskFor(risk.Id))
            },
            "add_incident_timeline_entry" => new JsonObject { ["incident_id"] = incident.Id, ["text"] = "Contained" },
            // M108 (T660–T663): the entry the signed-in user wrote on incident 1 or on the withheld incident 2; a document of the
            // process attach_entity_document takes; the one evidence file of the same runs; flag 6, declared on risk 1 or 2.
            "update_incident_timeline_entry" => new JsonObject
            {
                ["incident_id"] = incident.Id, ["entry_id"] = TimelineEntryOf(incident.Id).Id,
                ["version"] = AgentVersions.TimelineEntry(TimelineEntryOf(incident.Id)), ["text"] = "Contained at the gateway"
            },
            "delete_incident_timeline_entry" => new JsonObject
            {
                ["incident_id"] = incident.Id, ["entry_id"] = TimelineEntryOf(incident.Id).Id,
                ["version"] = AgentVersions.TimelineEntry(TimelineEntryOf(incident.Id)), ["expected_entry_count"] = 1
            },
            "delete_entity_document" => DocumentDeletionArguments(excluded ? 41 : 42, excluded ? 20 : 22),
            "delete_assessment_evidence" => new JsonObject
            {
                ["assessment_id"] = 1, ["run_id"] = run.Id, ["question_id"] = 1, ["evidence_id"] = EvidenceOf(run.Id).Id,
                ["version"] = AgentVersions.AssessmentEvidence(run.Id, EvidenceOf(run.Id)), ["expected_file_count"] = 1
            },
            "retract_risk_flag" => RetractArguments(risk.Id),
            // M98 (T629–T631): incident 1 or the withheld incident 2; plan 2 (no task) or plan 1, whose second task is
            // withheld with its assignee (counted: two tasks); plan 1's task assigned to the visible person or to the clinic.
            "delete_incident" => new JsonObject
            {
                ["incident_id"] = incident.Id, ["version"] = AgentVersions.Incident(incident), ["expected_dependant_count"] = 0
            },
            "delete_response_plan" => new JsonObject
            {
                ["plan_id"] = excluded ? 1 : 2,
                ["version"] = AgentVersions.ResponsePlan(new IncidentResponsePlan { Id = excluded ? 1 : 2, Name = "Portal playbook" }),
                ["expected_dependant_count"] = excluded ? 2 : 0
            },
            "delete_response_plan_task" => new JsonObject
            {
                ["plan_id"] = 1, ["task_id"] = excluded ? 2 : 1,
                ["version"] = AgentVersions.ResponsePlanTask(PlanOneTasks().Single(t => t.Id == (excluded ? 2 : 1)), Array.Empty<int>()),
                ["expected_dependant_count"] = 0
            },
            // A creation names no existing item: what makes one withheld is where the server files it (FileNewItemsUnder).
            "create_risk" => new JsonObject { ["subject"] = "New portal risk", ["category_id"] = 1, ["source_id"] = 1 },
            "create_incident" => new JsonObject { ["description"] = "New portal incident" },
            // M72: the review tools on risk 1 or risk 2. Risk 1's mitigation is still open (the world's mitigations are at
            // 0%), so the closing passes accept_open_work and the user is asked to acknowledge it.
            "update_risk_classification" => new JsonObject
            {
                ["risk_id"] = risk.Id, ["version"] = AgentVersions.Risk(risk, null, null), ["category_id"] = 1
            },
            "close_risk" => new JsonObject
            {
                ["risk_id"] = risk.Id, ["version"] = AgentVersions.Risk(risk, null, null), ["close_reason_id"] = 1,
                ["reason"] = "No longer applies after the review.", ["accept_open_work"] = true
            },
            "set_risk_response_plan" => new JsonObject
            {
                ["risk_id"] = risk.Id, ["version"] = AgentVersions.Risk(risk, null, null), ["plan_id"] = 1
            },
            // M72: the technique tools on risk 1 or risk 2, at the techniques_version get_risk_techniques hands out.
            "add_risk_techniques" => new JsonObject
            {
                ["risk_id"] = risk.Id, ["techniques_version"] = AgentVersions.RiskTechniques(risk.Id, TechniqueLinks[risk.Id]),
                ["technique_ids"] = new JsonArray("T1059")
            },
            "unlink_risk_techniques" => new JsonObject
            {
                ["risk_id"] = risk.Id, ["techniques_version"] = AgentVersions.RiskTechniques(risk.Id, TechniqueLinks[risk.Id]),
                ["technique_ids"] = new JsonArray("T1566")
            },
            // M77: a plan for a risk the server says has none; a change to the plan it has; a flag; a review request.
            "plan_risk_mitigation" => PlanArguments(risk),
            "update_risk_mitigation" => new JsonObject
            {
                ["risk_id"] = risk.Id, ["version"] = AgentVersions.Mitigation(MitigationFor(risk.Id)), ["current_solution"] = "Patch weekly"
            },
            "declare_risk_flag" => new JsonObject
            {
                ["risk_id"] = risk.Id, ["flags_version"] = AgentVersions.RiskFlags(risk.Id, new RiskFlagsStateDto { RiskId = risk.Id }),
                ["flag"] = 6, ["reason"] = "The portal runs on one server."
            },
            "request_risk_review" => new JsonObject
            {
                ["risk_id"] = risk.Id, ["version"] = AgentVersions.Risk(risk, null, null), ["reason"] = "A new attack campaign started."
            },
            // M78: a plan for risk 1; a task assigned to the visible person or to the withheld clinic application; a change to
            // the task assigned to either; and an approved plan started for incident 1 or for the withheld incident 2.
            "create_response_plan" => new JsonObject
            {
                ["risk_id"] = risk.Id, ["version"] = AgentVersions.Risk(risk, null, null), ["name"] = "Portal playbook",
                ["description"] = "Restore the portal."
            },
            "update_response_plan" => new JsonObject
            {
                ["plan_id"] = 1, ["version"] = AgentVersions.ResponsePlan(new IncidentResponsePlan { Id = 1, Name = "Portal playbook" }),
                ["notes"] = "Reviewed"
            },
            "add_response_plan_task" => new JsonObject
            {
                ["plan_id"] = 1, ["name"] = "Call the vendor", ["description"] = "Open a ticket.", ["success_criteria"] = "Ticket open",
                ["failure_criteria"] = "No ticket", ["completion_criteria"] = "Ticket number logged", ["task_type"] = "notification",
                ["estimated_duration_minutes"] = 15, ["assigned_to_id"] = excluded ? 20 : 50
            },
            "update_response_plan_task" => TaskArguments(excluded ? 2 : 1),
            "start_response_plan_execution" => new JsonObject
            {
                ["incident_id"] = incident.Id, ["version"] = AgentVersions.Incident(incident), ["plan_id"] = 2
            },
            // M79: a module under the withheld clinic application or the visible portal; the portal moved under the clinic,
            // or the public catalogue under the portal; and the clinic or the public catalogue deleted.
            "create_entity" => new JsonObject { ["definition"] = "applicationModule", ["name"] = "New module", ["parent_id"] = excluded ? 20 : 22 },
            "create_entities" => new JsonObject
            {
                ["items"] = new JsonArray(new JsonObject
                {
                    ["definition"] = "applicationModule", ["name"] = "New module", ["parent_id"] = excluded ? 20 : 22
                })
            },
            "move_entity" => excluded
                ? new JsonObject { ["entity_id"] = 22, ["version"] = AgentVersions.Entity(Entities.First(e => e.Id == 22)), ["parent_id"] = 20 }
                : new JsonObject { ["entity_id"] = 31, ["version"] = AgentVersions.Entity(Entities.First(e => e.Id == 31)), ["parent_id"] = 22 },
            "delete_entity" => excluded
                ? new JsonObject { ["entity_id"] = 20, ["version"] = AgentVersions.Entity(entity), ["cascade"] = true }
                : new JsonObject { ["entity_id"] = 31, ["version"] = AgentVersions.Entity(Entities.First(e => e.Id == 31)) },
            // T521: a process under the withheld clinic application, or under the visible portal.
            "attach_entity_document" => AttachArguments(excluded ? 41 : 42, excluded ? 20 : 22),
            // T559: a visible process under the organisation, linked to the portal and the withheld clinic application; the
            // clinic is linked or unlinked when excluded, the portal (linked) or nothing withheld otherwise.
            "link_entity_applications" => LinkArguments(43, excluded ? 20 : 22, linked: false),
            "unlink_entity_applications" => LinkArguments(44, excluded ? 20 : 22, linked: true),
            // T573: a visible unit under the organisation, Bruno Reis (50, visible) or a person filed under the withheld clinic
            // application (51, withheld by inheritance) named or removed as its responsible.
            "assign_entity_responsible" => ResponsibleArguments(45, excluded ? 51 : 50, responsibleNow: false),
            "unassign_entity_responsible" => ResponsibleArguments(46, excluded ? 51 : 50, responsibleNow: true),
            // T575: a person registered under a unit filed under the withheld clinic application (47, withheld by
            // inheritance), or under a visible unit of the organisation (48).
            "create_person" => PersonArguments(excluded ? 47 : 48),
            // M99 (T633, T634): Bruno Reis (50, visible) renamed, or the person filed under the withheld clinic application
            // (51, withheld by inheritance); a visible person who holds nothing (52) deleted, or 51.
            "update_person" => new JsonObject
            {
                ["person_id"] = excluded ? 51 : 50, ["version"] = AgentVersions.Entity(PersonOf(excluded ? 51 : 50)), ["name"] = "Bruno Lima"
            },
            "delete_person" => new JsonObject
            {
                ["person_id"] = excluded ? 51 : 52, ["version"] = AgentVersions.Entity(PersonOf(excluded ? 51 : 52)),
                ["expected_dependant_count"] = 0
            },
            // M99 (T635): the portal finding 1, deleted with its one history entry and its linked risks, or the clinic's finding 2.
            "delete_finding" => new JsonObject
            {
                ["finding_id"] = finding.Id, ["version"] = AgentVersions.Finding(finding),
                ["expected_dependant_count"] = 1 + finding.Risks.Count
            },
            // M99 (T636): a finding of the withheld clinic application, or of the portal; the clinic's finding 2, or the portal's 1.
            "create_finding" => new JsonObject
            {
                ["title"] = "Portal directory listing", ["description"] = "The folder lists its content.", ["severity"] = "low",
                ["technology"] = "Not Specified", ["fix_team_id"] = 2, ["entity_id"] = excluded ? 20 : 22
            },
            "update_finding_fields" => new JsonObject
            {
                ["finding_id"] = finding.Id, ["version"] = AgentVersions.Finding(finding), ["solution"] = "Turn the listing off."
            },
            // M100 (T637–T639): a new assessment by name; the portal review or the withheld assessment 2 deleted; the
            // portal's run 1 or the clinic application's run 2 (withheld) deleted.
            "create_assessment" => new JsonObject { ["name"] = "Portal review 2027" },
            "delete_assessment" => AssessmentDeletionArguments(excluded),
            "delete_assessment_run" => new JsonObject
            {
                ["assessment_id"] = 1, ["run_id"] = run.Id, ["version"] = RunAnswersVersion(run),
                ["expected_dependant_count"] = RunDependantCount(run)
            },
            // M89 (T576): visible risk 1 filed under the withheld clinic application (20) or the public catalogue (31); the
            // withheld risk 2's association removed, or visible risk 1's (the portal, 22).
            "set_risk_entity" => new JsonObject
            {
                ["risk_id"] = 1, ["version"] = AgentVersions.Risk(Risks.First(r => r.Id == 1), null, null), ["entity_id"] = excluded ? 20 : 31
            },
            "unlink_risk_from_entity" => EntityUnlinkArguments(risk),
            // M89 (T577): risk 1 linked to, or unlinked from, the portal's run 1 or the withheld clinic application's run 2, and
            // the answer each holds for question 1.
            "link_risk_to_assessment_run" => RunLinkArguments(run, answer: false, linked: false),
            "unlink_risk_from_assessment_run" => RunLinkArguments(run, answer: false, linked: true),
            "link_risk_to_assessment_answer" => RunLinkArguments(run, answer: true, linked: false),
            "unlink_risk_from_assessment_answer" => RunLinkArguments(run, answer: true, linked: true),
            // M89 (T578): risk 1 linked to, or unlinked from, the portal finding 1 or the withheld clinic host finding 2.
            "link_risk_to_finding" => new JsonObject { ["finding_id"] = finding.Id, ["risk_id"] = 1 },
            "unlink_risk_from_finding" => FindingUnlinkArguments(finding),
            // T667, T668: the portal finding 1 alone, or 1 then the withheld clinic host finding 2 — the whole batch refused.
            "update_findings_status" => FindingBatchArguments(excluded, f => new JsonObject
            {
                ["finding_id"] = f.Id, ["version"] = AgentVersions.Finding(f), ["status"] = "verified"
            }),
            "update_findings_assignment" => FindingBatchArguments(excluded, f => new JsonObject
            {
                ["finding_id"] = f.Id, ["version"] = AgentVersions.Finding(f), ["fix_team_id"] = 3
            }),
            "add_findings_note" => FindingBatchArguments(excluded, f => new JsonObject { ["finding_id"] = f.Id, ["note"] = "Checked" }),
            "link_risks_to_findings" => FindingBatchArguments(excluded, f => new JsonObject { ["finding_id"] = f.Id, ["risk_id"] = 1 }, "links"),
            "unlink_risks_from_findings" => FindingBatchArguments(excluded, f =>
            {
                FindingUnlinkArguments(f);
                return new JsonObject { ["finding_id"] = f.Id, ["risk_id"] = 1 };
            }, "links"),
            "update_assessment" or "create_assessment_questions" or "update_assessment_question" or "arrange_assessment_questions"
                or "delete_assessment_question" or "add_assessment_options" or "update_assessment_option"
                or "delete_assessment_option" => StructureArguments(tool, excluded),
            // M102 (T642–T646, T659): the risk-level registers.
            _ => RegisterArguments(tool, excluded) ?? throw new Xunit.Sdk.XunitException("No arguments for " + tool)
        };
    }

    /// <summary>M89 (T576): <paramref name="risk"/> associated with the portal (22) first, at the version get_risk hands out then.</summary>
    private JsonObject EntityUnlinkArguments(Risk risk)
    {
        RiskAssociations[risk.Id] = 22;
        return new JsonObject { ["risk_id"] = risk.Id, ["version"] = AgentVersions.Risk(risk, null, 22) };
    }

    /// <summary>
    /// M89 (T577): risk 1 and <paramref name="run"/> — its own link, or its answer to question 1 (answered first); with
    /// <paramref name="linked"/> the link exists first, so it can be removed.
    /// </summary>
    private JsonObject RunLinkArguments(AssessmentRun run, bool answer, bool linked)
    {
        int? answerId = null;
        if (answer)
        {
            answerId = 800 + run.Id;
            if (DraftRows.All(a => a.Id != answerId))
                DraftRows.Add(new AssessmentRunAnswer
                {
                    Id = answerId.Value, AssessmentRunId = run.Id, AssessmentQuestionId = 1,
                    AnswerContentJson = Model.Assessments.AssessmentAnswerValue.Encode("Yes")
                });
        }
        if (linked && !RunRiskLinks.Contains((run.Id, answerId, 1))) RunRiskLinks.Add((run.Id, answerId, 1));
        var arguments = new JsonObject { ["assessment_id"] = run.AssessmentId, ["run_id"] = run.Id, ["risk_id"] = 1 };
        if (answer) arguments["question_id"] = 1;
        return arguments;
    }

    /// <summary>T667, T668: a batch over finding 1, and over findings 1 and 2 (withheld) when <paramref name="excluded"/>.</summary>
    private JsonObject FindingBatchArguments(bool excluded, Func<Vulnerability, JsonObject> item, string list = "items")
    {
        var array = new JsonArray(item(Findings.First(f => f.Id == 1)));
        if (excluded) array.Add(item(Findings.First(f => f.Id == 2)));
        return new JsonObject { [list] = array };
    }

    /// <summary>M89 (T578): risk 1 linked to <paramref name="finding"/> first, so it can be removed.</summary>
    private JsonObject FindingUnlinkArguments(Vulnerability finding)
    {
        if (finding.Risks.All(r => r.Id != 1)) finding.Risks.Add(Risks.First(r => r.Id == 1));
        return new JsonObject { ["finding_id"] = finding.Id, ["risk_id"] = 1 };
    }

    /// <summary>
    /// T559: process <paramref name="processId"/> under the organisation (made on first use); with <paramref name="linked"/>
    /// it already links both applications (20, withheld, and 22), so either can be unlinked.
    /// </summary>
    private JsonObject LinkArguments(int processId, int applicationId, bool linked)
    {
        if (Entities.All(e => e.Id != processId))
            Entities.Add(linked
                ? AgentDataClassExclusionTest.Entity(processId, "businessProcess", "Process " + processId, 10,
                    ("applications", "20"), ("applications", "22"))
                : AgentDataClassExclusionTest.Entity(processId, "businessProcess", "Process " + processId, 10));
        return new JsonObject
        {
            ["entity_id"] = processId, ["version"] = AgentVersions.Entity(Entities.First(e => e.Id == processId)),
            ["application_ids"] = new JsonArray(applicationId)
        };
    }

    /// <summary>
    /// T573: organisation unit <paramref name="unitId"/> under the organisation (made on first use), and the withheld person
    /// 51 under the clinic application; with <paramref name="responsibleNow"/> the unit already holds both 50 and 51.
    /// </summary>
    private JsonObject ResponsibleArguments(int unitId, int personId, bool responsibleNow)
    {
        if (Entities.All(e => e.Id != 51))
            Entities.Add(AgentDataClassExclusionTest.Entity(51, "person", Marker + " person", 20));
        if (Entities.All(e => e.Id != unitId))
            Entities.Add(responsibleNow
                ? AgentDataClassExclusionTest.Entity(unitId, "organizationUnit", "Unit " + unitId, 10,
                    ("responsible", "50"), ("responsible", "51"))
                : AgentDataClassExclusionTest.Entity(unitId, "organizationUnit", "Unit " + unitId, 10));
        return new JsonObject
        {
            ["entity_id"] = unitId, ["version"] = AgentVersions.Entity(Entities.First(e => e.Id == unitId)),
            ["person_ids"] = new JsonArray(personId)
        };
    }

    /// <summary>
    /// M99: person 50 (Bruno Reis, visible), 51 (filed under the withheld clinic application) or 52 (a visible person under
    /// the organisation whom nothing names); 51 and 52 are made on first use.
    /// </summary>
    private Entity PersonOf(int id)
    {
        if (Entities.All(e => e.Id != id))
            Entities.Add(id == 51
                ? AgentDataClassExclusionTest.Entity(51, "person", Marker + " person", 20)
                : AgentDataClassExclusionTest.Entity(id, "person", "Rui Costa", 10));
        return Entities.First(e => e.Id == id);
    }

    /// <summary>T575: Carla Dias under unit <paramref name="unitId"/> — 47 under the withheld clinic application, 48 under the organisation.</summary>
    private JsonObject PersonArguments(int unitId)
    {
        if (Entities.All(e => e.Id != unitId))
            Entities.Add(unitId == 47
                ? AgentDataClassExclusionTest.Entity(47, "organizationUnit", Marker + " unit", 20)
                : AgentDataClassExclusionTest.Entity(unitId, "organizationUnit", "Unit " + unitId, 10));
        return new JsonObject { ["name"] = "Carla Dias", ["parent_id"] = unitId };
    }

    // ---- M108: the sub-records, one of each on a visible and on a withheld parent ----------------------------------------

    /// <summary>What GET /Entities/{id}/Documents lists: the withheld clinic application's and its module's, and the portal's.</summary>
    public List<EntityDocument> AttachedDocuments { get; } = new()
    {
        new() { Id = 201, EntityId = 20, Name = Marker + ".pdf", UniqueName = "doc-201", Size = 10 },
        new() { Id = 211, EntityId = 21, Name = Marker + ".pdf", UniqueName = "doc-211", Size = 10 },
        new() { Id = 221, EntityId = 22, Name = "Portal manual.pdf", UniqueName = "doc-221", Size = 10 }
    };

    public List<IncidentTimelineEntryDto> Timeline { get; } = new()
    {
        new() { Id = 101, IncidentId = 1, UserId = AgentRig.UserId, Text = "Portal isolated", At = new DateTime(2026, 11, 1, 9, 0, 0) },
        new() { Id = 102, IncidentId = 2, UserId = AgentRig.UserId, Text = Marker, At = new DateTime(2026, 11, 2, 9, 0, 0) }
    };

    private IncidentTimelineEntryDto TimelineEntryOf(int incidentId) => Timeline.First(e => e.IncidentId == incidentId);

    /// <summary>The evidence files a DELETE took away, by unique name.</summary>
    private HashSet<string> GoneEvidence { get; } = new(StringComparer.Ordinal);

    private static AssessmentAnswerEvidence EvidenceOf(int runId) => new()
    {
        Id = 300 + runId, QuestionId = 1, Name = runId == 1 ? "portal.pdf" : Marker + ".pdf", UniqueName = "evidence-" + runId,
        Type = "application/pdf", OwnerId = AgentRig.UserId
    };

    /// <summary>The risks flag 6 is declared on; none until retract_risk_flag's arguments ask for it.</summary>
    private HashSet<int> Dependent { get; } = new();

    private RiskFlagsStateDto FlagsOf(int riskId) => new()
    {
        RiskId = riskId,
        Flags = Dependent.Contains(riskId)
            ? new List<RiskFlagStateDto> { new() { Code = RiskFlagCode.SystemicSinglePointOfFailure, IsSet = true, Declared = true } }
            : new List<RiskFlagStateDto>()
    };

    private JsonObject RetractArguments(int riskId)
    {
        Dependent.Add(riskId);
        return new JsonObject
        {
            ["risk_id"] = riskId, ["flags_version"] = AgentVersions.RiskFlags(riskId, FlagsOf(riskId)),
            ["flag"] = (int)RiskFlagCode.SystemicSinglePointOfFailure, ["reason"] = "A second site now takes over"
        };
    }

    private JsonObject DocumentDeletionArguments(int processId, int parentId)
    {
        AttachArguments(processId, parentId);
        if (AttachedDocuments.All(d => d.EntityId != processId))
            AttachedDocuments.Add(new EntityDocument { Id = processId * 10, EntityId = processId, Name = "Manual.pdf", UniqueName = "doc-" + processId });
        var document = AttachedDocuments.First(d => d.EntityId == processId);
        return new JsonObject
        {
            ["entity_id"] = processId, ["document_id"] = document.Id, ["version"] = AgentVersions.EntityDocument(document),
            ["expected_document_count"] = 1
        };
    }

    private JsonObject AttachArguments(int processId, int parentId)
    {
        if (Entities.All(e => e.Id != processId))
            Entities.Add(AgentDataClassExclusionTest.Entity(processId, "businessProcess", "Process " + processId, parentId));
        return new JsonObject
        {
            ["entity_id"] = processId, ["version"] = AgentVersions.Entity(Entities.First(e => e.Id == processId)),
            ["file"] = AgentTestIntake.FileName
        };
    }

    /// <summary>M78: plan 1's tasks, a fresh copy each read — one assigned to a visible person, one to the clinic application.</summary>
    private static List<IncidentResponsePlanTask> PlanOneTasks() => new()
    {
        new() { Id = 1, PlanId = 1, Name = "Isolate the portal", AssignedToId = 50, TaskType = "mitigation" },
        new() { Id = 2, PlanId = 1, Name = Marker + " clinic task", AssignedToId = 20, TaskType = "mitigation" }
    };

    /// <summary>M78: a change to the notes of plan 1's task <paramref name="taskId"/>, at the version the server would answer.</summary>
    private static JsonObject TaskArguments(int taskId) => new()
    {
        ["plan_id"] = 1, ["task_id"] = taskId,
        ["version"] = AgentVersions.ResponsePlanTask(PlanOneTasks().Single(t => t.Id == taskId), Array.Empty<int>()),
        ["notes"] = "Checked"
    };

    private JsonObject PlanArguments(Risk risk)
    {
        WithoutMitigation.Add(risk.Id);
        return new JsonObject
        {
            ["risk_id"] = risk.Id, ["version"] = AgentVersions.Risk(risk, null, null), ["strategy_id"] = 1, ["effort_id"] = 1,
            ["cost_id"] = 1, ["planning_date"] = "2027-01-31"
        };
    }

    /// <summary>How many write calls reached ClientServices.</summary>
    public int Writes() =>
        RisksService.ReceivedCalls().Count(c => c.GetMethodInfo().Name is nameof(IRisksService.SaveRisk)
            or nameof(IRisksService.RemoveEntityFromRiskAsync)
            or nameof(IRisksService.CreateRisk) or nameof(IRisksService.CreateRiskScoring)
            or nameof(IRisksService.SaveRiskScoring) or nameof(IRisksService.AssociateEntityToRisk)
            or nameof(IRisksService.CloseRisk) or nameof(IRisksService.AssociateRiskToIncidentResponsePlanAsync)
            or nameof(IRisksService.UnlinkIncidentResponsePlanAsync)
            // M97 (T627): a risk deletion, awaited or not.
            or nameof(IRisksService.DeleteRiskAsync) or nameof(IRisksService.DeleteRisk)) +
        FindingsService.ReceivedCalls().Count(c => c.GetMethodInfo().Name is nameof(IVulnerabilitiesService.UpdateLifecycleStatusAsync)
            or nameof(IVulnerabilitiesService.UpdateAsync) or nameof(IVulnerabilitiesService.AddActionAsync)
            or nameof(IVulnerabilitiesService.LinkRiskAsync) or nameof(IVulnerabilitiesService.UnlinkRiskAsync)
            or nameof(IVulnerabilitiesService.AssociateRisksAsync)
            // M99 (T635): a finding deletion, awaited or not.
            or nameof(IVulnerabilitiesService.DeleteAsync) or nameof(IVulnerabilitiesService.Delete)
            // M99 (T636): a finding created or changed, by the tools' calls or the screen's.
            or nameof(IVulnerabilitiesService.CreateFindingAsync) or nameof(IVulnerabilitiesService.UpdateFindingAsync)
            or nameof(IVulnerabilitiesService.CreateAsync)) +
        IncidentsService.ReceivedCalls().Count(c => c.GetMethodInfo().Name is nameof(IIncidentsService.UpdateAsync)
            or nameof(IIncidentsService.CreateAsync) or nameof(IIncidentsService.AddTimelineEntryAsync)
            // M98 (T629): an incident deletion. M108 (T662): a timeline entry changed or deleted.
            or nameof(IIncidentsService.DeleteAsync) or nameof(IIncidentsService.UpdateTimelineEntryAsync)
            or nameof(IIncidentsService.DeleteTimelineEntryAsync)) +
        AssessmentsService.ReceivedCalls().Count(c => c.GetMethodInfo().Name is nameof(IAssessmentsService.CreateRunAnswer)
            or nameof(IAssessmentsService.UpdateAssessmentRun) or nameof(IAssessmentsService.SaveRunAnswerAsync)
            or nameof(IAssessmentsService.SaveDraftAnswerAsync) or nameof(IAssessmentsService.CreateAssessmentRunAsync)
            or nameof(IAssessmentsService.CreateAssessmentRun) or nameof(IAssessmentsService.SubmitRunAsync)
            or nameof(IAssessmentsService.LinkRunRiskAsync)
            or nameof(IAssessmentsService.UnlinkRunRiskAsync) or nameof(IAssessmentsService.LinkAnswerRiskAsync)
            or nameof(IAssessmentsService.UnlinkAnswerRiskAsync)
            // M100 (T639): a run deleted, awaited or not; an assessment created or deleted is a structure write (below).
            or nameof(IAssessmentsService.DeleteRunAsync) or nameof(IAssessmentsService.DeleteRun)
            or nameof(IAssessmentsService.Delete) or nameof(IAssessmentsService.CreateAsync)) +
        EntitiesService.ReceivedCalls().Count(c => c.GetMethodInfo().Name is nameof(IEntitiesService.SaveEntityAsync)
            or nameof(IEntitiesService.CreateEntityAsync) or nameof(IEntitiesService.DeleteAsync)) +
        DocumentsService.ReceivedCalls().Count(c => c.GetMethodInfo().Name is nameof(IAgentEntityDocumentStore.UploadAsync)
            or nameof(IAgentEntityDocumentStore.DeleteAsync)) +
        HostsService.ReceivedCalls().Count(c => c.GetMethodInfo().Name is nameof(IHostsService.UpdateHostAsync)
            or nameof(IHostsService.Create) or nameof(IHostsService.DeleteHostAsync) or nameof(IHostsService.Delete)
            or nameof(IHostsService.UpdateAsync)) +
        Signals.ReceivedCalls().Count(c => c.GetMethodInfo().Name is nameof(IExploitationSignalsService.AddRiskTechniqueAsync)
            or nameof(IExploitationSignalsService.DeleteRiskTechniqueAsync)) +
        // M77: the mitigation, flag and review-request writes.
        Mitigations.ReceivedCalls().Count(c => c.GetMethodInfo().Name is nameof(IMitigationService.Create)
            or nameof(IMitigationService.Save)) +
        Flags.ReceivedCalls().Count(c => c.GetMethodInfo().Name is nameof(IRiskFlagsService.DeclareAsync)
            or nameof(IRiskFlagsService.WithdrawAsync) or nameof(IRiskFlagsService.RefreshAsync)
            or nameof(IRiskFlagsService.RecordDecisionAsync)) +
        Governance.ReceivedCalls().Count(c => c.GetMethodInfo().Name is nameof(IRiskGovernanceService.RequestReviewAsync)
            // M97 (T628): a mitigation task changed or deleted.
            or nameof(IRiskGovernanceService.UpdateTaskAsync) or nameof(IRiskGovernanceService.DeleteTaskAsync)) +
        // M78: the plan, task and dependency writes, and the incident's plan link that starts a plan.
        Plans.ReceivedCalls().Count(c => c.GetMethodInfo().Name is nameof(IIncidentResponsePlansService.CreateAsync)
            or nameof(IIncidentResponsePlansService.UpdateAsync) or nameof(IIncidentResponsePlansService.CreateTaskAsync)
            or nameof(IIncidentResponsePlansService.UpdateTaskAsync) or nameof(IIncidentResponsePlansService.AddDependencyAsync)
            or nameof(IIncidentResponsePlansService.RemoveDependencyAsync) or nameof(IIncidentResponsePlansService.CreateExecutionAsync)
            or nameof(IIncidentResponsePlansService.UpdateExecutionAsync) or nameof(IIncidentResponsePlansService.CreateTaskExecutionAsync)
            or nameof(IIncidentResponsePlansService.UpdateTaskExecutionAsync)
            // M98 (T630, T631): a plan or a task deleted, and the execution deletes no tool calls.
            or nameof(IIncidentResponsePlansService.DeleteAsync) or nameof(IIncidentResponsePlansService.DeleteTaskAsync)
            or nameof(IIncidentResponsePlansService.DeleteExecutionAsync)
            or nameof(IIncidentResponsePlansService.DeleteTaskExecutionAsync)) +
        IncidentsService.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IIncidentsService.AssociateIncidentResponsPlanIdsByIdAsync)) +
        // M88 (T564, T565): the answers' comments and the evidence uploads.
        Evidence.ReceivedCalls().Count(c => c.GetMethodInfo().Name is nameof(IAssessmentEvidenceService.SaveCommentAsync)
            or nameof(IAssessmentEvidenceService.UploadEvidenceAsync) or nameof(IAssessmentEvidenceService.DeleteEvidenceAsync)) +
        // M87: every assessment structure write, landed or not.
        Structure.Writes.Count +
        // M102: every register write, landed or not.
        RegisterWrites.Count;

    public void AssertNothingWritten() => Assert.Equal(0, Writes());

    /// <summary>
    /// T638: assessment 1 or the withheld assessment 2, at the version and count get_assessment_structure hands out. The
    /// clinic application's run 2 (withheld) is moved off the portal review first for the visible case: a withheld run
    /// refuses the deletion (T362), which <c>TestDeleteAssessmentWithAWithheldRunIsRefusedAsWithheld</c> pins.
    /// </summary>
    public JsonObject AssessmentDeletionArguments(bool excluded)
    {
        var id = excluded ? 2 : 1;
        if (!excluded) Runs.First(r => r.Id == 2).AssessmentId = 2;
        var questions = Structure.QuestionsOf(id).ToList();
        return new JsonObject
        {
            ["assessment_id"] = id, ["version"] = Structure.Version(id),
            ["expected_dependant_count"] = questions.Count + questions.Sum(q => q.AssessmentAnswers.Count) +
                                           Runs.Count(r => r.AssessmentId == id)
        };
    }

    /// <summary>T639: a run's count as get_assessment_run_answers hands it out: answer rows, legacy rows, evidence, links.</summary>
    public int RunDependantCount(AssessmentRun run) =>
        DraftRows.Count(a => a.AssessmentRunId == run.Id) +
        (AssessmentsService.GetAssessmentRunAnsers(run.AssessmentId, run.Id) ?? new List<AssessmentRunsAnswer>()).Count +
        1 + RunRiskLinks.Count(l => l.Run == run.Id); // GET …/evidence answers one file for every run

    /// <summary>M88 (T564): a run's answers version as get_assessment_run_answers hands it out in this world.</summary>
    private string RunAnswersVersion(AssessmentRun run) => AgentVersions.AssessmentRunAnswers(run, new List<AssessmentRunAnswer>(),
        AssessmentsService.GetAssessmentRunAnsers(run.AssessmentId, run.Id) ?? new List<AssessmentRunsAnswer>(),
        new Dictionary<int, int> { [1] = 1 });

    private sealed class WorldSource(ClassifiedWorld world) : IAgentClassificationSource
    {
        private readonly ClientServicesClassificationSource _production = new(world.EntitiesService, world.Catalogue,
            world.Flags, world.HostsService, world.AssessmentsService, world.Chains);

        public Task<AgentRiskChainTargets> RiskChainAsync(int riskId, CancellationToken cancellationToken) =>
            _production.RiskChainAsync(riskId, cancellationToken);

        public Task<EntitySkeletonDto?> SkeletonAsync(EntitySkeletonQuery query, CancellationToken cancellationToken) =>
            world.FailEntities ? throw new HttpRequestException("unreachable") : _production.SkeletonAsync(query, cancellationToken);

        public Task<IReadOnlyList<Entity>> EntitiesAsync(AgentFreshRead? fresh, CancellationToken cancellationToken) =>
            world.FailEntities ? throw new HttpRequestException("unreachable") : _production.EntitiesAsync(fresh, cancellationToken);

        public Task<IReadOnlyList<DataRecordSummaryDto>> DataRecordsAsync(CancellationToken cancellationToken) =>
            _production.DataRecordsAsync(cancellationToken);

        public Task<IReadOnlyCollection<int>> SensitiveDataRiskIdsAsync(CancellationToken cancellationToken) =>
            _production.SensitiveDataRiskIdsAsync(cancellationToken);

        public Task<IReadOnlyList<Host>> HostsAsync(IReadOnlyCollection<int> ids, CancellationToken cancellationToken) =>
            _production.HostsAsync(ids, cancellationToken);

        public Task<IReadOnlyList<Assessment>> AssessmentsAsync(CancellationToken cancellationToken) =>
            _production.AssessmentsAsync(cancellationToken);
    }
}
