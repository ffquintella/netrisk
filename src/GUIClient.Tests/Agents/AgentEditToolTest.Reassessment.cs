using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DAL.Enums;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using GUIClient.Agents.ReadTools;
using Model.DecisionCycle;
using Model.Monitoring;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M102 (T645): the reassessment events — each risk named with what the event does to it, a reopened archive ticked on its own,
/// the same event never declared twice — and there is no tool that changes or deletes one, because the screen has none.
/// </summary>
public partial class AgentEditToolTest
{
    private const string Declare = AgentReassessmentTools.DeclareToolName;
    private const string AddRisks = AgentReassessmentTools.AddRisksToolName;

    [Fact]
    public async Task TestDeclaringAnEventNamesEveryRiskByWhatItDoesToIt()
    {
        // Risk 1 is open, archived risk 3 watches a new regulation, and risk 4 is closed with no archive.
        var f = new AgentEditFixtures();
        f.CreatedRisks.Add(new DAL.Entities.Risk { Id = 4, Subject = "Retired portal", Status = "Closed", LastUpdate = new DateTime(2026, 2, 4) });
        var (rig, _, prompter) = Approved(f);
        var arguments = With(f.ArgumentsFor(Declare), "trigger_type", "new_regulation");
        arguments["risk_ids"] = new JsonArray(1, 3, 4);

        var answer = await rig.CallAsync(Declare, arguments);

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.True(prompt.NewItem);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("trigger_type", null, "new_regulation"), ("title", null, "Payroll moved to a new platform"), ("occurred_at", null, "2026-01-25"),
            ("description", null, "The old servers are gone."), ("reassessed risk #1", null, "“Ransomware on payroll” (#1)"),
            ("reopened risk #3", null, "“Old payroll risk” (#3)"), ("skipped risk #4", null, "“Retired portal” (#4): closed")
        }, Rows(prompt));
        Assert.Equal(new[] { AgentReassessmentTools.AckReopensKey }, prompt.Acknowledgements);
        var data = answer.Data!;
        int[] Ids(string name) => data[name]!.AsArray().Select(n => (int)n!).ToArray();
        Assert.Equal(AgentReassessmentTools.Created, (string?)data["outcome"]);
        Assert.Equal(new[] { 1 }, Ids("reassessed_risk_ids"));
        Assert.Equal(new[] { 3 }, Ids("reopened_risk_ids"));
        Assert.Equal(new[] { 4 }, Ids("skipped_closed_risk_ids"));
        Assert.Equal(f.Register.EventVersion((int)data["event_id"]!), (string?)data["version"]);
        Assert.Equal("Mgmt Reviewed", f.ClosedRisk.Status);
    }

    [Fact]
    public async Task TestTheSameEventIsDeclaredOnce()
    {
        var (rig, f, prompter) = Approved();

        var first = await rig.CallAsync(Declare, f.ArgumentsFor(Declare));
        var again = await rig.CallAsync(Declare, f.ArgumentsFor(Declare));

        Assert.False(again.IsError, again.Body);
        Assert.Equal(AgentReassessmentTools.AlreadyExists, (string?)again.Data!["outcome"]);
        Assert.Equal((int)first.Data!["event_id"]!, (int)again.Data!["event_id"]!);
        Assert.Single(prompter.WritePrompts);
        Assert.Single(f.Register.Writes);
    }

    [Theory]
    [InlineData("trigger_type", "null", AgentToolErrors.Invalid)]
    [InlineData("trigger_type", "\"boredom\"", AgentToolErrors.Invalid)]
    [InlineData("title", "\"Two\\nlines\"", AgentToolErrors.Invalid)]
    [InlineData("occurred_at", "\"2099-01-01\"", AgentToolErrors.Invalid)]
    [InlineData("risk_ids", "[]", AgentToolErrors.Invalid)]
    [InlineData("risk_ids", "[1,99]", AgentToolErrors.NotFound)]
    [InlineData("risk_ids", "[3]", AgentToolErrors.RefusedByRule)]         // archived, but it watches another trigger type
    [InlineData("incident_id", "1", AgentToolErrors.Invalid)]              // only a significant incident or near miss names one
    public async Task TestDeclareRefusesAnEventThatIsIncompleteOrTouchesNothing(string argument, string value, string status)
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(Declare);
        if (value == "null") arguments.Remove(argument);
        else arguments[argument] = JsonNode.Parse(value);

        var answer = await rig.CallAsync(Declare, arguments);

        Assert.Equal(status, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAnIncidentHasOneReassessmentEvent()
    {
        var (rig, f, prompter) = Approved();
        var arguments = With(With(f.ArgumentsFor(Declare), "trigger_type", "significant_incident_or_near_miss"), "incident_id", 1);

        var first = await rig.CallAsync(Declare, arguments);
        var second = await rig.CallAsync(Declare, With(arguments, "title", "The same incident, told again"));

        Assert.False(first.IsError, first.Body);
        Assert.Contains(prompter.WritePrompts[0].Changes, c => c is { Field: "incident", After: "“2026-7” (#1)" });
        Assert.Equal(1, Assert.IsType<ReassessmentEventRequest>(f.Register.LastRequest).IncidentId);
        Assert.Equal(AgentToolErrors.RefusedByRule, second.Status);
        Assert.Contains(AddRisks, (string?)second.Structured["message"]);
        Assert.Single(prompter.WritePrompts);
    }

    [Fact]
    public async Task TestAnEventDeclaredOrAnArchiveReopenedWhileTheDialogWasOpenStopsTheWrite()
    {
        foreach (var what in new[] { "event", "archive" })
        {
            var (rig, f, prompter) = Approved();
            var arguments = With(f.ArgumentsFor(Declare), "trigger_type", "new_regulation");
            arguments["risk_ids"] = new JsonArray(1, 3);
            prompter.OnWrite = (_, _) =>
            {
                if (what == "archive") f.Register.Archives[0].State = RiskArchiveState.Reopened; // risk 3 would be skipped now
                else
                    f.Register.Events.Add(new ReassessmentEventDto
                    {
                        Id = 40, TriggerType = ReassessmentTriggerType.NewRegulation, Origin = ReassessmentEventOrigin.Declared,
                        Title = "Payroll moved to a new platform", OccurredAt = new DateTime(2026, 1, 25, 0, 0, 0, DateTimeKind.Utc)
                    });
                return Task.FromResult(true);
            };

            var answer = await rig.CallAsync(Declare, arguments);

            Assert.True(answer.Status == AgentToolErrors.Stale, what + ": " + answer.Body);
            AssertNothingWritten(f);
        }
    }

    [Fact]
    public async Task TestAddingRisksAppliesTheEventToTheNewOnesAndReportsTheOthers()
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(AddRisks);
        arguments["risk_ids"] = new JsonArray(1, 2, 3); // risk 1 was reached already; archived risk 3 watches this type

        var answer = await rig.CallAsync(AddRisks, arguments);

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[] { "reassessed risk #2", "reopened risk #3" }, prompt.Changes.Select(c => c.Field));
        Assert.Equal(new[] { AgentReassessmentTools.AckReopensKey }, prompt.Acknowledgements);
        Assert.Equal(new[] { 1 }, answer.Data!["already_triggered_risk_ids"]!.AsArray().Select(n => (int)n!));
        Assert.Equal(new[] { 1, 2, 3 }, f.Register.Events[0].Triggers.Select(t => t.RiskId).Order());

        arguments["version"] = (string?)answer.Data!["version"];
        var again = await rig.CallAsync(AddRisks, arguments);
        Assert.Equal(AgentReassessmentTools.AlreadyApplied, (string?)again.Data!["outcome"]);
        Assert.Single(prompter.WritePrompts);
        Assert.Single(f.Register.Writes);
    }

    [Theory]
    [InlineData("event_id", "99", AgentToolErrors.NotFound)]
    [InlineData("version", "\"rev-0000000000000000\"", AgentToolErrors.Stale)]
    [InlineData("risk_ids", "[99]", AgentToolErrors.NotFound)]
    [InlineData("kri_breach", "2", AgentToolErrors.RefusedByRule)]         // an indicator's breach takes no risk: link it instead
    public async Task TestAddingRisksRefusesAnEventItCannotApply(string argument, string value, string status)
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(AddRisks);
        if (argument == "kri_breach") (arguments["event_id"], arguments["version"], arguments["risk_ids"]) = (2, f.Register.EventVersion(2), new JsonArray(1));
        else arguments[argument] = JsonNode.Parse(value);

        var answer = await rig.CallAsync(AddRisks, arguments);

        Assert.Equal(status, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAnEventThatReachedAWithheldRiskTakesNoMore()
    {
        // The event itself is read as withheld when a risk it reached is (as list_reassessment_events leaves it out).
        var world = new ClassifiedWorld();
        var arguments = world.EditArguments(AddRisks, excluded: false);
        world.Register.Events[0].Triggers.Add(new ReassessmentTriggerDto { Id = 9, EventId = 1, RiskId = 2 });
        arguments["version"] = world.Register.EventVersion();

        var answer = await world.Rig(Approving()).CallAsync(AddRisks, arguments);

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.Empty(world.RegisterWrites);
    }

    [Fact]
    public void TestNoToolChangesOrDeletesAnEvent()
    {
        // The Reassessment section offers neither (T645 note), so neither does the catalogue.
        var names = AgentAllTools.Catalog().Select(t => t.Name).Where(n => n.Contains("reassessment", StringComparison.Ordinal));

        Assert.Equal(new[] { AddRisks, Declare, "list_reassessment_events", "list_reassessment_triggers" }, names.Order(StringComparer.Ordinal));
    }
}
