using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Enums;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M77 (T499, S67): the gate tools. get_risk_flags reads and explains a risk's flags and Gate A; declare_risk_flag and
/// request_risk_review only ever raise — a declaration with a written reason, a review request — each confirmed on screen
/// with what NetRisk will do; and no tool reaches a route that withdraws a gate condition, re-derives the flags, records a decision or
/// clears a review request.
/// </summary>
public partial class AgentEditToolTest
{
    // ---- get_risk_flags ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestGetRiskFlagsExplainsEveryFlagGateAAndTheDecisionInForceAsUntrustedData()
    {
        var answer = await AgentReadRig.OverFixtures().CallAsync("get_risk_flags", new JsonObject { ["risk_id"] = 1 });

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("untrusted", (string?)answer.Structured["data_trust"]);
        var flags = answer.Data!["flags"]!.AsArray();
        Assert.Equal(Enumerable.Range(1, 12), flags.Select(f => (int)f!["code"]!));
        var three = flags[2]!;
        Assert.Equal((true, true, true, false, "kev"), ((bool)three["is_set"]!, (bool)three["declared"]!,
            (bool)three["gate_a_condition"]!, (bool)three["derived"]!, (string?)three["origin"]));
        Assert.StartsWith("Active attack seen " + AgentUntrustedData.RedactedVaultReference, (string?)three["declaration_note"]);
        var four = flags[3]!;
        Assert.Equal((true, false, true, false, "bia"), ((bool)four["is_set"]!, (bool)four["declared"]!, (bool)four["derived"]!,
            (bool)four["gate_a_condition"]!, (string?)four["origin"]));
        Assert.Equal("declared_only", (string?)flags[11]!["origin"]);
        Assert.True((bool)flags[11]!["gate_a_condition"]!);
        Assert.True((bool)answer.Data["gate_a"]!["holds"]!);
        Assert.Equal(new[] { 3 }, answer.Data["gate_a"]!["conditions"]!.AsArray().Select(c => (int)c!));
        Assert.Equal(("act_immediately", "gate_a"), ((string?)answer.Data["current_decision"]!["decision"],
            (string?)answer.Data["current_decision"]!["source"]));
        Assert.StartsWith(AgentItemVersion.Prefix, (string?)answer.Data["flags_version"]);
        // The decision's own text is never returned; an injection in a note stays inside the untrusted-data tag.
        Assert.DoesNotContain("Gate A condition reached", answer.Body);
        Assert.Equal(1, answer.Text.Split("</" + AgentUntrustedData.Tag).Length - 1);
    }

    // ---- declare_risk_flag ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestDeclareRiskFlagDeclaresWithTheReasonAndShowsWhatItAddsByName()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync("declare_risk_flag", f.ArgumentsFor("declare_risk_flag"));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal((1, RiskFlagCode.SystemicSinglePointOfFailure, "Payroll runs on one server with no failover."),
            Assert.Single(f.Declarations));
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("flag", null, "6 Systemic risk or single point of failure"), ("declared", "no", "yes"),
            ("reason", null, "Payroll runs on one server with no failover.")
        }, prompt.Changes.Select(c => (c.Field, c.Before, c.After)));
        Assert.Equal(AgentRiskFlagTools.FlagSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(f.FlagsVersion(), (string?)answer.Data!["version"]); // the new flags_version
        Assert.DoesNotContain("no failover", answer.Body);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(12)]
    public async Task TestDeclaringAGateAConditionShowsTheOnsetNetRiskRecordsAndItsConsequences(int code)
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync("declare_risk_flag", With(f.ArgumentsFor("declare_risk_flag"), "flag", code));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Contains(("gate_a", "does not hold", "holds"), prompt.Changes.Select(c => (c.Field, c.Before, c.After)));
        Assert.Contains(("review_requested", "no", "yes"), prompt.Changes.Select(c => (c.Field, c.Before, c.After)));
        Assert.EndsWith("(Gate A condition)", prompt.Changes[0].After);
        Assert.Equal(AgentRiskFlagTools.GateAFlagSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal((RiskFlagCode)code, Assert.Single(f.Declarations).Code);
    }

    [Fact]
    public async Task TestDeclaringAGateAConditionWhileGateAAlreadyHoldsShowsNoOnset()
    {
        var f = new AgentEditFixtures { GateAHolds = true };
        var (rig, _, prompter) = Approved(f);

        await rig.CallAsync("declare_risk_flag", With(f.ArgumentsFor("declare_risk_flag"), "flag", 3));

        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.DoesNotContain(prompt.Changes, c => c.Field is "gate_a" or "review_requested");
        Assert.Equal(AgentRiskFlagTools.GateAFlagSideEffectsKey, prompt.SideEffectsKey);
    }

    [Fact]
    public async Task TestDeclareRiskFlagRefusesAFlagAlreadyDeclaredWithoutADialog()
    {
        var (rig, f, prompter) = Approved();
        f.FlagsState(1);
        f.FlagRows[1].Single(r => r.Code == RiskFlagCode.SystemicSinglePointOfFailure).Declared = true;

        var answer = await rig.CallAsync("declare_risk_flag", f.ArgumentsFor("declare_risk_flag"));

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        Assert.Contains("withdrawing it first", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestDeclareRiskFlagRefusesAStaleFlagsVersionAtPrepareAndAtTheWrite()
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor("declare_risk_flag");
        f.FlagRows[1].Single(r => r.Code == RiskFlagCode.EmergingRapidGrowth).Declared = true; // someone declared flag 9
        var stale = await rig.CallAsync("declare_risk_flag", arguments);
        Assert.Equal(AgentToolErrors.Stale, stale.Status);
        Assert.Contains("get_risk_flags", (string?)stale.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);

        // The risk's own version is not the flags_version: one cannot stand in for the other.
        var wrongToken = await rig.CallAsync("declare_risk_flag",
            With(f.ArgumentsFor("declare_risk_flag"), "flags_version", f.RiskVersion(f.Risk)));
        Assert.Equal(AgentToolErrors.Stale, wrongToken.Status);

        // The nightly pass raising a derived flag, or reverting one, while the dialog was open moves the version too:
        // stopped at the write either way.
        foreach (var raised in new[] { true, false })
        {
            var g = new AgentEditFixtures();
            g.FlagsState(1);
            var derived = g.FlagRows[1].Single(r => r.Code == RiskFlagCode.KnownExploitation);
            derived.Derived = !raised; // reverting: the flag was derived when the agent read it
            var late = new ScriptedPrompter
            {
                OnWrite = (_, _) =>
                {
                    derived.Derived = raised;
                    return Task.FromResult(true);
                }
            };
            var answer = await AgentReadRig.OverAllFixtures(edits: g, prompter: late).CallAsync("declare_risk_flag");
            Assert.Single(late.WritePrompts);
            Assert.Equal(AgentToolErrors.Stale, answer.Status);
            AssertNothingWritten(g);
        }
        AssertNothingWritten(f);
    }

    public static TheoryData<string, JsonNode?> FlagRefusals() => new()
    {
        { "flag", 0 }, { "flag", 13 }, { "flag", "3" }, { "flag", null }, { "reason", "too short" }, { "reason", null },
        { "reason", new string('a', AgentRiskFlagTools.ReasonMaxLength + 1) },
        { "reason", string.Join("\n", Enumerable.Repeat("a line of text", AgentEditLimits.MaxLines + 1)) },
        { "reason", "Attack \u202Eseen now" }, { "flags_version", "anything" }, { "flags_version", null }
    };

    [Theory]
    [MemberData(nameof(FlagRefusals))]
    public async Task TestDeclareRiskFlagRefusesABadFlagReasonOrVersionWithoutADialog(string argument, JsonNode? value)
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync("declare_risk_flag", With(f.ArgumentsFor("declare_risk_flag"), argument, value?.DeepClone()));

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- request_risk_review -------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestRequestRiskReviewFlagsTheRiskOnceAndLeavesARequestAlreadyWaitingAlone()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync("request_risk_review", f.ArgumentsFor("request_risk_review"));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal((1, "A new phishing campaign targets payroll staff."), Assert.Single(f.ReviewRequests));
        Assert.Equal(new (string, string?, string?)[]
        {
            ("review_requested", "no", "yes"), ("reason", null, "A new phishing campaign targets payroll staff.")
        }, Assert.Single(prompter.WritePrompts).Changes.Select(c => (c.Field, c.Before, c.After)));
        Assert.Equal(f.RiskVersion(f.Risk), (string?)answer.Data!["version"]);

        // Now waiting: asking again changes nothing, asks nobody and writes nothing (the first reason is kept).
        var again = await rig.CallAsync("request_risk_review", f.ArgumentsFor("request_risk_review"));
        Assert.Equal("unchanged", (string?)again.Data!["outcome"]);
        Assert.Single(prompter.WritePrompts);
        Assert.Single(f.ReviewRequests);
    }

    [Fact]
    public async Task TestRequestRiskReviewRefusesAStaleVersionAndAShortReason()
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor("request_risk_review");
        f.Risk.Notes = "Changed by someone else";

        var stale = await rig.CallAsync("request_risk_review", arguments);
        var shortReason = await rig.CallAsync("request_risk_review", With(f.ArgumentsFor("request_risk_review"), "reason", "review"));

        Assert.Equal(AgentToolErrors.Stale, stale.Status);
        Assert.Equal(AgentToolErrors.Invalid, shortReason.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- the guardrails that hold for every gate tool --------------------------------------------------------------------

    [Theory]
    [InlineData("declare_risk_flag", "withdraw")]
    [InlineData("declare_risk_flag", "declared")]
    [InlineData("declare_risk_flag", "gate_a")]
    [InlineData("declare_risk_flag", "acknowledge")]
    [InlineData("declare_risk_flag", "decision")]
    [InlineData("request_risk_review", "review_requested")]
    [InlineData("request_risk_review", "clear")]
    [InlineData("retract_risk_flag", "gate_a")]
    [InlineData("retract_risk_flag", "acknowledge")]
    [InlineData("retract_risk_flag", "decision")]
    public async Task TestTheGateToolsRefuseAnyUndeclaredArgumentWithoutEchoingIt(string tool, string name)
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(tool, With(f.ArgumentsFor(tool), name, false));

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        Assert.DoesNotContain(name, (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestNoEditToolEverReachesARouteThatLowersOrSettlesAGate()
    {
        // Every edit tool run once with its arguments, approved on screen: the flags service sees only reads and the one
        // declaration declare_risk_flag makes; the review service only the request. No re-derivation (which can revert a
        // derived flag), no decision, no clearing of a review request — by any tool. M108 (T663): the withdrawal route is
        // retract_risk_flag's alone, once, and only for a flag no gate rests on: every other code is refused before anything is
        // read (TestRetractRiskFlagNeverTakesBackAGateConditionOrTheSensitiveDataFlag runs each).
        var lowering = new[] { nameof(IRiskFlagsService.RefreshAsync), nameof(IRiskFlagsService.RecordDecisionAsync) };
        foreach (var tool in new AgentEditFixtures().Catalog().Select(t => t.Name))
        {
            var f = new AgentEditFixtures();
            var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: Approving());
            var answer = await rig.CallAsync(tool, f.ArgumentsFor(tool));
            Assert.False(answer.IsError, tool + ": " + answer.Body);

            var flagCalls = f.RiskFlags.ReceivedCalls().Select(c => c.GetMethodInfo().Name).ToList();
            Assert.DoesNotContain(flagCalls, n => lowering.Contains(n));
            Assert.Equal(tool == "retract_risk_flag" ? 1 : 0, flagCalls.Count(n => n == nameof(IRiskFlagsService.WithdrawAsync)));
            Assert.All(f.Withdrawals, w =>
            {
                Assert.Contains(w.Code, AgentRiskFlagTools.RetractableFlags);
                Assert.False(Model.RiskFlags.RiskFlagCatalogue.Find(w.Code)!.NonDiscretionary, tool);
            });
            Assert.Equal(tool == "declare_risk_flag" ? 1 : 0, flagCalls.Count(n => n == nameof(IRiskFlagsService.DeclareAsync)));
            // Reads are allowed (delete_risk counts tasks, acceptances and decisions; cancel_mitigation_task reads the
            // task); the only governance writes are the review request and the task cancellation, each by its own tool.
            var governanceWrites = f.Governance.ReceivedCalls().Select(c => c.GetMethodInfo().Name)
                .Where(n => !n.StartsWith("Get", StringComparison.Ordinal)).ToList();
            Assert.All(governanceWrites, n => Assert.Contains(n, new[]
            {
                nameof(IRiskGovernanceService.RequestReviewAsync), nameof(IRiskGovernanceService.UpdateTaskAsync)
            }));
            Assert.Equal(tool == "request_risk_review" ? 1 : 0,
                governanceWrites.Count(n => n == nameof(IRiskGovernanceService.RequestReviewAsync)));
            Assert.Equal(tool == "cancel_mitigation_task" ? 1 : 0,
                governanceWrites.Count(n => n == nameof(IRiskGovernanceService.UpdateTaskAsync)));
            // M103 (S80 D5, O5): a committee's vote is an approval and its decisions are the product owner's to allow; the
            // archive's review is a sign-off (D9). No tool calls any of them.
            Assert.DoesNotContain(f.Register.DecisionCycle.ReceivedCalls().Select(c => c.GetMethodInfo().Name), n => n is
                nameof(IDecisionCycleService.VoteAsync) or nameof(IDecisionCycleService.OpenCommitteeDecisionAsync)
                or nameof(IDecisionCycleService.WithdrawCommitteeDecisionAsync) or nameof(IDecisionCycleService.ReviewArchiveAsync));
        }
    }

    [Theory]
    [InlineData("declare_risk_flag")]
    [InlineData("retract_risk_flag")]
    [InlineData("request_risk_review")]
    public async Task TestEachGateWriteRunsInsideTheAgentsHeaderScopeAndTheThirdLineIsForbidden(string tool)
    {
        var (rig, f, _) = Approved();
        var answer = await rig.CallAsync(tool, f.ArgumentsFor(tool));
        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(rig.Agent.Id, Assert.Single(f.WriteScopes).Agent);

        var g = new AgentEditFixtures();
        var auditor = AgentRig.DefaultUser(AgentReadRig.AllCatalogKeys()
            .Append(Model.DecisionCycle.ThirdLineAssurance.PermissionKey).ToArray());
        var prompter = Approving();
        var refused = await AgentReadRig.OverAllFixtures(user: auditor, edits: g, prompter: prompter).CallAsync(tool, g.ArgumentsFor(tool));
        Assert.Equal("forbidden", refused.Status);
        Assert.Empty(prompter.WritePrompts);
        Assert.Empty(g.RiskFlags.ReceivedCalls());
        AssertNothingWritten(g);
    }

    [Theory]
    [InlineData("Localization.resx")]
    [InlineData("Localization.en-US.resx")]
    [InlineData("Localization.pt-BR.resx")]
    public void TestEverySideEffectKeyOfTheGateToolsResolvesIn(string file)
    {
        // A key that resolves nowhere renders as its own name: a dialog that would not say what a Gate A declaration blocks.
        var values = System.Xml.Linq.XDocument.Load(GUIClient.Tests.Resources.EntityConfigurationSchema.ResourcePath(file)).Root!
            .Elements("data").ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");

        foreach (var key in AgentRiskFlagTools.SideEffectKeys)
            Assert.False(string.IsNullOrWhiteSpace(values.GetValueOrDefault(key)), $"{file} does not declare {key}");
    }
}
