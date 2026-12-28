using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using GUIClient.Agents;
using JetBrains.Annotations;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// T357 (S55 confirm-each-write): under a lease that asks for it, every edit waits for the user's approval in a dialog
/// showing the tool, the item and each field's old and new value — one dialog at a time. Deny, a time-out, the lease
/// ending or being paused while the dialog is open, or no approval queue at all write nothing and answer cleanly.
/// </summary>
[TestSubject(typeof(AgentApprovalCoordinator))]
public class AgentWriteConfirmationTest
{
    private static (AgentRig Rig, StubEditTool Tool, ScriptedPrompter Prompter, AgentRegistration Agent, string Key)
        Confirming(Func<WritePrompt, CancellationToken, Task<bool>> onWrite, TimeSpan? wait = null)
    {
        var prompter = new ScriptedPrompter { OnWrite = onWrite };
        var tool = new StubEditTool();
        var rig = new AgentRig(prompter: prompter, tools: new IAgentTool[] { tool }, writeConfirmationWait: wait);
        var (agent, key) = rig.RegisterApproved();
        rig.Grant(agent, 1, AgentAccessMode.ReadWrite, confirmEachWrite: true);
        rig.Approvals.Start();
        return (rig, tool, prompter, agent, key);
    }

    private static async Task<JsonObject> EditAsync(AgentRig rig, string key)
    {
        var response = await rig.SendAsync(AgentRig.Post(AgentRig.ToolCall(4, "edit_item", $"{{\"agent_key\":\"{key}\"}}")));
        return JsonNode.Parse(response.Body)!["result"]!["structuredContent"]!.AsObject();
    }

    [Fact]
    public async Task TestAnApprovedWriteRunsAndTheDialogShowedTheExactChange()
    {
        var (rig, tool, prompter, agent, key) = Confirming((_, _) => Task.FromResult(true));

        var result = await EditAsync(rig, key);

        Assert.Equal("ok", (string?)result["status"]);
        Assert.Equal(1, tool.Applied);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal("edit_item", prompt.ToolName);
        Assert.Equal(agent.Name, prompt.AgentName);
        Assert.Equal(agent.Fingerprint, prompt.AgentFingerprint);
        Assert.Equal(new AgentItemRef(AgentItemKinds.Risk, 1), prompt.Item);
        Assert.Equal(new AgentFieldChange("notes", "old text", "new text"), Assert.Single(prompt.Changes));
        Assert.Contains(rig.Audit.Events, e => e.Kind == AgentAuditKind.WriteConfirmed);
    }

    [Fact]
    public async Task TestADeniedWriteIsACleanRefusalAndWritesNothing()
    {
        var (rig, tool, _, _, key) = Confirming((_, _) => Task.FromResult(false));

        var result = await EditAsync(rig, key);

        Assert.Equal(AgentToolErrors.WriteDenied, (string?)result["status"]);
        Assert.Equal(2, result.Count); // status and message, nothing else
        Assert.Equal(0, tool.Applied);
        Assert.Contains(rig.Audit.Events, e => e.Kind == AgentAuditKind.WriteDeclined);
        Assert.Null(rig.Presence.ChangedSince(new AgentItemRef(AgentItemKinds.Risk, 1), DateTimeOffset.MinValue));
    }

    [Fact]
    public async Task TestAWriteNotConfirmedInTimeWritesNothing()
    {
        var (rig, tool, _, _, key) = Confirming(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return true;
        }, wait: TimeSpan.FromMilliseconds(100));

        var result = await EditAsync(rig, key);

        Assert.Equal(AgentToolErrors.NotConfirmed, (string?)result["status"]);
        Assert.Equal(0, tool.Applied);
    }

    [Theory]
    [InlineData("ended", "access_expired")]
    [InlineData("paused", "paused")]
    [InlineData("revoked", "access_expired")]
    public async Task TestAccessEndingWhileTheDialogIsOpenClosesItAndWritesNothing(string change, string status)
    {
        var dialogClosed = new TaskCompletionSource();
        AgentRig? rigRef = null;
        AgentRegistration? agentRef = null;
        var (rig, tool, _, agent, key) = Confirming(async (_, token) =>
        {
            token.Register(() => dialogClosed.TrySetResult());
            switch (change)
            {
                case "ended": rigRef!.Leases.End(agentRef!.Id, LeaseEndReason.EndedByUser); break;
                case "paused": rigRef!.Leases.Pause(agentRef!.Id); break;
                default: rigRef!.Leases.End(agentRef!.Id, LeaseEndReason.Revoked); break;
            }
            await Task.Delay(Timeout.Infinite, token);
            return true; // never reached: the dialog was closed under the user
        });
        rigRef = rig;
        agentRef = agent;

        var result = await EditAsync(rig, key);

        Assert.Equal(status, (string?)result["status"]);
        Assert.Equal(0, tool.Applied);
        await dialogClosed.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task TestWritesFromSeveralAgentsAreConfirmedOneDialogAtATime()
    {
        var prompter = new ScriptedPrompter
        {
            OnWrite = async (_, _) =>
            {
                await Task.Delay(30);
                return true;
            }
        };
        var tool = new StubEditTool();
        var rig = new AgentRig(prompter: prompter, tools: new IAgentTool[] { tool });
        var keys = Enumerable.Range(0, 4).Select(i =>
        {
            var (agent, key) = rig.RegisterApproved("Agent " + i);
            rig.Grant(agent, 1, AgentAccessMode.ReadWrite, confirmEachWrite: true);
            return key;
        }).ToList();
        rig.Approvals.Start();

        var results = await Task.WhenAll(keys.Select(key => EditAsync(rig, key)));

        Assert.All(results, r => Assert.Equal("ok", (string?)r["status"]));
        Assert.Equal(4, tool.Applied);
        Assert.Equal(1, prompter.MaxOnScreen);
        Assert.Equal(4, prompter.WritePrompts.Count);
    }

    /// <summary>Review M63 #6: one change per agent waits for the user; a parallel one is refused before it reads anything.</summary>
    [Fact]
    public async Task TestASecondChangeWhileOneWaitsForTheUserIsBusyAndWritesNothing()
    {
        var shown = new TaskCompletionSource();
        var release = new TaskCompletionSource<bool>();
        var (rig, tool, prompter, _, key) = Confirming((_, _) =>
        {
            shown.TrySetResult();
            return release.Task;
        });

        var first = EditAsync(rig, key);
        await shown.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = await EditAsync(rig, key);
        release.SetResult(true);
        var firstResult = await first;
        prompter.OnWrite = (_, _) => Task.FromResult(true);
        var third = await EditAsync(rig, key);

        Assert.Equal("busy", (string?)second["status"]);
        Assert.Equal("ok", (string?)firstResult["status"]);
        Assert.Equal("ok", (string?)third["status"]);          // the slot is free again once the first was answered
        Assert.Equal(2, tool.Prepared);                         // the busy one read nothing
        Assert.Equal(2, tool.Applied);
    }

    /// <summary>
    /// Review M63 #8: the user signs out, or another user signs in, while the dialog is open, and then the dialog is
    /// approved. The gate checked again before the write is what stops it.
    /// </summary>
    [Theory]
    [InlineData("signed-out")]
    [InlineData("other-user")]
    [InlineData("permission-lost")]
    public async Task TestAnApprovalAfterTheSessionChangedWritesNothing(string change)
    {
        AgentRig? rigRef = null;
        var (rig, tool, _, _, key) = Confirming((_, _) =>
        {
            switch (change)
            {
                case "signed-out": rigRef!.User = null; break;
                case "other-user":
                    var other = AgentRig.DefaultUser(StubTool.StubPermission);
                    other.UserId = AgentRig.UserId + 1;
                    rigRef!.User = other;
                    break;
                default: rigRef!.User = AgentRig.DefaultUser("something_else"); break;
            }
            return Task.FromResult(true);
        });
        rigRef = rig;

        var result = await EditAsync(rig, key);

        Assert.Equal(change == "permission-lost" ? "forbidden" : "unavailable", (string?)result["status"]);
        Assert.Equal(0, tool.Applied);
        Assert.Contains(rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolRefused && e.Detail.EndsWith("before the write"));
    }

    /// <summary>
    /// Review M63 #5: a write that landed just before access ended is reported as landed — field names and version only —
    /// and listed as such, never as "nothing happened".
    /// </summary>
    [Theory]
    [InlineData("ended")]
    [InlineData("paused")]
    [InlineData("signed-out")]
    public async Task TestAccessEndingAfterTheWriteIsReportedAsALandedWrite(string change)
    {
        var tool = new StubEditTool();
        var rig = new AgentRig(tools: new IAgentTool[] { tool });
        var (agent, key) = rig.RegisterApproved();
        rig.Grant(agent, 1, AgentAccessMode.ReadWrite);
        tool.OnApply = () =>
        {
            switch (change)
            {
                case "ended": rig.Leases.End(agent.Id, LeaseEndReason.EndedByUser); break;
                case "paused": rig.Leases.Pause(agent.Id); break;
                default: rig.User = null; break;
            }
        };

        var response = await rig.SendAsync(AgentRig.Post(AgentRig.ToolCall(4, "edit_item", $"{{\"agent_key\":\"{key}\"}}")));
        var result = JsonNode.Parse(response.Body)!["result"]!.AsObject();
        var structured = result["structuredContent"]!.AsObject();

        Assert.Equal(1, tool.Applied);
        Assert.False((bool)result["isError"]!);
        Assert.Equal(McpDispatcher.WrittenAccessEnded, (string?)structured["status"]);
        Assert.Equal(new[] { "notes" }, structured["changed_fields"]!.AsArray().Select(n => (string)n!));
        Assert.Equal("rev-0000000000000002", (string?)structured["version"]);
        Assert.Equal(new[] { "status", "message", "changed_fields", "version" }, structured.Select(p => p.Key));
        Assert.Equal(McpDispatcher.WrittenAccessEnded, rig.Activity.Entries().Single().Result);
        Assert.NotNull(rig.Presence.ChangedSince(new AgentItemRef(AgentItemKinds.Risk, 1), DateTimeOffset.MinValue));
    }

    [Fact]
    public async Task TestWithoutAnApprovalQueueNothingIsWrittenAndNothingIsClaimedDeclined()
    {
        var (rig, tool, prompter, _, key) = Confirming((_, _) => Task.FromResult(true));
        await rig.Approvals.StopAsync();

        var result = await EditAsync(rig, key);

        Assert.Equal(AgentToolErrors.NotConfirmed, (string?)result["status"]);
        Assert.Equal(0, tool.Applied);
        Assert.Empty(prompter.WritePrompts);
    }

    [Fact]
    public async Task TestALeaseWithoutConfirmationWritesWithoutADialog()
    {
        var prompter = new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(false) };
        var tool = new StubEditTool();
        var rig = new AgentRig(prompter: prompter, tools: new IAgentTool[] { tool });
        var (agent, key) = rig.RegisterApproved();
        rig.Grant(agent, 1, AgentAccessMode.ReadWrite, confirmEachWrite: false);

        var result = await EditAsync(rig, key);

        Assert.Equal("ok", (string?)result["status"]);
        Assert.Equal(1, tool.Applied);
        Assert.Empty(prompter.WritePrompts);
    }

    [Theory]
    [InlineData(true, "ok", 1)]
    [InlineData(false, AgentToolErrors.WriteDenied, 0)]
    public async Task TestAnAlwaysConfirmingToolWaitsForTheUserUnderALeaseWithoutConfirmation(bool approve, string status,
        int applied)
    {
        // M72 D1: a review tool's write waits for the user whatever the lease says — here a lease without
        // confirm-each-write, under which an ordinary tool writes with no dialog (the test above).
        var prompter = new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(approve) };
        var tool = new StubEditTool { AlwaysConfirms = true };
        var rig = new AgentRig(prompter: prompter, tools: new IAgentTool[] { tool });
        var (agent, key) = rig.RegisterApproved();
        rig.Grant(agent, 1, AgentAccessMode.ReadWrite, confirmEachWrite: false);
        rig.Approvals.Start();

        var result = await EditAsync(rig, key);

        Assert.Equal(status, (string?)result["status"]);
        Assert.Equal(applied, tool.Applied);
        Assert.Equal("edit_item", Assert.Single(prompter.WritePrompts).ToolName);
    }

    [Fact]
    public async Task TestAnAlwaysConfirmingToolWritesNothingWhenNobodyCanBeAsked()
    {
        // No approval queue under a lease without confirm-each-write: an ordinary tool would write; this one must not.
        var tool = new StubEditTool { AlwaysConfirms = true };
        var rig = new AgentRig(prompter: new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) },
            tools: new IAgentTool[] { tool });
        var (agent, key) = rig.RegisterApproved();
        rig.Grant(agent, 1, AgentAccessMode.ReadWrite, confirmEachWrite: false);

        var result = await EditAsync(rig, key);

        Assert.Equal(AgentToolErrors.NotConfirmed, (string?)result["status"]);
        Assert.Equal(0, tool.Applied);
    }

    /// <summary>The review tool's arguments for its <paramref name="round"/>th call: a change from what is there now.</summary>
    private static JsonObject ReviewArguments(string tool, AgentEditFixtures f, int round) => tool switch
    {
        // update_risk_classification saves onto the risk the fixtures hold, so each round moves the category back or forth.
        "update_risk_classification" => new JsonObject
        {
            ["risk_id"] = 1, ["version"] = f.RiskVersion(f.Risk), ["category_id"] = round % 2 == 0 ? 2 : 1
        },
        // M72 techniques: the fixtures keep what landed, so each round links (or unlinks) another technique.
        "add_risk_techniques" when round > 0 => new JsonObject
        {
            ["risk_id"] = 1, ["techniques_version"] = f.TechniquesVersion(), ["technique_ids"] = new JsonArray("T1003")
        },
        "unlink_risk_techniques" when round > 0 => new JsonObject
        {
            ["risk_id"] = 1, ["techniques_version"] = f.TechniquesVersion(), ["technique_ids"] = new JsonArray("T1078")
        },
        // M77: risk 1 has a plan after round 0, so round 1 plans the risk again once its mitigation is gone; the update
        // writes other text; the declaration another flag; and the review request follows a review that cleared the first.
        "plan_risk_mitigation" when round > 0 => Fresh(f, () => { f.Mitigation = null; f.Risk.MitigationId = null; }, tool),
        "update_risk_mitigation" when round > 0 => new JsonObject
        {
            ["risk_id"] = 2, ["version"] = GUIClient.Agents.ReadTools.AgentVersions.Mitigation(f.OpenRiskMitigation),
            ["current_solution"] = "Round " + round
        },
        "declare_risk_flag" when round > 0 => new JsonObject
        {
            ["risk_id"] = 1, ["flags_version"] = f.FlagsVersion(), ["flag"] = 7,
            ["reason"] = "Payroll depends on one cloud provider."
        },
        "request_risk_review" when round > 0 => Fresh(f, () => f.Risk.ReviewRequested = false, tool),
        // M78: the fixtures keep what landed, so each round writes other text (at the version that gives), adds another task,
        // and starts another approved plan for the incident.
        "update_response_plan" when round > 0 => With(f.ArgumentsFor(tool), "notes", "Round " + round),
        "update_response_plan_task" when round > 0 => With(f.ArgumentsFor(tool), "notes", "Round " + round),
        "start_response_plan_execution" when round > 0 => With(f.ArgumentsFor(tool), "plan_id", 2),
        _ => f.ArgumentsFor(tool)
    };

    private static JsonObject With(JsonObject arguments, string name, JsonNode value)
    {
        arguments[name] = value;
        return arguments;
    }

    /// <summary>The fixtures after <paramref name="change"/>, and the tool's usual arguments at the versions that gives.</summary>
    private static JsonObject Fresh(AgentEditFixtures f, Action change, string tool)
    {
        change();
        return f.ArgumentsFor(tool);
    }

    [Theory]
    [InlineData("update_risk_classification")]
    [InlineData("close_risk")]
    [InlineData("set_risk_response_plan")]
    [InlineData("add_risk_techniques")]
    [InlineData("unlink_risk_techniques")]
    [InlineData("plan_risk_mitigation")]
    [InlineData("update_risk_mitigation")]
    [InlineData("declare_risk_flag")]
    [InlineData("request_risk_review")]
    [InlineData("update_response_plan")]
    [InlineData("add_response_plan_task")]
    [InlineData("update_response_plan_task")]
    [InlineData("start_response_plan_execution")]
    public async Task TestEveryReviewToolAsksUnderALeaseWithoutConfirmationAndAfterTwentyWritesAndSpendsNoBudget(string tool)
    {
        // M72 D1 over the real tools: a lease without confirm-each-write, no write made yet — the review tool still asks.
        var f = new AgentEditFixtures();
        var prompter = new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) };
        var rig = new AgentRig(prompter: prompter, tools: AgentAllTools.Catalog(f), user: AgentReadRig.Everything());
        var (agent, key) = rig.RegisterApproved();
        rig.Grant(agent, 1, AgentAccessMode.ReadWrite, confirmEachWrite: false);
        rig.Approvals.Start();
        async Task<JsonObject> Call(string name, JsonObject arguments)
        {
            arguments["agent_key"] = key;
            var response = await rig.SendAsync(AgentRig.Post(AgentRig.ToolCall(1, name, arguments.ToJsonString())));
            return JsonNode.Parse(response.Body)!["result"]!["structuredContent"]!.AsObject();
        }

        Assert.Equal("ok", (string?)(await Call(tool, ReviewArguments(tool, f, 0)))["status"]);
        Assert.Equal(tool, Assert.Single(prompter.WritePrompts).ToolName);

        // Twenty unconfirmed writes of an ordinary tool: the review write above spent none of the budget, so all twenty
        // go through unasked.
        for (var i = 0; i < AgentWriteBudget.WritesWithoutConfirmation; i++)
            Assert.Equal("ok", (string?)(await Call("add_finding_note", f.ArgumentsFor("add_finding_note")))["status"]);
        Assert.Single(prompter.WritePrompts);

        // After them the review tool still asks — as it always does — and still spends nothing.
        Assert.Equal("ok", (string?)(await Call(tool, ReviewArguments(tool, f, 1)))["status"]);
        Assert.Equal(2, prompter.WritePrompts.Count);
        Assert.Equal(tool, prompter.WritePrompts[1].ToolName);
        Assert.Equal("ok", (string?)(await Call("add_finding_note", f.ArgumentsFor("add_finding_note")))["status"]);
        Assert.Equal(3, prompter.WritePrompts.Count); // the 21st ordinary write: the budget, and only it, now asks
    }

    [Fact]
    public void TestConfirmEachWriteIsTheDefaultOfAReadWriteGrantAndMeaninglessUnderARead()
    {
        var rig = new AgentRig();
        var (writer, _) = rig.RegisterApproved("Writer");
        var (reader, _) = rig.RegisterApproved("Reader");

        var request = rig.Leases.Request(writer, 1, AgentAccessMode.ReadWrite, "edit").Request!;
        rig.Leases.Decide(request.RequestId, AccessDecision.Grant(1, AgentAccessMode.ReadWrite));
        var readRequest = rig.Leases.Request(reader, 1, AgentAccessMode.Read, "read").Request!;
        rig.Leases.Decide(readRequest.RequestId, AccessDecision.Grant(1, AgentAccessMode.Read));

        Assert.True(AgentAccessChoices.DefaultConfirmEachWrite);
        Assert.True(rig.Leases.GetLease(writer.Id)!.ConfirmEachWrite);
        Assert.False(rig.Leases.GetLease(reader.Id)!.ConfirmEachWrite);
    }

    [Fact]
    public async Task TestTheLeaseTellsTheAgentWhetherEachWriteIsConfirmedAndWhichEditToolsItHas()
    {
        var (rig, _, _, _, key) = Confirming((_, _) => Task.FromResult(true));

        var response = await rig.SendAsync(AgentRig.Post(AgentRig.ToolCall(2, McpDispatcher.GetStatusTool,
            $"{{\"agent_key\":\"{key}\"}}")));
        var lease = JsonNode.Parse(response.Body)!["result"]!["structuredContent"]!["lease"]!;

        Assert.True((bool)lease["confirm_each_write"]!);
        Assert.Equal(new[] { "edit_item" }, lease["edit_tools"]!.AsArray().Select(n => (string)n!));
    }
    [Theory]
    [InlineData("update_assessment", false)]
    [InlineData("create_assessment_questions", true)]
    [InlineData("update_assessment_question", false)]
    [InlineData("arrange_assessment_questions", false)]
    [InlineData("delete_assessment_question", false)]
    [InlineData("add_assessment_options", true)]
    [InlineData("update_assessment_option", false)]
    [InlineData("delete_assessment_option", false)]
    public async Task TestEveryAssessmentStructureToolAsksUnderALeaseWithoutConfirmation(string tool, bool spendsBudget)
    {
        // M87 (S73 D3): a lease without confirm-each-write, no write made yet — every structure tool still asks; only the two
        // creating tools spend one write of the budget, so the ordinary write that asks comes one earlier after them.
        var f = new AgentEditFixtures();
        var prompter = new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) };
        var rig = new AgentRig(prompter: prompter, tools: AgentAllTools.Catalog(f), user: AgentReadRig.Everything());
        var (agent, key) = rig.RegisterApproved();
        rig.Grant(agent, 1, AgentAccessMode.ReadWrite, confirmEachWrite: false);
        rig.Approvals.Start();
        async Task<JsonObject> Call(string name, JsonObject arguments)
        {
            arguments["agent_key"] = key;
            var response = await rig.SendAsync(AgentRig.Post(AgentRig.ToolCall(1, name, arguments.ToJsonString())));
            return JsonNode.Parse(response.Body)!["result"]!["structuredContent"]!.AsObject();
        }

        Assert.Equal("ok", (string?)(await Call(tool, f.ArgumentsFor(tool)))["status"]);
        Assert.Equal(tool, Assert.Single(prompter.WritePrompts).ToolName);

        var unasked = AgentWriteBudget.WritesWithoutConfirmation - (spendsBudget ? 1 : 0);
        for (var i = 0; i < unasked; i++)
            Assert.Equal("ok", (string?)(await Call("add_finding_note", f.ArgumentsFor("add_finding_note")))["status"]);
        Assert.Single(prompter.WritePrompts);
        Assert.Equal("ok", (string?)(await Call("add_finding_note", f.ArgumentsFor("add_finding_note")))["status"]);
        Assert.Equal(2, prompter.WritePrompts.Count); // the budget, and only it, now asks
    }

    [Theory]
    [InlineData("answer_assessment_question", false)]
    [InlineData("create_assessment_run", true)]
    [InlineData("answer_assessment_questions", false)]
    [InlineData("attach_assessment_evidence", true)]
    [InlineData("submit_assessment_run", true)]
    public async Task TestEveryAssessmentRunToolAsksUnderALeaseWithoutConfirmation(string tool, bool spendsBudget)
    {
        // M88 (S74 D2, O3): a lease without confirm-each-write, no write made yet — every run tool still asks; only the run
        // creation spends one write of the budget, so the ordinary write that asks comes one earlier after it. Before T562
        // answer_assessment_question ran unasked under such a lease.
        var f = new AgentEditFixtures();
        var prompter = new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) };
        var rig = new AgentRig(prompter: prompter, tools: AgentAllTools.Catalog(f), user: AgentReadRig.Everything());
        var (agent, key) = rig.RegisterApproved();
        rig.Grant(agent, 1, AgentAccessMode.ReadWrite, confirmEachWrite: false);
        rig.Approvals.Start();
        async Task<JsonObject> Call(string name, JsonObject arguments)
        {
            arguments["agent_key"] = key;
            var response = await rig.SendAsync(AgentRig.Post(AgentRig.ToolCall(1, name, arguments.ToJsonString())));
            return JsonNode.Parse(response.Body)!["result"]!["structuredContent"]!.AsObject();
        }

        Assert.Equal("ok", (string?)(await Call(tool, f.ArgumentsFor(tool)))["status"]);
        Assert.Equal(tool, Assert.Single(prompter.WritePrompts).ToolName);

        var unasked = AgentWriteBudget.WritesWithoutConfirmation - (spendsBudget ? 1 : 0);
        for (var i = 0; i < unasked; i++)
            Assert.Equal("ok", (string?)(await Call("add_finding_note", f.ArgumentsFor("add_finding_note")))["status"]);
        Assert.Single(prompter.WritePrompts);
        Assert.Equal("ok", (string?)(await Call("add_finding_note", f.ArgumentsFor("add_finding_note")))["status"]);
        Assert.Equal(2, prompter.WritePrompts.Count); // the budget, and only it, now asks
    }
}
