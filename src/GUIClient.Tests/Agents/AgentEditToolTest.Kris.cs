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
/// M102 (T643, T644, S80 D8): the indicator tools. The definition is an administrator's; a retirement keeps the record; a
/// breach the write opens is named risk by risk with a box; and no tool ends a breach, the refusal Gate B by indicator rests
/// on (S49 §4.8, S66, S67) — asked before the dialog and again after it.
/// </summary>
public partial class AgentEditToolTest
{
    private const string CreateKri = AgentKriTools.CreateToolName;
    private const string UpdateKri = AgentKriTools.UpdateToolName;
    private const string RetireKri = AgentKriTools.RetireToolName;
    private const string RecordReading = AgentKriTools.RecordToolName;
    private const string VoidReading = AgentKriTools.VoidToolName;
    private const string LinkKri = AgentKriTools.LinkToolName;
    private const string UnlinkKri = AgentKriTools.UnlinkToolName;

    /// <summary>Indicator 2, whose latest reading (22: 12, tolerance 10) refuses the acceptance of risk 2.</summary>
    private static JsonObject OnTheBreached(AgentEditFixtures f, string tool, params (string Name, JsonNode Value)[] set)
    {
        var arguments = f.ArgumentsFor(tool);
        arguments["kri_id"] = 2;
        if (arguments.ContainsKey("version")) arguments["version"] = f.Register.KriVersion(2);
        foreach (var (name, value) in set) arguments[name] = value;
        return arguments;
    }

    // ---- create_kri (T643) ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestCreateKriShowsItsWholeDefinitionAndStartsWithNoReadingAndNoRisk()
    {
        var (rig, f, prompter) = Approved();
        var arguments = With(With(With(f.ArgumentsFor(CreateKri), "owner_id", 5), "entity_id", 1), "warning_threshold", 3);

        var answer = await rig.CallAsync(CreateKri, arguments);

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.True(prompt.NewItem);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("name", null, "Unpatched servers"), ("category", null, "other"), ("source", null, "Patch report"), ("unit", null, "servers"),
            ("direction", null, "higher_is_worse"), ("tolerance_threshold", null, "5"), ("warning_threshold", null, "3"),
            ("tolerance_rationale", null, "Set by the risk committee"),
            ("max_reading_age_days", null, MonitoringLimits.DefaultMaxReadingAgeDays.ToString()),
            ("owner", null, "Bruno Reis"), ("entity", null, "Payroll (#1)")
        }, Rows(prompt));
        var created = f.Register.Kris.Single(k => k.Name == "Unpatched servers");
        Assert.Equal((5, 1, 0, 0), (created.OwnerId!.Value, created.EntityId!.Value, created.Readings.Count, created.Risks.Count));
        Assert.Equal((created.Id, f.Register.KriVersion(created.Id)), ((int)answer.Data!["item_id"]!, (string?)answer.Data!["version"]));
    }

    [Fact]
    public async Task TestCreateKriTwiceAnswersTheExistingOneAndWritesOnce()
    {
        var (rig, f, prompter) = Approved();

        var first = await rig.CallAsync(CreateKri, f.ArgumentsFor(CreateKri));
        var again = await rig.CallAsync(CreateKri, With(f.ArgumentsFor(CreateKri), "name", "  unpatched SERVERS "));

        Assert.False(again.IsError, again.Body);
        Assert.Equal("already_exists", (string?)again.Data!["outcome"]);
        Assert.Equal((int)first.Data!["item_id"]!, (int)again.Data!["item_id"]!);
        Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[] { "CREATE kri" }, f.Register.Writes);

        f.Register.Kris[^1].RetiredAt = AgentRegisterFake.Day(28); // a retired one is history: the name is free again
        Assert.Equal("created", (string?)(await rig.CallAsync(CreateKri, f.ArgumentsFor(CreateKri))).Data!["outcome"]);
    }

    [Theory]
    [InlineData("name", "null", AgentToolErrors.Invalid)]
    [InlineData("tolerance_rationale", "null", AgentToolErrors.Invalid)]
    [InlineData("tolerance_threshold", "null", AgentToolErrors.Invalid)]
    [InlineData("name", "\"Two\\nlines\"", AgentToolErrors.Invalid)]
    [InlineData("category", "\"galaxy\"", AgentToolErrors.Invalid)]
    [InlineData("direction", "\"sideways\"", AgentToolErrors.Invalid)]
    [InlineData("tolerance_threshold", "5.00001", AgentToolErrors.Invalid)]
    [InlineData("max_reading_age_days", "0", AgentToolErrors.Invalid)]
    [InlineData("warning_threshold", "5", AgentToolErrors.Invalid)]     // higher is worse: the warning comes below the tolerance
    [InlineData("owner_id", "99", AgentToolErrors.NotFound)]
    [InlineData("entity_id", "99", AgentToolErrors.NotFound)]
    [InlineData("source", "\"token vault:v1:3:c2VjcmV0LWlk\"", AgentToolErrors.Invalid)]
    [InlineData("retired", "true", AgentToolErrors.Invalid)]             // no argument carries a state
    public async Task TestCreateKriRefusesAnIncompleteOrUnknownDefinition(string argument, string value, string status)
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(CreateKri);
        if (value == "null") arguments.Remove(argument);
        else arguments[argument] = JsonNode.Parse(value);

        var answer = await rig.CallAsync(CreateKri, arguments);

        Assert.Equal(status, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAnIndicatorTheServerFilesUnderAWithheldEntityReturnsNoIdOrVersion()
    {
        // Kri is IEntityScoped: a user with a single entity claim gets it filed there, here the clinic (withheld).
        var world = new ClassifiedWorld();
        var arguments = world.EditArguments(CreateKri, excluded: false);
        arguments.Remove("entity_id");
        world.Register.FileNewItemsUnder = 20;

        var answer = await world.Rig(Approving()).CallAsync(CreateKri, arguments);

        Assert.False(answer.IsError, answer.Body); // it exists: never "nothing was written"
        Assert.Equal(McpDispatcher.CreatedWithheld, answer.Status);
        Assert.Null(answer.Structured["item_id"]);
        Assert.Null(answer.Structured["version"]);
        Assert.Single(world.RegisterWrites);
    }

    [Fact]
    public async Task TestAWithheldIndicatorOfTheSameNameIsNeitherMentionedNorInTheWay()
    {
        var world = new ClassifiedWorld();
        var arguments = world.EditArguments(CreateKri, excluded: false);
        world.Register.Kris.Add(new KriDetailDto { Id = 70, Name = "Unpatched servers", EntityId = 22, RetiredAt = null });
        world.Register.KriOf(70).EntityId = 20;
        arguments["entity_id"] = 22;

        var answer = await world.Rig(Approving()).CallAsync(CreateKri, arguments);

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("created", (string?)answer.Data!["outcome"]);
    }

    // ---- update_kri (T643) ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestUpdateKriSendsTheWholeDefinitionAndChangesOnlyWhatWasSent()
    {
        var (rig, f, prompter) = Approved();
        var before = f.Register.KriOf(1);
        var description = before.Description;

        var answer = await rig.CallAsync(UpdateKri, With(f.ArgumentsFor(UpdateKri), "owner_id", 5));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[] { ("source", "Mail gateway report", (string?)"Awareness platform"), ("owner", (string?)"Ana Lima", "Bruno Reis") }, Rows(prompt));
        Assert.Empty(prompt.Acknowledgements ?? Array.Empty<string>());
        var sent = Assert.IsType<KriRequest>(f.Register.LastRequest);
        Assert.Equal(("Phishing click rate", description, KriCategory.Other, "%", 10m, 8m, 31),
            (sent.Name, sent.Description, sent.Category!.Value, sent.Unit, sent.ToleranceThreshold!.Value, sent.WarningThreshold!.Value, sent.MaxReadingAgeDays!.Value));
        Assert.Equal(new[] { "source", "owner" }, answer.Data!["changed_fields"]!.AsArray().Select(n => (string?)n));
    }

    [Theory]
    [InlineData("tolerance_threshold", "20", true)]
    [InlineData("tolerance_threshold", "9", false)]       // tighter
    [InlineData("max_reading_age_days", "90", true)]
    [InlineData("max_reading_age_days", "7", false)]
    public async Task TestLooseningAnIndicatorAsksTheUserToTickThatItDoes(string argument, string value, bool relaxes)
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(UpdateKri);
        arguments.Remove("source");
        arguments[argument] = JsonNode.Parse(value);

        var answer = await rig.CallAsync(UpdateKri, arguments);

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(relaxes ? new[] { AgentKriTools.AckRelaxedKey } : Array.Empty<string>(),
            Assert.Single(prompter.WritePrompts).Acknowledgements ?? Array.Empty<string>());
    }

    [Fact]
    public async Task TestATighterToleranceThatOpensABreachNamesEveryRiskItReachesAndAsksForIt()
    {
        // The latest reading is 7; under a tolerance of 6.5 it is a breach, and the indicator governs open risk 1 and closed
        // risk 3, whose archive watches indicators.
        var (rig, f, prompter) = Approved();
        f.Register.KriOf(1).Risks.Add(new KriLinkedRiskDto { RiskId = 3 });
        f.Register.Archives[0].Conditions[0].TriggerType = ReassessmentTriggerType.NewDataOrKriBreach;
        var arguments = f.ArgumentsFor(UpdateKri);
        arguments.Remove("source");
        (arguments["tolerance_threshold"], arguments["warning_threshold"]) = (6.5, 5);

        var answer = await rig.CallAsync(UpdateKri, arguments);

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[] { "tolerance_threshold", "warning_threshold", "reassessed risk #1", "reopened risk #3" }, prompt.Changes.Select(c => c.Field));
        Assert.Equal(new[] { AgentKriTools.AckBreachKey }, prompt.Acknowledgements);
        Assert.NotNull(f.Register.KriOf(1).OpenBreachEventId);
        // The rows of what the change sets off are the risks', not the indicator's changed fields.
        Assert.Equal(new[] { "tolerance_threshold", "warning_threshold" }, answer.Data!["changed_fields"]!.AsArray().Select(n => (string?)n));
        Assert.Equal(new[] { "status", "review_requested" }, rig.Rig.Presence.Unacknowledged(new AgentItemRef(AgentItemKinds.Risk, 3))!.Fields);
    }

    [Fact]
    public async Task TestUpdateKriRefusesNothingToChangeAStaleVersionARetiredOneAndAnotherEntitysRisk()
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(UpdateKri);

        var nothing = await rig.CallAsync(UpdateKri, new JsonObject { ["kri_id"] = 1, ["version"] = f.Register.KriVersion() });
        var stale = await rig.CallAsync(UpdateKri, With(arguments, "version", "rev-0000000000000000"));
        var unknown = await rig.CallAsync(UpdateKri, With(arguments, "kri_id", 99));
        f.Risk.EntityId = 2; // it governs a risk of Billing
        var entity = await rig.CallAsync(UpdateKri, With(arguments, "entity_id", 1));
        f.Register.KriOf(1).RetiredAt = AgentRegisterFake.Day(28);
        var retired = await rig.CallAsync(UpdateKri, With(arguments, "version", f.Register.KriVersion()));

        Assert.Equal(AgentToolErrors.Invalid, nothing.Status);
        Assert.Equal(AgentToolErrors.Stale, stale.Status);
        Assert.Equal(AgentToolErrors.NotFound, unknown.Status);
        Assert.Equal(AgentToolErrors.RefusedByRule, entity.Status);
        Assert.Equal(AgentToolErrors.RefusedByRule, retired.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- retire_kri (T643, S80 D8) ----------------------------------------------------------------------------------------

    [Fact]
    public async Task TestRetireKriNamesTheRisksItStopsGoverningAndKeepsTheRecord()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(RetireKri, f.ArgumentsFor(RetireKri));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("tolerance_threshold", "10 %", null), ("latest_value", "7 %", null), ("risks_no_longer_gated", "1", "0"),
            ("risk #1", "“Ransomware on payroll” (#1)", null)
        }, Rows(prompt));
        Assert.Equal(new[] { AgentKriTools.AckRetirePermanentKey, AgentKriTools.AckRetireRisksKey }, prompt.Acknowledgements);
        Assert.Equal("retired", (string?)answer.Data!["outcome"]);
        var kri = f.Register.KriOf(1); // kept, with its readings and links: nothing is deleted
        Assert.NotNull(kri.RetiredAt);
        Assert.Equal((2, 1), (kri.Readings.Count, kri.Risks.Count));
        // Audited as the change it is, never as a deletion.
        Assert.Contains(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolEdited && e.Detail.StartsWith(RetireKri, StringComparison.Ordinal));
        Assert.DoesNotContain(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolDeleted);
    }

    [Fact]
    public async Task TestRetireKriRefusesAWrongCountARetiredOneAndAStaleVersion()
    {
        var (rig, f, prompter) = Approved();

        var count = await rig.CallAsync(RetireKri, With(f.ArgumentsFor(RetireKri), "expected_dependant_count", 0));
        var stale = await rig.CallAsync(RetireKri, With(f.ArgumentsFor(RetireKri), "version", "rev-0000000000000000"));
        f.Register.KriOf(1).RetiredAt = AgentRegisterFake.Day(28);
        var retired = await rig.CallAsync(RetireKri, f.ArgumentsFor(RetireKri));

        Assert.Equal((AgentToolErrors.Stale, AgentToolErrors.Stale, AgentToolErrors.Invalid), (count.Status, stale.Status, retired.Status));
        Assert.Contains("already retired", (string?)retired.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestARiskLinkedWhileTheRetirementWasOpenMakesItStaleEvenWhenTheCountIsTheSame()
    {
        // Compared by id after the approval, not by number: risk 1 went and risk 2 came.
        var (rig, f, prompter) = Approved();
        prompter.OnWrite = (_, _) =>
        {
            f.Register.KriOf(1).Risks[0].RiskId = 2;
            return Task.FromResult(true);
        };

        var answer = await rig.CallAsync(RetireKri, f.ArgumentsFor(RetireKri));

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        AssertNothingWritten(f);
    }

    // ---- a breach is never ended by a tool (Gate B by indicator) -----------------------------------------------------------

    /// <summary>(tool, what it would do to indicator 2, in breach): each one ends the breach and is refused.</summary>
    public static TheoryData<string, string> BreachEnders() => new()
    {
        { UpdateKri, "{\"tolerance_threshold\":15}" }, { UpdateKri, "{\"direction\":\"lower_is_worse\",\"warning_threshold\":11}" },
        { RetireKri, "{}" }, { VoidReading, "{\"reading_id\":22}" }, { RecordReading, "{\"value\":4,\"observed_at\":\"2026-01-25\"}" },
        { UnlinkKri, "{\"risk_id\":2}" }
    };

    [Theory]
    [MemberData(nameof(BreachEnders))]
    public async Task TestNoIndicatorToolEndsABreach(string tool, string set)
    {
        var (rig, f, prompter) = Approved();
        var arguments = OnTheBreached(f, tool, JsonNode.Parse(set)!.AsObject().Select(p => (p.Key, p.Value!.DeepClone())).ToArray());

        var answer = await rig.CallAsync(tool, arguments);

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Contains("stays with the user", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts); // refused before the user is asked, not left to a box
        AssertNothingWritten(f);
        Assert.Equal(2, f.Register.KriOf(2).OpenBreachEventId);
    }

    [Theory]
    [InlineData("retire_kri")]
    [InlineData("unlink_kri_risk")]
    [InlineData("update_kri")]
    [InlineData("void_kri_reading")]
    [InlineData("record_kri_reading")]
    public async Task TestABreachThatOpensWhileTheDialogIsOpenStopsTheWrite(string tool)
    {
        // Within tolerance when the user was asked; a reading of 30 recorded meanwhile is a breach the write would end.
        var (rig, f, prompter) = Approved();
        prompter.OnWrite = (_, _) =>
        {
            f.Register.KriOf(1).Readings.Add(new KriReadingDto { Id = 95, KriId = 1, Value = 30, ObservedAt = AgentRegisterFake.Day(21) });
            return Task.FromResult(true);
        };

        var answer = await rig.CallAsync(tool, f.ArgumentsFor(tool));

        Assert.True(answer.IsError, answer.Body);
        Assert.Contains(answer.Status, new[] { AgentToolErrors.Stale, AgentToolErrors.RefusedByRule });
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAnIndicatorInBreachStillTakesWhatDoesNotEndIt()
    {
        var (rig, f, prompter) = Approved();

        var name = await rig.CallAsync(UpdateKri, OnTheBreached(f, UpdateKri, ("tolerance_threshold", 11))); // 12 is still beyond
        var worse = await rig.CallAsync(RecordReading, OnTheBreached(f, RecordReading, ("value", 14)));
        var older = await rig.CallAsync(RecordReading, OnTheBreached(f, RecordReading, ("value", 3), ("observed_at", "2026-01-05")));
        var other = await rig.CallAsync(VoidReading, OnTheBreached(f, VoidReading, ("reading_id", 21)));

        Assert.All(new[] { name, worse, older, other }, a => Assert.False(a.IsError, a.Body));
        Assert.Equal(4, prompter.WritePrompts.Count);
        Assert.Equal(2, f.Register.KriOf(2).OpenBreachEventId); // the same breach, from the first to the last
        Assert.DoesNotContain(prompter.WritePrompts, p => (p.Acknowledgements ?? Array.Empty<string>()).Contains(AgentKriTools.AckBreachKey));
    }

    // ---- record_kri_reading, void_kri_reading (T644) ----------------------------------------------------------------------

    [Fact]
    public async Task TestRecordReadingWithinToleranceShowsItAndAnswersTheState()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(RecordReading, f.ArgumentsFor(RecordReading));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("reading", null, "5.5 %, observed 2026-01-25"), ("beyond_tolerance", null, "no"), ("note", null, "January campaign")
        }, Rows(Assert.Single(prompter.WritePrompts)));
        var stored = f.Register.KriOf(1).Readings[^1];
        Assert.Equal((5.5m, new DateTime(2026, 1, 25, 0, 0, 0, DateTimeKind.Utc)), (stored.Value, stored.ObservedAt));
        Assert.Equal((AgentKriTools.Recorded, stored.Id, 5.5m, false),
            ((string?)answer.Data!["outcome"], (int)answer.Data!["reading_id"]!, (decimal)answer.Data!["latest_value"]!, (bool)answer.Data!["last_reading_breached"]!));
    }

    [Fact]
    public async Task TestAReadingBeyondToleranceNamesTheRisksItReachesAndAsksForTheBreach()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(RecordReading, With(f.ArgumentsFor(RecordReading), "value", 10.5));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(("beyond_tolerance", "yes: the tolerance is 10 %"), (prompt.Changes[1].Field, prompt.Changes[1].After));
        Assert.Equal("reassessed risk #1", prompt.Changes[^1].Field);
        Assert.Equal(new[] { AgentKriTools.AckBreachKey }, prompt.Acknowledgements);
        Assert.True((bool)answer.Data!["last_reading_breached"]!);
        Assert.Equal(f.Register.KriOf(1).OpenBreachEventId, (int?)answer.Data!["open_breach_event_id"]);
        Assert.True(f.Risk.ReviewRequested);
        Assert.Contains("review_requested", rig.Rig.Presence.Unacknowledged(new AgentItemRef(AgentItemKinds.Risk, 1))!.Fields);
    }

    [Fact]
    public async Task TestTheSameReadingTwiceIsWrittenOnce()
    {
        var (rig, f, prompter) = Approved();

        var first = await rig.CallAsync(RecordReading, f.ArgumentsFor(RecordReading));
        var again = await rig.CallAsync(RecordReading, f.ArgumentsFor(RecordReading));

        Assert.False(again.IsError, again.Body);
        Assert.Equal(AgentKriTools.AlreadyRecorded, (string?)again.Data!["outcome"]);
        Assert.Equal((int)first.Data!["reading_id"]!, (int)again.Data!["reading_id"]!);
        Assert.Single(prompter.WritePrompts);
        Assert.Single(f.Register.Writes);
    }

    [Theory]
    [InlineData("value", "null", AgentToolErrors.Invalid)]
    [InlineData("value", "\"5\"", AgentToolErrors.Invalid)]
    [InlineData("value", "1.23456", AgentToolErrors.Invalid)]
    [InlineData("observed_at", "null", AgentToolErrors.Invalid)]
    [InlineData("observed_at", "\"25/01/2026\"", AgentToolErrors.Invalid)]
    [InlineData("observed_at", "\"2099-01-01\"", AgentToolErrors.Invalid)] // never in the future
    [InlineData("observed_at", "\"1899-01-01\"", AgentToolErrors.Invalid)]
    [InlineData("version", "\"rev-0000000000000000\"", AgentToolErrors.Stale)]
    [InlineData("kri_id", "99", AgentToolErrors.NotFound)]
    public async Task TestRecordReadingRefusesABadValueOrMoment(string argument, string value, string status)
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(RecordReading);
        if (value == "null") arguments.Remove(argument);
        else arguments[argument] = JsonNode.Parse(value);

        var answer = await rig.CallAsync(RecordReading, arguments);

        Assert.Equal(status, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestVoidReadingKeepsItInTheHistoryWithTheReasonAndIsSaidToBePermanent()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(VoidReading, f.ArgumentsFor(VoidReading));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("reading", "6 %, observed 2026-01-10 09:00:00 UTC", "voided"), ("reason", null, AgentRegisterFake.ReasonText)
        }, Rows(prompt));
        Assert.Equal(new[] { AgentKriTools.AckVoidPermanentKey }, prompt.Acknowledgements);
        var reading = f.Register.KriOf(1).Readings.Single(r => r.Id == 11);
        Assert.NotNull(reading.VoidedAt);
        Assert.Equal(AgentRegisterFake.ReasonText, reading.VoidReason);
        Assert.Equal((AgentKriTools.Voided, 11), ((string?)answer.Data!["outcome"], (int)answer.Data!["reading_id"]!));
    }

    [Fact]
    public async Task TestVoidingTheReadingAfterABreachBringsItBackAndSaysSo()
    {
        // 12 is beyond the tolerance and 6 came after it: without the 6 the indicator is in breach again.
        var (rig, f, prompter) = Approved();
        (f.Register.KriOf(1).Readings[0].Value, f.Register.KriOf(1).Readings[1].Value) = (12, 6);

        var answer = await rig.CallAsync(VoidReading, With(f.ArgumentsFor(VoidReading), "reading_id", 12));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[] { AgentKriTools.AckVoidPermanentKey, AgentKriTools.AckBreachKey }, prompt.Acknowledgements);
        Assert.Contains(prompt.Changes, c => c.Field == "reassessed risk #1");
        Assert.True((bool)answer.Data!["last_reading_breached"]!);
    }

    [Theory]
    [InlineData("reading_id", "77", AgentToolErrors.NotFound)]
    [InlineData("reading_id", "22", AgentToolErrors.NotFound)]           // a reading of another indicator
    [InlineData("reason", "\"Too short\"", AgentToolErrors.Invalid)]
    [InlineData("reason", "null", AgentToolErrors.Invalid)]
    [InlineData("version", "\"rev-0000000000000000\"", AgentToolErrors.Stale)]
    [InlineData("voided", "11", AgentToolErrors.Invalid)]                 // the reading was voided already
    public async Task TestVoidReadingRefusesWhatItCannotVoid(string argument, string value, string status)
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(VoidReading);
        if (argument == "voided") f.Register.KriOf(1).Readings[0].VoidedAt = AgentRegisterFake.Day(28);
        else if (value == "null") arguments.Remove(argument);
        else arguments[argument] = JsonNode.Parse(value);

        var answer = await rig.CallAsync(VoidReading, arguments);

        Assert.Equal(status, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- link_kri_risk, unlink_kri_risk (T644) ----------------------------------------------------------------------------

    [Fact]
    public async Task TestLinkAndUnlinkNameTheRiskInTheDialogAndAnswerIds()
    {
        var (rig, f, prompter) = Approved();

        var linked = await rig.CallAsync(LinkKri, f.ArgumentsFor(LinkKri));
        var already = await rig.CallAsync(LinkKri, f.ArgumentsFor(LinkKri));
        var unlinked = await rig.CallAsync(UnlinkKri, With(f.ArgumentsFor(UnlinkKri), "risk_id", 2));
        var notLinked = await rig.CallAsync(UnlinkKri, With(f.ArgumentsFor(UnlinkKri), "risk_id", 2));

        Assert.Equal("linked", (string?)linked.Data!["outcome"]);
        Assert.Equal("already_linked", (string?)already.Data!["outcome"]);
        Assert.Equal("unlinked", (string?)unlinked.Data!["outcome"]);
        Assert.Equal(AgentToolErrors.Invalid, notLinked.Status);
        Assert.Equal(new[] { "LINK kri 1 risk 2", "UNLINK kri 1 risk 2" }, f.Register.Writes);
        Assert.Equal(2, prompter.WritePrompts.Count); // already_linked and the refusal asked nobody
        Assert.Equal("“Payroll fraud” (#2)", Assert.Single(prompter.WritePrompts[0].Changes).After);
        Assert.Equal(new[] { AgentKriTools.AckUnlinkKey }, prompter.WritePrompts[1].Acknowledgements);
        Assert.Equal(2, (int)linked.Data!["risk_id"]!);
    }

    [Fact]
    public async Task TestLinkingARiskToAnIndicatorInBreachSaysTheBreachReachesItAtOnce()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(LinkKri, new JsonObject { ["kri_id"] = 2, ["risk_id"] = 1 });

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal("reassessed risk #1", prompt.Changes[^1].Field);
        Assert.Equal(new[] { AgentKriTools.AckBreachKey }, prompt.Acknowledgements);
        Assert.True(f.Risk.ReviewRequested);
    }

    [Theory]
    [InlineData("retired", AgentToolErrors.RefusedByRule)]
    [InlineData("other_entity", AgentToolErrors.RefusedByRule)]
    [InlineData("unknown_risk", AgentToolErrors.NotFound)]
    [InlineData("unknown_kri", AgentToolErrors.NotFound)]
    public async Task TestLinkKriRefusesWhatTheSectionRefuses(string what, string status)
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(LinkKri);
        switch (what)
        {
            case "retired": f.Register.KriOf(1).RetiredAt = AgentRegisterFake.Day(28); break;
            case "other_entity": f.Register.KriOf(1).EntityId = 1; break; // risk 2 is filed under no entity
            case "unknown_risk": arguments["risk_id"] = 99; break;
            default: arguments["kri_id"] = 99; break;
        }

        var answer = await rig.CallAsync(LinkKri, arguments);

        Assert.Equal(status, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }
}
