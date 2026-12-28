using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DAL.Enums;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using GUIClient.Agents.ReadTools;
using GUIClient.Tools.Track9;
using Model.DataCatalogue;
using SharedServices.DataPolicy;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M105 (T652, S80 D1, D4): save_data_catalogue_record. The record is sent whole, so what the agent did not send goes back as it
/// was; what leaves it is on a row and a box of its own; and it never says less of its data than it says now, because that is
/// what withholds it, and the risks linked to it, from agents (T362). What it shares with the other registers (a declined
/// dialog, a refusal, a lost answer, the version, the data classes) is in <c>AgentEditToolTest.Registers.cs</c>.
/// </summary>
public partial class AgentEditToolTest
{
    private const string SaveRecord = AgentDataCatalogueTools.SaveToolName;

    private static JsonObject RecordSave(AgentEditFixtures f, params (string Name, JsonNode? Value)[] fields)
    {
        var arguments = new JsonObject { ["entity_id"] = AgentRegisterFake.RecordEntityId, ["version"] = f.Register.RecordVersion() };
        foreach (var (name, value) in fields) arguments[name] = value;
        return arguments;
    }

    private static JsonObject Item(params (string Name, JsonNode? Value)[] fields)
    {
        var item = new JsonObject();
        foreach (var (name, value) in fields) item[name] = value;
        return item;
    }

    [Fact]
    public async Task TestSaveDataRecordShowsEveryFieldItChangesByName()
    {
        var (rig, f, prompter) = Approved();
        var arguments = RecordSave(f,
            ("personal_data", "sensitive_personal"), ("involves_minors", true), ("large_volume", true), ("strategic_research", true),
            ("data_subjects", "Employees and their children"), ("data_categories", "Name, salary and health"), ("retention_period_months", 72),
            ("retention_trigger", "End of the year"), ("retention_basis", "Labour law"), ("retention_requirement_id", 2),
            ("retention_review_due_at", "2027-01-10"), ("retention_reviewed_at", "2026-01-10"), ("international_transfer", true),
            ("transfer_mechanism", "standard_contractual_clauses"), ("notes", "Exported weekly"));

        var answer = await rig.CallAsync(SaveRecord, arguments);

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Contains("Payroll records", prompt.ItemLabel);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("personal_data", "personal", "sensitive_personal"), ("involves_minors", "no", "yes"), ("large_volume", "no", "yes"),
            ("strategic_research", "no", "yes"), ("data_subjects", "Employees", "Employees and their children"),
            ("data_categories", "Name, salary and bank account", "Name, salary and health"), ("retention_period_months", "60", "72"),
            ("retention_trigger", "End of the contract", "End of the year"),
            ("retention_basis", "Labour claims " + AgentReadFixtures.Vault, "Labour law"), ("retention_review_due_at", null, "2027-01-10"),
            ("retention_reviewed_at", AgentWorkspaceWrites.Moment(AgentRegisterFake.Day(3)), "2026-01-10"), ("international_transfer", "no", "yes"),
            ("transfer_mechanism", null, "standard_contractual_clauses"), ("notes", "Exported monthly", "Exported weekly"),
            ("retention_requirement", "REQ-1", "CON-7")
        }, Rows(prompt));
        Assert.Equal(AgentDataCatalogueTools.SaveSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(new[] { AgentDataCatalogueTools.AckRaisedKey }, prompt.Acknowledgements);
        Assert.Equal(new[] { "SAVE data record 80" }, f.Register.Writes);
        var saved = f.Register.RecordOf();
        Assert.Equal((PersonalDataCategory.SensitivePersonal, 72, 2, InternationalTransferMechanism.StandardContractualClauses),
            (saved.PersonalData!.Value, saved.RetentionPeriodMonths!.Value, saved.RetentionRequirement!.Id, saved.TransferMechanism!.Value));
        Assert.Equal(new DateTime(2027, 1, 10, 0, 0, 0, DateTimeKind.Utc), saved.RetentionReviewDueAt);
        Assert.Equal(("updated", AgentItemKinds.DataCatalogueRecord, 80, f.Register.RecordVersion()), ((string?)answer.Data!["outcome"],
            (string?)answer.Data!["item_type"], (int)answer.Data!["item_id"]!, (string?)answer.Data!["version"]));
        Assert.Equal(prompt.Changes.Select(c => c.Field), answer.Data!["changed_fields"]!.AsArray().Select(n => (string?)n));
    }

    [Fact]
    public async Task TestSaveDataRecordSendsTheWholeRecordAndChangesOnlyWhatWasSent()
    {
        // The route replaces the record: a field left out, one no agent is shown included, goes back as it was.
        var (rig, f, prompter) = Approved();
        var expected = Track9DataCatalogueForms.BuildRequest(f.Register.RecordOf());
        expected.Notes = "Exported weekly";

        var answer = await rig.CallAsync(SaveRecord, RecordSave(f, ("notes", "Exported weekly")));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[] { ("notes", "Exported monthly", "Exported weekly") }, Rows(prompt));
        Assert.Empty(prompt.Acknowledgements ?? Array.Empty<string>());
        var sent = Assert.IsType<DataCatalogueEntryRequest>(f.Register.LastRequest);
        Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(sent));
        Assert.Contains(AgentReadFixtures.Vault, sent.RetentionBasis);
        Assert.DoesNotContain(AgentReadFixtures.Vault, answer.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestAListSentReplacesItKeepsWhatAnItemLeavesOutAndAsksForWhatGoes()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(SaveRecord, RecordSave(f,
            // The first purpose again, in another case and with accents: it keeps its basis and its requirement. The second one goes.
            ("purposes", new JsonArray(Item(("purpose", "PAY SALÁRIES"), ("basis_reference", "Clause 5")),
                Item(("purpose", "Report to the authority"), ("legal_basis", "art7_legal_obligation"), ("legal_requirement_id", 2)))),
            // The place again, without its region, which stays; and a new one.
            ("locations", new JsonArray(Item(("country", "br"), ("purpose", "storage")), Item(("country", "pt"), ("purpose", "backup"), ("region", "Lisbon"))))));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("purpose #1", "Pay salaries; art7_contract; REQ-1; Clause 3", "PAY SALÁRIES; art7_contract; REQ-1; Clause 5"),
            ("purpose #2", "Answer audits; art7_legal_obligation", null),
            ("new purpose 1", null, "Report to the authority; art7_legal_obligation; CON-7"),
            ("new location 1", null, "PT; backup; Lisbon")
        }, Rows(prompt));
        Assert.Equal(new[] { AgentDataCatalogueTools.AckRemovedKey }, prompt.Acknowledgements);
        var sent = Assert.IsType<DataCatalogueEntryRequest>(f.Register.LastRequest);
        Assert.Equal(new[] { ("PAY SALÁRIES", (LgpdLegalBasis?)LgpdLegalBasis.Art7Contract, (int?)1, (string?)"Clause 5"),
                ("Report to the authority", LgpdLegalBasis.Art7LegalObligation, 2, null) },
            sent.Purposes!.Select(p => (p.Purpose!, p.LegalBasis, p.LegalRequirementId, p.BasisReference)));
        Assert.Equal(new[] { ("BR", (string?)"Data centre 1", (DataLocationPurpose?)DataLocationPurpose.Storage), ("PT", "Lisbon", DataLocationPurpose.Backup) },
            sent.Locations!.Select(l => (l.Country!, l.Region, l.Purpose)));
    }

    [Fact]
    public async Task TestAPlaceLeftOutOfTheListIsShownGoingAndAsksItsBox()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(SaveRecord, RecordSave(f, ("locations", new JsonArray(Item(("country", "BR"), ("purpose", "backup"))))));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[] { ("location #3", "BR; storage; Data centre 1", null), ("new location 1", null, "BR; backup") }, Rows(prompt));
        Assert.Equal(new[] { AgentDataCatalogueTools.AckRemovedKey }, prompt.Acknowledgements);
    }

    [Fact]
    public async Task TestSayingThereIsNoTransferShowsTheMechanismItTakesAwayAndAsksForIt()
    {
        var (rig, f, prompter) = Approved();
        var record = f.Register.RecordOf();
        (record.InternationalTransfer, record.TransferMechanism) = (true, InternationalTransferMechanism.AdequateCountry);

        var kept = await rig.CallAsync(SaveRecord, RecordSave(f, ("notes", "Exported weekly"))); // a mechanism not mentioned stays
        Assert.False(kept.IsError, kept.Body);
        Assert.Equal(InternationalTransferMechanism.AdequateCountry, f.Register.RecordOf().TransferMechanism);
        var answer = await rig.CallAsync(SaveRecord, RecordSave(f, ("international_transfer", false)));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new (string, string?, string?)[] { ("international_transfer", "yes", "no"), ("transfer_mechanism", "adequate_country", null) },
            Rows(prompter.WritePrompts[^1]));
        Assert.Equal(new[] { AgentDataCatalogueTools.AckRemovedKey }, prompter.WritePrompts[^1].Acknowledgements);
        Assert.Null(f.Register.RecordOf().TransferMechanism);
    }

    // ---- what the record says of its data (T362) ----------------------------------------------------------------------------

    [Theory]
    [InlineData("personal_data", "\"sensitive_personal\"")]
    [InlineData("involves_minors", "true")]
    [InlineData("large_volume", "true")]
    [InlineData("strategic_research", "true")]
    public async Task TestSayingTheRecordHoldsMoreSensitiveDataAsksItsBox(string argument, string value)
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(SaveRecord, RecordSave(f, (argument, JsonNode.Parse(value))));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { AgentDataCatalogueTools.AckRaisedKey }, Assert.Single(prompter.WritePrompts).Acknowledgements);
    }

    [Theory]
    [InlineData("personal_data", "\"personal\"")] // still personal, no longer sensitive
    [InlineData("personal_data", "\"not_personal\"")]
    [InlineData("personal_data", "\"anonymised\"")]
    [InlineData("involves_minors", "false")]
    [InlineData("large_volume", "false")]
    [InlineData("strategic_research", "false")]
    public async Task TestSaveDataRecordNeverSaysLessThanTheRecordSays(string argument, string value)
    {
        // NetRisk derives a risk's sensitive-data flag from these marks, and the flag withholds the risk: an agent that could
        // clear one would open to itself what the policy keeps from it. Refused before the user is asked, whatever the policy.
        var (rig, f, prompter) = Approved();
        var record = f.Register.RecordOf();
        (record.PersonalData, record.InvolvesMinors, record.LargeVolume, record.StrategicResearch) = (PersonalDataCategory.SensitivePersonal, true, true, true);

        var answer = await rig.CallAsync(SaveRecord, RecordSave(f, (argument, JsonNode.Parse(value)), ("notes", "Exported weekly")));

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Contains("stays with the user", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("involves_minors", "false")]           // undeclared counts as held, so saying no takes it away
    [InlineData("personal_data", "\"sensitive_personal\"")] // a record with no category counts as every class
    public async Task TestWhatTheRecordNeverDeclaredIsNotDeclaredByAnAgent(string argument, string value)
    {
        var (rig, f, prompter) = Approved();
        f.Register.RecordOf().InvolvesMinors = null;
        if (argument == "personal_data") f.Register.RecordOf().PersonalData = null;

        var answer = await rig.CallAsync(SaveRecord, RecordSave(f, (argument, JsonNode.Parse(value))));

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    // before: category, minors, volume, research -> after; and whether it lowers
    [InlineData(PersonalDataCategory.Personal, false, false, false, PersonalDataCategory.SensitivePersonal, false, false, false, false)]
    [InlineData(PersonalDataCategory.SensitivePersonal, false, false, false, PersonalDataCategory.Personal, false, false, false, true)]
    [InlineData(PersonalDataCategory.Personal, false, false, false, PersonalDataCategory.Anonymised, false, false, false, true)]
    [InlineData(PersonalDataCategory.Anonymised, false, false, false, PersonalDataCategory.NotPersonal, false, false, false, false)]
    [InlineData(PersonalDataCategory.NotPersonal, true, false, false, PersonalDataCategory.SensitivePersonal, false, true, true, true)]
    [InlineData(PersonalDataCategory.NotPersonal, false, true, false, PersonalDataCategory.NotPersonal, true, true, true, false)]
    [InlineData(PersonalDataCategory.NotPersonal, null, false, false, PersonalDataCategory.NotPersonal, false, false, false, true)]
    [InlineData(PersonalDataCategory.NotPersonal, true, false, false, PersonalDataCategory.NotPersonal, null, false, false, false)]
    [InlineData(null, false, false, false, PersonalDataCategory.SensitivePersonal, true, true, true, true)]
    [InlineData(PersonalDataCategory.SensitivePersonal, true, true, true, null, false, false, false, false)]
    public void TestARecordIsLoweredWhenAnyClassItHeldIsGone(PersonalDataCategory? personal, bool? minors, bool volume, bool research,
        PersonalDataCategory? personalAfter, bool? minorsAfter, bool volumeAfter, bool researchAfter, bool lowers)
    {
        static DataRecordSummaryDto Record(PersonalDataCategory? personal, bool? minors, bool volume, bool research) => new()
        {
            Catalogued = true, PersonalData = personal, InvolvesMinors = minors, LargeVolume = volume, StrategicResearch = research
        };

        Assert.Equal(lowers, AgentEntityClassifier.Lowers(Record(personal, minors, volume, research),
            Record(personalAfter, minorsAfter, volumeAfter, researchAfter)));
    }

    [Fact]
    public async Task TestARecordNobodyCataloguedYetStaysWithTheUser()
    {
        // The insert half of the section's upsert. With no policy the tool itself refuses it; with one, the record is withheld.
        var (rig, f, prompter) = Approved();
        f.Register.Records.Add(new DataRecordDto { EntityId = 81, Name = "Mail archive" });
        var arguments = new JsonObject { ["entity_id"] = 81, ["version"] = f.Register.RecordVersion(81), ["personal_data"] = "sensitive_personal" };

        var answer = await rig.CallAsync(SaveRecord, arguments);

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Contains("not catalogued yet", (string?)answer.Structured["message"]);

        var world = new ClassifiedWorld();
        var asked = Approving();
        world.EditArguments(SaveRecord, excluded: false);
        world.Register.Records.Add(new DataRecordDto { EntityId = 32, Name = ClassifiedWorld.Marker });
        var withheld = await world.Rig(asked).CallAsync(SaveRecord, With(With(arguments, "entity_id", 32), "version", world.Register.RecordVersion(32)));

        Assert.Equal(AgentToolErrors.Withheld, withheld.Status);
        Assert.Empty(prompter.WritePrompts);
        Assert.Empty(asked.WritePrompts);
        AssertNothingWritten(f);
        Assert.Empty(world.RegisterWrites);
    }

    // ---- what is refused ----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("personal_data", "\"secret\"", AgentToolErrors.Invalid)]
    [InlineData("involves_minors", "\"yes\"", AgentToolErrors.Invalid)]
    [InlineData("retention_period_months", "-1", AgentToolErrors.Invalid)]
    [InlineData("retention_period_months", "1201", AgentToolErrors.Invalid)]
    [InlineData("retention_reviewed_at", "\"2099-01-01\"", AgentToolErrors.Invalid)] // not in the future
    [InlineData("retention_review_due_at", "\"10/01/2027\"", AgentToolErrors.Invalid)]
    [InlineData("retention_requirement_id", "99", AgentToolErrors.NotFound)]
    [InlineData("transfer_mechanism", "\"adequate_country\"", AgentToolErrors.Invalid)] // the record declares no transfer
    [InlineData("notes", "\"token vault:v1:3:c2VjcmV0LWlk\"", AgentToolErrors.Invalid)]
    [InlineData("purposes", "[]", AgentToolErrors.Invalid)]
    [InlineData("purposes", "[{\"legal_basis\":\"art7_consent\"}]", AgentToolErrors.Invalid)]              // no purpose text
    [InlineData("purposes", "[{\"purpose\":\"Two\\nlines\"}]", AgentToolErrors.Invalid)]
    [InlineData("purposes", "[{\"purpose\":\"Pay salaries\"},{\"purpose\":\"pay salariés\"}]", AgentToolErrors.Invalid)] // one purpose twice
    [InlineData("purposes", "[{\"purpose\":\"Pay salaries\",\"legal_basis\":\"because\"}]", AgentToolErrors.Invalid)]
    [InlineData("purposes", "[{\"purpose\":\"Pay salaries\",\"legal_requirement_id\":99}]", AgentToolErrors.NotFound)]
    [InlineData("locations", "[{\"country\":\"BRA\",\"purpose\":\"storage\"}]", AgentToolErrors.Invalid)]
    [InlineData("locations", "[{\"country\":\"B1\",\"purpose\":\"storage\"}]", AgentToolErrors.Invalid)]
    [InlineData("locations", "[{\"country\":\"BR\"}]", AgentToolErrors.Invalid)]
    [InlineData("locations", "[{\"country\":\"BR\",\"purpose\":\"storage\"},{\"country\":\"br\",\"purpose\":\"storage\"}]", AgentToolErrors.Invalid)]
    [InlineData("processors", "[]", AgentToolErrors.Invalid)]              // read from the third parties' links, never written here
    [InlineData("catalogued", "true", AgentToolErrors.Invalid)]
    [InlineData("entity_id", "99", AgentToolErrors.NotFound)]
    [InlineData("version", "\"rev-0000000000000000\"", AgentToolErrors.Stale)]
    [InlineData("version", "null", AgentToolErrors.Invalid)]
    [InlineData("retention_period_months", "null", AgentToolErrors.Invalid)] // nothing left to change
    public async Task TestSaveDataRecordRefusesABadValueAndWritesNothing(string argument, string value, string status)
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(SaveRecord);
        if (value == "null") arguments.Remove(argument);
        else arguments[argument] = JsonNode.Parse(value);

        var answer = await rig.CallAsync(SaveRecord, arguments);

        Assert.Equal(status, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("data_subjects")]
    [InlineData("data_categories")]
    [InlineData("retention_trigger")]
    [InlineData("retention_basis")]
    [InlineData("notes")]
    [InlineData("purpose")]
    [InlineData("basis_reference")]
    [InlineData("region")]
    public async Task TestAPersonsOwnDataIsRefusedInEveryTextAndNotRepeated(string argument)
    {
        // S52 D13: the catalogue holds kinds of data. The answer says why, and never gives the value back.
        foreach (var value in new[] { "Written by person@example.test", "Holder 000.000.000-00" })
        {
            var (rig, f, prompter) = Approved();
            var arguments = argument switch
            {
                "purpose" => RecordSave(f, ("purposes", new JsonArray(Item(("purpose", value))))),
                "basis_reference" => RecordSave(f, ("purposes", new JsonArray(Item(("purpose", "Pay salaries"), ("basis_reference", value))))),
                "region" => RecordSave(f, ("locations", new JsonArray(Item(("country", "BR"), ("purpose", "storage"), ("region", value))))),
                _ => RecordSave(f, (argument, value))
            };

            var answer = await rig.CallAsync(SaveRecord, arguments);

            Assert.Equal(AgentToolErrors.Invalid, answer.Status);
            Assert.Contains("a person's own data", (string?)answer.Structured["message"]);
            Assert.DoesNotContain(value.Split(' ')[^1], answer.Body, StringComparison.Ordinal);
            Assert.Empty(prompter.WritePrompts);
            AssertNothingWritten(f);
        }
    }

    [Fact]
    public async Task TestSavingADataRecordAsItIsWritesNothingAndAsksNobody()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(SaveRecord, RecordSave(f, ("retention_period_months", 60), ("personal_data", "personal"),
            ("purposes", new JsonArray(Item(("purpose", "Pay salaries")), Item(("purpose", "Answer audits"))))));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("unchanged", (string?)answer.Data!["outcome"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("renamed")]
    [InlineData("deleted")]
    public async Task TestARequirementThatChangedWhileTheDialogWasOpenIsNotCited(string what)
    {
        // The user approved the citation by the requirement's code, which the record's version does not cover.
        var (rig, f, prompter) = Approved();
        prompter.OnWrite = (_, _) =>
        {
            if (what == "renamed") f.Register.RequirementOf(2).Code = "CON-8";
            else f.Register.Requirements.RemoveAll(r => r.Id == 2);
            return Task.FromResult(true);
        };

        var answer = await rig.CallAsync(SaveRecord, RecordSave(f, ("retention_requirement_id", 2)));

        Assert.Equal(what == "renamed" ? AgentToolErrors.Stale : AgentToolErrors.NotFound, answer.Status);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestATextCannotForgeAnotherRowOfTheDialog()
    {
        var (rig, f, prompter) = Approved();
        f.Register.RequirementOf(2).Code = "CON-7\npersonal_data: not personal";

        var answer = await rig.CallAsync(SaveRecord, RecordSave(f, ("retention_requirement_id", 2)));

        Assert.False(answer.IsError, answer.Body);
        Assert.All(Assert.Single(prompter.WritePrompts).Changes, c => Assert.DoesNotContain('\n', c.Before + c.After));
    }
}
