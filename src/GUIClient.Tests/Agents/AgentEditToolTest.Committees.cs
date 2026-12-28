using System;
using System.Linq;
using System.Net;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DAL.Enums;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using GUIClient.Agents.ReadTools;
using Model.DecisionCycle;
using Model.Exceptions;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M103 (T647, T648, S80 D4, D5, D8, O5): the committee tools. A retirement keeps the record and is refused while a decision is
/// open, which it would withdraw; a member change names the decisions the person may, or may no longer, vote on; and no tool
/// votes, opens or withdraws a decision, nor reads a vote out. What they share with the other registers (a declined dialog, a
/// refusal, a lost answer, the version, the data classes) is in <c>AgentEditToolTest.Registers.cs</c>, and who may run them in
/// <c>AgentToolsNeverEscalateTest</c>.
/// </summary>
public partial class AgentEditToolTest
{
    private const string CreateCommittee = AgentCommitteeTools.CreateToolName;
    private const string UpdateCommittee = AgentCommitteeTools.UpdateToolName;
    private const string RetireCommittee = AgentCommitteeTools.RetireToolName;
    private const string AddMember = AgentCommitteeTools.AddMemberToolName;
    private const string RemoveMember = AgentCommitteeTools.RemoveMemberToolName;

    // ---- create_committee (T647) ------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestCreateCommitteeShowsItsWholeDefinitionAndStartsWithNoMember()
    {
        var (rig, f, prompter) = Approved();
        var arguments = With(With(f.ArgumentsFor(CreateCommittee), "mandate", "Accepts supplier risks."), "entity_id", 1);

        var answer = await rig.CallAsync(CreateCommittee, arguments);

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.True(prompt.NewItem);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("name", null, "Supplier risk committee"), ("mandate", null, "Accepts supplier risks."), ("required_approvals", null, "3"),
            ("entity", null, "Payroll (#1)")
        }, Rows(prompt));
        Assert.Equal(AgentCommitteeTools.CreateSideEffectsKey, prompt.SideEffectsKey);
        var created = f.Register.Committees.Single(c => c.Name == "Supplier risk committee");
        Assert.Equal((1, 3, 0), (created.EntityId!.Value, created.RequiredApprovals, created.Members.Count));
        Assert.Equal(("created", created.Id, f.Register.CommitteeVersion(created.Id)),
            ((string?)answer.Data!["outcome"], (int)answer.Data!["item_id"]!, (string?)answer.Data!["version"]));
    }

    [Fact]
    public async Task TestCreateCommitteeTwiceAnswersTheExistingOneAndWritesOnce()
    {
        var (rig, f, prompter) = Approved();

        var first = await rig.CallAsync(CreateCommittee, f.ArgumentsFor(CreateCommittee));
        var again = await rig.CallAsync(CreateCommittee, With(f.ArgumentsFor(CreateCommittee), "name", "  supplier RISK committee "));

        Assert.False(again.IsError, again.Body);
        Assert.Equal("already_exists", (string?)again.Data!["outcome"]);
        Assert.Equal((int)first.Data!["item_id"]!, (int)again.Data!["item_id"]!);
        Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[] { "CREATE committee" }, f.Register.Writes);

        f.Register.Committees[^1].RetiredAt = AgentRegisterFake.Day(28); // a retired one is history: the name is free again
        Assert.Equal("created", (string?)(await rig.CallAsync(CreateCommittee, f.ArgumentsFor(CreateCommittee))).Data!["outcome"]);
    }

    [Theory]
    [InlineData("name", "null", AgentToolErrors.Invalid)]
    [InlineData("required_approvals", "null", AgentToolErrors.Invalid)]
    [InlineData("name", "\"Two\\nlines\"", AgentToolErrors.Invalid)]
    [InlineData("required_approvals", "1", AgentToolErrors.Invalid)]  // one approval would be an individual's
    [InlineData("required_approvals", "51", AgentToolErrors.Invalid)]
    [InlineData("required_approvals", "\"3\"", AgentToolErrors.Invalid)]
    [InlineData("entity_id", "99", AgentToolErrors.NotFound)]
    [InlineData("mandate", "\"token vault:v1:3:c2VjcmV0LWlk\"", AgentToolErrors.Invalid)]
    [InlineData("member_ids", "[4]", AgentToolErrors.Invalid)]        // no member comes with the creation
    public async Task TestCreateCommitteeRefusesAnIncompleteOrUnknownDefinition(string argument, string value, string status)
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(CreateCommittee);
        if (value == "null") arguments.Remove(argument);
        else arguments[argument] = JsonNode.Parse(value);

        var answer = await rig.CallAsync(CreateCommittee, arguments);

        Assert.Equal(status, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestACommitteeTheServerFilesUnderAWithheldEntityReturnsNoIdOrVersion()
    {
        // RiskCommittee is IEntityScoped: a user with a single entity claim gets it filed there, here the clinic (withheld).
        var world = new ClassifiedWorld();
        var arguments = world.EditArguments(CreateCommittee, excluded: false);
        arguments.Remove("entity_id");
        world.Register.FileNewItemsUnder = 20;

        var answer = await world.Rig(Approving()).CallAsync(CreateCommittee, arguments);

        Assert.False(answer.IsError, answer.Body); // it exists: never "nothing was written"
        Assert.Equal(McpDispatcher.CreatedWithheld, answer.Status);
        Assert.Null(answer.Structured["item_id"]);
        Assert.Null(answer.Structured["version"]);
        Assert.Single(world.RegisterWrites);
    }

    // ---- update_committee (T647) ------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestUpdateCommitteeSendsTheWholeDefinitionAndChangesOnlyWhatWasSent()
    {
        var (rig, f, prompter) = Approved();
        var mandate = f.Register.CommitteeOf(1).Mandate;
        var arguments = With(With(f.ArgumentsFor(UpdateCommittee), "name", "Payroll committee"), "entity_id", 1);
        arguments.Remove("mandate");

        var answer = await rig.CallAsync(UpdateCommittee, arguments);

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[] { ("name", "Payroll risk committee", (string?)"Payroll committee"), ("entity", (string?)null, "Payroll (#1)") }, Rows(prompt));
        Assert.Empty(prompt.Acknowledgements ?? Array.Empty<string>());
        var sent = Assert.IsType<RiskCommitteeRequest>(f.Register.LastRequest);
        Assert.Equal(("Payroll committee", mandate, 2, 1), (sent.Name, sent.Mandate, sent.RequiredApprovals!.Value, sent.EntityId!.Value));
        Assert.Equal(new[] { "name", "entity" }, answer.Data!["changed_fields"]!.AsArray().Select(n => (string?)n));
        Assert.Single(f.Register.CommitteeOf(1).Members); // who sits on it is another tool's
    }

    [Theory]
    [InlineData(5, true)]
    [InlineData(8, false)] // more approvals: tighter
    public async Task TestAskingForFewerApprovalsAsksTheUserToTickThatItDoes(int approvals, bool fewer)
    {
        var (rig, f, prompter) = Approved();
        f.Register.CommitteeOf(1).RequiredApprovals = 7;
        var arguments = With(f.ArgumentsFor(UpdateCommittee), "required_approvals", approvals);
        arguments.Remove("mandate");

        var answer = await rig.CallAsync(UpdateCommittee, arguments);

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[] { ("required_approvals", (string?)"7", (string?)approvals.ToString()) }, Rows(prompt));
        Assert.Equal(fewer ? new[] { AgentCommitteeTools.AckFewerApprovalsKey } : Array.Empty<string>(),
            prompt.Acknowledgements ?? Array.Empty<string>());
    }

    [Fact]
    public async Task TestUpdateCommitteeRefusesNothingToChangeAStaleVersionAnUnknownAndARetiredOne()
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(UpdateCommittee);

        var nothing = await rig.CallAsync(UpdateCommittee, new JsonObject { ["committee_id"] = 1, ["version"] = f.Register.CommitteeVersion() });
        var stale = await rig.CallAsync(UpdateCommittee, With(arguments, "version", "rev-0000000000000000"));
        var unknown = await rig.CallAsync(UpdateCommittee, With(arguments, "committee_id", 99));
        f.Register.CommitteeOf(1).RetiredAt = AgentRegisterFake.Day(28);
        var retired = await rig.CallAsync(UpdateCommittee, With(arguments, "version", f.Register.CommitteeVersion()));

        Assert.Equal((AgentToolErrors.Invalid, AgentToolErrors.Stale, AgentToolErrors.NotFound, AgentToolErrors.RefusedByRule),
            (nothing.Status, stale.Status, unknown.Status, retired.Status));
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestUpdatingACommitteeAsItIsWritesNothingAndAsksNobody()
    {
        var (rig, f, prompter) = Approved();
        var arguments = With(f.ArgumentsFor(UpdateCommittee), "required_approvals", 2);
        arguments.Remove("mandate");

        var answer = await rig.CallAsync(UpdateCommittee, arguments);

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("unchanged", (string?)answer.Data!["outcome"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestACommitteeIsNotMovedToAWithheldEntity()
    {
        var world = new ClassifiedWorld();
        var prompter = Approving();
        var arguments = With(world.EditArguments(UpdateCommittee, excluded: false), "entity_id", 20);

        var answer = await world.Rig(prompter).CallAsync(UpdateCommittee, arguments);

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        Assert.Empty(world.RegisterWrites);
    }

    // ---- retire_committee (T647, S80 D8) ------------------------------------------------------------------------------------

    [Fact]
    public async Task TestRetireCommitteeNamesItsMembersAndKeepsTheRecord()
    {
        var (rig, f, prompter) = Approved();
        f.Register.CommitteeOf(1).Mandate = "Constituted by the board";
        f.Register.CommitteeOf(1).Members.Insert(0, new RiskCommitteeMemberDto { UserId = 5, Name = "Bruno Reis", AddedAt = AgentRegisterFake.Day(2) });
        f.Register.OpenDecision(7, 1);
        f.Register.Decisions[0].Status = RiskCommitteeDecisionStatus.Approved; // settled: nothing to withdraw

        var answer = await rig.CallAsync(RetireCommittee, With(f.ArgumentsFor(RetireCommittee), "expected_dependant_count", 2));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("mandate", "Constituted by the board", null), ("required_approvals", "2", null), ("voting_members", "2", "0"),
            ("member #4", "Ana Lima", null), ("member #5", "Bruno Reis", null)
        }, Rows(prompt));
        Assert.Equal(new[] { AgentCommitteeTools.AckRetirePermanentKey, AgentCommitteeTools.AckRetireMembersKey }, prompt.Acknowledgements);
        Assert.Equal("retired", (string?)answer.Data!["outcome"]);
        var committee = f.Register.CommitteeOf(1); // kept, with its members and decisions: nothing is deleted
        Assert.NotNull(committee.RetiredAt);
        Assert.Equal((2, RiskCommitteeDecisionStatus.Approved), (committee.Members.Count, Assert.Single(f.Register.Decisions).Status));
        // Audited as the change it is, never as a deletion.
        Assert.Contains(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolEdited && e.Detail.StartsWith(RetireCommittee, StringComparison.Ordinal));
        Assert.DoesNotContain(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolDeleted);
    }

    [Fact]
    public async Task TestRetireCommitteeAsksOnlyThePermanenceBoxWhenNobodySitsOnIt()
    {
        var (rig, f, prompter) = Approved();
        f.Register.CommitteeOf(1).Members.Clear();

        var answer = await rig.CallAsync(RetireCommittee, With(f.ArgumentsFor(RetireCommittee), "expected_dependant_count", 0));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[] { AgentCommitteeTools.AckRetirePermanentKey }, prompt.Acknowledgements);
        Assert.Contains(("voting_members", "0", "0"), Rows(prompt));
    }

    [Fact]
    public async Task TestRetireCommitteeRefusesAWrongCountAStaleVersionAnUnknownAndARetiredOne()
    {
        var (rig, f, prompter) = Approved();

        var count = await rig.CallAsync(RetireCommittee, With(f.ArgumentsFor(RetireCommittee), "expected_dependant_count", 0));
        var none = f.ArgumentsFor(RetireCommittee);
        none.Remove("expected_dependant_count");
        var uncounted = await rig.CallAsync(RetireCommittee, none);
        var stale = await rig.CallAsync(RetireCommittee, With(f.ArgumentsFor(RetireCommittee), "version", "rev-0000000000000000"));
        var unknown = await rig.CallAsync(RetireCommittee, With(f.ArgumentsFor(RetireCommittee), "committee_id", 99));
        f.Register.CommitteeOf(1).RetiredAt = AgentRegisterFake.Day(28);
        var retired = await rig.CallAsync(RetireCommittee, f.ArgumentsFor(RetireCommittee));

        Assert.Equal((AgentToolErrors.Stale, AgentToolErrors.Invalid, AgentToolErrors.Stale, AgentToolErrors.NotFound, AgentToolErrors.Invalid),
            (count.Status, uncounted.Status, stale.Status, unknown.Status, retired.Status));
        Assert.Contains("already retired", (string?)retired.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestACommitteeWithAnOpenDecisionIsNotRetiredByATool()
    {
        // The server withdraws every open decision of a committee it retires, and a withdrawal is held for the product owner (O5).
        var (rig, f, prompter) = Approved();
        f.Register.OpenDecision(7, 1);
        f.Register.OpenDecision(9, 2);
        f.Register.OpenDecision(11, 2, committeeId: 2); // another committee's is no reason

        var answer = await rig.CallAsync(RetireCommittee, f.ArgumentsFor(RetireCommittee));

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        var message = (string?)answer.Structured["message"];
        Assert.Contains("(#7, #9)", message);
        Assert.Contains("stays with the user", message);
        Assert.DoesNotContain("Ransomware on payroll", answer.Body, StringComparison.Ordinal); // ids to the agent (S80 D3)
        Assert.Empty(prompter.WritePrompts); // refused before the user is asked, not left to a box
        AssertNothingWritten(f);
        Assert.All(f.Register.Decisions, d => Assert.Equal(RiskCommitteeDecisionStatus.Open, d.Status));
    }

    [Fact]
    public async Task TestAnOpenDecisionOnAWithheldRiskWithholdsTheCommitteesWrites()
    {
        // T362: the decision names withheld risk 2, so its committee is neither retired nor given or denied a voter, and the
        // refusal does not say why. A risk the register does not list cannot be classified: the same answer.
        foreach (var risk in new[] { 2, 77 })
            foreach (var tool in new[] { RetireCommittee, AddMember, RemoveMember })
            {
                var world = new ClassifiedWorld();
                var prompter = Approving();
                var arguments = world.EditArguments(tool, excluded: false);
                world.Register.OpenDecision(7, risk);

                var answer = await world.Rig(prompter).CallAsync(tool, arguments);

                Assert.Equal((tool, AgentToolErrors.Withheld), (tool, answer.Status));
                Assert.DoesNotContain("#7", answer.Body, StringComparison.Ordinal);
                Assert.Empty(prompter.WritePrompts);
                Assert.Empty(world.RegisterWrites);
            }
    }

    // ---- add_committee_member (T648) ----------------------------------------------------------------------------------------

    [Fact]
    public async Task TestAddMemberNamesThePersonInTheDialogAndAnswersIds()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(AddMember, f.ArgumentsFor(AddMember));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[] { ("added member #5", null, "Bruno Reis"), ("voting_members", "1", "2") }, Rows(prompt));
        Assert.Empty(prompt.Acknowledgements ?? Array.Empty<string>()); // nothing is being decided: no vote follows at once
        Assert.Equal(new[] { "ADD committee 1 member 5" }, f.Register.Writes);
        Assert.Equal((AgentCommitteeTools.Added, 1, 5, 2, f.Register.CommitteeVersion()),
            ((string?)answer.Data!["outcome"], (int)answer.Data!["committee_id"]!, (int)answer.Data!["user_id"]!,
                (int)answer.Data!["member_count"]!, (string?)answer.Data!["version"]));
        Assert.Equal(new[] { "added member #5", "voting_members" }, rig.Rig.Presence.Unacknowledged(new AgentItemRef(AgentItemKinds.RiskCommittee, 1))!.Fields);
    }

    [Fact]
    public async Task TestAddingAMemberTwiceIsWrittenOnce()
    {
        var (rig, f, prompter) = Approved();

        await rig.CallAsync(AddMember, f.ArgumentsFor(AddMember));
        var again = await rig.CallAsync(AddMember, f.ArgumentsFor(AddMember)); // the version read again

        Assert.False(again.IsError, again.Body);
        Assert.Equal((AgentCommitteeTools.AlreadyMember, 2), ((string?)again.Data!["outcome"], (int)again.Data!["member_count"]!));
        Assert.Single(prompter.WritePrompts);
        Assert.Single(f.Register.Writes);
    }

    [Theory]
    [InlineData("add_committee_member")]
    [InlineData("remove_committee_member")]
    public async Task TestAMemberChangeWhileTheCommitteeDecidesNamesTheDecisionsAndAsksForThem(string tool)
    {
        // The server reads who may vote from the members at the time of the vote, so the change reaches the decisions open now.
        var (rig, f, prompter) = Approved();
        f.Register.OpenDecision(7, 1);
        f.Register.OpenDecision(9, 2);
        f.Register.Decisions[1].Status = RiskCommitteeDecisionStatus.Rejected; // closed: nothing to vote on

        var answer = await rig.CallAsync(tool, f.ArgumentsFor(tool));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(("open decision #7", null, "“Ransomware on payroll” (#1)"), Rows(prompt)[^1]);
        Assert.Equal(3, prompt.Changes.Count);
        Assert.Equal(tool == AddMember
            ? new[] { AgentCommitteeTools.AckOpenDecisionsKey }
            : new[] { AgentCommitteeTools.AckRemoveMemberKey, AgentCommitteeTools.AckOpenDecisionsKey }, prompt.Acknowledgements);
        // The decision and the vote already cast are as they were, and neither the vote nor its comment leaves NetRisk (D5).
        var decision = f.Register.Decisions[0];
        Assert.Equal((RiskCommitteeDecisionStatus.Open, 1, 1), (decision.Status, decision.Approvals, decision.Votes.Count));
        Assert.DoesNotContain(AgentRegisterFake.VoteComment, answer.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(prompt.Changes, c => (c.Before + c.After).Contains(AgentRegisterFake.VoteComment, StringComparison.Ordinal));
        Assert.DoesNotContain("open decision", answer.Body, StringComparison.Ordinal); // it is not a change
    }

    [Theory]
    [InlineData("add_committee_member", "user_id", "99", AgentToolErrors.NotFound)]    // not on list_risk_assignees
    [InlineData("add_committee_member", "committee_id", "99", AgentToolErrors.NotFound)]
    [InlineData("add_committee_member", "version", "\"rev-0000000000000000\"", AgentToolErrors.Stale)]
    [InlineData("add_committee_member", "version", "null", AgentToolErrors.Invalid)]
    [InlineData("add_committee_member", "retired", "true", AgentToolErrors.RefusedByRule)]
    [InlineData("remove_committee_member", "user_id", "5", AgentToolErrors.Invalid)]   // does not sit on it
    [InlineData("remove_committee_member", "committee_id", "99", AgentToolErrors.NotFound)]
    [InlineData("remove_committee_member", "version", "\"rev-0000000000000000\"", AgentToolErrors.Stale)]
    [InlineData("remove_committee_member", "retired", "true", AgentToolErrors.RefusedByRule)]
    public async Task TestAMemberChangeRefusesWhomOrWhatItCannotChange(string tool, string argument, string value, string status)
    {
        var (rig, f, prompter) = Approved();
        if (argument == "retired") f.Register.CommitteeOf(1).RetiredAt = AgentRegisterFake.Day(28);
        var arguments = f.ArgumentsFor(tool);
        if (value == "null") arguments.Remove(argument);
        else if (argument != "retired") arguments[argument] = JsonNode.Parse(value);

        var answer = await rig.CallAsync(tool, arguments);

        Assert.Equal(status, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, AgentToolErrors.Invalid)]                   // a disabled account
    [InlineData(HttpStatusCode.UnprocessableEntity, AgentToolErrors.RefusedByRule)]    // the third line
    [InlineData(HttpStatusCode.Forbidden, AgentToolErrors.Refused)]                    // no longer an administrator
    public async Task TestAPersonTheServerWillNotSeatIsRefusedWithoutItsOwnWords(HttpStatusCode code, string status)
    {
        var (rig, f, _) = Approved();
        f.Register.Refusal = new InvalidHttpRequestException("server text about Bruno Reis", "/x", "PUT") { StatusCode = code };

        var answer = await rig.CallAsync(AddMember, f.ArgumentsFor(AddMember));

        Assert.Equal(status, answer.Status);
        Assert.DoesNotContain("Bruno Reis", answer.Body, StringComparison.Ordinal);
        Assert.Empty(f.Register.Writes);
        Assert.Single(f.WriteScopes); // sent once
    }

    [Fact]
    public async Task TestAPersonsNameCannotForgeARowOfTheDialog()
    {
        var (rig, f, prompter) = Approved();
        f.Assignees[1].Name = "Bruno Reis\nvoting_members: 1 -> 1";

        var answer = await rig.CallAsync(AddMember, f.ArgumentsFor(AddMember));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("Bruno Reis voting_members: 1 -> 1", Assert.Single(prompter.WritePrompts).Changes[0].After); // one line
    }

    // ---- remove_committee_member (T648) -------------------------------------------------------------------------------------

    [Fact]
    public async Task TestRemoveMemberAlwaysAsksItsBoxAndTheSeatCanBeGivenBack()
    {
        var (rig, f, prompter) = Approved();

        var removed = await rig.CallAsync(RemoveMember, f.ArgumentsFor(RemoveMember));
        var given = await rig.CallAsync(AddMember, With(f.ArgumentsFor(AddMember), "user_id", 4));

        Assert.False(removed.IsError, removed.Body);
        Assert.False(given.IsError, given.Body);
        var prompt = prompter.WritePrompts[0];
        Assert.Equal(new (string, string?, string?)[] { ("removed member #4", "Ana Lima", null), ("voting_members", "1", "0") }, Rows(prompt));
        Assert.Equal(new[] { AgentCommitteeTools.AckRemoveMemberKey }, prompt.Acknowledgements);
        Assert.Equal((AgentCommitteeTools.Removed, 4, 0), ((string?)removed.Data!["outcome"], (int)removed.Data!["user_id"]!, (int)removed.Data!["member_count"]!));
        Assert.Equal(new[] { "REMOVE committee 1 member 4", "ADD committee 1 member 4" }, f.Register.Writes);
        // An association, never a declared deletion (S80 D1): audited as an edit.
        Assert.DoesNotContain(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolDeleted);
    }

    [Fact]
    public async Task TestARemovalThatLandedIsReportedEvenWhenTheCommitteeCannotBeReadBack()
    {
        var (rig, f, prompter) = Approved();
        var reads = 0;
        prompter.OnWrite = (_, _) =>
        {
            // The read after the approval answers; the one after the write does not.
            f.Register.DecisionCycle.GetCommitteeAsync(1).Returns(_ => ++reads == 1
                ? Task.FromResult(f.Register.CommitteeOf(1))
                : Task.FromException<RiskCommitteeDto>(new System.Net.Http.HttpRequestException("connection reset")));
            return Task.FromResult(true);
        };

        var answer = await rig.CallAsync(RemoveMember, f.ArgumentsFor(RemoveMember));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(AgentCommitteeTools.Removed, (string?)answer.Data!["outcome"]);
        Assert.Null(answer.Data!["member_count"]);
        Assert.Null(answer.Data!["version"]);
        Assert.Single(f.Register.Writes);
    }

    // ---- never a vote (S80 D5), never a decision (O5) -------------------------------------------------------------------------

    [Fact]
    public async Task TestNoCommitteeToolVotesOrOpensOrWithdrawsADecision()
    {
        foreach (var tool in new[] { CreateCommittee, UpdateCommittee, RetireCommittee, AddMember, RemoveMember })
        {
            var (rig, f, prompter) = Approved();
            f.Register.OpenDecision(7, 1);
            // A committee with an open decision is not retired: this one is settled, with its vote.
            var status = tool == RetireCommittee ? RiskCommitteeDecisionStatus.Approved : RiskCommitteeDecisionStatus.Open;
            f.Register.Decisions[0].Status = status;

            var answer = await rig.CallAsync(tool, f.ArgumentsFor(tool));
            var read = await rig.CallAsync("get_committee", new JsonObject { ["committee_id"] = 1 });

            Assert.False(answer.IsError, tool + ": " + answer.Body);
            Assert.False(read.IsError, read.Body);
            // The vote and its comment reach neither the agent, by the write or the read, nor the dialog.
            Assert.Single(f.Register.Decisions[0].Votes);
            Assert.DoesNotContain(AgentRegisterFake.VoteComment, answer.Body + read.Body, StringComparison.Ordinal);
            Assert.DoesNotContain(Assert.Single(prompter.WritePrompts).Changes,
                c => (c.Before + c.After).Contains(AgentRegisterFake.VoteComment, StringComparison.Ordinal));
            await f.Register.DecisionCycle.DidNotReceive().VoteAsync(Arg.Any<int>(), Arg.Any<RiskCommitteeVoteRequest>());
            await f.Register.DecisionCycle.DidNotReceive().OpenCommitteeDecisionAsync(Arg.Any<int>(), Arg.Any<RiskCommitteeDecisionRequest>());
            await f.Register.DecisionCycle.DidNotReceive().WithdrawCommitteeDecisionAsync(Arg.Any<int>(), Arg.Any<RiskCommitteeWithdrawRequest>());
            Assert.Equal(status, Assert.Single(f.Register.Decisions).Status);
        }
    }

    [Theory]
    [InlineData("vote")]
    [InlineData("choice")]
    [InlineData("decision_id")]
    [InlineData("withdraw_open_decisions")]
    public async Task TestACommitteeToolRefusesAnArgumentThatWouldCarryAVoteOrADecision(string argument)
    {
        foreach (var tool in new[] { CreateCommittee, UpdateCommittee, RetireCommittee, AddMember, RemoveMember })
        {
            var (rig, f, prompter) = Approved();

            var answer = await rig.CallAsync(tool, With(f.ArgumentsFor(tool), argument, 1));

            Assert.Equal((tool, AgentToolErrors.Invalid), (tool, answer.Status));
            Assert.Empty(prompter.WritePrompts);
            AssertNothingWritten(f);
        }
    }
}
