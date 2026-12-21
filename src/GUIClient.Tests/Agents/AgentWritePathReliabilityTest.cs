using System;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using GUIClient.Agents;
using JetBrains.Annotations;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// T670: what an agent is told about a write must match what happened. A write that landed is answered as landed even
/// when the connection stops or the client hangs up meanwhile; a pending approval belongs to the call that made it and
/// goes when that call ends or is abandoned; a dialog that does not close cannot stall the approval queue; and every
/// refusal names its own cause — the queue switched off, a dialog never shown, a lease ended early or replaced.
/// Dialogs, clock, user and API are stand-ins; the item and agent names are invented.
/// </summary>
[TestSubject(typeof(McpDispatcher))]
public class AgentWritePathReliabilityTest
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    /// <summary>A one-field edit whose preparation and write each wait where the test says.</summary>
    private sealed class GatedEditTool : IAgentEditTool
    {
        private TaskCompletionSource? _holdNextPrepare;

        public string Name => "edit_item";
        public string Description => "Stub gated edit";
        public bool RequiresEdit => true;
        public AgentToolPermission Permission { get; } = AgentToolPermission.AnyOf(StubTool.StubPermission);
        public Type ResultType => typeof(AgentEditResult);
        public int Prepared;
        public int Applied;

        /// <summary>Signalled when a preparation starts.</summary>
        public TaskCompletionSource PrepareStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Signalled when the write's first step has landed.</summary>
        public TaskCompletionSource Landed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>
        /// When set, the write waits here after its first step landed, observing the token it was given — as a tool's
        /// read-back does (<c>TryReadBackAsync</c>).
        /// </summary>
        public TaskCompletionSource? HoldAfterLanding { get; set; }

        /// <summary>Holds the next preparation only, ignoring the call's cancellation — a REST read with no token.</summary>
        public TaskCompletionSource HoldNextPrepare()
        {
            var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _holdNextPrepare = hold;
            return hold;
        }

        public JsonObject InputSchema() => new()
        {
            ["type"] = "object",
            ["properties"] = new JsonObject { ["risk_id"] = new JsonObject { ["type"] = "integer" } }
        };

        public Task<JsonObject> InvokeAsync(AgentToolCall call, JsonObject arguments, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("edit tools never run through InvokeAsync");

        public async Task<AgentEditPlan> PrepareAsync(AgentToolCall call, JsonObject arguments,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Prepared);
            var hold = Interlocked.Exchange(ref _holdNextPrepare, null);
            PrepareStarted.TrySetResult();
            if (hold is not null) await hold.Task;
            return new AgentEditPlan(new AgentItemRef(AgentItemKinds.Risk, 1), "Risk one",
                new[] { new AgentFieldChange("notes", "old text", "new text") }, "updated",
                async token =>
                {
                    Interlocked.Increment(ref Applied);
                    Landed.TrySetResult();
                    if (HoldAfterLanding is { } after) await after.Task.WaitAsync(token);
                    return "rev-0000000000000002";
                }, "rev-0000000000000001");
        }
    }

    /// <summary>A prompter whose first write dialog ignores its token (it never closes when withdrawn); later ones approve.</summary>
    private sealed class StickyPrompter : IAgentApprovalPrompter
    {
        private int _writes;

        public TaskCompletionSource<bool> Stale { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int WritesShown => Volatile.Read(ref _writes);

        public Task<bool> ConfirmRegistrationAsync(RegistrationPrompt prompt, CancellationToken cancellationToken) =>
            Task.FromResult(false);

        public Task<AccessDecision> ConfirmAccessAsync(AccessPrompt prompt, CancellationToken cancellationToken) =>
            Task.FromResult(AccessDecision.Deny);

        public Task<bool> ConfirmWriteAsync(WritePrompt prompt, CancellationToken cancellationToken) =>
            Interlocked.Increment(ref _writes) == 1 ? Stale.Task : Task.FromResult(true);
    }

    private static (AgentRig Rig, GatedEditTool Tool, AgentRegistration Agent, string Key) Leased(
        IAgentApprovalPrompter? prompter = null, bool confirmEachWrite = true, TimeSpan? wait = null)
    {
        var tool = new GatedEditTool();
        var rig = new AgentRig(prompter: prompter ?? new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) },
            tools: new IAgentTool[] { tool }, writeConfirmationWait: wait);
        var (agent, key) = rig.RegisterApproved("Agent Alpha");
        rig.Grant(agent, 3, AgentAccessMode.ReadWrite, confirmEachWrite: confirmEachWrite);
        rig.Approvals.Start();
        return (rig, tool, agent, key);
    }

    private static byte[] EditRequest(string key, int id = 4) =>
        Encoding.UTF8.GetBytes(AgentRig.Post(AgentRig.ToolCall(id, "edit_item", $"{{\"risk_id\":1,\"agent_key\":\"{key}\"}}")));

    private static async Task<JsonObject> EditAsync(AgentRig rig, string key)
    {
        var response = await rig.SendAsync(Encoding.UTF8.GetString(EditRequest(key)));
        return JsonNode.Parse(response.Body)!["result"]!["structuredContent"]!.AsObject();
    }

    private static JsonObject Structured(DuplexStream connection) =>
        JsonNode.Parse(RawResponse.Parse(Encoding.UTF8.GetString(connection.Output.ToArray())).Body)!
            ["result"]!["structuredContent"]!.AsObject();

    // ---- a write that landed is answered as landed -----------------------------------------------------------------

    /// <summary>
    /// The symptom "not running, and yet it was written": the connection was switched off (the server stopping) after the
    /// user approved and the write landed. The endpoint used to drop the call and close the socket with no answer, which the
    /// bridge reads as "NetRisk is not running".
    /// </summary>
    [Fact]
    public async Task TestAWriteThatLandedIsAnsweredAsWrittenWhenTheConnectionStopsMeanwhile()
    {
        var (rig, tool, _, key) = Leased();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tool.HoldAfterLanding = release;
        using var serverStop = new CancellationTokenSource();
        var connection = new DuplexStream(EditRequest(key));

        var handling = rig.Endpoint.HandleConnectionAsync(connection, IPAddress.Loopback, serverStop.Token);
        await tool.Landed.Task.WaitAsync(Patience);
        serverStop.Cancel();
        release.SetResult();
        await handling.WaitAsync(Patience);

        Assert.Equal(1, tool.Applied);
        Assert.Equal("ok", (string?)Structured(connection)["status"]);
        Assert.Contains(rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolEdited);
    }

    /// <summary>
    /// The client hung up after the write's first step landed: the write still runs to its end and is recorded as a write
    /// (audit, activity panel, the screens' change notice) — before, the call was cancelled half-way and nothing recorded it.
    /// </summary>
    [Fact]
    public async Task TestAWriteThatLandedBeforeTheClientHungUpIsStillRecordedAsWritten()
    {
        var (rig, tool, _, key) = Leased();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tool.HoldAfterLanding = release;
        var connection = new DuplexStream(EditRequest(key));

        var handling = rig.Endpoint.HandleConnectionAsync(connection, IPAddress.Loopback, CancellationToken.None);
        await tool.Landed.Task.WaitAsync(Patience);
        connection.CloseFromClient();
        await Task.Delay(200); // the endpoint notices the hang-up and cancels the call
        release.SetResult();
        await handling.WaitAsync(Patience);

        Assert.Equal(1, tool.Applied);
        Assert.Contains(rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolEdited && e.Detail.StartsWith("edit_item"));
        Assert.NotNull(rig.Presence.ChangedSince(new AgentItemRef(AgentItemKinds.Risk, 1), DateTimeOffset.MinValue));
        Assert.Equal("ok", rig.Activity.Entries().Single().Result);
    }

    /// <summary>A call stopped by the connection switching off before it wrote anything is answered, never dropped silently.</summary>
    [Fact]
    public async Task TestACallStoppedBeforeItWroteIsAnsweredAsStoppedWithNothingWritten()
    {
        var (rig, tool, _, key) = Leased();
        var hold = tool.HoldNextPrepare();
        using var serverStop = new CancellationTokenSource();
        var connection = new DuplexStream(EditRequest(key));

        var handling = rig.Endpoint.HandleConnectionAsync(connection, IPAddress.Loopback, serverStop.Token);
        await tool.PrepareStarted.Task.WaitAsync(Patience);
        serverStop.Cancel();
        hold.SetResult();
        await handling.WaitAsync(Patience);

        var answer = Structured(connection);
        Assert.Equal("connection_stopped", (string?)answer["status"]);
        Assert.Contains("Nothing was written", (string?)answer["message"]);
        Assert.Equal(0, tool.Applied);
    }

    // ---- a pending approval belongs to the call that made it -----------------------------------------------------

    /// <summary>
    /// The symptom "busy stuck for minutes": a call abandoned while its preparation was still reading kept the agent's
    /// one approval slot until that read returned. It is freed when the call is abandoned — and the abandoned call, when its
    /// read finally returns, neither asks the user nor frees the slot another call holds by then.
    /// </summary>
    [Fact]
    public async Task TestAnAbandonedWriteFreesTheAgentsApprovalSlotAtOnce()
    {
        var dialog = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondShown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var prompter = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                secondShown.TrySetResult();
                return dialog.Task;
            }
        };
        var (rig, tool, _, key) = Leased(prompter);
        var stuckRead = tool.HoldNextPrepare();
        var abandonedConnection = new DuplexStream(EditRequest(key, id: 1));

        var abandoned = rig.Endpoint.HandleConnectionAsync(abandonedConnection, IPAddress.Loopback, CancellationToken.None);
        await tool.PrepareStarted.Task.WaitAsync(Patience);
        abandonedConnection.CloseFromClient();
        await Task.Delay(200); // the endpoint notices the hang-up

        var second = EditAsync(rig, key);                         // not "busy": the abandoned call holds nothing now
        await secondShown.Task.WaitAsync(Patience);
        stuckRead.SetResult();                                    // the abandoned call's read returns at last
        await abandoned.WaitAsync(Patience);
        var third = await EditAsync(rig, key).WaitAsync(Patience); // the second still waits for the user: this one is busy
        dialog.SetResult(true);

        Assert.Equal("ok", (string?)(await second.WaitAsync(Patience))["status"]);
        Assert.Equal("busy", (string?)third["status"]);
        Assert.Single(prompter.WritePrompts);                     // the abandoned call never reached the user
        Assert.Equal(0, abandonedConnection.Output.Length);       // and answered nobody
        Assert.Equal(1, tool.Applied);
    }

    /// <summary>
    /// The symptom "not_confirmed without the dialog ever being seen": a write dialog that did not close when its call
    /// stopped waiting held the one-at-a-time queue, so every later approval waited behind it until it timed out unseen.
    /// The queue moves on after a short grace, and an Approve clicked on the stale dialog still writes nothing.
    /// </summary>
    [Fact]
    public async Task TestADialogThatDoesNotCloseWhenWithdrawnNoLongerStallsTheApprovalQueue()
    {
        var prompter = new StickyPrompter();
        var (rig, tool, _, key) = Leased(prompter, wait: TimeSpan.FromSeconds(3));

        var first = await EditAsync(rig, key).WaitAsync(Patience);   // shown, never answered, never closed
        var second = await EditAsync(rig, key).WaitAsync(Patience);  // must still reach the user
        prompter.Stale.SetResult(true);                              // the user clicks Approve on the stale dialog
        await Task.Delay(200);

        Assert.Equal(AgentToolErrors.NotConfirmed, (string?)first["status"]);
        Assert.Equal("ok", (string?)second["status"]);
        Assert.Equal(2, prompter.WritesShown);
        Assert.Equal(1, tool.Applied);                               // only the second: the stale approval wrote nothing
        Assert.Single(rig.Audit.Events, e => e.Kind == AgentAuditKind.WriteConfirmed);
    }

    // ---- every refusal names its own cause -----------------------------------------------------------------------

    /// <summary>A write that times out queued behind another approval says its dialog was never shown, not that the user ignored it.</summary>
    [Fact]
    public async Task TestAWriteThatTimedOutBehindAnotherApprovalSaysItsDialogWasNotShown()
    {
        var accessOnScreen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var prompter = new ScriptedPrompter
        {
            OnAccess = async _ =>
            {
                accessOnScreen.TrySetResult();
                await Task.Delay(Timeout.Infinite);
                return AccessDecision.Deny;
            },
            OnWrite = (_, _) => Task.FromResult(true)
        };
        var (rig, tool, _, key) = Leased(prompter, wait: TimeSpan.FromMilliseconds(300));
        var (other, _) = rig.RegisterApproved("Agent Beta");
        rig.Approvals.EnqueueAccess(rig.Leases.Request(other, 1, AgentAccessMode.Read, "Read the register").Request!.RequestId);
        await accessOnScreen.Task.WaitAsync(Patience);

        var answer = await EditAsync(rig, key).WaitAsync(Patience);

        Assert.Equal(AgentToolErrors.NotConfirmed, (string?)answer["status"]);
        Assert.Contains("could not be shown", (string?)answer["message"]);
        Assert.Empty(prompter.WritePrompts);
        Assert.Equal(0, tool.Applied);
    }

    /// <summary>The connection switched off while the dialog was open: that is not the user declining.</summary>
    [Fact]
    public async Task TestSwitchingTheConnectionOffWhileADialogIsOpenIsNotReportedAsADecline()
    {
        var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var prompter = new ScriptedPrompter
        {
            OnWrite = async (_, token) =>
            {
                shown.TrySetResult();
                await Task.Delay(Timeout.Infinite, token);
                return true;
            }
        };
        var (rig, tool, _, key) = Leased(prompter);

        var call = EditAsync(rig, key);
        await shown.Task.WaitAsync(Patience);
        await rig.Approvals.StopAsync();
        var answer = await call.WaitAsync(Patience);

        Assert.Equal(AgentToolErrors.NotConfirmed, (string?)answer["status"]);
        Assert.Contains("switched off", (string?)answer["message"]);
        Assert.DoesNotContain("declined", (string?)answer["message"]);
        Assert.Equal(0, tool.Applied);
    }

    /// <summary>A dialog that failed to open is not the user declining either.</summary>
    [Fact]
    public async Task TestADialogThatFailedToOpenIsNotReportedAsADecline()
    {
        var prompter = new ScriptedPrompter { OnWrite = (_, _) => throw new InvalidOperationException("no window") };
        var (rig, tool, _, key) = Leased(prompter);

        var answer = await EditAsync(rig, key).WaitAsync(Patience);

        Assert.Equal(AgentToolErrors.NotConfirmed, (string?)answer["status"]);
        Assert.Contains("could not show", (string?)answer["message"]);
        Assert.Equal(0, tool.Applied);
    }

    /// <summary>
    /// The symptom "access_expired a few minutes after a 30-minute grant": the lease clock is right (the next test), but a
    /// lease ended for any other reason was reported as if it had expired. Each cause now says what it was.
    /// </summary>
    [Theory]
    [InlineData(LeaseEndReason.EndedByUser, "The user ended")]
    [InlineData(LeaseEndReason.ServerStopped, "switched off")]
    [InlineData(LeaseEndReason.Logout, "signed out")]
    [InlineData(LeaseEndReason.Lock, "signed out")]
    public async Task TestALeaseEndedEarlyNamesWhyInsteadOfSayingItExpired(LeaseEndReason reason, string cause)
    {
        var (rig, tool, agent, key) = Leased(confirmEachWrite: false);
        rig.Leases.End(agent.Id, reason);

        var answer = await EditAsync(rig, key);

        Assert.Equal("access_expired", (string?)answer["status"]);
        Assert.Contains(cause, (string?)answer["message"]);
        Assert.DoesNotContain("expired", (string?)answer["message"]);
        Assert.Contains("request_access with mode read_write", (string?)answer["message"]);
        Assert.Equal(0, tool.Prepared);
    }

    /// <summary>Hypothesis (d) checked: a 30-minute lease runs to its last second and then says it expired.</summary>
    [Fact]
    public async Task TestALeaseLastsTheTimeItWasGrantedForAndThenSaysItExpired()
    {
        var (rig, tool, _, key) = Leased(confirmEachWrite: false);

        rig.Time.Advance(TimeSpan.FromMinutes(30) - TimeSpan.FromSeconds(1));
        var lastSecond = await EditAsync(rig, key);
        rig.Time.Advance(TimeSpan.FromSeconds(1));
        var after = await EditAsync(rig, key);

        Assert.Equal("ok", (string?)lastSecond["status"]);
        Assert.Equal("access_expired", (string?)after["status"]);
        Assert.Contains("expired", (string?)after["message"]);
        Assert.Equal(1, tool.Applied);
    }

    /// <summary>A lease replaced while a call ran is not "no lease is active": a newer one is.</summary>
    [Fact]
    public async Task TestALeaseReplacedWhileACallRanSaysSo()
    {
        var read = new StubTool("read_item", requiresEdit: false);
        var rig = new AgentRig(tools: new IAgentTool[] { read });
        var (agent, key) = rig.RegisterApproved("Agent Alpha");
        rig.Grant(agent, 1, AgentAccessMode.Read);
        read.OnInvoke = _ =>
        {
            rig.Grant(agent, 1, AgentAccessMode.Read); // the user grants a new request meanwhile
            return new JsonObject { ["status"] = "ok", ["tool"] = "read_item" };
        };

        var response = await rig.SendAsync(AgentRig.Post(AgentRig.ToolCall(2, "read_item", $"{{\"id\":1,\"agent_key\":\"{key}\"}}")));
        var answer = JsonNode.Parse(response.Body)!["result"]!["structuredContent"]!.AsObject();

        Assert.Equal("access_expired", (string?)answer["status"]);
        Assert.Contains("replaced", (string?)answer["message"]);
        Assert.DoesNotContain("No access lease is active", (string?)answer["message"]);
    }
}
