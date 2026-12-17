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
/// T559: <c>link_entity_applications</c> and <c>unlink_entity_applications</c>. The link is the Entities screen's own — the
/// multi-valued <c>applications</c> property of a business process — saved through its <c>PUT /Entities/{id}</c> with every
/// other property sent back as stored. Everything the screen or the server would refuse is refused before the user is
/// asked; every write waits for the user whatever the lease, spends no write budget, and writes nothing on any refusal.
/// The fixture process (5, Month-end close) links the Payroll application (1); Billing (2) is not linked.
/// </summary>
public partial class AgentEditToolTest
{
    private const string Link = AgentEntityLinkTools.LinkToolName;
    private const string Unlink = AgentEntityLinkTools.UnlinkToolName;

    /// <summary>
    /// PUT /Entities/{id} as <c>EntitiesController.Update</c> answers it: the sent property set becomes the entity's, its
    /// update stamp moves (so its version does). Records each body and the agent the request carried.
    /// </summary>
    private static List<(EntityDto Sent, string? Agent)> SaveLikeTheServer(AgentEditFixtures f)
    {
        var saves = new List<(EntityDto, string?)>();
        f.Entities.SaveEntityAsync(Arg.Any<EntityDto>()).Returns(c =>
        {
            var sent = c.Arg<EntityDto>();
            saves.Add((sent, ClientServices.Http.AgentCallContext.Current));
            var stored = f.EntityOf(sent.Id);
            stored.EntitiesProperties = sent.EntitiesProperties.Select((p, i) => new EntitiesProperty
            {
                Id = p.Id != 0 ? p.Id : 900 + i, Type = p.Type, Name = p.Name, Value = p.Value, Entity = sent.Id
            }).ToList();
            stored.Updated = new DateTime(2026, 12, 16);
            return Task.FromResult<Entity?>(stored);
        });
        return saves;
    }

    private static JsonObject LinkArguments(AgentEditFixtures f, int entityId, params int[] applications) => new()
    {
        ["entity_id"] = entityId, ["version"] = AgentVersions.Entity(f.EntityOf(entityId)),
        ["application_ids"] = new JsonArray(applications.Select(a => (JsonNode?)a).ToArray())
    };

    private static (string Type, string Value)[] Rows(Entity e) =>
        e.EntitiesProperties.Select(p => (p.Type, p.Value)).ToArray();

    // ---- link_entity_applications: what lands ----------------------------------------------------------------------------

    [Fact]
    public async Task TestLinkEntityApplicationsAddsTheLinkThroughTheScreensPutAndKeepsEveryOtherProperty()
    {
        var (rig, f, prompter) = EntityRig();
        var saves = SaveLikeTheServer(f);
        var before = Rows(f.Process);
        var started = rig.Rig.Time.GetUtcNow();

        var answer = await rig.CallAsync(Link, LinkArguments(f, 5, 2));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("linked", (string?)answer.Data!["outcome"]);
        Assert.Equal((AgentItemKinds.Entity, 5, "applications"),
            ((string?)answer.Data["item_type"], (int)answer.Data["item_id"]!, (string?)answer.Data["property"]));
        Assert.Equal(AgentVersions.Entity(f.Process), (string?)answer.Data["version"]); // the read-back, after the write
        var item = Assert.Single(answer.Data["applications"]!.AsArray());
        Assert.Equal((2, "linked"), ((int)item!["application_id"]!, (string?)item["status"]));
        Assert.DoesNotContain("Billing", answer.Body);           // ids only: no name of an entity is echoed
        Assert.DoesNotContain("Month-end close", answer.Body);

        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new AgentItemRef(AgentItemKinds.Entity, 5), prompt.Item);
        Assert.False(prompt.NewItem);
        Assert.Equal(AgentEntityLinkTools.LinkSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(new AgentFieldChange("linked application #2", null, "application “Billing” (#2)"), Assert.Single(prompt.Changes));

        // EntityFormViewModel.ExecuteSaveAsync: every stored row as it was, plus one row for the new value, named as the
        // screen names a multi-select value; the parent and the status as stored.
        var (sent, agent) = Assert.Single(saves);
        Assert.Equal((5, "businessProcess", "active", (int?)4), (sent.Id, sent.DefinitionName, sent.Status, sent.Parent));
        Assert.Equal(before.Append(("applications", "2")), sent.EntitiesProperties.Select(p => (p.Type, p.Value)));
        Assert.Equal(new[] { 50, 51, 52, 53, 54, 55, 0 }, sent.EntitiesProperties.Select(p => p.Id));
        Assert.Equal("applications-5-2", sent.EntitiesProperties.Last().Name);
        // T358: the PUT ran inside this agent's header scope — the user's session, attributed to the agent.
        Assert.Equal(rig.Agent.Id, agent);

        // Presence names the row on the process's form; the audit line carries ids only.
        Assert.Equal(new[] { "linked application #2" },
            rig.Rig.Presence.ChangedSince(new AgentItemRef(AgentItemKinds.Entity, 5), started.AddSeconds(-1))!.Fields);
        Assert.Contains(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.WriteConfirmed && e.Detail.Contains("entity 5"));
        Assert.Contains(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolEdited
                                                   && e.Detail == Link + ": entity 5 applications: linked 2");
        Assert.DoesNotContain(rig.Rig.Audit.Events, e => e.Detail.Contains("Billing", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TestLinkEntityApplicationsShowsAnAlreadyLinkedOneAndWritesOnlyTheNewOne()
    {
        var (rig, f, prompter) = EntityRig();
        var saves = SaveLikeTheServer(f);

        var answer = await rig.CallAsync(Link, LinkArguments(f, 5, 1, 2));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("linked", (string?)answer.Data!["outcome"]);
        Assert.Equal(new[] { (1, "already_exists"), (2, "linked") }, answer.Data["applications"]!.AsArray()
            .Select(i => ((int)i!["application_id"]!, (string?)i["status"])));
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[] { "already linked application #1", "linked application #2" }, prompt.Changes.Select(c => c.Field));
        var shown = prompt.Changes[0];
        Assert.Equal(("application “Payroll” (#1)", "application “Payroll” (#1)"), (shown.Before, shown.After)); // no change
        var (sent, _) = Assert.Single(saves);
        Assert.Equal(new[] { "1", "2" }, sent.EntitiesProperties.Where(p => p.Type == "applications").Select(p => p.Value));
        Assert.Contains(rig.Rig.Audit.Events, e => e.Detail == Link + ": entity 5 applications: linked 2; already linked 1");
    }

    [Fact]
    public async Task TestLinkEntityApplicationsAlreadyLinkedIsAnsweredOnlyAfterTheUserApprovesAndWritesNothing()
    {
        // Approved: the user saw that nothing would change; only then is the agent told already_exists.
        var (rig, f, prompter) = EntityRig();
        var version = AgentVersions.Entity(f.Process);

        var answer = await rig.CallAsync(Link, LinkArguments(f, 5, 1));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("already_exists", (string?)answer.Data!["outcome"]);
        Assert.Equal(version, (string?)answer.Data["version"]);
        Assert.Equal("already_exists", (string?)answer.Data["applications"]![0]!["status"]);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentEntityLinkTools.AlreadyLinkedSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(new[] { "already linked application #1" }, prompt.Changes.Select(c => c.Field));
        AssertNothingWritten(f);

        // Declined: the same call answers write_denied — status and message only, nothing about the link.
        var (declinedRig, g, declinedPrompter) = EntityRig(_ => false);
        var declined = await declinedRig.CallAsync(Link, LinkArguments(g, 5, 1));
        Assert.Equal(AgentToolErrors.WriteDenied, declined.Status);
        Assert.Equal(2, declined.Structured.Count);
        Assert.DoesNotContain("already", declined.Body);
        Assert.Single(declinedPrompter.WritePrompts);
        AssertNothingWritten(g);
    }

    [Fact]
    public async Task TestLinkEntityApplicationsLeavesATypeTheDefinitionNoLongerDeclaresToTheServer()
    {
        // A legacy row of a type the definition dropped: the screen does not send it (it builds fields from the definition)
        // and ReplaceProperties leaves its rows alone; sent, ValidatePropertyList would refuse the whole PUT.
        var (rig, f, _) = EntityRig();
        f.Process.EntitiesProperties.Add(new EntitiesProperty { Id = 59, Type = "legacyOwner", Name = "legacyOwner-5", Value = "x" });
        var saves = SaveLikeTheServer(f);

        var answer = await rig.CallAsync(Link, LinkArguments(f, 5, 2));

        Assert.False(answer.IsError, answer.Body);
        var (sent, _) = Assert.Single(saves);
        Assert.DoesNotContain(sent.EntitiesProperties, p => p.Type == "legacyOwner");
    }

    // ---- unlink_entity_applications ----------------------------------------------------------------------------------------

    [Fact]
    public async Task TestUnlinkEntityApplicationsRemovesOnlyThatLinkAndKeepsEveryOtherProperty()
    {
        var (rig, f, prompter) = EntityRig();
        var saves = SaveLikeTheServer(f);
        var before = Rows(f.Process);

        var answer = await rig.CallAsync(Unlink, LinkArguments(f, 5, 1));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("unlinked", (string?)answer.Data!["outcome"]);
        Assert.Equal((1, "unlinked"), ((int)answer.Data["applications"]![0]!["application_id"]!,
            (string?)answer.Data["applications"]![0]!["status"]));
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentEntityLinkTools.UnlinkSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(new AgentFieldChange("unlinked application #1", "application “Payroll” (#1)", null), Assert.Single(prompt.Changes));
        var (sent, agent) = Assert.Single(saves);
        Assert.Equal(before.Where(r => r != ("applications", "1")), sent.EntitiesProperties.Select(p => (p.Type, p.Value)));
        Assert.Equal(rig.Agent.Id, agent);
        // Only the link goes: no entity is deleted, and no deleting client call is made.
        f.Entities.DidNotReceive().DeleteAsync(Arg.Any<int>());
        Assert.Contains(f.EntityMap, e => e.Id == 1);
        Assert.Contains(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolEdited
                                                   && e.Detail == Unlink + ": entity 5 applications: unlinked 1");
    }

    // ---- refused before the user is asked, nothing written --------------------------------------------------------------

    /// <summary>(tool, entity, application_ids as JSON, status): each guard, at the entity's current version.</summary>
    public static TheoryData<string, int, string, string> LinkRefusals() => new()
    {
        { Link, 5, "[5]", AgentToolErrors.Invalid },             // the entity itself
        { Link, 5, "[2,5]", AgentToolErrors.Invalid },           // itself, among others
        { Link, 999, "[2]", AgentToolErrors.NotFound },          // no such entity
        { Link, 5, "[999]", AgentToolErrors.NotFound },          // no such application
        { Link, 5, "[4]", AgentToolErrors.RefusedByRule },       // the Finance unit: not an application
        { Link, 3, "[2]", AgentToolErrors.Refused },             // a person's record
        { Link, 2, "[1]", AgentToolErrors.RefusedByRule },       // an application: its type has no application link
        { Link, 4, "[2]", AgentToolErrors.RefusedByRule },       // an organisation unit: no application link either
        { Link, 5, "[2,2]", AgentToolErrors.Invalid },           // an id twice
        { Link, 5, "[]", AgentToolErrors.Invalid },              // none
        { Link, 5, "[\"2\"]", AgentToolErrors.Invalid },         // not an integer
        { Link, 5, "[0]", AgentToolErrors.Invalid },             // not a positive id
        { Link, 5, "[" + string.Join(",", Enumerable.Range(100, 21)) + "]", AgentToolErrors.Invalid }, // over 20
        { Unlink, 5, "[2]", AgentToolErrors.Invalid },           // not linked now
        { Unlink, 5, "[5]", AgentToolErrors.Invalid },           // the entity itself
        { Unlink, 5, "[4]", AgentToolErrors.RefusedByRule },     // not an application
        { Unlink, 2, "[1]", AgentToolErrors.RefusedByRule }      // a type without an application link
    };

    [Theory]
    [MemberData(nameof(LinkRefusals))]
    public async Task TestTheLinkToolsRefuseWhatTheEntitiesScreenWouldNotOfferWithoutADialog(string tool, int entityId,
        string applications, string status)
    {
        var (rig, f, prompter) = EntityRig();
        var arguments = new JsonObject
        {
            ["entity_id"] = entityId,
            ["version"] = f.EntityMap.FirstOrDefault(e => e.Id == entityId) is { } e ? AgentVersions.Entity(e) : "rev-0000000000000000",
            ["application_ids"] = JsonNode.Parse(applications)
        };

        var answer = await rig.CallAsync(tool, arguments);

        Assert.True(answer.IsError, answer.Body);
        Assert.Equal(status, answer.Status);
        Assert.Contains("Nothing was written", (string?)answer.Structured["message"]);
        Assert.Equal(2, answer.Structured.Count);                // the uniform refusal: status and message only
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData(Link)]
    [InlineData(Unlink)]
    public async Task TestTheLinkToolsRefuseAMissingAStaleAndAForgedVersion(string tool)
    {
        var (rig, f, prompter) = EntityRig();
        var arguments = f.ArgumentsFor(tool);
        var missing = await rig.CallAsync(tool, With(arguments, "version", null));
        var forged = await rig.CallAsync(tool, With(arguments, "version", "anything"));
        f.Process.Updated = f.Process.Updated.AddMinutes(1); // someone saved the process after the agent read it

        var stale = await rig.CallAsync(tool, arguments);

        Assert.Equal(AgentToolErrors.Invalid, missing.Status);
        Assert.Equal(AgentToolErrors.Invalid, forged.Status);
        Assert.Equal(AgentToolErrors.Stale, stale.Status);
        Assert.Contains("Read it again with get_entity", (string?)stale.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestLinkEntityApplicationsRefusesASubProcessWhenTheServerStillAnswersConfiguration29()
    {
        // Renamed deliberately by T560, not weakened: the shipped configuration (2.10) gives subProcess the application link,
        // and TestLinkEntityApplicationsLinksASubProcessUnderTheShippedConfiguration covers that. The refusal still holds for
        // a server not yet upgraded, whose 2.9 answer gives a sub-process name, description, isActive and criticality only:
        // the tool follows the configuration the server answers, never a list of its own.
        var (rig, f, prompter) = EntityRig();
        f.Configuration.Definitions["subProcess"] = SubProcessDefinition();
        SubProcess(f);

        var answer = await rig.CallAsync(Link, LinkArguments(f, 71, 2));

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Contains("gives a subProcess no application link", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestLinkEntityApplicationsFollowsTheConfigurationForAnyTypeThatDeclaresTheLink()
    {
        // The link is read from the configuration the server answers, not from a list in the client: the day a
        // configuration gives sub-processes the screen's applications field, the tool links them too.
        var (rig, f, _) = EntityRig();
        var subProcess = SubProcessDefinition();
        subProcess.Properties["applications"] = new EntityType
        {
            Type = "Definition(application)", Multiple = true, Nullable = true, DefaultValue = "", MaxSize = 250
        };
        f.Configuration.Definitions["subProcess"] = subProcess;
        SubProcess(f);
        var saves = SaveLikeTheServer(f);

        var answer = await rig.CallAsync(Link, LinkArguments(f, 71, 2));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(("applications", "2"), Assert.Single(saves).Sent.EntitiesProperties
            .Where(p => p.Type == "applications").Select(p => (p.Type, p.Value)).Single());
    }

    [Theory]
    [InlineData("several")]
    [InlineData("unreviewed")]
    [InlineData("single")]
    public async Task TestLinkEntityApplicationsNeverGuessesWhichFieldHoldsTheLinks(string shape)
    {
        // Two application fields (which one?), one an agent cannot read (not on the reviewed property list, so get_entity
        // withholds it and the version does not cover it), or a single-valued reference (not a set of links): all refused.
        var (rig, f, prompter) = EntityRig();
        var process = f.Configuration.Definitions["businessProcess"].Properties;
        switch (shape)
        {
            case "several":
                process["data"] = new EntityType { Type = "Definition(application)", Multiple = true, Nullable = true, MaxSize = 250 };
                break;
            case "unreviewed":
                process.Remove("applications");
                process["systems"] = new EntityType { Type = "Definition(application)", Multiple = true, Nullable = true, MaxSize = 250 };
                break;
            default:
                process["applications"].Multiple = false;
                break;
        }

        var answer = await rig.CallAsync(Link, LinkArguments(f, 5, 2));

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("missing_required")]
    [InlineData("several_single_values")]
    public async Task TestLinkEntityApplicationsRefusesAnEntityTheServerWouldNotSaveWithoutADialog(string problem)
    {
        // EntitiesController.Update validates the whole set (ValidatePropertyList) and ReplaceProperties refuses a single-
        // valued property holding several values: the user is never asked to approve a PUT the server would refuse.
        var (rig, f, prompter) = EntityRig();
        if (problem == "missing_required")
            f.Process.EntitiesProperties.Remove(f.Process.EntitiesProperties.Single(p => p.Type == "objective"));
        else
            f.Process.EntitiesProperties.Add(new EntitiesProperty { Id = 58, Type = "isActive", Name = "isActive-5", Value = "False" });

        var answer = await rig.CallAsync(Link, LinkArguments(f, 5, 2));

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Contains("NetRisk would refuse to save this entity", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- the approval gate --------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(Link)]
    [InlineData(Unlink)]
    public async Task TestTheLinkToolsDeclinedWriteNothing(string tool)
    {
        var (rig, f, prompter) = EntityRig(_ => false);

        var answer = await rig.CallAsync(tool);

        Assert.Equal(AgentToolErrors.WriteDenied, answer.Status);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
        Assert.Contains(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.WriteDeclined && e.Detail.StartsWith(tool + ":"));
    }

    [Theory]
    [InlineData(Link)]
    [InlineData(Unlink)]
    public async Task TestTheLinkToolsNotConfirmedInTimeWriteNothing(string tool)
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
    [InlineData(Link)]
    [InlineData(Unlink)]
    public async Task TestTheLinkToolsWaitForTheUserEvenWhenTheLeaseDoesNotAsk(string tool)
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
    [InlineData(Link)]
    [InlineData(Unlink)]
    public void TestTheRegistryRefusesALinkToolWithoutTheApprovalGate(string name)
    {
        // The inventory pins AlwaysConfirms by name (M72 D1): the same tool composed without it is refused wherever it is
        // composed, so it can never run under a lease that does not confirm each write.
        var real = new AgentEditFixtures().Catalog().OfType<IAgentEditTool>().Single(t => t.Name == name);
        Assert.True(real.AlwaysConfirms && !real.CreatesItems && !real.CountsTowardsWriteBudget);
        Assert.True(AgentToolInventory.Reviewed[name].AlwaysConfirms);
        var quiet = new AgentEditTool(name, real.Description, real.Permission, real.InputSchema(),
            (_, _, _) => throw new InvalidOperationException("never prepared here"), alwaysConfirms: false,
            resultType: typeof(AgentEntityLinkResult));

        var error = Assert.Throws<ArgumentException>(() =>
            new AgentToolRegistry(new IAgentTool[] { quiet }, McpDispatcher.BootstrapToolNames));
        Assert.Contains("confirm", error.Message);
    }

    [Theory]
    [InlineData("none", Link, "access_expired")]
    [InlineData("read", Link, "read_only")]
    [InlineData("none", Unlink, "access_expired")]
    [InlineData("read", Unlink, "read_only")]
    public async Task TestTheLinkToolsWithoutAReadWriteLeaseAreRefusedBeforeAnyRead(string lease, string tool, string status)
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
    public async Task TestALinkSpendsNoWriteBudgetAndStillAsksOnceTheBudgetIsUsedUp()
    {
        // A lease without confirm-each-write: 19 notes go through unasked; the link asks (always) and spends nothing, so the
        // next note is the 20th write and still goes unasked; the 21st asks (T359 review #6); a link after that still asks.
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
        await Call(Link);
        Assert.Single(prompter.WritePrompts);
        await Call("add_finding_note");                  // the 20th write: still within the budget
        Assert.Single(prompter.WritePrompts);
        await Call("add_finding_note");                  // the 21st: past the budget, asks
        Assert.Equal(2, prompter.WritePrompts.Count);
        await Call(Unlink);
        Assert.Equal(3, prompter.WritePrompts.Count);
    }

    // ---- what the user saw is what is written ----------------------------------------------------------------------------

    [Fact]
    public async Task TestLinkEntityApplicationsRefusesAnApplicationRenamedWhileTheDialogWasOpen()
    {
        // The dialog named "Billing"; renamed meanwhile, the user approved something that no longer reads so.
        var f = new AgentEditFixtures();
        var (rig, _, prompter) = EntityRig(_ =>
        {
            f.Billing.EntitiesProperties.Single(p => p.Type == "name").Value = "Billing (old)";
            return true;
        }, f);

        var answer = await rig.CallAsync(Link, LinkArguments(f, 5, 2));

        Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestLinkEntityApplicationsWithheldWhenTheApplicationWasClassifiedWhileTheDialogWasOpen()
    {
        // The portal's level (12) made sensitive while the dialog is open: only a fresh classification view after the
        // approval sees it, and the link is refused with nothing written.
        var world = new ClassifiedWorld();
        var arguments = world.EditArguments(Link, excluded: false);
        var prompter = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                world.Entities[world.Entities.FindIndex(e => e.Id == 12)] =
                    AgentDataClassExclusionTest.Entity(12, "securityClassificationLevel", "Internal", 10, ("sensitive", "True"));
                return Task.FromResult(true);
            }
        };

        var answer = await world.Rig(prompter).CallAsync(Link, arguments);

        Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        world.AssertNothingWritten();
    }

    // ---- the surface ----------------------------------------------------------------------------------------------------

    [Fact]
    public void TestTheLinkToolsTakeExactlyTheirArgumentsAndMirrorTheScreensRoutes()
    {
        foreach (var name in new[] { Link, Unlink })
        {
            var tool = Assert.IsAssignableFrom<IAgentEditTool>(new AgentEditFixtures().Catalog().Single(t => t.Name == name));
            var schema = tool.InputSchema();
            Assert.Equal(new[] { "application_ids", "entity_id", "version" },
                schema["properties"]!.AsObject().Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal));
            Assert.Equal(new[] { "application_ids", "entity_id", "version" },
                schema["required"]!.AsArray().Select(r => (string)r!).OrderBy(k => k, StringComparer.Ordinal));
            var ids = schema["properties"]!["application_ids"]!.AsObject();
            Assert.Equal((1, 20, "integer"), ((int)ids["minItems"]!, (int)ids["maxItems"]!, (string?)ids["items"]!["type"]));
            // PUT /Entities/{id}: entities_manage; never the third line (ThirdLineReadOnlyRequirement).
            Assert.Equal("permission entities_manage and not the third line", tool.Permission.Description);
            Assert.Equal(typeof(AgentEntityLinkResult), tool.ResultType);
            Assert.True(tool.AlwaysConfirms && !tool.CreatesItems && !tool.CountsTowardsWriteBudget, name);
            Assert.Contains("approves every change on screen", tool.Description);
        }
    }

    [Theory]
    [InlineData("Localization.resx")]
    [InlineData("Localization.en-US.resx")]
    [InlineData("Localization.pt-BR.resx")]
    public void TestEverySideEffectKeyOfTheLinkToolsResolvesIn(string file)
    {
        // A key that resolves nowhere renders as its own name: a dialog that would not say what the link changes.
        var values = System.Xml.Linq.XDocument.Load(GUIClient.Tests.Resources.EntityConfigurationSchema.ResourcePath(file)).Root!
            .Elements("data").ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");

        foreach (var key in AgentEntityLinkTools.SideEffectKeys)
            Assert.False(string.IsNullOrWhiteSpace(values.GetValueOrDefault(key)), $"{file} does not declare {key}");
    }

    /// <summary>Entity configuration 2.9's subProcess, as a server not yet on 2.10 answers it: no application link.</summary>
    private static EntityDefinition SubProcessDefinition() => new()
    {
        AllowedChildren = new List<string> { "activity" },
        Properties = new Dictionary<string, EntityType>
        {
            ["name"] = new() { Type = "String", Nullable = false, DefaultValue = "", MaxSize = 250 },
            ["description"] = new() { Type = "String", Nullable = true, DefaultValue = "", MaxSize = 250 },
            ["isActive"] = new() { Type = "Boolean", Nullable = false, DefaultValue = "True", MaxSize = -1 },
            ["criticality"] = new() { Type = "Integer", Nullable = true, DefaultValue = "", MaxSize = -1 }
        }
    };

    /// <summary>Sub-process 71 under the Month-end close process, saved as the screen saves one.</summary>
    private static void SubProcess(AgentEditFixtures f)
    {
        var subProcess = f.AddEntity(71, "subProcess", "Reconciliation", 5);
        subProcess.EntitiesProperties.Add(new EntitiesProperty { Id = 711, Type = "isActive", Name = "isActive-71", Value = "True" });
    }
}
