using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using GUIClient.Agents.ReadTools;
using Model.AiGovernance;
using Model.Exceptions;
using Model.ThirdParties;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M106 (T655, T656, S80 D1–D5, D8, O5): the AI model tools. A model is registered, changed with everything the agent did not send
/// carried through, and retired — its deletion — only when no risk is linked to it; its readings are recorded and voided, never
/// edited; and no tool of the catalogue records, voids or reads an override. What they share with the other registers (a declined
/// dialog, a refusal, a lost answer, the version, the data classes) is in <c>AgentEditToolTest.Registers.cs</c>, and who may run
/// them in <c>AgentToolsNeverEscalateTest</c>.
/// </summary>
public partial class AgentEditToolTest
{
    private const string CreateModel = AgentAiModelTools.CreateToolName;
    private const string UpdateModel = AgentAiModelTools.UpdateToolName;
    private const string RetireModel = AgentAiModelTools.RetireToolName;
    private const string SetModelData = AgentAiModelTools.SetDataToolName;
    private const string RecordModelReading = AgentAiModelTools.RecordToolName;
    private const string VoidModelReading = AgentAiModelTools.VoidToolName;
    private const string LinkModelRisk = AgentAiModelTools.LinkToolName;
    private const string UnlinkModelRisk = AgentAiModelTools.UnlinkToolName;
    private static readonly string[] AiModelTools =
        { CreateModel, UpdateModel, RetireModel, SetModelData, RecordModelReading, VoidModelReading, LinkModelRisk, UnlinkModelRisk };

    /// <summary><paramref name="fields"/> sent to <paramref name="tool"/> for model <paramref name="id"/>, at its version now.</summary>
    private static JsonObject OfModel(AgentEditFixtures f, int id, params (string Name, JsonNode? Value)[] fields)
    {
        var arguments = new JsonObject { ["model_id"] = id, ["version"] = f.Register.AiModelVersion(id) };
        foreach (var (name, value) in fields) arguments[name] = value;
        return arguments;
    }

    private static JsonObject ModelUpdate(AgentEditFixtures f, params (string Name, JsonNode? Value)[] fields) => OfModel(f, 1, fields);

    /// <summary><paramref name="value"/> put on the tool's own arguments: JSON, or "null" for an argument left out.</summary>
    private static JsonObject Changed(JsonObject arguments, string argument, string value)
    {
        if (value == "null") arguments.Remove(argument);
        else arguments[argument] = JsonNode.Parse(value);
        return arguments;
    }

    private static (string Field, string? Before, string? After)[] Unquoted(WritePrompt prompt) =>
        Rows(prompt).Select(r => (r.Field, r.Before?.Replace("“", "").Replace("”", ""), r.After?.Replace("“", "").Replace("”", ""))).ToArray();

    // ---- create_ai_model (T655) ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestCreateAiModelShowsItsWholeRecordAndStartsWithNoRiskAndNoReading()
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(CreateModel);
        foreach (var (name, value) in new (string, JsonNode)[]
                 {
                     ("source", "vendor"), ("third_party_id", 2), ("model_version_since", "2026-01-10"), ("status", "pilot"), ("risk_tier", "limited"),
                     ("human_oversight", "every_output"), ("owner_id", 5), ("entity_id", 1), ("notes", "Reviewed every quarter")
                 }) arguments[name] = value;

        var answer = await rig.CallAsync(CreateModel, arguments);

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.True(prompt.NewItem);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("name", null, "Invoice matching model"), ("purpose", null, "Matches invoices to orders"), ("kind", null, "classification"),
            ("source", null, "vendor"), ("model_version", null, "1.0"), ("status", null, "pilot"), ("risk_tier", null, "limited"),
            ("human_oversight", null, "every_output"), ("max_evaluation_age_days", null, "180"), ("notes", null, "Reviewed every quarter"),
            ("model_version_since", null, "2026-01-10"), ("third_party", null, "Supplier B"), ("owner", null, "Bruno Reis"), ("entity", null, "Payroll (#1)")
        }, Rows(prompt));
        Assert.Equal(AgentAiModelTools.CreateSideEffectsKey, prompt.SideEffectsKey);
        var created = f.Register.Models.Single(m => m.Name == "Invoice matching model");
        Assert.Equal((AiModelStatus.Pilot, 2, 5, 1, AgentRegisterFake.Day(10).Date),
            (created.Status, created.ThirdPartyId!.Value, created.OwnerId!.Value, created.EntityId!.Value, created.VersionSince!.Value));
        Assert.Equal((0, 0, (DateTime?)null), (created.Risks.Count, created.Data.Count, created.DataDeclaredAt));
        Assert.Equal(("created", AgentItemKinds.AiModel, created.Id, f.Register.AiModelVersion(created.Id)),
            ((string?)answer.Data!["outcome"], (string?)answer.Data!["item_type"], (int)answer.Data!["item_id"]!, (string?)answer.Data!["version"]));
    }

    [Fact]
    public async Task TestCreateAiModelIsProposedByDefaultAndSaysSo()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(CreateModel, f.ArgumentsFor(CreateModel));

        Assert.False(answer.IsError, answer.Body);
        Assert.Contains(("status", (string?)null, (string?)"proposed"), Rows(Assert.Single(prompter.WritePrompts)));
        // Nothing the agent did not declare is declared for it: no tier, no oversight and no start.
        var sent = Assert.IsType<AiModelRequest>(f.Register.LastRequest);
        Assert.Equal((AiModelStatus.Proposed, (AiModelRiskTier?)null, (AiHumanOversight?)null, (DateTime?)null),
            (sent.Status!.Value, sent.RiskTier, sent.HumanOversight, sent.VersionSince));
    }

    [Fact]
    public async Task TestCreateAiModelTwiceAnswersTheExistingOneAndWritesOnce()
    {
        var (rig, f, prompter) = Approved();

        var first = await rig.CallAsync(CreateModel, f.ArgumentsFor(CreateModel));
        var again = await rig.CallAsync(CreateModel, With(f.ArgumentsFor(CreateModel), "name", "  invoice MATCHING model "));

        Assert.False(again.IsError, again.Body);
        Assert.Equal(("already_exists", (int)first.Data!["item_id"]!, (string?)first.Data!["version"]),
            ((string?)again.Data!["outcome"], (int)again.Data!["item_id"]!, (string?)again.Data!["version"]));
        Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[] { "CREATE ai model" }, f.Register.Writes);

        // A retired model keeps its name: the server's uniqueness covers it, so it is answered, never registered twice.
        f.Register.ModelOf(2).Status = AiModelStatus.Retired;
        var retired = await rig.CallAsync(CreateModel, With(f.ArgumentsFor(CreateModel), "name", "Ticket triage model"));
        Assert.Equal(("already_exists", 2), ((string?)retired.Data!["outcome"], (int)retired.Data!["item_id"]!));
        Assert.Single(f.Register.Writes);
    }

    [Fact]
    public async Task TestAnExistingModelThatCannotBeReadBackIsStillAnsweredWithoutAVersion()
    {
        var (rig, f, prompter) = Approved();
        f.Register.AiModels.GetModelAsync(2).Returns(_ => Task.FromException<AiModelDto>(new HttpRequestException("connection reset")));

        var answer = await rig.CallAsync(CreateModel, With(f.ArgumentsFor(CreateModel), "name", "Ticket triage model"));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(("already_exists", 2), ((string?)answer.Data!["outcome"], (int)answer.Data!["item_id"]!));
        Assert.Null(answer.Data!["version"]);
        Assert.Empty(prompter.WritePrompts);
    }

    [Theory]
    [InlineData("name", "null", AgentToolErrors.Invalid)]
    [InlineData("purpose", "null", AgentToolErrors.Invalid)]
    [InlineData("kind", "null", AgentToolErrors.Invalid)]
    [InlineData("source", "null", AgentToolErrors.Invalid)]
    [InlineData("model_version", "null", AgentToolErrors.Invalid)]
    [InlineData("max_evaluation_age_days", "null", AgentToolErrors.Invalid)]
    [InlineData("name", "\"Two\\nlines\"", AgentToolErrors.Invalid)]
    [InlineData("model_version", "\"Two\\nlines\"", AgentToolErrors.Invalid)]
    [InlineData("kind", "\"oracle\"", AgentToolErrors.Invalid)]
    [InlineData("source", "\"borrowed\"", AgentToolErrors.Invalid)]
    [InlineData("status", "\"retired\"", AgentToolErrors.Invalid)]              // retire_ai_model's alone, with a reason
    [InlineData("risk_tier", "\"unacceptable\"", AgentToolErrors.Invalid)]
    [InlineData("human_oversight", "\"none\"", AgentToolErrors.Invalid)]
    [InlineData("max_evaluation_age_days", "0", AgentToolErrors.Invalid)]
    [InlineData("max_evaluation_age_days", "1097", AgentToolErrors.Invalid)]
    [InlineData("model_version_since", "\"2099-01-01\"", AgentToolErrors.Invalid)] // not in the future
    [InlineData("model_version_since", "\"01/02/2026\"", AgentToolErrors.Invalid)]
    [InlineData("notes", "\"token vault:v1:3:c2VjcmV0LWlk\"", AgentToolErrors.Invalid)]
    [InlineData("third_party_id", "2", AgentToolErrors.Invalid)]                // an in-house model has no vendor
    [InlineData("owner_id", "99", AgentToolErrors.NotFound)]                    // not on list_risk_assignees
    [InlineData("entity_id", "99", AgentToolErrors.NotFound)]
    [InlineData("data", "[]", AgentToolErrors.Invalid)]                         // declared with its own tool
    [InlineData("override_rate", "0.1", AgentToolErrors.Invalid)]
    public async Task TestCreateAiModelRefusesABadValueAndWhatItDoesNotTake(string argument, string value, string status)
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(CreateModel, Changed(f.ArgumentsFor(CreateModel), argument, value));

        Assert.Equal((argument, status), (argument, answer.Status));
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    /// <summary>Every free text of the inventory's tools: (tool, argument).</summary>
    public static TheoryData<string, string> InventoryTexts() => new()
    {
        { CreateModel, "name" }, { CreateModel, "purpose" }, { CreateModel, "model_version" }, { CreateModel, "notes" },
        { UpdateModel, "name" }, { UpdateModel, "purpose" }, { UpdateModel, "model_version" }, { UpdateModel, "notes" },
        { RetireModel, "reason" }, { RecordModelReading, "method" }, { RecordModelReading, "evidence_reference" },
        { VoidModelReading, "reason" }, { LinkModelRisk, "note" }
    };

    [Theory]
    [MemberData(nameof(InventoryTexts))]
    public async Task TestATextThatCarriesAPersonsOwnDataIsRefusedWithoutRepeatingIt(string tool, string argument)
    {
        // S52 D13, as AiGovernanceService refuses it: told before the user is asked, and never echoed.
        foreach (var personal in new[] { "Reported by someone@example.com", "Case of 000.000.000-00" })
        {
            var (rig, f, prompter) = Approved();

            var answer = await rig.CallAsync(tool, With(f.ArgumentsFor(tool), argument, personal));

            Assert.Equal(AgentToolErrors.Invalid, answer.Status);
            Assert.Contains($"'{argument}'", (string?)answer.Structured["message"]);
            Assert.DoesNotContain("someone@example.com", answer.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("000.000", answer.Body, StringComparison.Ordinal);
            Assert.Empty(prompter.WritePrompts);
            AssertNothingWritten(f);
        }
    }

    [Theory]
    [InlineData(CreateModel)]
    [InlineData(UpdateModel)]
    public async Task TestANameAWithheldModelHasIsRefusedWithoutSayingWhichOneItIs(string tool)
    {
        var world = new ClassifiedWorld();
        var prompter = Approving();
        var arguments = With(world.EditArguments(tool, excluded: false), "name", "Invoice matching model");
        world.Register.Models.Add(new AiModelDto { Id = 77, Name = "INVOICE matching model", EntityId = 30 });

        var answer = await world.Rig(prompter).CallAsync(tool, arguments);

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.DoesNotContain("77", answer.Body, StringComparison.Ordinal);
        Assert.Empty(prompter.WritePrompts);
        Assert.Empty(world.RegisterWrites);
    }

    [Fact]
    public async Task TestAnAiModelTheServerFilesUnderAWithheldEntityReturnsNoIdOrVersion()
    {
        // AiModel is IEntityScoped: a user with a single entity claim gets it filed there, here the clinic (withheld).
        var world = new ClassifiedWorld();
        var arguments = world.EditArguments(CreateModel, excluded: false);
        arguments.Remove("entity_id");
        world.Register.FileNewItemsUnder = 20;

        var answer = await world.Rig(Approving()).CallAsync(CreateModel, arguments);

        Assert.False(answer.IsError, answer.Body); // it exists: never "nothing was written"
        Assert.Equal(McpDispatcher.CreatedWithheld, answer.Status);
        Assert.Null(answer.Structured["item_id"]);
        Assert.Null(answer.Structured["version"]);
        Assert.Single(world.RegisterWrites);
    }

    // ---- the vendor (T655) ----------------------------------------------------------------------------------------------------

    /// <summary>A call that names Supplier B as the vendor.</summary>
    private static JsonObject NamingAVendor(AgentEditFixtures f, string tool) =>
        With(With(f.ArgumentsFor(tool), "source", "vendor"), "third_party_id", 2);

    [Theory]
    [InlineData(CreateModel)]
    [InlineData(UpdateModel)]
    public async Task TestAVendorThisUserMayNotReadIsRefusedByTheServer(string tool)
    {
        // ai_governance_manage alone does not open GET /ThirdParties/{id}: the call is refused, and one without a vendor goes through.
        var (rig, f, prompter) = Approved();
        f.Register.ThirdParties.GetThirdPartyAsync(Arg.Any<int>()).Returns(_ => Task.FromException<ThirdPartyDto>(
            new InvalidHttpRequestException("server text about Supplier B", "/x", "GET") { StatusCode = HttpStatusCode.Forbidden }));

        var refused = await rig.CallAsync(tool, NamingAVendor(f, tool));

        Assert.Equal(AgentToolErrors.Refused, refused.Status);
        Assert.DoesNotContain("Supplier B", refused.Body, StringComparison.Ordinal);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
        // Model 1 already names its vendor: a change that leaves it alone reads no third party.
        var without = await rig.CallAsync(tool, f.ArgumentsFor(tool));
        Assert.False(without.IsError, without.Body);
    }

    [Theory]
    [InlineData(CreateModel)]
    [InlineData(UpdateModel)]
    public async Task TestAWithheldOrUnknownVendorRefusesTheCall(string tool)
    {
        var world = new ClassifiedWorld();
        var prompter = Approving();
        var arguments = With(With(world.EditArguments(tool, excluded: false), "source", "vendor"), "third_party_id", 2);
        world.Register.PartyOf(2).EntityId = 30;

        var withheld = await world.Rig(prompter).CallAsync(tool, arguments);
        var unknown = await world.Rig(prompter).CallAsync(tool, With(arguments, "third_party_id", 99));

        Assert.Equal((AgentToolErrors.Withheld, AgentToolErrors.NotFound), (withheld.Status, unknown.Status));
        Assert.DoesNotContain("supplier", withheld.Body, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(prompter.WritePrompts);
        Assert.Empty(world.RegisterWrites);
    }

    [Theory]
    [InlineData(CreateModel, "vendor")]
    [InlineData(CreateModel, "entity")]
    [InlineData(CreateModel, "owner")]
    [InlineData(UpdateModel, "vendor")]
    [InlineData(UpdateModel, "entity")]
    [InlineData(UpdateModel, "owner")]
    public async Task TestWhatTheModelNamesRenamedWhileTheDialogWasOpenIsNotWhatTheUserSaw(string tool, string what)
    {
        // None of the three is in the model's version, and the user approved them by name.
        var (rig, f, prompter) = Approved();
        prompter.OnWrite = (_, _) =>
        {
            if (what == "vendor") f.Register.PartyOf(2).Name = "Supplier Z";
            else if (what == "owner") f.Assignees.Single(p => p.Id == 5).Name = "Someone Else";
            else f.Billing.EntitiesProperties.Single(p => p.Type == "name").Value = "Invoicing";
            return Task.FromResult(true);
        };
        var arguments = what switch
        {
            "vendor" => NamingAVendor(f, tool),
            "owner" => With(f.ArgumentsFor(tool), "owner_id", 5),
            _ => With(f.ArgumentsFor(tool), "entity_id", 2)
        };

        var answer = await rig.CallAsync(tool, arguments);

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- update_ai_model (T655) -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestUpdateAiModelSendsTheWholeRecordAndChangesOnlyWhatWasSent()
    {
        var (rig, f, prompter) = Approved();
        var before = f.Register.ModelOf(1);
        var expected = new AiModelRequest
        {
            Name = "Payment screening", Purpose = before.Purpose, Kind = before.Kind, Source = before.Source, ThirdPartyId = 1, Version = "2.1",
            VersionSince = before.VersionSince, Status = AiModelStatus.Production, RiskTier = AiModelRiskTier.High,
            HumanOversight = AiHumanOversight.EveryOutput, OwnerId = 5, EntityId = 1, MaxEvaluationAgeDays = 180, Notes = before.Notes
        };

        var answer = await rig.CallAsync(UpdateModel, ModelUpdate(f, ("name", "Payment screening"), ("human_oversight", "every_output"),
            ("max_evaluation_age_days", 180), ("owner_id", 5)));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("name", "Payment screening model", "Payment screening"), ("human_oversight", "sampled", "every_output"),
            ("max_evaluation_age_days", "365", "180"), ("owner", "Ana Lima", "Bruno Reis")
        }, Rows(prompt));
        Assert.Empty(prompt.Acknowledgements ?? Array.Empty<string>()); // it asks more of the model, not less
        Assert.Equal(AgentAiModelTools.UpdateSideEffectsKey, prompt.SideEffectsKey);
        // The purpose and the notes carry a vault reference no agent is shown: they go back as they were.
        Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(Assert.IsType<AiModelRequest>(f.Register.LastRequest)));
        Assert.Equal((AgentRegisterFake.Day(4), 1, 1),
            (f.Register.ModelOf(1).VersionSince!.Value, f.Register.ModelOf(1).Data.Count, f.Register.ModelOf(1).Risks.Count));
        Assert.Equal(new[] { "name", "human_oversight", "max_evaluation_age_days", "owner" },
            answer.Data!["changed_fields"]!.AsArray().Select(n => (string)n!));
    }

    [Fact]
    public async Task TestUpdateAiModelRefusesNothingToChangeAStaleVersionAndAnUnknownOneAndSkipsNoChange()
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(UpdateModel);

        var nothing = await rig.CallAsync(UpdateModel, ModelUpdate(f));
        var stale = await rig.CallAsync(UpdateModel, With(arguments, "version", "rev-0000000000000000"));
        var unknown = await rig.CallAsync(UpdateModel, With(arguments, "model_id", 99));
        var unversioned = await rig.CallAsync(UpdateModel, Changed(f.ArgumentsFor(UpdateModel), "version", "null"));
        var same = await rig.CallAsync(UpdateModel, ModelUpdate(f, ("status", "production"), ("model_version", "2.1"), ("owner_id", 4)));

        Assert.Equal((AgentToolErrors.Invalid, AgentToolErrors.Stale, AgentToolErrors.NotFound, AgentToolErrors.Invalid),
            (nothing.Status, stale.Status, unknown.Status, unversioned.Status));
        Assert.False(same.IsError, same.Body);
        Assert.Equal("unchanged", (string?)same.Data!["outcome"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("status", "\"retired\"")]
    [InlineData("source", "\"open_source\"")] // it still names its vendor, which no tool takes away
    [InlineData("model_version_since", "\"2099-01-01\"")]
    [InlineData("max_evaluation_age_days", "1097")]
    [InlineData("purpose", "\"\"")]           // no tool clears a field
    [InlineData("risks", "[1]")]
    public async Task TestUpdateAiModelRefusesABadValueAndWhatAnotherToolDoes(string argument, string value)
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(UpdateModel, ModelUpdate(f, (argument, JsonNode.Parse(value))));

        Assert.Equal((argument, AgentToolErrors.Invalid), (argument, answer.Status));
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAnInHouseModelTakesNoVendorUntilItsSourceSaysSo()
    {
        var (rig, f, prompter) = Approved();

        var refused = await rig.CallAsync(UpdateModel, OfModel(f, 2, ("third_party_id", 2)));
        Assert.Equal(AgentToolErrors.Invalid, refused.Status);
        Assert.Contains("'third_party_id'", (string?)refused.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);

        var answer = await rig.CallAsync(UpdateModel, OfModel(f, 2, ("third_party_id", 2), ("source", "vendor")));
        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new (string, string?, string?)[] { ("source", "in_house", "vendor"), ("third_party", null, "Supplier B") },
            Rows(Assert.Single(prompter.WritePrompts)));
        Assert.Equal((AiModelSource.Vendor, 2), (f.Register.ModelOf(2).Source, f.Register.ModelOf(2).ThirdPartyId!.Value));
    }

    [Fact]
    public async Task TestANewModelVersionStartsItsEvaluationAgainAndTheUserTicksIt()
    {
        // S53 D3: the start of the version replaced is not the new one's, so it is never sent back with it.
        var (rig, f, prompter) = Approved();
        var evaluated = (await ReadAsync(f, "get_ai_model", new JsonObject { ["model_id"] = 1 }))["evaluation"]!;
        Assert.Equal("incomplete", (string?)evaluated["state"]);

        var answer = await rig.CallAsync(UpdateModel, ModelUpdate(f, ("model_version", "3.0")));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("model_version", "2.1", "3.0"), ("model_version_since", "2026-01-04 09:00:00 UTC", "when this change is made")
        }, Rows(prompt));
        Assert.Equal(new[] { AgentAiModelTools.AckEvaluationRestartsKey }, prompt.Acknowledgements);
        Assert.Null(Assert.IsType<AiModelRequest>(f.Register.LastRequest).VersionSince);
        Assert.True(f.Register.ModelOf(1).VersionSince > AgentRegisterFake.Day(31));
        Assert.Equal("not_evaluated", (string?)(await ReadAsync(f, "get_ai_model", new JsonObject { ["model_id"] = 1 }))["evaluation"]!["state"]);
        Assert.Equal(3, f.Register.ModelReadings.Count(r => r.VoidedAt is null)); // the readings stay: they are of the version before
    }

    [Theory]
    [InlineData("2026-01-20", true)]
    [InlineData("2026-01-04T09:00:00Z", false)] // the very moment the version it replaces came into use
    [InlineData("2026-01-02", false)]
    public async Task TestANewModelVersionStartsAfterTheOneItReplaces(string since, bool accepted)
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(UpdateModel, ModelUpdate(f, ("model_version", "3.0"), ("model_version_since", since)));

        if (!accepted)
        {
            Assert.Equal(AgentToolErrors.Invalid, answer.Status);
            Assert.Contains("'model_version_since'", (string?)answer.Structured["message"]);
            Assert.Empty(prompter.WritePrompts);
            AssertNothingWritten(f);
            return;
        }
        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new DateTime(2026, 1, 20, 0, 0, 0, DateTimeKind.Utc), Assert.IsType<AiModelRequest>(f.Register.LastRequest).VersionSince);
        Assert.Equal(new[] { AgentAiModelTools.AckEvaluationRestartsKey }, Assert.Single(prompter.WritePrompts).Acknowledgements);
    }

    [Fact]
    public async Task TestMovingTheStartOfTheSameVersionAlsoAsksTheBoxSinceItDropsReadings()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(UpdateModel, ModelUpdate(f, ("model_version_since", "2026-01-11")));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[] { ("model_version_since", "2026-01-04 09:00:00 UTC", "2026-01-11") }, Rows(prompt));
        Assert.Equal(new[] { AgentAiModelTools.AckEvaluationRestartsKey }, prompt.Acknowledgements);
    }

    [Theory]
    [InlineData(1, "risk_tier", "\"limited\"", true)]
    [InlineData(1, "human_oversight", "\"no_review\"", true)]
    [InlineData(1, "max_evaluation_age_days", "366", true)]
    [InlineData(1, "status", "\"proposed\"", true)]          // out of use: the panel stops counting it
    [InlineData(1, "human_oversight", "\"every_output\"", false)]
    [InlineData(1, "max_evaluation_age_days", "90", false)]
    [InlineData(1, "status", "\"pilot\"", false)]            // still in use
    // Model 2 declares neither: undeclared is held to high and read as reviewed, so only less than that asks less.
    [InlineData(2, "risk_tier", "\"high\"", false)]
    [InlineData(2, "risk_tier", "\"limited\"", true)]
    [InlineData(2, "human_oversight", "\"sampled\"", false)]
    [InlineData(2, "human_oversight", "\"no_review\"", true)]
    [InlineData(2, "status", "\"production\"", false)]
    public async Task TestAChangeThatAsksLessOfTheModelAsksABox(int model, string argument, string value, bool relaxes)
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(UpdateModel, OfModel(f, model, (argument, JsonNode.Parse(value))));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(relaxes ? new[] { AgentAiModelTools.AckRelaxedKey } : Array.Empty<string>(),
            Assert.Single(prompter.WritePrompts).Acknowledgements ?? Array.Empty<string>());
    }

    [Fact]
    public async Task TestAModelIsNotRenamedToAnothersNameAndMayChangeOnlyItsLetters()
    {
        var (rig, f, prompter) = Approved();

        var taken = await rig.CallAsync(UpdateModel, ModelUpdate(f, ("name", "ticket triage MODEL")));
        Assert.Equal(AgentToolErrors.RefusedByRule, taken.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);

        var recased = await rig.CallAsync(UpdateModel, ModelUpdate(f, ("name", "PAYMENT screening model")));
        Assert.False(recased.IsError, recased.Body);
        Assert.Equal("PAYMENT screening model", f.Register.ModelOf(1).Name);
    }

    [Fact]
    public async Task TestAnAiModelIsNotMovedToAWithheldEntity()
    {
        var world = new ClassifiedWorld();
        var prompter = Approving();
        var arguments = With(world.EditArguments(UpdateModel, excluded: false), "entity_id", 20);

        var answer = await world.Rig(prompter).CallAsync(UpdateModel, arguments);

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        Assert.Empty(prompter.WritePrompts);
        Assert.Empty(world.RegisterWrites);
    }

    // ---- a retired model is evidence ----------------------------------------------------------------------------------------

    [Theory]
    [InlineData(UpdateModel)]
    [InlineData(SetModelData)]
    [InlineData(RecordModelReading)]
    [InlineData(VoidModelReading)]
    [InlineData(LinkModelRisk)]
    [InlineData(UnlinkModelRisk)] // the server lets it go: the links are part of why a retired model is kept
    public async Task TestARetiredModelTakesNoChange(string tool)
    {
        var (rig, f, prompter) = Approved();
        foreach (var model in f.Register.Models) model.Status = AiModelStatus.Retired;

        var answer = await rig.CallAsync(tool, f.ArgumentsFor(tool));

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Contains("kept as evidence", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- set_ai_model_data (T655) ---------------------------------------------------------------------------------------------

    private const int PublicPrices = 81;

    private static JsonObject Declaring(AgentEditFixtures f, int model, params (int Entity, string Usage)[] uses) =>
        OfModel(f, model, ("data", new JsonArray(uses.Select(use => (JsonNode)AgentRegisterFake.DataUse(use.Entity, use.Usage)).ToArray())));

    [Fact]
    public async Task TestSetAiModelDataReplacesTheListAndShowsEachRecordByName()
    {
        var (rig, f, prompter) = Approved();
        f.AddEntity(PublicPrices, "organizationData", "Public prices", 4);

        var answer = await rig.CallAsync(SetModelData, Declaring(f, 1, (PublicPrices, "training"), (PublicPrices, "evaluation")));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("data record #80", "Payroll records (#80): input", null), ("data record #81", null, "Public prices (#81): training, evaluation")
        }, Unquoted(prompt));
        Assert.Equal(new[] { AgentAiModelTools.AckDataRemovedKey }, prompt.Acknowledgements);
        Assert.Equal(AgentAiModelTools.SetDataSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(new[] { (81, AiModelDataUsage.Training), (81, AiModelDataUsage.Evaluation) },
            f.Register.ModelOf(1).Data.Select(d => (d.EntityId, d.Usage)));
        Assert.Equal(("updated", f.Register.AiModelVersion()), ((string?)answer.Data!["outcome"], (string?)answer.Data!["version"]));
        Assert.DoesNotContain("Public prices", answer.Body, StringComparison.Ordinal);
        Assert.Empty(f.DeletedEntities); // the records themselves stay
    }

    [Fact]
    public async Task TestAddingAUseKeepsTheOthersAndAsksNoBox()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(SetModelData, f.ArgumentsFor(SetModelData)); // input kept, output added

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[] { ("data record #80", "Payroll records (#80): input", "Payroll records (#80): input, output") },
            Unquoted(prompt));
        Assert.Empty(prompt.Acknowledgements ?? Array.Empty<string>());
        Assert.Contains(f.Register.ModelOf(1).Data, d => d is { Id: 1, Usage: AiModelDataUsage.Input }); // the use kept keeps its id
    }

    [Theory]
    [InlineData(2, "data_declared", false)] // the first declaration may be that it uses none
    [InlineData(1, "data record #80", true)]
    public async Task TestAnEmptyListDeclaresThatTheModelUsesNoData(int model, string field, bool removes)
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(SetModelData, Declaring(f, model));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(field, Assert.Single(prompt.Changes).Field);
        Assert.Equal(removes ? new[] { AgentAiModelTools.AckDataRemovedKey } : Array.Empty<string>(), prompt.Acknowledgements ?? Array.Empty<string>());
        Assert.Empty(Assert.IsType<AiModelDataRequest>(f.Register.LastRequest).Data!); // sent empty, never left out
        Assert.NotNull(f.Register.ModelOf(model).DataDeclaredAt);
    }

    [Fact]
    public async Task TestDeclaringTheSameDataAgainWritesNothingAndAsksNobody()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(SetModelData, Declaring(f, 1, (80, "input")));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("unchanged", (string?)answer.Data!["outcome"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("data", "null", AgentToolErrors.Invalid)] // left out is not empty
    [InlineData("data", "[{\"entity_id\":80,\"usage\":\"input\"},{\"entity_id\":80,\"usage\":\"input\"}]", AgentToolErrors.Invalid)]
    [InlineData("data", "[{\"entity_id\":80}]", AgentToolErrors.Invalid)]
    [InlineData("data", "[{\"entity_id\":80,\"usage\":\"storage\"}]", AgentToolErrors.Invalid)]
    [InlineData("data", "[{\"entity_id\":80,\"usage\":\"input\",\"note\":\"x\"}]", AgentToolErrors.Invalid)]
    [InlineData("data", "[{\"entity_id\":1,\"usage\":\"input\"}]", AgentToolErrors.RefusedByRule)] // an application, no data record
    [InlineData("data", "[{\"entity_id\":99,\"usage\":\"input\"}]", AgentToolErrors.NotFound)]
    [InlineData("version", "\"rev-0000000000000000\"", AgentToolErrors.Stale)]
    [InlineData("model_id", "99", AgentToolErrors.NotFound)]
    public async Task TestSetAiModelDataRefusesABadList(string argument, string value, string status)
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(SetModelData, Changed(f.ArgumentsFor(SetModelData), argument, value));

        Assert.Equal(status, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData(true)]  // the model uses the health records already: a list that cannot name them would remove them
    [InlineData(false)] // the call names them
    public async Task TestADeclarationThatTouchesAWithheldRecordIsRefusedWhole(bool held)
    {
        var world = new ClassifiedWorld();
        var prompter = Approving();
        var arguments = world.EditArguments(SetModelData, excluded: false);
        if (held) world.Register.ModelOf(1).Data.Add(new AiModelDataLinkDto { Id = 9, EntityId = 30, Name = ClassifiedWorld.Marker, Usage = AiModelDataUsage.Training });
        else arguments["data"] = new JsonArray(AgentRegisterFake.DataUse(30, "input"));
        arguments["version"] = world.Register.AiModelVersion();

        var answer = await world.Rig(prompter).CallAsync(SetModelData, arguments);

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("30", answer.Body, StringComparison.Ordinal);
        Assert.Empty(prompter.WritePrompts);
        Assert.Empty(world.RegisterWrites);
    }

    // ---- retire_ai_model (T655, S80 D8) -----------------------------------------------------------------------------------------

    [Theory]
    [InlineData(AiModelStatus.Proposed, "proposed")]
    [InlineData(AiModelStatus.Production, "production")]
    public async Task TestRetireAiModelShowsWhatIsKeptAndAsksAnotherBoxWhenItIsInUse(AiModelStatus was, string shown)
    {
        var (rig, f, prompter) = Approved();
        f.Register.ModelOf(2).Status = was;
        f.Register.ModelOf(2).Data.Add(new AiModelDataLinkDto { Id = 8, EntityId = 80, Name = "Payroll records", Usage = AiModelDataUsage.Training });

        var answer = await rig.CallAsync(RetireModel, f.ArgumentsFor(RetireModel));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("status", shown, "retired"), ("linked_risks", "0", "0"), ("data_uses", "1", "1, kept"), ("reason", null, AgentRegisterFake.ReasonText)
        }, Rows(prompt));
        Assert.Equal(was == AiModelStatus.Production
            ? new[] { AgentAiModelTools.AckRetirePermanentKey, AgentAiModelTools.AckRetireInUseKey }
            : new[] { AgentAiModelTools.AckRetirePermanentKey }, prompt.Acknowledgements);
        Assert.Equal(AgentAiModelTools.RetireSideEffectsKey, prompt.SideEffectsKey);
        // Retired, never deleted: the row, its reason and its data stay as evidence, and no deletion is audited.
        Assert.Equal(AgentDeletionContract.RetiredOutcome, (string?)answer.Data!["outcome"]);
        var row = f.Register.ModelOf(2);
        Assert.Equal((AiModelStatus.Retired, AgentRegisterFake.ReasonText, 1), (row.Status, row.RetireReason, row.Data.Count));
        Assert.DoesNotContain(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolDeleted);
    }

    /// <summary>Retires model 1, linked to risk 1 and to <paramref name="hidden"/> risks this user may not see.</summary>
    private static JsonObject RetiringTheLinkedModel(AgentEditFixtures f, int hidden = 0)
    {
        f.Register.ModelOf(1).HiddenRiskCount = hidden;
        return OfModel(f, 1, ("expected_dependant_count", 1 + hidden), ("reason", AgentRegisterFake.ReasonText));
    }

    [Theory]
    [InlineData(0, "1 (#1)", "1, kept as evidence but no longer counted")]
    [InlineData(2, "3 (#1, 2 you may not see)", "3, kept as evidence but no longer counted")]
    public async Task TestRetiringALinkedAiModelShowsItsRisksByIdAndAsksTheirBox(int hidden, string shown, string becomes)
    {
        var (rig, f, prompter) = Approved();
        f.Register.ModelOf(1).Status = AiModelStatus.Proposed;

        var answer = await rig.CallAsync(RetireModel, RetiringTheLinkedModel(f, hidden));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(("linked_risks", shown, becomes), Rows(prompt).Single(r => r.Item1 == "linked_risks"));
        Assert.Equal(new[] { AgentAiModelTools.AckRetirePermanentKey, AgentAiModelTools.AckRetireRisksKey }, prompt.Acknowledgements);
        // The risk is told by id alone, in the dialog and to the agent (S80 D3).
        Assert.DoesNotContain("Ransomware", string.Join("|", Rows(prompt)), StringComparison.Ordinal);
        Assert.DoesNotContain("Ransomware", answer.Body, StringComparison.Ordinal);
        // The links are not removed: the retired model keeps them as evidence.
        Assert.Equal(AgentDeletionContract.RetiredOutcome, (string?)answer.Data!["outcome"]);
        var row = f.Register.ModelOf(1);
        Assert.Equal((AiModelStatus.Retired, AgentRegisterFake.ReasonText), (row.Status, row.RetireReason));
        Assert.Equal(1, Assert.Single(row.Risks).RiskId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TestALinkedAiModelIsRetiredOnlyWhenTheRisksBoxIsTickedToo(bool ticked)
    {
        // The user ticks every other box and, or not, the risks' one; the dialog's own rule says whether Approve may be clicked.
        var f = new AgentEditFixtures();
        var prompter = new ScriptedPrompter
        {
            OnWrite = (prompt, _) => Task.FromResult(AgentWriteApproval.CanApprove(armDelayElapsed: true,
                prompt.Acknowledgements!.Count(box => ticked || box != AgentAiModelTools.AckRetireRisksKey), prompt.Acknowledgements!.Count))
        };
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var answer = await rig.CallAsync(RetireModel, RetiringTheLinkedModel(f));

        // In use and linked: each asks a box of its own, after the permanence.
        Assert.Equal(new[] { AgentAiModelTools.AckRetirePermanentKey, AgentAiModelTools.AckRetireInUseKey, AgentAiModelTools.AckRetireRisksKey },
            Assert.Single(prompter.WritePrompts).Acknowledgements);
        Assert.Equal(ticked, f.Register.ModelOf(1).Status == AiModelStatus.Retired);
        if (ticked)
        {
            Assert.False(answer.IsError, answer.Body);
            return;
        }
        Assert.Equal(AgentToolErrors.WriteDenied, answer.Status);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAModelLinkedOnlyToRisksTheUserMayNotSeeCountsThemAndAsksTheBox()
    {
        var (rig, f, prompter) = Approved();
        f.Register.ModelOf(2).HiddenRiskCount = 1;

        var answer = await rig.CallAsync(RetireModel, With(f.ArgumentsFor(RetireModel), "expected_dependant_count", 1));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Contains(("linked_risks", "1 (1 you may not see)", "1, kept as evidence but no longer counted"), Rows(prompt));
        Assert.Contains(AgentAiModelTools.AckRetireRisksKey, prompt.Acknowledgements!);
        Assert.Equal(AiModelStatus.Retired, f.Register.ModelOf(2).Status);
    }

    [Fact]
    public async Task TestALinkedAiModelIsRetiredByAUserWhoMayNotReadTheRiskRegister()
    {
        // ai_governance_manage without riskmanagement: GET /Risks answers 403. With no policy active there is nothing to classify.
        var (rig, f, prompter) = Approved();
        f.Risks.GetAllRisksAsync(Arg.Any<bool>()).Returns<Task<List<Risk>>>(_ =>
            throw new InvalidHttpRequestException("Forbidden", "/Risks", "GET") { StatusCode = HttpStatusCode.Forbidden });

        var answer = await rig.CallAsync(RetireModel, RetiringTheLinkedModel(f));

        Assert.False(answer.IsError, answer.Body);
        Assert.Contains(AgentAiModelTools.AckRetireRisksKey, Assert.Single(prompter.WritePrompts).Acknowledgements!);
        Assert.Equal(AiModelStatus.Retired, f.Register.ModelOf(1).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the last risk is swapped for another while the dialog is open: past the ids shown, at the same count
    public async Task TestTheDialogNamesAtMostFiftyRisksCountsTheRestAndComparesThemAll(bool swapped)
    {
        var f = new AgentEditFixtures();
        var prompter = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                if (swapped) f.Register.ModelOf(2).Risks[^1].RiskId = 2000;
                return Task.FromResult(true);
            }
        };
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);
        f.Register.ModelOf(2).Risks.AddRange(Enumerable.Range(1001, 52).Select(id => new AiModelRiskDto { RiskId = id }));

        var answer = await rig.CallAsync(RetireModel, With(f.ArgumentsFor(RetireModel), "expected_dependant_count", 52));

        var (_, before, _) = Rows(Assert.Single(prompter.WritePrompts)).Single(r => r.Item1 == "linked_risks");
        Assert.StartsWith("52 (#1001, #1002, ", before);
        Assert.EndsWith("#1050, 2 more)", before);
        Assert.Equal(swapped ? AgentToolErrors.Stale : null, answer.IsError ? answer.Status : null);
        Assert.Equal(!swapped, f.Register.ModelOf(2).Status == AiModelStatus.Retired);
        if (swapped) AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("withheld")]   // the model is involved in the risk on health data
    [InlineData("unlisted")]   // in one the register does not list, which cannot be classified
    [InlineData("unreadable")] // the register itself is refused to this user (ai_governance_manage without riskmanagement)
    public async Task TestAModelLinkedToAWithheldRiskIsNotRetiredAndTheRefusalNamesNothing(string what)
    {
        var world = new ClassifiedWorld();
        var prompter = Approving();
        var arguments = With(world.EditArguments(RetireModel, excluded: false), "expected_dependant_count", 1);
        var riskId = what switch { "withheld" => 2, "unlisted" => 404, _ => 1 };
        world.Register.ModelOf(2).Risks.Add(new AiModelRiskDto { RiskId = riskId, Subject = ClassifiedWorld.Marker });
        if (what == "unreadable")
            world.RisksService.GetAllRisksAsync(Arg.Any<bool>()).Returns<Task<List<Risk>>>(_ =>
                throw new InvalidHttpRequestException("Forbidden", "/Risks", "GET") { StatusCode = HttpStatusCode.Forbidden });

        var answer = await world.Rig(prompter).CallAsync(RetireModel, arguments);

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain("#" + riskId, answer.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        Assert.Empty(prompter.WritePrompts);
        Assert.Empty(world.RegisterWrites);
    }

    [Theory]
    [InlineData("expected_dependant_count", "1", AgentToolErrors.Stale)]
    [InlineData("expected_dependant_count", "null", AgentToolErrors.Invalid)]
    [InlineData("reason", "null", AgentToolErrors.Invalid)]
    [InlineData("reason", "\"Too short\"", AgentToolErrors.Invalid)]
    [InlineData("reason", "\"The key is vault:v1:3:c2VjcmV0LWlk\"", AgentToolErrors.Invalid)]
    [InlineData("version", "\"rev-0000000000000000\"", AgentToolErrors.Stale)]
    [InlineData("model_id", "99", AgentToolErrors.NotFound)]
    [InlineData("retired", "", AgentToolErrors.Invalid)]
    public async Task TestRetireAiModelRefusesAWrongCountAShortReasonAndOneAlreadyRetired(string argument, string value, string status)
    {
        var (rig, f, prompter) = Approved();
        if (argument == "retired") f.Register.ModelOf(2).Status = AiModelStatus.Retired;
        var arguments = f.ArgumentsFor(RetireModel);

        var answer = await rig.CallAsync(RetireModel, argument == "retired" ? arguments : Changed(arguments, argument, value));

        Assert.Equal(status, answer.Status);
        if (argument == "retired") Assert.Contains("already retired", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- record_ai_model_reading (T656) -----------------------------------------------------------------------------------------

    [Fact]
    public async Task TestRecordAReadingShowsItWholeAndAnswersTheEvaluationItLeft()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(RecordModelReading,
            With(With(f.ArgumentsFor(RecordModelReading), "period_start", "2026-01-10"), "period_end", "2026-01-24"));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("reading", null, "recall 0.87, measured 2026-01-25, of version 2.1"), ("period", null, "2026-01-10 to 2026-01-24"),
            ("sample_size", null, "4000"), ("method", null, "Held-out sample"), ("evidence_reference", null, "Report 9")
        }, Rows(prompt));
        Assert.Empty(prompt.Acknowledgements ?? Array.Empty<string>());
        Assert.Equal(AgentAiModelTools.RecordSideEffectsKey, prompt.SideEffectsKey);
        var recorded = f.Register.ModelReadings.Single(r => r.Metric == AiModelMetric.Recall);
        Assert.Equal((0.87m, "2.1", 4000, new DateTime(2026, 1, 25, 0, 0, 0, DateTimeKind.Utc)),
            (recorded.Value, recorded.ModelVersion, recorded.SampleSize!.Value, recorded.MeasuredAt));
        Assert.Equal(("recorded", 1, recorded.Id, "recall", 0.87m, "incomplete", f.Register.AiModelVersion()),
            ((string?)answer.Data!["outcome"], (int)answer.Data!["model_id"]!, (int)answer.Data!["reading_id"]!, (string?)answer.Data!["metric"],
                (decimal)answer.Data!["value"]!, (string?)answer.Data!["evaluation_state"], (string?)answer.Data!["version"]));
    }

    [Fact]
    public async Task TestTheHumanOverrideRateIsComputedByNetRiskFromWhatPeopleRecorded()
    {
        // S53 D8: the agent says over which outputs, never the rate; two of the three overrides on record fall in the period.
        var (rig, f, prompter) = Approved();
        var arguments = ModelUpdate(f, ("metric", "human_override_rate"), ("period_start", "2026-01-05"), ("period_end", "2026-01-15"), ("sample_size", 80));

        var answer = await rig.CallAsync(RecordModelReading, arguments);

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("reading", null, "human_override_rate, computed by NetRisk from the overrides people recorded in the period, of version 2.1"),
            ("period", null, "2026-01-05 to 2026-01-15"), ("sample_size", null, "80")
        }, Rows(Assert.Single(prompter.WritePrompts)));
        var sent = Assert.IsType<AiModelReadingRequest>(f.Register.LastRequest);
        Assert.Equal(((decimal?)null, (DateTime?)null), (sent.Value, sent.MeasuredAt));
        Assert.Equal(0.025m, (decimal)answer.Data!["value"]!);

        // A retry says the same period and sample: the reading on record answers it, whatever the rate is.
        var again = await rig.CallAsync(RecordModelReading, arguments);
        Assert.Equal(("already_recorded", (int)answer.Data!["reading_id"]!, 0.025m),
            ((string?)again.Data!["outcome"], (int)again.Data!["reading_id"]!, (decimal)again.Data!["value"]!));
        Assert.Single(prompter.WritePrompts);
        Assert.Single(f.Register.Writes);
    }

    [Fact]
    public async Task TestRecordingTheSameReadingTwiceWritesOnceAndAVoidedOrOlderOneIsNotTheSame()
    {
        var (rig, f, prompter) = Approved();
        // Reading 11, as it was recorded; and 13, whose figure was of version 2.0, which does not count for this one.
        var known = ModelUpdate(f, ("metric", "accuracy"), ("value", 0.93), ("measured_at", "2026-01-10T09:00:00Z"), ("sample_size", 5000));

        var same = await rig.CallAsync(RecordModelReading, known);
        Assert.False(same.IsError, same.Body);
        Assert.Equal(("already_recorded", 11, f.Register.AiModelVersion()),
            ((string?)same.Data!["outcome"], (int)same.Data!["reading_id"]!, (string?)same.Data!["version"]));
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);

        f.Register.ModelReadingOf(11).ModelVersion = "2.0";
        Assert.Equal("recorded", (string?)(await rig.CallAsync(RecordModelReading, known)).Data!["outcome"]);
        f.Register.ModelReadings.Single(r => r.Id > 13).VoidedAt = AgentRegisterFake.Day(28);
        Assert.Equal("recorded", (string?)(await rig.CallAsync(RecordModelReading, known)).Data!["outcome"]);
        Assert.Equal(2, f.Register.Writes.Count);
    }

    [Theory]
    [InlineData("metric", "null")]
    [InlineData("metric", "\"f1\"")]
    [InlineData("value", "null")]
    [InlineData("value", "1.01")]        // recall is a fraction
    [InlineData("value", "-0.1")]
    [InlineData("value", "0.1234567")]   // never rounded: the user approves what is stored
    [InlineData("measured_at", "null")]
    [InlineData("measured_at", "\"2099-01-01\"")]
    [InlineData("measured_at", "\"2026-01-02\"")]  // before version 2.1 came into use
    [InlineData("period_start", "\"2026-01-10\"")] // a period has two ends
    [InlineData("period_end", "\"2026-01-10\"")]
    [InlineData("sample_size", "0")]
    [InlineData("sample_size", "100000001")]
    [InlineData("evidence_reference", "\"Two\\nlines\"")]
    [InlineData("method", "\"token vault:v1:3:c2VjcmV0LWlk\"")]
    [InlineData("version", "null")]
    public async Task TestRecordAReadingRefusesABadValue(string argument, string value)
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(RecordModelReading, Changed(f.ArgumentsFor(RecordModelReading), argument, value));

        Assert.Equal((argument, AgentToolErrors.Invalid), (argument, answer.Status));
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("2026-01-24", "2026-01-24")] // it ends when it starts
    [InlineData("2026-01-24", "2026-01-10")]
    [InlineData("2026-01-02", "2026-01-24")] // it starts before version 2.1 came into use
    public async Task TestAReadingsPeriodIsOfTheVersionAndEndsAfterItStarts(string start, string end)
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(RecordModelReading,
            With(With(f.ArgumentsFor(RecordModelReading), "period_start", start), "period_end", end));

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("value", "0.02")]                  // a rate an agent states is not one NetRisk computed
    [InlineData("measured_at", "\"2026-01-15\"")]
    [InlineData("period_start", "null")]
    [InlineData("sample_size", "null")]
    public async Task TestTheHumanOverrideRateTakesItsPeriodAndSampleAndNoTypedValue(string argument, string value)
    {
        var (rig, f, prompter) = Approved();
        var arguments = ModelUpdate(f, ("metric", "human_override_rate"), ("period_start", "2026-01-05"), ("period_end", "2026-01-15"), ("sample_size", 80));
        if (argument == "period_start") arguments.Remove("period_end");

        var answer = await rig.CallAsync(RecordModelReading, Changed(arguments, argument, value));

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        Assert.Contains($"'{argument}'", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("1000", true)]
    [InlineData("1000.1", false)]
    public async Task TestDriftIsAStatisticAndNotAFraction(string value, bool accepted)
    {
        var (rig, f, _) = Approved();

        var answer = await rig.CallAsync(RecordModelReading,
            Changed(With(f.ArgumentsFor(RecordModelReading), "metric", "drift"), "value", value));

        Assert.Equal((value, accepted), (value, !answer.IsError));
        Assert.Equal(accepted ? 1 : 0, f.Register.Writes.Count);
    }

    // ---- void_ai_model_reading (T656) -------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(11, "accuracy 0.93, measured 2026-01-10 09:00:00 UTC, of version 2.1")]
    [InlineData(13, "accuracy 0.88, measured 2026-01-02 09:00:00 UTC, of version 2.0")] // an earlier version's can be wrong too
    public async Task TestVoidAReadingShowsItAndItsReasonAndKeepsItInTheHistory(int reading, string shown)
    {
        var (rig, f, prompter) = Approved();
        (f.Register.ModelReadingOf(reading).PeriodStart, f.Register.ModelReadingOf(reading).PeriodEnd) =
            (new DateTime(2025, 12, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2025, 12, 31, 0, 0, 0, DateTimeKind.Utc));

        var answer = await rig.CallAsync(VoidModelReading, With(f.ArgumentsFor(VoidModelReading), "reading_id", reading));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("reading", shown, "voided"), ("period", "2025-12-01 to 2025-12-31", null), ("reason", null, AgentRegisterFake.ReasonText)
        }, Rows(prompt));
        Assert.Equal(new[] { AgentAiModelTools.AckVoidPermanentKey }, prompt.Acknowledgements);
        Assert.Equal(AgentAiModelTools.VoidSideEffectsKey, prompt.SideEffectsKey);
        var row = f.Register.ModelReadingOf(reading);
        Assert.Equal((true, AgentRegisterFake.ReasonText), (row.VoidedAt is not null, row.VoidReason));
        Assert.Equal(3, f.Register.ModelReadings.Count); // voided, never deleted
        Assert.Equal(("voided", 1, reading), ((string?)answer.Data!["outcome"], (int)answer.Data!["model_id"]!, (int)answer.Data!["reading_id"]!));
        Assert.DoesNotContain(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolDeleted);
    }

    [Theory]
    [InlineData("reading_id", "99", AgentToolErrors.NotFound)]
    [InlineData("reading_id", "14", AgentToolErrors.NotFound)] // another model's
    [InlineData("model_id", "99", AgentToolErrors.NotFound)]
    [InlineData("reason", "null", AgentToolErrors.Invalid)]
    [InlineData("reason", "\"Too short\"", AgentToolErrors.Invalid)]
    [InlineData("version", "\"rev-0000000000000000\"", AgentToolErrors.Stale)]
    [InlineData("reading_id", "11", AgentToolErrors.Invalid)] // already voided
    public async Task TestVoidAReadingRefusesOneThatIsNotThereOrAlreadyVoided(string argument, string value, string status)
    {
        var (rig, f, prompter) = Approved();
        f.Register.ModelReadings.Add(new AiModelReadingDto { Id = 14, ModelId = 2, Metric = AiModelMetric.Drift, ModelVersion = "0.3" });
        if (value == "11") f.Register.ModelReadingOf(11).VoidedAt = AgentRegisterFake.Day(20);

        var answer = await rig.CallAsync(VoidModelReading, Changed(f.ArgumentsFor(VoidModelReading), argument, value));

        Assert.Equal(status, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData(RecordModelReading, "recorded")]
    [InlineData(VoidModelReading, "voided")]
    [InlineData(LinkModelRisk, "linked")]
    [InlineData(UnlinkModelRisk, "unlinked")]
    public async Task TestAWriteThatLandedIsReportedEvenWhenTheModelCannotBeReadBack(string tool, string outcome)
    {
        var (rig, f, prompter) = Approved();
        prompter.OnWrite = (_, _) =>
        {
            var reads = 0;
            foreach (var model in f.Register.Models)
                f.Register.AiModels.GetModelAsync(model.Id).Returns(_ => ++reads == 1
                    ? Task.FromResult(JsonSerializer.Deserialize<AiModelDto>(JsonSerializer.Serialize(model))!)
                    : Task.FromException<AiModelDto>(new HttpRequestException("connection reset")));
            return Task.FromResult(true);
        };

        var answer = await rig.CallAsync(tool, f.ArgumentsFor(tool));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(outcome, (string?)answer.Data!["outcome"]);
        Assert.Null(answer.Data!["version"]);
        Assert.Null(answer.Data!["evaluation_state"]);
        Assert.Single(f.Register.Writes);
    }

    // ---- link_ai_model_risk and unlink_ai_model_risk (T656) --------------------------------------------------------------------

    [Fact]
    public async Task TestLinkingARiskNamesItInTheDialogAndAnswersIds()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(LinkModelRisk, f.ArgumentsFor(LinkModelRisk));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("linked risk #2", null, "Payroll fraud (#2)"), ("link_note", null, "Sorts the fraud reports")
        }, Unquoted(prompt));
        Assert.Empty(prompt.Acknowledgements ?? Array.Empty<string>());
        Assert.Equal(AgentAiModelTools.LinkSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal("Sorts the fraud reports", Assert.Single(f.Register.ModelOf(2).Risks).Note);
        Assert.Equal((AgentRiskLinkTools.Linked, 2, 2, f.Register.AiModelVersion(2)),
            ((string?)answer.Data!["outcome"], (int)answer.Data!["model_id"]!, (int)answer.Data!["risk_id"]!, (string?)answer.Data!["version"]));
    }

    [Theory]
    [InlineData(AiModelStatus.Production)]
    [InlineData(AiModelStatus.Retired)] // nothing would change, so nothing is refused
    public async Task TestARiskAlreadyLinkedIsAnsweredAndItsNoteIsNeverWrittenOver(AiModelStatus status)
    {
        var (rig, f, prompter) = Approved();
        f.Register.ModelOf(1).Status = status;

        var answer = await rig.CallAsync(LinkModelRisk, OfModel(f, 1, ("risk_id", 1), ("note", "Another note")));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal((AgentRiskLinkTools.AlreadyLinked, f.Register.AiModelVersion()), ((string?)answer.Data!["outcome"], (string?)answer.Data!["version"]));
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
        Assert.Equal("Screens the monthly run", f.Register.ModelOf(1).Risks.Single().Note);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Screens the monthly run")]
    public async Task TestUnlinkingARiskShowsTheNoteThatGoesAndAlwaysAsksItsBox(string? note)
    {
        var (rig, f, prompter) = Approved();
        f.Register.ModelOf(1).Risks[0].Note = note;

        var answer = await rig.CallAsync(UnlinkModelRisk, f.ArgumentsFor(UnlinkModelRisk));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        var link = ("unlinked risk #1", (string?)"Ransomware on payroll (#1)", (string?)null);
        Assert.Equal(note is null ? new[] { link } : new[] { link, ("link_note", note, null) }, Unquoted(prompt));
        Assert.Equal(new[] { AgentAiModelTools.AckUnlinkKey }, prompt.Acknowledgements);
        Assert.Equal(AgentAiModelTools.UnlinkSideEffectsKey, prompt.SideEffectsKey);
        Assert.Empty(f.Register.ModelOf(1).Risks);
        Assert.Equal((AgentRiskLinkTools.Unlinked, 1, 1), ((string?)answer.Data!["outcome"], (int)answer.Data!["model_id"]!, (int)answer.Data!["risk_id"]!));
        // An association, never a declared deletion (S80 D1): the risk and the model stay.
        Assert.DoesNotContain(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolDeleted);
        Assert.Equal((2, 0), (f.Register.Models.Count, f.DeletedRisks.Count));
    }

    [Theory]
    [InlineData(LinkModelRisk, "risk_id", "99", AgentToolErrors.NotFound)]
    [InlineData(LinkModelRisk, "model_id", "99", AgentToolErrors.NotFound)]
    [InlineData(LinkModelRisk, "version", "\"rev-0000000000000000\"", AgentToolErrors.Stale)]
    [InlineData(LinkModelRisk, "version", "null", AgentToolErrors.Invalid)]
    [InlineData(LinkModelRisk, "note", "\"token vault:v1:3:c2VjcmV0LWlk\"", AgentToolErrors.Invalid)]
    [InlineData(UnlinkModelRisk, "risk_id", "2", AgentToolErrors.Invalid)] // not linked
    [InlineData(UnlinkModelRisk, "risk_id", "99", AgentToolErrors.NotFound)]
    [InlineData(UnlinkModelRisk, "model_id", "99", AgentToolErrors.NotFound)]
    [InlineData(UnlinkModelRisk, "version", "\"rev-0000000000000000\"", AgentToolErrors.Stale)]
    [InlineData(UnlinkModelRisk, "note", "\"Any\"", AgentToolErrors.Invalid)]
    public async Task TestALinkToolRefusesWhatItCannotSeeOrDo(string tool, string argument, string value, string status)
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(tool, Changed(f.ArgumentsFor(tool), argument, value));

        Assert.Equal(status, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData(LinkModelRisk, true)]
    [InlineData(LinkModelRisk, false)]
    [InlineData(UnlinkModelRisk, true)]
    [InlineData(UnlinkModelRisk, false)]
    public async Task TestAWithheldRiskIsAnsweredTheSameWhetherOrNotTheModelIsLinkedToIt(string tool, bool linked)
    {
        // T362: the risk on health data. Neither the outcome nor the words may tell of the link.
        var world = new ClassifiedWorld();
        var prompter = Approving();
        var arguments = With(world.EditArguments(tool, excluded: false), "risk_id", 2);
        if (linked) world.Register.ModelOf((int)arguments["model_id"]!).Risks.Add(new AiModelRiskDto { RiskId = 2, Subject = ClassifiedWorld.Marker });

        var answer = await world.Rig(prompter).CallAsync(tool, arguments);

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain("linked", answer.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        Assert.Empty(prompter.WritePrompts);
        Assert.Empty(world.RegisterWrites);
    }

    [Theory]
    [InlineData(LinkModelRisk, "risk")]
    [InlineData(LinkModelRisk, "model")]
    [InlineData(UnlinkModelRisk, "risk")]
    [InlineData(UnlinkModelRisk, "model")]
    public async Task TestARiskOrAModelThatMovedWhileTheDialogWasOpenStopsTheLinkAndTheUnlink(string tool, string what)
    {
        var (rig, f, prompter) = Approved();
        prompter.OnWrite = (_, _) =>
        {
            if (what == "model") foreach (var model in f.Register.Models) model.Name += ", renamed";
            else (f.Risk.Subject, f.OpenRisk.Subject) = ("Another subject", "Another subject");
            return Task.FromResult(true);
        };

        var answer = await rig.CallAsync(tool, f.ArgumentsFor(tool));

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- never an override (T656, S80 O5) ---------------------------------------------------------------------------------------

    [Fact]
    public async Task TestNoToolOverridesAnAiModelReading()
    {
        // An override is a person's own decision against a model's output, held for the product owner (S80 O5). Every method the
        // client has for one, by name, so a new one is seen here too; no tool of the whole catalogue calls any of them, a read
        // included; and no argument of an AI model tool names one, or what one holds.
        var kept = typeof(IAiGovernanceService).GetMethods().Select(m => m.Name)
            .Where(n => n.Contains("Overrid", StringComparison.OrdinalIgnoreCase)).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(new[] { nameof(IAiGovernanceService.GetOverridesAsync), nameof(IAiGovernanceService.RecordOverrideAsync),
            nameof(IAiGovernanceService.VoidOverrideAsync) }, kept.OrderBy(n => n, StringComparer.Ordinal));
        var catalog = new AgentEditFixtures().Catalog();
        Assert.Equal(AiModelTools.Length, catalog.Count(t => AiModelTools.Contains(t.Name)));
        foreach (var tool in catalog.Where(t => AiModelTools.Contains(t.Name)))
            Assert.DoesNotContain(tool.InputSchema()["properties"]!.AsObject().Select(p => p.Key),
                a => new[] { "overrid", "decision", "output" }.Any(stem => a.Contains(stem, StringComparison.Ordinal)));

        foreach (var name in catalog.Select(t => t.Name).ToList())
        {
            var f = new AgentEditFixtures();
            var (rig, _, _) = Approved(f);
            var answer = await rig.CallAsync(name, f.ArgumentsFor(name));

            Assert.False(answer.IsError, name + ": " + answer.Body);
            Assert.DoesNotContain(f.Register.AiModels.ReceivedCalls().Select(c => c.GetMethodInfo().Name), kept.Contains);
            Assert.Equal(3, f.Register.ModelOverrides.Count);
            Assert.Equal((name, AiModelTools.Contains(name)), (name, f.Register.Writes.Any(w => w.Contains("ai model", StringComparison.Ordinal))));
        }

        // The two reads and the one reading made from overrides reach none either: the rate is asked of NetRisk, which counts them.
        var g = new AgentEditFixtures();
        await ReadAsync(g, "list_ai_models", new JsonObject());
        await ReadAsync(g, "get_ai_model", new JsonObject { ["model_id"] = 1 });
        var rate = await Approved(g).Rig.CallAsync(RecordModelReading,
            ModelUpdate(g, ("metric", "human_override_rate"), ("period_start", "2026-01-05"), ("period_end", "2026-01-15"), ("sample_size", 80)));
        Assert.False(rate.IsError, rate.Body);
        Assert.DoesNotContain(g.Register.AiModels.ReceivedCalls().Select(c => c.GetMethodInfo().Name), kept.Contains);
    }
}
