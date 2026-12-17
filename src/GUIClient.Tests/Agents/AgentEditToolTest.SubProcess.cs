using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DAL.Entities;
using GUIClient.Agents;
using GUIClient.Agents.ReadTools;
using GUIClient.Tests.Resources;
using Model.Entities;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// T517: the entity tools over the real <c>EntitiesConfiguration.yaml</c> hierarchy, not the fixture's subset — a
/// sub-process only under a process, an activity under either, and nothing that the Entities screen would not offer.
/// </summary>
public partial class AgentEditToolTest
{
    // Finance unit 4 ── Payroll process 70 ─┬─ sub-process 71 "Month-end close" ── activity 73 "Approve"
    //                                        └─ activity 72 "Reconcile accounts"
    private const int Payroll = 70, MonthEnd = 71, Reconcile = 72, Approve = 73;

    private static (AgentReadRig Rig, AgentEditFixtures Fixtures, ScriptedPrompter Prompter) SubProcessRig()
    {
        var f = new AgentEditFixtures();
        f.Configuration.Definitions = EntityConfigurationSchema.Load().Definitions;
        f.AddEntity(Payroll, "businessProcess", "Payroll", 4);
        f.AddEntity(MonthEnd, "subProcess", "Month-end close", Payroll);
        f.AddEntity(Reconcile, "activity", "Reconcile accounts", Payroll);
        f.AddEntity(Approve, "activity", "Approve", MonthEnd);
        return EntityRig(fixtures: f);
    }

    private static JsonObject CreateArgs(string definition, string name, int? parent) =>
        parent is { } p
            ? new JsonObject { ["definition"] = definition, ["name"] = name, ["parent_id"] = p }
            : new JsonObject { ["definition"] = definition, ["name"] = name };

    [Fact]
    public async Task TestCreateEntityFilesASubProcessUnderAProcessWithoutItsCriticality()
    {
        var (rig, f, prompter) = SubProcessRig();

        var answer = await rig.CallAsync("create_entity", CreateArgs("subProcess", "Payroll approval", Payroll));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("created", (string?)answer.Data!["outcome"]);
        Assert.Single(prompter.WritePrompts);
        var sent = Assert.Single(f.CreatedEntities);
        Assert.Equal(("subProcess", (int?)Payroll), (sent.DefinitionName, sent.Parent));
        Assert.Equal(new[] { ("name", "Payroll approval"), ("isActive", "True") },
            sent.EntitiesProperties.Select(p => (p.Type, p.Value)));
    }

    [Fact]
    public async Task TestCreateEntityFilesAnActivityUnderASubProcess()
    {
        var (rig, f, _) = SubProcessRig();

        var answer = await rig.CallAsync("create_entity", CreateArgs("activity", "Post journal", MonthEnd));

        Assert.False(answer.IsError, answer.Body);
        var sent = Assert.Single(f.CreatedEntities);
        Assert.Equal(("activity", (int?)MonthEnd), (sent.DefinitionName, sent.Parent));
    }

    [Theory]
    [InlineData(null)]          // not a root type
    [InlineData(Reconcile)]     // under an activity
    [InlineData(MonthEnd)]      // under another sub-process
    [InlineData(4)]             // under a unit
    public async Task TestCreateEntityRefusesASubProcessAnywhereButUnderAProcess(int? parent)
    {
        var (rig, f, prompter) = SubProcessRig();

        var answer = await rig.CallAsync("create_entity", CreateArgs("subProcess", "Misplaced", parent));

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestCreateEntitiesFilesAProcessItsSubProcessAndItsActivityInOneCall()
    {
        var (rig, f, _) = SubProcessRig();
        var items = new JsonArray(
            new JsonObject { ["ref"] = "bp", ["definition"] = "businessProcess", ["name"] = "Billing", ["parent_id"] = 4 },
            new JsonObject { ["ref"] = "sp", ["definition"] = "subProcess", ["name"] = "Invoicing", ["parent_ref"] = "bp" },
            new JsonObject { ["definition"] = "activity", ["name"] = "Issue invoice", ["parent_ref"] = "sp" });

        var answer = await rig.CallAsync("create_entities", new JsonObject { ["items"] = items });

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { ("businessProcess", (int?)4), ("subProcess", 100), ("activity", 101) },
            f.CreatedEntities.Select(e => (e.DefinitionName, e.Parent)));
    }

    [Theory]
    [InlineData(Reconcile, MonthEnd)]   // an activity from its process to a sub-process
    [InlineData(Approve, Payroll)]      // and from a sub-process back to the process
    public async Task TestMoveEntityMovesAnActivityBetweenItsProcessAndASubProcess(int activity, int parent)
    {
        var (rig, f, prompter) = SubProcessRig();

        var answer = await rig.CallAsync("move_entity", new JsonObject
        {
            ["entity_id"] = activity, ["version"] = AgentVersions.Entity(f.EntityOf(activity)), ["parent_id"] = parent
        });

        Assert.False(answer.IsError, answer.Body);
        Assert.Single(prompter.WritePrompts);
        await f.Entities.Received(1).SaveEntityAsync(Arg.Is<EntityDto>(d => d.Id == activity && d.Parent == parent
            && d.DefinitionName == "activity"));
    }

    /// <summary>
    /// T560: under the shipped configuration (2.10) a sub-process carries the business process's <c>applications</c> link,
    /// so <c>link_entity_applications</c> links it with no change of its own. The tool takes only a key on the reviewed list
    /// an agent reads (<c>TestLinkEntityApplicationsNeverGuessesWhichFieldHoldsTheLinks</c>), so the link is readable on a
    /// sub-process as on a process; the PUT is the screen's, every other property sent back as stored.
    /// </summary>
    [Fact]
    public async Task TestLinkEntityApplicationsLinksASubProcessUnderTheShippedConfiguration()
    {
        var (rig, f, prompter) = SubProcessRig();
        var monthEnd = f.EntityOf(MonthEnd);
        monthEnd.EntitiesProperties.Add(new EntitiesProperty { Id = 711, Type = "isActive", Name = "isActive-71", Value = "True" });
        monthEnd.EntitiesProperties.Add(new EntitiesProperty { Id = 712, Type = "applications", Name = "applications-71-1", Value = "1" });
        var saves = SaveLikeTheServer(f);
        Assert.Contains("applications", AgentDataPolicy.SafeEntityProperties);
        Assert.Contains("applications", AgentDataPolicy.EntityReferenceProperties);

        var answer = await rig.CallAsync(Link, LinkArguments(f, MonthEnd, 2));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(("linked", "applications"), ((string?)answer.Data!["outcome"], (string?)answer.Data["property"]));
        Assert.Single(prompter.WritePrompts);
        var (sent, _) = Assert.Single(saves);
        Assert.Equal(("subProcess", (int?)Payroll), (sent.DefinitionName, sent.Parent));
        Assert.Equal(new[] { ("name", "Month-end close"), ("isActive", "True"), ("applications", "1"), ("applications", "2") },
            sent.EntitiesProperties.Select(p => (p.Type, p.Value)));
    }

    [Theory]
    [InlineData(Reconcile)]   // a sub-process under an activity
    [InlineData(4)]           // or under a unit
    public async Task TestMoveEntityRefusesASubProcessAnywhereButUnderAProcess(int parent)
    {
        var (rig, f, prompter) = SubProcessRig();

        var answer = await rig.CallAsync("move_entity", new JsonObject
        {
            ["entity_id"] = MonthEnd, ["version"] = AgentVersions.Entity(f.EntityOf(MonthEnd)), ["parent_id"] = parent
        });

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }
}
