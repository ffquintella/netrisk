using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Enums;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using GUIClient.Agents.ReadTools;
using Model.Exceptions;
using Model.ThirdParties;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M104 (T649–T651, S80 D1, D2, D4, O5): the third-party tools. A third party in use is not deleted, and each of its links,
/// assessments and bills of materials is listed by id before the user is asked; an update carries through what the agent did not
/// send, the tax id no tool shows included; and no tool touches an assessment, a bill of materials or a declaration. What they
/// share with the other registers (a declined dialog, a refusal, a lost answer, the version, the data classes) is in
/// <c>AgentEditToolTest.Registers.cs</c>, and who may run them in <c>AgentToolsNeverEscalateTest</c>.
/// </summary>
public partial class AgentEditToolTest
{
    private const string CreateParty = AgentThirdPartyTools.CreateToolName;
    private const string UpdateParty = AgentThirdPartyTools.UpdateToolName;
    private const string DeleteParty = AgentThirdPartyTools.DeleteToolName;
    private const string LinkParty = AgentThirdPartyTools.LinkToolName;
    private const string UnlinkParty = AgentThirdPartyTools.UnlinkToolName;
    private static readonly string[] PartyTools = { CreateParty, UpdateParty, DeleteParty, LinkParty, UnlinkParty };

    private static JsonObject PartyUpdate(AgentEditFixtures f, params (string Name, JsonNode? Value)[] fields)
    {
        var arguments = new JsonObject { ["third_party_id"] = 1, ["version"] = f.Register.ThirdPartyVersion() };
        foreach (var (name, value) in fields) arguments[name] = value;
        return arguments;
    }

    // ---- create_third_party (T649) ----------------------------------------------------------------------------------------

    [Fact]
    public async Task TestCreateThirdPartyShowsItsWholeRecordAndStartsWithNoLink()
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(CreateParty);
        foreach (var (name, value) in new (string, JsonNode)[]
                 {
                     ("legal_name", "Supplier C Ltd"), ("description", "Hosts the mail"), ("website", "https://supplier-c.example.com"),
                     ("status", "active"), ("entity_id", 1), ("owner_id", 5), ("is_cloud_provider", true), ("processes_personal_data", false),
                     ("contract_reference", "Contract C"), ("contract_start", "2026-01-01"), ("contract_end", "2027-01-01"),
                     ("sla_availability_percent", 99.95), ("contracted_rto_minutes", 60), ("contracted_rpo_minutes", 0),
                     ("vulnerability_fix_days", 30), ("right_to_audit", true), ("audit_clause_reference", "Clause 9"),
                     ("exit_plan", "Move the mailboxes"), ("exit_plan_reviewed_at", "2026-01-02"), ("exit_plan_tested_at", "2026-01-03"),
                     ("data_portability", "Standard mailbox export")
                 }) arguments[name] = value;

        var answer = await rig.CallAsync(CreateParty, arguments);

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.True(prompt.NewItem);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("name", null, "Supplier C"), ("legal_name", null, "Supplier C Ltd"), ("country", null, "PT"), ("description", null, "Hosts the mail"),
            ("website", null, "https://supplier-c.example.com"), ("status", null, "active"), ("is_cloud_provider", null, "yes"),
            ("is_identity_provider", null, "no"), ("processes_personal_data", null, "no"), ("contract_reference", null, "Contract C"),
            ("contract_start", null, "2026-01-01"), ("contract_end", null, "2027-01-01"), ("sla_availability_percent", null, "99.95"),
            ("contracted_rto_minutes", null, "60"), ("contracted_rpo_minutes", null, "0"), ("vulnerability_fix_days", null, "30"),
            ("right_to_audit", null, "yes"), ("audit_clause_reference", null, "Clause 9"), ("exit_plan", null, "Move the mailboxes"),
            ("exit_plan_reviewed_at", null, "2026-01-02"), ("exit_plan_tested_at", null, "2026-01-03"),
            ("data_portability", null, "Standard mailbox export"), ("owner", null, "Bruno Reis"), ("entity", null, "Payroll (#1)")
        }, Rows(prompt));
        Assert.Equal(AgentThirdPartyTools.CreateSideEffectsKey, prompt.SideEffectsKey);
        var created = f.Register.Parties.Single(p => p.Name == "Supplier C");
        Assert.Equal((1, 5, 99.95m, ThirdPartyStatus.Active), (created.EntityId!.Value, created.OwnerId!.Value, created.SlaAvailabilityPercent!.Value, created.Status));
        Assert.Equal(new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc), created.ContractEnd);
        Assert.Empty(created.Links);
        Assert.Equal(("created", created.Id, f.Register.ThirdPartyVersion(created.Id)),
            ((string?)answer.Data!["outcome"], (int)answer.Data!["item_id"]!, (string?)answer.Data!["version"]));
    }

    [Fact]
    public async Task TestCreateThirdPartyDefaultsToProspectiveAndShowsTheDefaults()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(CreateParty, f.ArgumentsFor(CreateParty));

        Assert.False(answer.IsError, answer.Body);
        // What the agent left out and the record will carry anyway is on the screen too.
        Assert.Equal(new (string, string?, string?)[]
        {
            ("name", null, "Supplier C"), ("country", null, "PT"), ("status", null, "prospective"), ("is_cloud_provider", null, "no"),
            ("is_identity_provider", null, "no")
        }, Rows(Assert.Single(prompter.WritePrompts)));
        Assert.Null(Assert.IsType<ThirdPartyRequest>(f.Register.LastRequest).TaxId);
    }

    [Fact]
    public async Task TestCreateThirdPartyTwiceAnswersTheExistingOneAndWritesOnce()
    {
        var (rig, f, prompter) = Approved();

        var first = await rig.CallAsync(CreateParty, f.ArgumentsFor(CreateParty));
        var again = await rig.CallAsync(CreateParty, With(f.ArgumentsFor(CreateParty), "name", "  supplier C "));

        Assert.False(again.IsError, again.Body);
        Assert.Equal(("already_exists", (int)first.Data!["item_id"]!, (string?)first.Data!["version"]),
            ((string?)again.Data!["outcome"], (int)again.Data!["item_id"]!, (string?)again.Data!["version"]));
        Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[] { "CREATE third party" }, f.Register.Writes);

        // A terminated one keeps its name: the server's uniqueness covers it, so it is answered, never registered twice.
        f.Register.PartyOf(1).Status = ThirdPartyStatus.Terminated;
        var ended = await rig.CallAsync(CreateParty, With(f.ArgumentsFor(CreateParty), "name", "SUPPLIER A"));
        Assert.Equal(("already_exists", 1), ((string?)ended.Data!["outcome"], (int)ended.Data!["item_id"]!));
        Assert.Single(f.Register.Writes);
    }

    [Theory]
    [InlineData("name", "null", AgentToolErrors.Invalid)]
    [InlineData("name", "\"Two\\nlines\"", AgentToolErrors.Invalid)]
    [InlineData("country", "\"PRT\"", AgentToolErrors.Invalid)]
    [InlineData("country", "\"P1\"", AgentToolErrors.Invalid)]
    [InlineData("website", "\"supplier-c.example.com\"", AgentToolErrors.Invalid)]
    [InlineData("website", "\"file:///etc/hosts\"", AgentToolErrors.Invalid)]
    [InlineData("website", "\"https://user:pass@supplier-c.example.com\"", AgentToolErrors.Invalid)] // carries a credential
    [InlineData("status", "\"approved\"", AgentToolErrors.Invalid)]
    [InlineData("entity_id", "99", AgentToolErrors.NotFound)]
    [InlineData("owner_id", "99", AgentToolErrors.NotFound)]              // not on list_risk_assignees
    [InlineData("sla_availability_percent", "0", AgentToolErrors.Invalid)]
    [InlineData("sla_availability_percent", "100.1", AgentToolErrors.Invalid)]
    [InlineData("sla_availability_percent", "99.9999", AgentToolErrors.Invalid)] // never rounded: the user approves what is stored
    [InlineData("contracted_rto_minutes", "-1", AgentToolErrors.Invalid)]
    [InlineData("contracted_rpo_minutes", "525601", AgentToolErrors.Invalid)]
    [InlineData("vulnerability_fix_days", "3651", AgentToolErrors.Invalid)]
    [InlineData("contract_start", "\"01/02/2026\"", AgentToolErrors.Invalid)]
    [InlineData("contract_end", "\"2101-01-01\"", AgentToolErrors.Invalid)]
    [InlineData("exit_plan_reviewed_at", "\"2099-01-01\"", AgentToolErrors.Invalid)] // not in the future
    [InlineData("exit_plan_tested_at", "\"2099-01-01\"", AgentToolErrors.Invalid)]
    [InlineData("is_cloud_provider", "\"yes\"", AgentToolErrors.Invalid)]
    [InlineData("description", "\"token vault:v1:3:c2VjcmV0LWlk\"", AgentToolErrors.Invalid)]
    [InlineData("tax_id", "\"000\"", AgentToolErrors.Invalid)]            // may identify a person: never taken
    [InlineData("subprocessors", "[]", AgentToolErrors.Invalid)]
    public async Task TestCreateThirdPartyRefusesAnIncompleteOrUnknownRecord(string argument, string value, string status)
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(CreateParty);
        if (value == "null") arguments.Remove(argument);
        else arguments[argument] = JsonNode.Parse(value);

        var answer = await rig.CallAsync(CreateParty, arguments);

        Assert.Equal(status, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAContractThatEndsBeforeItStartsIsRefusedAgainstWhatIsStoredToo()
    {
        var (rig, f, prompter) = Approved();

        var created = await rig.CallAsync(CreateParty,
            With(With(f.ArgumentsFor(CreateParty), "contract_start", "2026-02-01"), "contract_end", "2026-01-31"));
        var updated = await rig.CallAsync(UpdateParty, PartyUpdate(f, ("contract_end", "2025-12-31"))); // starts on 2026-01-01

        Assert.Equal((AgentToolErrors.Invalid, AgentToolErrors.Invalid), (created.Status, updated.Status));
        Assert.Contains(AgentThirdPartyTools.ContractEndField, updated.Body);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestANameAWithheldThirdPartyHasIsRefusedWithoutSayingWhichOneItIs()
    {
        var world = new ClassifiedWorld();
        var prompter = Approving();
        var arguments = world.EditArguments(CreateParty, excluded: false);
        world.Register.Parties.Add(new ThirdPartyDto { Id = 77, Name = "Supplier C", EntityId = 30 });

        var answer = await world.Rig(prompter).CallAsync(CreateParty, arguments);

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.DoesNotContain("77", answer.Body, StringComparison.Ordinal);
        Assert.Empty(prompter.WritePrompts);
        Assert.Empty(world.RegisterWrites);
    }

    [Fact]
    public async Task TestAThirdPartyTheServerFilesUnderAWithheldEntityReturnsNoIdOrVersion()
    {
        // ThirdParty is IEntityScoped: a user with a single entity claim gets it filed there, here the clinic (withheld).
        var world = new ClassifiedWorld();
        var arguments = world.EditArguments(CreateParty, excluded: false);
        arguments.Remove("entity_id");
        world.Register.FileNewItemsUnder = 20;

        var answer = await world.Rig(Approving()).CallAsync(CreateParty, arguments);

        Assert.False(answer.IsError, answer.Body); // it exists: never "nothing was written"
        Assert.Equal(McpDispatcher.CreatedWithheld, answer.Status);
        Assert.Null(answer.Structured["item_id"]);
        Assert.Null(answer.Structured["version"]);
        Assert.Single(world.RegisterWrites);
    }

    // ---- update_third_party (T649) ----------------------------------------------------------------------------------------

    [Fact]
    public async Task TestUpdateThirdPartySendsTheWholeRecordAndChangesOnlyWhatWasSent()
    {
        var (rig, f, prompter) = Approved();
        var before = f.Register.PartyOf(1);
        var expected = GUIClient.Tools.Track9.Track9ThirdPartyForms.BuildRequest(before);
        (expected.ContractedRtoMinutes, expected.OwnerId, expected.EntityId) = (120, 5, 2);

        var answer = await rig.CallAsync(UpdateParty, PartyUpdate(f, ("contracted_rto_minutes", 120), ("owner_id", 5), ("entity_id", 2)));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("contracted_rto_minutes", "240", "120"), ("owner", "Ana Lima", "Bruno Reis"), ("entity", "Payroll (#1)", "Billing (#2)")
        }, Rows(prompt));
        Assert.Empty(prompt.Acknowledgements ?? Array.Empty<string>());
        Assert.Equal(AgentThirdPartyTools.UpdateSideEffectsKey, prompt.SideEffectsKey);
        // Every other field goes back as it was — the tax id, which neither the dialog nor the agent is shown, included.
        var sent = Assert.IsType<ThirdPartyRequest>(f.Register.LastRequest);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(expected), System.Text.Json.JsonSerializer.Serialize(sent));
        Assert.Equal(AgentRegisterFake.TaxId, sent.TaxId);
        Assert.DoesNotContain(prompt.Changes, c => (c.Field + c.Before + c.After).Contains(AgentRegisterFake.TaxId, StringComparison.Ordinal));
        Assert.DoesNotContain(AgentRegisterFake.TaxId, answer.Body, StringComparison.Ordinal);
        Assert.Equal(new[] { "contracted_rto_minutes", "owner", "entity" }, answer.Data!["changed_fields"]!.AsArray().Select(n => (string?)n));
        Assert.Equal((1, 0), (f.Register.PartyOf(1).Links.Count, f.Register.PartyOf(1).Subprocessors.Count)); // other tools', other screens'
    }

    [Fact]
    public async Task TestUpdateThirdPartyCarriesTheTaxIdAsItIsAfterTheApprovalNotBefore()
    {
        // The version does not cover the tax id, since no tool shows it: one corrected while the dialog was open must survive.
        var (rig, f, prompter) = Approved();
        prompter.OnWrite = (_, _) =>
        {
            f.Register.PartyOf(1).TaxId = "CORRECTED-MEANWHILE";
            return Task.FromResult(true);
        };

        var answer = await rig.CallAsync(UpdateParty, f.ArgumentsFor(UpdateParty));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("CORRECTED-MEANWHILE", f.Register.PartyOf(1).TaxId);
    }

    [Theory]
    [InlineData("active", "terminated", true)]
    [InlineData("active", "prospective", true)]
    [InlineData("exiting", "terminated", true)]
    [InlineData("active", "exiting", false)]      // it still supplies the organization
    [InlineData("prospective", "active", false)]
    [InlineData("prospective", "terminated", false)]
    public async Task TestEndingASupplyAsksTheUserToTickThatItNoLongerCounts(string from, string to, bool asks)
    {
        var (rig, f, prompter) = Approved();
        f.Register.PartyOf(1).Status = Enum.Parse<ThirdPartyStatus>(from, ignoreCase: true);

        var answer = await rig.CallAsync(UpdateParty, PartyUpdate(f, ("status", to)));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[] { ("status", from, to) }, Rows(prompt));
        Assert.Equal(asks ? new[] { AgentThirdPartyTools.AckNoLongerSuppliesKey } : Array.Empty<string>(),
            prompt.Acknowledgements ?? Array.Empty<string>());
        Assert.Equal(to == "terminated", f.Register.PartyOf(1).TerminatedAt is not null);
    }

    [Fact]
    public async Task TestResumingATerminatedThirdPartyShowsTheDateItErasesAndAsksForIt()
    {
        var (rig, f, prompter) = Approved();
        var party = f.Register.PartyOf(1);
        (party.Status, party.TerminatedAt) = (ThirdPartyStatus.Terminated, new DateTime(2026, 1, 9, 0, 0, 0, DateTimeKind.Utc));

        var kept = await rig.CallAsync(UpdateParty, PartyUpdate(f, ("exit_plan", "Done"))); // a terminated one can still be corrected
        var resumed = await rig.CallAsync(UpdateParty, PartyUpdate(f, ("status", "active")));

        Assert.False(kept.IsError, kept.Body);
        Assert.False(resumed.IsError, resumed.Body);
        Assert.Equal(new[] { "exit_plan" }, prompter.WritePrompts[0].Changes.Select(c => c.Field));
        Assert.Empty(prompter.WritePrompts[0].Acknowledgements ?? Array.Empty<string>());
        Assert.Equal(new (string, string?, string?)[] { ("status", "terminated", "active"), ("terminated_at", "2026-01-09", null) },
            Rows(prompter.WritePrompts[1]));
        Assert.Equal(new[] { AgentThirdPartyTools.AckResumedKey }, prompter.WritePrompts[1].Acknowledgements);
        Assert.Null(f.Register.PartyOf(1).TerminatedAt);
    }

    [Fact]
    public async Task TestUpdateThirdPartyRefusesNothingToChangeAStaleVersionAnUnknownOneAndATakenName()
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(UpdateParty);

        var nothing = await rig.CallAsync(UpdateParty, PartyUpdate(f));
        var stale = await rig.CallAsync(UpdateParty, With(arguments, "version", "rev-0000000000000000"));
        var unknown = await rig.CallAsync(UpdateParty, With(arguments, "third_party_id", 99));
        var taken = await rig.CallAsync(UpdateParty, PartyUpdate(f, ("name", "supplier b")));
        var taxId = await rig.CallAsync(UpdateParty, PartyUpdate(f, ("tax_id", "000")));

        Assert.Equal((AgentToolErrors.Invalid, AgentToolErrors.Stale, AgentToolErrors.NotFound, AgentToolErrors.RefusedByRule, AgentToolErrors.Invalid),
            (nothing.Status, stale.Status, unknown.Status, taken.Status, taxId.Status));
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAThirdPartysOwnNameIsNotTakenAndANewLetterCaseIsAChange()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(UpdateParty, PartyUpdate(f, ("name", "SUPPLIER A")));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { ("name", (string?)"Supplier A", (string?)"SUPPLIER A") }, Rows(Assert.Single(prompter.WritePrompts)));
    }

    [Fact]
    public async Task TestUpdatingAThirdPartyAsItIsWritesNothingAndAsksNobody()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(UpdateParty, PartyUpdate(f, ("contracted_rto_minutes", 240), ("owner_id", 4), ("country", "br")));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("unchanged", (string?)answer.Data!["outcome"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAThirdPartyIsNotMovedToAWithheldEntity()
    {
        var world = new ClassifiedWorld();
        var prompter = Approving();
        var arguments = With(world.EditArguments(UpdateParty, excluded: false), "entity_id", 20);

        var answer = await world.Rig(prompter).CallAsync(UpdateParty, arguments);

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        Assert.Empty(world.RegisterWrites);
    }

    // ---- delete_third_party (T649, S80 D1) --------------------------------------------------------------------------------

    [Fact]
    public async Task TestDeleteThirdPartyListsWhatGoesWithItAndKeepsTheOthers()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(DeleteParty, f.ArgumentsFor(DeleteParty));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("status", "prospective", null), ("is_cloud_provider", "no", null), ("is_identity_provider", "no", null),
            ("links", "0", "0"), ("assessments", "0", "0"), ("bills_of_materials", "0", "0"), ("subprocessors", "1", "0"), ("data_locations", "1", "0"),
            ("declared subprocessor #7", "Supplier D, Backups, PT", null), ("declared data location #8", "PT, Lisbon, backup", null)
        }, Rows(prompt));
        Assert.Equal(new[] { AgentThirdPartyTools.AckDeletePermanentKey, AgentThirdPartyTools.AckDeleteDeclarationsKey }, prompt.Acknowledgements);
        Assert.Equal(AgentThirdPartyTools.DeleteSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal("deleted", (string?)answer.Data!["outcome"]);
        Assert.Equal(new[] { "DELETE third party 2" }, f.Register.Writes);
        Assert.Equal(1, Assert.Single(f.Register.Parties).Id);
        Assert.Contains(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolDeleted); // S80 D1: audited as the deletion it is
        Assert.DoesNotContain(AgentRegisterFake.TaxId, answer.Body + string.Concat(prompt.Changes.Select(c => c.Before)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestDeleteThirdPartyAsksOnlyThePermanenceBoxWhenItDeclaredNothing()
    {
        var (rig, f, prompter) = Approved();
        f.Register.PartyOf(2).Subprocessors.Clear();
        f.Register.PartyOf(2).DataLocations.Clear();

        var answer = await rig.CallAsync(DeleteParty, With(f.ArgumentsFor(DeleteParty), "expected_dependant_count", 0));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { AgentThirdPartyTools.AckDeletePermanentKey }, Assert.Single(prompter.WritePrompts).Acknowledgements);
    }

    [Theory]
    [InlineData("link", "linked to entities #1, #5")]
    [InlineData("assessment", "assessments #31")]
    [InlineData("sbom", "bills of materials #41, #42")]
    [InlineData("all", "linked to entities #1, #5; assessments #31; bills of materials #41, #42")]
    public async Task TestAThirdPartyInUseIsNotDeletedAndEachUseIsListedByIdBeforeTheUserIsAsked(string use, string listed)
    {
        var (rig, f, prompter) = Approved();
        var party = f.Register.PartyOf(2);
        if (use is "link" or "all")
            party.Links.AddRange(new[] { new ThirdPartyLinkDto { EntityId = 5, EntityName = "Month-end close" }, new ThirdPartyLinkDto { EntityId = 1 } });
        if (use is "assessment" or "all") // a voided one is evidence too: the server refuses the deletion for it
            party.Assessments.Add(new ThirdPartyAssessmentDto { Id = 31, VoidedAt = AgentRegisterFake.Day(5), Notes = "Answered by phone" });
        if (use is "sbom" or "all")
            party.Sboms.AddRange(new[] { new ThirdPartySbomDto { Id = 42 }, new ThirdPartySbomDto { Id = 41, ComponentName = "Mail server" } });
        var count = 2 + party.Links.Count + party.Assessments.Count + party.Sboms.Count;

        var answer = await rig.CallAsync(DeleteParty, With(f.ArgumentsFor(DeleteParty), "expected_dependant_count", count));

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        var message = (string?)answer.Structured["message"];
        Assert.Contains(": " + listed + ". ", message);
        Assert.Contains(UnlinkParty, message);
        // Ids to the agent, never a name or a note (S80 D3).
        foreach (var text in new[] { "Month-end close", "Answered by phone", "Mail server", "Supplier B" })
            Assert.DoesNotContain(text, answer.Body, StringComparison.Ordinal);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestARefusalNamesAtMostFiftyIdsOfAKindAndSaysHowManyMoreThereAre()
    {
        var (rig, f, _) = Approved();
        f.Register.PartyOf(2).Links.AddRange(Enumerable.Range(1000, 53).Select(id => new ThirdPartyLinkDto { EntityId = id }));
        foreach (var id in Enumerable.Range(1000, 53)) f.AddEntity(id, "itService", "Service " + id, 4);

        var answer = await rig.CallAsync(DeleteParty, With(f.ArgumentsFor(DeleteParty), "expected_dependant_count", 55));

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Contains("#1049 and 3 more", (string?)answer.Structured["message"]);
        Assert.DoesNotContain("#1050", answer.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestDeleteThirdPartyRefusesAWrongOrMissingCountAStaleVersionAndAnUnknownOne()
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(DeleteParty);
        var none = f.ArgumentsFor(DeleteParty);
        none.Remove("expected_dependant_count");

        var count = await rig.CallAsync(DeleteParty, With(arguments, "expected_dependant_count", 0));
        var uncounted = await rig.CallAsync(DeleteParty, none);
        var stale = await rig.CallAsync(DeleteParty, With(arguments, "version", "rev-0000000000000000"));
        var unknown = await rig.CallAsync(DeleteParty, With(arguments, "third_party_id", 99));

        Assert.Equal((AgentToolErrors.Stale, AgentToolErrors.Invalid, AgentToolErrors.Stale, AgentToolErrors.NotFound),
            (count.Status, uncounted.Status, stale.Status, unknown.Status));
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("assessment")]
    [InlineData("subprocessor")]
    public async Task TestAUseOrADeclarationRecordedWhileTheDialogWasOpenStopsTheDeletion(string what)
    {
        // Neither an assessment nor a sub-processor's text is in the third party's version: both are re-read after the approval.
        var (rig, f, prompter) = Approved();
        prompter.OnWrite = (_, _) =>
        {
            if (what == "assessment") f.Register.PartyOf(2).Assessments.Add(new ThirdPartyAssessmentDto { Id = 31 });
            else f.Register.PartyOf(2).Subprocessors[0].Service = "Backups and payroll";
            return Task.FromResult(true);
        };

        var answer = await rig.CallAsync(DeleteParty, f.ArgumentsFor(DeleteParty));

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("link")]
    [InlineData("subprocessor")]
    [InlineData("unlisted_subprocessor")]
    public async Task TestAThirdPartyTiedToSomethingWithheldIsNotDeletedAndTheRefusalNamesNothing(string what)
    {
        // T362: the link names the clinic; the sub-processor is a registered third party of the health records, or one the register
        // does not list, which cannot be classified. The refusal must not list the withheld entity's id, as an open one's is.
        var world = new ClassifiedWorld();
        var prompter = Approving();
        var arguments = world.EditArguments(DeleteParty, excluded: false);
        var party = world.Register.PartyOf(2);
        world.Register.Parties.Add(new ThirdPartyDto { Id = 77, Name = ClassifiedWorld.Marker, EntityId = 30 });
        if (what == "link") party.Links.Add(new ThirdPartyLinkDto { EntityId = 20, EntityName = ClassifiedWorld.Marker });
        else party.Subprocessors[0].SubprocessorThirdPartyId = what == "subprocessor" ? 77 : 78;
        arguments["version"] = world.Register.ThirdPartyVersion(2);
        arguments["expected_dependant_count"] = what == "link" ? 3 : 2;

        var answer = await world.Rig(prompter).CallAsync(DeleteParty, arguments);

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain("#", answer.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        Assert.Empty(prompter.WritePrompts);
        Assert.Empty(world.RegisterWrites);
    }

    [Fact]
    public async Task TestAUseOnlyTheServerKnowsRefusesTheDeletionInFixedWords()
    {
        // Named as a sub-processor, a legal requirement's counterparty or a model's vendor: no read of the third party shows it.
        var (rig, f, _) = Approved();
        f.Register.Refusal = new InvalidHttpRequestException("server text about Supplier A", "/x", "DELETE") { StatusCode = HttpStatusCode.UnprocessableEntity };

        var answer = await rig.CallAsync(DeleteParty, f.ArgumentsFor(DeleteParty));

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Contains("a record not listed here uses it", (string?)answer.Structured["message"]);
        Assert.DoesNotContain("Supplier A", answer.Body, StringComparison.Ordinal);
        Assert.Equal(2, f.Register.Parties.Count);
    }

    // ---- link_third_party (T650) ------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("itService", "it_service")]
    [InlineData("businessProcess", "business_process")]
    [InlineData("organizationData", "data")]
    [InlineData("organizationDataGroup", "data")]
    public async Task TestLinkThirdPartyNamesTheEntityInTheDialogAndAnswersIds(string definition, string kind)
    {
        var (rig, f, prompter) = Approved();
        f.AddEntity(60, definition, "Payroll hosting", 4);

        var answer = await rig.CallAsync(LinkParty, With(With(f.ArgumentsFor(LinkParty), "entity_id", 60), "description", "Runs it at night"));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("linked entity #60", null, "Payroll hosting (#60)"), ("link_kind", null, kind), ("link_description", null, "Runs it at night")
        }, Rows(prompt));
        Assert.Empty(prompt.Acknowledgements ?? Array.Empty<string>());
        Assert.Equal(AgentThirdPartyTools.LinkSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(new[] { "LINK third party 2 entity 60" }, f.Register.Writes);
        Assert.Equal("Runs it at night", Assert.Single(f.Register.PartyOf(2).Links).Description);
        Assert.Equal((AgentRiskLinkTools.Linked, 2, 60, f.Register.ThirdPartyVersion(2)),
            ((string?)answer.Data!["outcome"], (int)answer.Data!["third_party_id"]!, (int)answer.Data!["entity_id"]!, (string?)answer.Data!["version"]));
        Assert.DoesNotContain("Payroll hosting", answer.Body, StringComparison.Ordinal);
        Assert.Equal(new[] { "linked entity #60" }, rig.Rig.Presence.Unacknowledged(new AgentItemRef(AgentItemKinds.ThirdParty, 2))!.Fields);
    }

    [Fact]
    public async Task TestLinkingAgainWritesNothingAndKeepsTheLinksDescription()
    {
        // The route restates the description, with nothing when none is sent: made again, it would erase what the user wrote.
        var (rig, f, prompter) = Approved();

        var again = await rig.CallAsync(LinkParty, With(f.ArgumentsFor(UnlinkParty), "description", "Something else"));

        Assert.False(again.IsError, again.Body);
        Assert.Equal((AgentRiskLinkTools.AlreadyLinked, f.Register.ThirdPartyVersion()), ((string?)again.Data!["outcome"], (string?)again.Data!["version"]));
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
        Assert.Equal("Runs the batch", Assert.Single(f.Register.PartyOf(1).Links).Description);
    }

    [Theory]
    [InlineData("entity_id", "1", AgentToolErrors.RefusedByRule)]      // an application: nothing a third party is linked to
    [InlineData("entity_id", "99", AgentToolErrors.NotFound)]
    [InlineData("third_party_id", "99", AgentToolErrors.NotFound)]
    [InlineData("version", "\"rev-0000000000000000\"", AgentToolErrors.Stale)]
    [InlineData("version", "null", AgentToolErrors.Invalid)]
    [InlineData("risk_id", "1", AgentToolErrors.Invalid)]              // the register links no third party to a risk
    [InlineData("terminated", "", AgentToolErrors.RefusedByRule)]
    public async Task TestLinkThirdPartyRefusesWhatItCannotLink(string argument, string value, string status)
    {
        var (rig, f, prompter) = Approved();
        if (argument == "terminated") f.Register.PartyOf(2).Status = ThirdPartyStatus.Terminated;
        var arguments = f.ArgumentsFor(LinkParty);
        if (value == "null") arguments.Remove(argument);
        else if (argument != "terminated") arguments[argument] = JsonNode.Parse(value);

        var answer = await rig.CallAsync(LinkParty, arguments);

        Assert.Equal(status, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("renamed")]
    [InlineData("retyped")]
    public async Task TestAnEntityThatChangedWhileTheDialogWasOpenIsNotLinked(string what)
    {
        // The entity is not in the third party's version, and the user approved the link by its name and kind.
        var (rig, f, prompter) = Approved();
        prompter.OnWrite = (_, _) =>
        {
            if (what == "renamed") f.EntityOf(5).EntitiesProperties.Single(p => p.Type == "name").Value = "Year-end close";
            else f.EntityOf(5).DefinitionName = "itService";
            return Task.FromResult(true);
        };

        var answer = await rig.CallAsync(LinkParty, f.ArgumentsFor(LinkParty));

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- unlink_third_party (T650) ----------------------------------------------------------------------------------------

    [Theory]
    [InlineData(ThirdPartyStatus.Active)]
    [InlineData(ThirdPartyStatus.Terminated)] // a link left on an ended relationship can still be removed
    public async Task TestUnlinkThirdPartyShowsTheLinkAndAlwaysAsksItsBox(ThirdPartyStatus state)
    {
        var (rig, f, prompter) = Approved();
        f.Register.PartyOf(1).Status = state;

        var answer = await rig.CallAsync(UnlinkParty, f.ArgumentsFor(UnlinkParty));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("unlinked entity #5", "Month-end close (#5)", null), ("link_kind", "business_process", null), ("link_description", "Runs the batch", null)
        }, Rows(prompt));
        Assert.Equal(new[] { AgentThirdPartyTools.AckUnlinkKey }, prompt.Acknowledgements);
        Assert.Equal(new[] { "UNLINK third party 1 entity 5" }, f.Register.Writes);
        Assert.Equal((AgentRiskLinkTools.Unlinked, 1, 5, f.Register.ThirdPartyVersion()),
            ((string?)answer.Data!["outcome"], (int)answer.Data!["third_party_id"]!, (int)answer.Data!["entity_id"]!, (string?)answer.Data!["version"]));
        // An association, never a declared deletion (S80 D1): the third party and the entity stay.
        Assert.DoesNotContain(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolDeleted);
        Assert.Equal((2, 0), (f.Register.Parties.Count, f.DeletedEntities.Count));
    }

    [Theory]
    [InlineData("entity_id", "1", AgentToolErrors.Invalid)] // not linked to it
    [InlineData("third_party_id", "99", AgentToolErrors.NotFound)]
    [InlineData("version", "\"rev-0000000000000000\"", AgentToolErrors.Stale)]
    [InlineData("version", "null", AgentToolErrors.Invalid)]
    public async Task TestUnlinkThirdPartyRefusesALinkThatIsNotThere(string argument, string value, string status)
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(UnlinkParty);
        if (value == "null") arguments.Remove(argument);
        else arguments[argument] = JsonNode.Parse(value);

        var answer = await rig.CallAsync(UnlinkParty, arguments);

        Assert.Equal(status, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TestUnlinkingAWithheldEntityIsAnsweredTheSameWhetherOrNotItIsLinked(bool linked)
    {
        var world = new ClassifiedWorld();
        var prompter = Approving();
        var arguments = With(world.EditArguments(UnlinkParty, excluded: false), "entity_id", 20);
        if (linked) world.Register.PartyOf(1).Links.Add(new ThirdPartyLinkDto { EntityId = 20, EntityName = ClassifiedWorld.Marker });
        arguments["version"] = world.Register.ThirdPartyVersion();

        var answer = await world.Rig(prompter).CallAsync(UnlinkParty, arguments);

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain("not linked", answer.Body, StringComparison.Ordinal);
        Assert.Empty(prompter.WritePrompts);
        Assert.Empty(world.RegisterWrites);
    }

    [Fact]
    public async Task TestALinkRestatedWhileTheDialogWasOpenIsNotRemoved()
    {
        // The version covers which entities are linked, not a link's description.
        var (rig, f, prompter) = Approved();
        prompter.OnWrite = (_, _) =>
        {
            f.Register.PartyOf(1).Links[0].Description = "Runs the batch and keeps the evidence";
            return Task.FromResult(true);
        };

        var answer = await rig.CallAsync(UnlinkParty, f.ArgumentsFor(UnlinkParty));

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAnUnlinkThatLandedIsReportedEvenWhenTheThirdPartyCannotBeReadBack()
    {
        var (rig, f, prompter) = Approved();
        var reads = 0;
        prompter.OnWrite = (_, _) =>
        {
            f.Register.ThirdParties.GetThirdPartyAsync(1).Returns(_ => ++reads == 1
                ? Task.FromResult(f.Register.PartyOf(1))
                : Task.FromException<ThirdPartyDto>(new System.Net.Http.HttpRequestException("connection reset")));
            return Task.FromResult(true);
        };

        var answer = await rig.CallAsync(UnlinkParty, f.ArgumentsFor(UnlinkParty));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(AgentRiskLinkTools.Unlinked, (string?)answer.Data!["outcome"]);
        Assert.Null(answer.Data!["version"]);
        Assert.Single(f.Register.Writes);
    }

    // ---- never an assessment, a bill of materials or a declaration (T651, S80 O5) -------------------------------------------

    [Fact]
    public async Task TestNoThirdPartyToolReachesAnAssessmentABillOfMaterialsOrADeclaration()
    {
        // T651: these stay in the section. Every method the client has for them, by name, so a new one is seen here too.
        var kept = typeof(IThirdPartiesService).GetMethods().Select(m => m.Name)
            .Where(n => new[] { "Assessment", "Sbom", "Answers", "Subprocessors", "DataLocations" }.Any(w => n.Contains(w, StringComparison.Ordinal)))
            .ToHashSet(StringComparer.Ordinal);
        Assert.Equal(new[] { "DeleteSbomAsync", "GetAssessmentAsync", "GetSbomAsync", "ImportSbomAsync", "RecordAssessmentAsync", "ReplaceAnswersAsync",
            "SetDataLocationsAsync", "SetSubprocessorsAsync", "VoidAssessmentAsync" }, kept.OrderBy(n => n, StringComparer.Ordinal));

        var f = new AgentEditFixtures();
        foreach (var name in f.Catalog().Select(t => t.Name).ToList())
        {
            var g = new AgentEditFixtures();
            var (rig, _, _) = Approved(g);
            var answer = await rig.CallAsync(name, g.ArgumentsFor(name));

            Assert.False(answer.IsError, name + ": " + answer.Body);
            Assert.DoesNotContain(g.Register.ThirdParties.ReceivedCalls().Select(c => c.GetMethodInfo().Name), kept.Contains);
            Assert.Equal((name, PartyTools.Contains(name)), (name, g.Register.Writes.Any(w => w.Contains("third party", StringComparison.Ordinal))));
        }
    }
}
