using System;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Enums;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using GUIClient.Agents.ReadTools;
using Model.DataCatalogue;
using Model.Exceptions;
using Model.ThirdParties;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M105 (T653, S80 D1, D2, D4): the legal requirement tools. A code is one requirement's; a requirement something cites is
/// changed only with a box and never deleted, the counts of what cites it told before the user is asked; and the counterparty
/// of a contract is read, classified and named before the user is asked. What they share with the other registers is in
/// <c>AgentEditToolTest.Registers.cs</c>.
/// </summary>
public partial class AgentEditToolTest
{
    private const string CreateRequirement = AgentLegalRequirementTools.CreateToolName;
    private const string UpdateRequirement = AgentLegalRequirementTools.UpdateToolName;
    private const string DeleteRequirement = AgentLegalRequirementTools.DeleteToolName;

    private static JsonObject RequirementUpdate(AgentEditFixtures f, int id, params (string Name, JsonNode? Value)[] fields)
    {
        var arguments = new JsonObject { ["requirement_id"] = id, ["version"] = f.Register.RequirementVersion(id) };
        foreach (var (name, value) in fields) arguments[name] = value;
        return arguments;
    }

    // ---- create_legal_requirement -------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestCreateRequirementShowsItsWholeRecordAndNamesTheCounterparty()
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(CreateRequirement);
        foreach (var (name, value) in new (string, JsonNode)[]
                 {
                     ("code", "CON-9"), ("title", "Mail hosting contract"), ("kind", "contract"), ("description", "Hosting of the mailboxes"),
                     ("reference", "Clause 11"), ("third_party_id", 2)
                 }) arguments[name] = value;

        var answer = await rig.CallAsync(CreateRequirement, arguments);

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.True(prompt.NewItem);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("code", null, "CON-9"), ("title", null, "Mail hosting contract"), ("kind", null, "contract"),
            ("description", null, "Hosting of the mailboxes"), ("reference", null, "Clause 11"), ("third_party", null, "Supplier B")
        }, Rows(prompt));
        Assert.Equal(AgentLegalRequirementTools.CreateSideEffectsKey, prompt.SideEffectsKey);
        var created = f.Register.Requirements.Single(r => r.Code == "CON-9");
        Assert.Equal((LegalRequirementKind.Contract, 2), (created.Kind, created.ThirdPartyId!.Value));
        Assert.Equal(("created", AgentItemKinds.LegalRequirement, created.Id, f.Register.RequirementVersion(created.Id)),
            ((string?)answer.Data!["outcome"], (string?)answer.Data!["item_type"], (int)answer.Data!["item_id"]!, (string?)answer.Data!["version"]));
    }

    [Fact]
    public async Task TestCreateRequirementWithACodeInUseAnswersTheExistingOneAndWritesOnce()
    {
        var (rig, f, prompter) = Approved();

        var first = await rig.CallAsync(CreateRequirement, f.ArgumentsFor(CreateRequirement));
        var again = await rig.CallAsync(CreateRequirement, With(f.ArgumentsFor(CreateRequirement), "code", "  req-9 "));

        Assert.False(again.IsError, again.Body);
        Assert.Equal(("already_exists", (int)first.Data!["item_id"]!, (string?)first.Data!["version"]),
            ((string?)again.Data!["outcome"], (int)again.Data!["item_id"]!, (string?)again.Data!["version"]));
        Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[] { "CREATE requirement" }, f.Register.Writes);
    }

    [Theory]
    [InlineData("code", "null", AgentToolErrors.Invalid)]
    [InlineData("title", "null", AgentToolErrors.Invalid)]
    [InlineData("kind", "null", AgentToolErrors.Invalid)]
    [InlineData("kind", "\"decree\"", AgentToolErrors.Invalid)]
    [InlineData("code", "\"Two\\nlines\"", AgentToolErrors.Invalid)]
    [InlineData("title", "\"Two\\nlines\"", AgentToolErrors.Invalid)]
    [InlineData("reference", "\"Two\\nlines\"", AgentToolErrors.Invalid)]
    [InlineData("description", "\"token vault:v1:3:c2VjcmV0LWlk\"", AgentToolErrors.Invalid)]
    [InlineData("third_party_id", "1", AgentToolErrors.Invalid)]          // a law has no counterparty
    [InlineData("risk_id", "1", AgentToolErrors.Invalid)]                 // a risk cites it in the section
    [InlineData("contract with nobody known", "99", AgentToolErrors.NotFound)]
    public async Task TestCreateRequirementRefusesAnIncompleteOrUnknownRecord(string argument, string value, string status)
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(CreateRequirement);
        if (argument.StartsWith("contract ", StringComparison.Ordinal)) (arguments["kind"], arguments["third_party_id"]) = ("contract", 99);
        else if (value == "null") arguments.Remove(argument);
        else arguments[argument] = JsonNode.Parse(value);

        var answer = await rig.CallAsync(CreateRequirement, arguments);

        Assert.Equal(status, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestACounterpartyThisUserMayNotReadIsRefusedByTheServer()
    {
        // data_catalogue_manage alone does not open GET /ThirdParties/{id}: the call is refused, and a law still goes through.
        var (rig, f, prompter) = Approved();
        f.Register.ThirdParties.GetThirdPartyAsync(Arg.Any<int>()).Returns(_ => Task.FromException<ThirdPartyDto>(
            new InvalidHttpRequestException("server text about Supplier B", "/x", "GET") { StatusCode = HttpStatusCode.Forbidden }));

        var refused = await rig.CallAsync(CreateRequirement, With(With(f.ArgumentsFor(CreateRequirement), "kind", "contract"), "third_party_id", 2));

        Assert.Equal(AgentToolErrors.Refused, refused.Status);
        Assert.DoesNotContain("Supplier B", refused.Body, StringComparison.Ordinal);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
        var law = await rig.CallAsync(CreateRequirement, f.ArgumentsFor(CreateRequirement));
        Assert.False(law.IsError, law.Body);
    }

    [Theory]
    [InlineData(CreateRequirement)]
    [InlineData(UpdateRequirement)]
    public async Task TestACounterpartyRenamedWhileTheDialogWasOpenIsNotTheOneTheUserSaw(string tool)
    {
        var (rig, f, prompter) = Approved();
        prompter.OnWrite = (_, _) =>
        {
            f.Register.PartyOf(2).Name = "Supplier Z";
            return Task.FromResult(true);
        };

        var answer = await rig.CallAsync(tool, With(With(f.ArgumentsFor(tool), "kind", "contract"), "third_party_id", 2));

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        Assert.Contains("get_third_party", (string?)answer.Structured["message"]);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- update_legal_requirement -------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestUpdateRequirementSendsTheWholeRecordAndAsksBecauseItIsCited()
    {
        var (rig, f, prompter) = Approved();
        var before = f.Register.RequirementOf(1);
        var expected = new LegalRequirementRequest
        {
            Code = before.Code, Title = "Keep the payroll six years", Kind = before.Kind, Description = before.Description, Reference = "Article 14"
        };

        var answer = await rig.CallAsync(UpdateRequirement, RequirementUpdate(f, 1, ("title", "Keep the payroll six years"), ("reference", "Article 14")));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("title", "Keep the payroll", "Keep the payroll six years"), ("reference", "Article 12", "Article 14")
        }, Rows(prompt));
        Assert.Equal(AgentLegalRequirementTools.UpdateSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(new[] { AgentLegalRequirementTools.AckCitedKey }, prompt.Acknowledgements);
        // The description carries a vault reference no agent is shown: it goes back as it was.
        Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(Assert.IsType<LegalRequirementRequest>(f.Register.LastRequest)));
        Assert.Equal(new[] { "title", "reference" }, answer.Data!["changed_fields"]!.AsArray().Select(n => (string?)n));
    }

    [Fact]
    public async Task TestUpdatingARequirementNothingCitesAsksNoBoxAndCanNameAnotherCounterparty()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(UpdateRequirement, RequirementUpdate(f, 2, ("third_party_id", 2)));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[] { ("third_party", "Supplier A", "Supplier B") }, Rows(prompt));
        Assert.Empty(prompt.Acknowledgements ?? Array.Empty<string>());
        Assert.Equal(2, f.Register.RequirementOf(2).ThirdPartyId);
    }

    [Fact]
    public async Task TestUpdateRequirementRefusesNothingToChangeAStaleVersionAnUnknownOneATakenCodeAndAHiddenCounterparty()
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(UpdateRequirement);

        var nothing = await rig.CallAsync(UpdateRequirement, RequirementUpdate(f, 1));
        var stale = await rig.CallAsync(UpdateRequirement, With(arguments, "version", "rev-0000000000000000"));
        var unknown = await rig.CallAsync(UpdateRequirement, With(arguments, "requirement_id", 99));
        var taken = await rig.CallAsync(UpdateRequirement, RequirementUpdate(f, 1, ("code", "con-7")));
        // No tool takes a counterparty away, so a contract that names one stays a contract; and only a contract gets one.
        var unkind = await rig.CallAsync(UpdateRequirement, RequirementUpdate(f, 2, ("kind", "law")));
        var lawful = await rig.CallAsync(UpdateRequirement, RequirementUpdate(f, 1, ("third_party_id", 2)));
        // The server says there is a counterparty this user may not see, and not which: saving the record would erase it.
        (f.Register.RequirementOf(2).ThirdPartyHidden, f.Register.RequirementOf(2).ThirdPartyId) = (true, null);
        var hidden = await rig.CallAsync(UpdateRequirement, RequirementUpdate(f, 2, ("reference", "Clause 10")));

        Assert.Equal((AgentToolErrors.Invalid, AgentToolErrors.Stale, AgentToolErrors.NotFound, AgentToolErrors.RefusedByRule),
            (nothing.Status, stale.Status, unknown.Status, taken.Status));
        Assert.Equal((AgentToolErrors.Invalid, AgentToolErrors.Invalid, AgentToolErrors.RefusedByRule), (unkind.Status, lawful.Status, hidden.Status));
        Assert.Contains("may not see", (string?)hidden.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestARequirementsOwnCodeIsNotTakenAndTheRecordAsItIsWritesNothing()
    {
        var (rig, f, prompter) = Approved();

        var same = await rig.CallAsync(UpdateRequirement, RequirementUpdate(f, 1, ("code", "REQ-1"), ("kind", "regulation")));
        Assert.Equal("unchanged", (string?)same.Data!["outcome"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);

        var recased = await rig.CallAsync(UpdateRequirement, RequirementUpdate(f, 1, ("code", "req-1")));
        Assert.False(recased.IsError, recased.Body);
        Assert.Equal(new (string, string?, string?)[] { ("code", "REQ-1", "req-1") }, Rows(Assert.Single(prompter.WritePrompts)));
    }

    [Theory]
    [InlineData("cited")]
    [InlineData("hidden")]
    public async Task TestARequirementCitedOnlySinceTheDialogOpenedIsNotChanged(string what)
    {
        // Neither is in the requirement's version, and the user was asked no box for what cites it.
        var (rig, f, prompter) = Approved();
        prompter.OnWrite = (_, _) =>
        {
            if (what == "cited") f.Register.RequirementOf(2).PurposeCount = 1;
            else f.Register.RequirementOf(2).ThirdPartyHidden = true;
            return Task.FromResult(true);
        };

        var answer = await rig.CallAsync(UpdateRequirement, RequirementUpdate(f, 2, ("reference", "Clause 10")));

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- delete_legal_requirement (S80 D1) ----------------------------------------------------------------------------------

    [Fact]
    public async Task TestDeleteRequirementShowsTheWholeRecordAndAsksThePermanenceBox()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(DeleteRequirement, f.ArgumentsFor(DeleteRequirement));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Contains("CON-7", prompt.ItemLabel);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("title", "Payroll hosting contract", null), ("kind", "contract", null), ("reference", "Clause 9", null),
            ("third_party", "Supplier A", null), ("risks_citing_it", "0", "0"), ("purposes_citing_it", "0", "0"),
            ("retention_rules_citing_it", "0", "0")
        }, Rows(prompt));
        Assert.Equal(new[] { AgentLegalRequirementTools.AckDeletePermanentKey }, prompt.Acknowledgements);
        Assert.Equal(AgentLegalRequirementTools.DeleteSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal("deleted", (string?)answer.Data!["outcome"]);
        Assert.Equal(1, Assert.Single(f.Register.Requirements).Id);
        Assert.Equal(2, f.Register.Parties.Count); // the counterparty stays
        Assert.Contains(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolDeleted);
    }

    [Theory]
    [InlineData(2, 0, 0, "2 risk(s), 0 purpose(s) and 0 retention rule(s)")]
    [InlineData(0, 3, 0, "0 risk(s), 3 purpose(s) and 0 retention rule(s)")]
    [InlineData(0, 0, 1, "0 risk(s), 0 purpose(s) and 1 retention rule(s)")]
    public async Task TestARequirementInUseIsNotDeletedAndTheRefusalCountsWhatCitesIt(int risks, int purposes, int retentions, string counted)
    {
        var (rig, f, prompter) = Approved();
        var row = f.Register.RequirementOf(2);
        (row.RiskLinkCount, row.PurposeCount, row.RetentionCount) = (risks, purposes, retentions);

        var answer = await rig.CallAsync(DeleteRequirement, With(f.ArgumentsFor(DeleteRequirement), "expected_dependant_count", risks + purposes + retentions));

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Contains(counted, (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestDeleteRequirementRefusesAWrongOrMissingCountAStaleVersionAnUnknownOneAndAHiddenCounterparty()
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(DeleteRequirement);
        var none = f.ArgumentsFor(DeleteRequirement);
        none.Remove("expected_dependant_count");

        var count = await rig.CallAsync(DeleteRequirement, With(arguments, "expected_dependant_count", 1));
        var uncounted = await rig.CallAsync(DeleteRequirement, none);
        var stale = await rig.CallAsync(DeleteRequirement, With(arguments, "version", "rev-0000000000000000"));
        var unknown = await rig.CallAsync(DeleteRequirement, With(arguments, "requirement_id", 99));
        (f.Register.RequirementOf(2).ThirdPartyHidden, f.Register.RequirementOf(2).ThirdPartyId) = (true, null);
        var hidden = await rig.CallAsync(DeleteRequirement, f.ArgumentsFor(DeleteRequirement));

        Assert.Equal((AgentToolErrors.Stale, AgentToolErrors.Invalid, AgentToolErrors.Stale, AgentToolErrors.NotFound, AgentToolErrors.RefusedByRule),
            (count.Status, uncounted.Status, stale.Status, unknown.Status, hidden.Status));
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestACitationOnlyTheServerKnowsRefusesTheRequirementsDeletionInFixedWords()
    {
        // The risks are counted only as far as this user sees them; the server counts them all.
        var (rig, f, _) = Approved();
        f.Register.Refusal = new InvalidHttpRequestException("server text about risk 77", "/x", "DELETE") { StatusCode = HttpStatusCode.Conflict };

        var answer = await rig.CallAsync(DeleteRequirement, f.ArgumentsFor(DeleteRequirement));

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Contains("something not counted here cites it", (string?)answer.Structured["message"]);
        Assert.DoesNotContain("77", answer.Body, StringComparison.Ordinal);
        Assert.Equal(2, f.Register.Requirements.Count);
    }
}
