using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Enums;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using GUIClient.Agents.ReadTools;
using Model.DataCatalogue;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M105 (T654, S80 D1, D4, D5, D8): the impact report tools. A draft is written and says what it covers; an approved report takes
/// no change, and retiring one is its deletion, shown with everything it stops covering and with its reason; and no tool of the
/// catalogue approves one. What they share with the other registers is in <c>AgentEditToolTest.Registers.cs</c>.
/// </summary>
public partial class AgentEditToolTest
{
    private const string CreateDpia = AgentDpiaTools.CreateToolName;
    private const string UpdateDpia = AgentDpiaTools.UpdateToolName;
    private const string RetireDpia = AgentDpiaTools.RetireToolName;
    private const string LinkDpia = AgentDpiaTools.LinkToolName;
    private const string UnlinkDpia = AgentDpiaTools.UnlinkToolName;
    private static readonly string[] DpiaTools = { CreateDpia, UpdateDpia, RetireDpia, LinkDpia, UnlinkDpia };

    /// <summary>What <paramref name="tool"/> takes for report <paramref name="id"/>, as it stands now.</summary>
    private static JsonObject OfReport(AgentEditFixtures f, string tool, int id) =>
        With(With(f.ArgumentsFor(tool), "dpia_id", id), "version", f.Register.DpiaVersion(id));

    private static JsonObject DpiaUpdate(AgentEditFixtures f, params (string Name, JsonNode? Value)[] fields)
    {
        var arguments = new JsonObject { ["dpia_id"] = 1, ["version"] = f.Register.DpiaVersion() };
        foreach (var (name, value) in fields) arguments[name] = value;
        return arguments;
    }

    // ---- create_dpia --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestCreateDpiaDraftsAReportThatCoversNothing()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(CreateDpia, new JsonObject
        {
            ["title"] = "Mail impact report", ["summary"] = "The mailboxes were assessed.\nLittle is exposed.", ["document_reference"] = "Document 14",
            ["residual_risk"] = "low", ["performed_at"] = "2026-01-12", ["next_review_due_at"] = "2027-01-12"
        });

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.True(prompt.NewItem);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("title", null, "Mail impact report"), ("summary", null, "The mailboxes were assessed.\nLittle is exposed."),
            ("document_reference", null, "Document 14"), ("residual_risk", null, "low"), ("performed_at", null, "2026-01-12"),
            ("next_review_due_at", null, "2027-01-12")
        }, Rows(prompt));
        Assert.Equal(AgentDpiaTools.CreateSideEffectsKey, prompt.SideEffectsKey);
        var created = f.Register.Dpias.Single(d => d.Title == "Mail impact report");
        Assert.Equal((DpiaStatus.Draft, 0, (DateTime?)null), (created.Status, created.Links.Count, created.ApprovedAt));
        Assert.Equal(("created", AgentItemKinds.Dpia, created.Id, f.Register.DpiaVersion(created.Id)),
            ((string?)answer.Data!["outcome"], (string?)answer.Data!["item_type"], (int)answer.Data!["item_id"]!, (string?)answer.Data!["version"]));
    }

    [Fact]
    public async Task TestCreateDpiaTwiceAnswersTheDraftAndOnlyADraftCounts()
    {
        var (rig, f, prompter) = Approved();

        var first = await rig.CallAsync(CreateDpia, f.ArgumentsFor(CreateDpia));
        var again = await rig.CallAsync(CreateDpia, With(f.ArgumentsFor(CreateDpia), "title", " mail IMPACT report "));
        Assert.False(again.IsError, again.Body);
        Assert.Equal(("already_exists", (int)first.Data!["item_id"]!, (string?)first.Data!["version"]),
            ((string?)again.Data!["outcome"], (int)again.Data!["item_id"]!, (string?)again.Data!["version"]));
        Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[] { "CREATE dpia" }, f.Register.Writes);

        // A review of an approved report is a new draft, under the same title if the user likes.
        var review = await rig.CallAsync(CreateDpia, new JsonObject { ["title"] = "Recruitment impact report" });
        Assert.False(review.IsError, review.Body);
        Assert.Equal("created", (string?)review.Data!["outcome"]);
        Assert.Equal(2, f.Register.Dpias.Count(d => d.Title == "Recruitment impact report"));
    }

    [Fact]
    public async Task TestADraftThatCannotBeReadBackIsStillAnsweredAsExistingWithoutAVersion()
    {
        var (rig, f, prompter) = Approved();
        f.Register.DataCatalogue.GetDpiaAsync(1).Returns(_ => Task.FromException<DpiaDto>(new System.Net.Http.HttpRequestException("connection reset")));

        var answer = await rig.CallAsync(CreateDpia, new JsonObject { ["title"] = "Payroll impact report" });

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(("already_exists", 1), ((string?)answer.Data!["outcome"], (int)answer.Data!["item_id"]!));
        Assert.Null(answer.Data!["version"]);
        Assert.Empty(prompter.WritePrompts);
    }

    [Theory]
    [InlineData("title", "null")]
    [InlineData("title", "\"Two\\nlines\"")]
    [InlineData("document_reference", "\"Two\\nlines\"")]
    [InlineData("summary", "\"token vault:v1:3:c2VjcmV0LWlk\"")]
    [InlineData("residual_risk", "\"none\"")]
    [InlineData("performed_at", "\"2099-01-01\"")]                // not in the future
    [InlineData("next_review_due_at", "\"12/01/2027\"")]
    [InlineData("status", "\"approved\"")]                        // no state is taken
    [InlineData("approved_by_id", "4")]
    [InlineData("entity_id", "5")]                                // what it covers is linked, one approval each
    public async Task TestCreateDpiaRefusesABadValueAndAnyState(string argument, string value)
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(CreateDpia);
        if (value == "null") arguments.Remove(argument);
        else arguments[argument] = JsonNode.Parse(value);

        var answer = await rig.CallAsync(CreateDpia, arguments);

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAReviewDueBeforeTheAssessmentIsRefusedAgainstWhatIsStoredToo()
    {
        var (rig, f, prompter) = Approved();

        var created = await rig.CallAsync(CreateDpia,
            With(With(f.ArgumentsFor(CreateDpia), "performed_at", "2026-01-12"), "next_review_due_at", "2026-01-12"));
        var updated = await rig.CallAsync(UpdateDpia, DpiaUpdate(f, ("next_review_due_at", "2026-01-05"))); // performed on that day

        Assert.Equal((AgentToolErrors.Invalid, AgentToolErrors.Invalid), (created.Status, updated.Status));
        Assert.Contains(AgentDpiaTools.NextReviewDueField, updated.Body);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- update_dpia --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestUpdateDpiaSendsTheWholeDraftAndChangesOnlyWhatWasSent()
    {
        var (rig, f, prompter) = Approved();
        var before = f.Register.DpiaOf(1);
        var expected = new DpiaRequest
        {
            Title = before.Title, Summary = before.Summary, DocumentReference = "Document 13", ResidualRisk = DpiaResidualRisk.High,
            PerformedAt = before.PerformedAt
        };

        var answer = await rig.CallAsync(UpdateDpia, DpiaUpdate(f, ("residual_risk", "high"), ("document_reference", "Document 13")));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[] { ("document_reference", "Document 12", "Document 13"), ("residual_risk", "medium", "high") },
            Rows(prompt));
        Assert.Equal(AgentDpiaTools.UpdateSideEffectsKey, prompt.SideEffectsKey);
        // The summary carries a vault reference no agent is shown: it goes back as it was.
        Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(Assert.IsType<DpiaRequest>(f.Register.LastRequest)));
        Assert.Equal((DpiaStatus.Draft, 1), (f.Register.DpiaOf(1).Status, f.Register.DpiaOf(1).Links.Count));
    }

    [Fact]
    public async Task TestUpdateDpiaRefusesNothingToChangeAStaleVersionAndAnUnknownOneAndSkipsNoChange()
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(UpdateDpia);

        var nothing = await rig.CallAsync(UpdateDpia, DpiaUpdate(f));
        var stale = await rig.CallAsync(UpdateDpia, With(arguments, "version", "rev-0000000000000000"));
        var unknown = await rig.CallAsync(UpdateDpia, With(arguments, "dpia_id", 99));
        var status = await rig.CallAsync(UpdateDpia, DpiaUpdate(f, ("status", "approved")));
        var same = await rig.CallAsync(UpdateDpia, DpiaUpdate(f, ("residual_risk", "medium")));

        Assert.Equal((AgentToolErrors.Invalid, AgentToolErrors.Stale, AgentToolErrors.NotFound, AgentToolErrors.Invalid),
            (nothing.Status, stale.Status, unknown.Status, status.Status));
        Assert.Equal("unchanged", (string?)same.Data!["outcome"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData(UpdateDpia)]
    [InlineData(LinkDpia)]
    [InlineData(UnlinkDpia)]
    public async Task TestAnApprovedOrRetiredReportTakesNoChange(string tool)
    {
        var (rig, f, prompter) = Approved();

        var approved = await rig.CallAsync(tool, OfReport(f, tool, 2));
        f.Register.DpiaOf(2).Status = DpiaStatus.Retired;
        var retired = await rig.CallAsync(tool, OfReport(f, tool, 2));

        Assert.Equal((AgentToolErrors.RefusedByRule, AgentToolErrors.RefusedByRule), (approved.Status, retired.Status));
        Assert.Contains("frozen", (string?)approved.Structured["message"]);
        Assert.Contains("kept as evidence", (string?)retired.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- link_dpia ----------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("organizationData", "data_record")]
    [InlineData("businessProcess", "business_process")]
    public async Task TestLinkDpiaNamesTheEntityInTheDialogAndAnswersIds(string definition, string kind)
    {
        var (rig, f, prompter) = Approved();
        f.AddEntity(60, definition, "Recruitment files", 4);

        var answer = await rig.CallAsync(LinkDpia, With(f.ArgumentsFor(LinkDpia), "entity_id", 60));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[] { ("linked entity #60", null, "Recruitment files (#60)"), ("link_kind", null, kind) }, Rows(prompt));
        Assert.Empty(prompt.Acknowledgements ?? Array.Empty<string>());
        Assert.Equal(AgentDpiaTools.LinkSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(new[] { "LINK dpia 1 entity 60" }, f.Register.Writes);
        Assert.Equal((AgentRiskLinkTools.Linked, 1, 60, f.Register.DpiaVersion()),
            ((string?)answer.Data!["outcome"], (int)answer.Data!["dpia_id"]!, (int)answer.Data!["entity_id"]!, (string?)answer.Data!["version"]));
        Assert.DoesNotContain("Recruitment files", answer.Body, StringComparison.Ordinal);
        Assert.Equal(new[] { "linked entity #60" }, rig.Rig.Presence.Unacknowledged(new AgentItemRef(AgentItemKinds.Dpia, 1))!.Fields);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)] // an approved one covers it already: nothing would change
    public async Task TestLinkingWhatTheReportAlreadyCoversWritesNothingAndAsksNobody(int report)
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(LinkDpia, With(OfReport(f, LinkDpia, report), "entity_id", 5));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal((AgentRiskLinkTools.AlreadyLinked, f.Register.DpiaVersion(report)), ((string?)answer.Data!["outcome"], (string?)answer.Data!["version"]));
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("entity_id", "1", AgentToolErrors.RefusedByRule)] // an application: nothing a report covers
    [InlineData("entity_id", "99", AgentToolErrors.NotFound)]
    [InlineData("dpia_id", "99", AgentToolErrors.NotFound)]
    [InlineData("version", "\"rev-0000000000000000\"", AgentToolErrors.Stale)]
    [InlineData("version", "null", AgentToolErrors.Invalid)]
    public async Task TestLinkDpiaRefusesWhatItCannotCover(string argument, string value, string status)
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(LinkDpia);
        if (value == "null") arguments.Remove(argument);
        else arguments[argument] = JsonNode.Parse(value);

        var answer = await rig.CallAsync(LinkDpia, arguments);

        Assert.Equal(status, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("renamed")]
    [InlineData("retyped")]
    public async Task TestAnEntityThatChangedWhileTheDialogWasOpenIsNotCovered(string what)
    {
        // The entity is not in the report's version, and the user approved the link by its name and kind.
        var (rig, f, prompter) = Approved();
        prompter.OnWrite = (_, _) =>
        {
            var entity = f.EntityOf(AgentRegisterFake.RecordEntityId);
            if (what == "renamed") entity.EntitiesProperties.Single(p => p.Type == "name").Value = "Payroll archive";
            else entity.DefinitionName = "businessProcess";
            return Task.FromResult(true);
        };

        var answer = await rig.CallAsync(LinkDpia, f.ArgumentsFor(LinkDpia));

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- unlink_dpia --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestUnlinkDpiaShowsTheLinkAndAlwaysAsksItsBox()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(UnlinkDpia, f.ArgumentsFor(UnlinkDpia));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[] { ("unlinked entity #5", "Month-end close (#5)", null), ("link_kind", "business_process", null) },
            Rows(prompt).Select(r => (r.Field, r.Before?.Replace("“", "").Replace("”", ""), r.After)));
        Assert.Equal(new[] { AgentDpiaTools.AckUnlinkKey }, prompt.Acknowledgements);
        Assert.Equal(AgentDpiaTools.UnlinkSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(new[] { "UNLINK dpia 1 entity 5" }, f.Register.Writes);
        Assert.Equal((AgentRiskLinkTools.Unlinked, 1, 5, f.Register.DpiaVersion()),
            ((string?)answer.Data!["outcome"], (int)answer.Data!["dpia_id"]!, (int)answer.Data!["entity_id"]!, (string?)answer.Data!["version"]));
        // An association, never a declared deletion (S80 D1): the report and the process stay.
        Assert.DoesNotContain(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolDeleted);
        Assert.Equal((2, 0), (f.Register.Dpias.Count, f.DeletedEntities.Count));
    }

    [Theory]
    [InlineData("entity_id", "1", AgentToolErrors.Invalid)] // not covered
    [InlineData("dpia_id", "99", AgentToolErrors.NotFound)]
    [InlineData("version", "\"rev-0000000000000000\"", AgentToolErrors.Stale)]
    [InlineData("version", "null", AgentToolErrors.Invalid)]
    public async Task TestUnlinkDpiaRefusesALinkThatIsNotThere(string argument, string value, string status)
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(UnlinkDpia);
        if (value == "null") arguments.Remove(argument);
        else arguments[argument] = JsonNode.Parse(value);

        var answer = await rig.CallAsync(UnlinkDpia, arguments);

        Assert.Equal(status, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData(LinkDpia, true)]
    [InlineData(LinkDpia, false)]
    [InlineData(UnlinkDpia, true)]
    [InlineData(UnlinkDpia, false)]
    public async Task TestAWithheldEntityIsAnsweredTheSameWhetherOrNotTheReportCoversIt(string tool, bool covered)
    {
        // T362: the clinic's health records. Neither the outcome nor the words may tell of the link.
        var world = new ClassifiedWorld();
        var prompter = Approving();
        var arguments = With(world.EditArguments(tool, excluded: false), "entity_id", 30);
        if (covered) world.Register.DpiaOf(1).Links.Add(new DpiaLinkDto { EntityId = 30, Kind = DpiaLinkKind.DataRecord, EntityName = ClassifiedWorld.Marker });
        arguments["version"] = world.Register.DpiaVersion();

        var answer = await world.Rig(prompter).CallAsync(tool, arguments);

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain("not cover", answer.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        Assert.Empty(prompter.WritePrompts);
        Assert.Empty(world.RegisterWrites);
    }

    [Fact]
    public async Task TestALinkedEntityRenamedWhileTheDialogWasOpenIsNotUnlinked()
    {
        var (rig, f, prompter) = Approved();
        prompter.OnWrite = (_, _) =>
        {
            f.Register.DpiaOf(1).Links[0].EntityName = "Year-end close";
            return Task.FromResult(true);
        };

        var answer = await rig.CallAsync(UnlinkDpia, f.ArgumentsFor(UnlinkDpia));

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAnUnlinkThatLandedIsReportedEvenWhenTheReportCannotBeReadBack()
    {
        var (rig, f, prompter) = Approved();
        var reads = 0;
        prompter.OnWrite = (_, _) =>
        {
            f.Register.DataCatalogue.GetDpiaAsync(1).Returns(_ => ++reads == 1
                ? Task.FromResult(JsonSerializer.Deserialize<DpiaDto>(JsonSerializer.Serialize(f.Register.DpiaOf(1)))!)
                : Task.FromException<DpiaDto>(new System.Net.Http.HttpRequestException("connection reset")));
            return Task.FromResult(true);
        };

        var answer = await rig.CallAsync(UnlinkDpia, f.ArgumentsFor(UnlinkDpia));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(AgentRiskLinkTools.Unlinked, (string?)answer.Data!["outcome"]);
        Assert.Null(answer.Data!["version"]);
        Assert.Single(f.Register.Writes);
    }

    // ---- retire_dpia (S80 D8) -----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(1, "draft")]
    [InlineData(2, "approved")]
    public async Task TestRetireDpiaShowsWhatItStopsCoveringAndItsReason(int report, string status)
    {
        var (rig, f, prompter) = Approved();
        f.Register.DpiaOf(report).Links.Add(new DpiaLinkDto { EntityId = 80, Kind = DpiaLinkKind.DataRecord, EntityName = "Payroll records" });

        var answer = await rig.CallAsync(RetireDpia, With(OfReport(f, RetireDpia, report), "expected_dependant_count", 2));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("status", status, "retired"), ("data_records_covered", "1", "0"), ("processes_covered", "1", "0"),
            ("covered entity #5", "Month-end close (#5)", null), ("covered entity #80", "Payroll records (#80)", null),
            ("reason", null, AgentRegisterFake.ReasonText)
        }, Rows(prompt).Select(r => (r.Field, r.Before?.Replace("“", "").Replace("”", ""), r.After)));
        Assert.Equal(status == "approved"
                ? new[] { AgentDpiaTools.AckRetirePermanentKey, AgentDpiaTools.AckRetireApprovedKey, AgentDpiaTools.AckRetireCoverageKey }
                : new[] { AgentDpiaTools.AckRetirePermanentKey, AgentDpiaTools.AckRetireCoverageKey }, prompt.Acknowledgements);
        Assert.Equal(AgentDpiaTools.RetireSideEffectsKey, prompt.SideEffectsKey);
        // Retired, never deleted: the row, its reason and what it covered stay as evidence.
        Assert.Equal(AgentDeletionContract.RetiredOutcome, (string?)answer.Data!["outcome"]);
        var row = f.Register.DpiaOf(report);
        Assert.Equal((DpiaStatus.Retired, AgentRegisterFake.ReasonText, 2), (row.Status, row.RetireReason, row.Links.Count));
        Assert.DoesNotContain(AgentRegisterFake.ReasonText, answer.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolDeleted);
    }

    [Fact]
    public async Task TestRetiringADraftThatCoversNothingAsksOnlyThePermanenceBox()
    {
        var (rig, f, prompter) = Approved();
        f.Register.DpiaOf(1).Links.Clear();

        var answer = await rig.CallAsync(RetireDpia, With(f.ArgumentsFor(RetireDpia), "expected_dependant_count", 0));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { AgentDpiaTools.AckRetirePermanentKey }, Assert.Single(prompter.WritePrompts).Acknowledgements);
    }

    [Theory]
    [InlineData("expected_dependant_count", "0", AgentToolErrors.Stale)]
    [InlineData("expected_dependant_count", "null", AgentToolErrors.Invalid)]
    [InlineData("reason", "null", AgentToolErrors.Invalid)]
    [InlineData("reason", "\"Too short\"", AgentToolErrors.Invalid)]
    [InlineData("reason", "\"The key is vault:v1:3:c2VjcmV0LWlk\"", AgentToolErrors.Invalid)]
    [InlineData("version", "\"rev-0000000000000000\"", AgentToolErrors.Stale)]
    [InlineData("dpia_id", "99", AgentToolErrors.NotFound)]
    [InlineData("retired", "", AgentToolErrors.Invalid)]
    public async Task TestRetireDpiaRefusesAWrongCountAShortReasonAndOneAlreadyRetired(string argument, string value, string status)
    {
        var (rig, f, prompter) = Approved();
        if (argument == "retired") f.Register.DpiaOf(1).Status = DpiaStatus.Retired;
        var arguments = f.ArgumentsFor(RetireDpia);
        if (value == "null") arguments.Remove(argument);
        else if (argument != "retired") arguments[argument] = JsonNode.Parse(value);

        var answer = await rig.CallAsync(RetireDpia, arguments);

        Assert.Equal(status, answer.Status);
        if (argument == "retired") Assert.Contains("already retired", (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Theory]
    [InlineData("renamed")]
    [InlineData("covered")]
    public async Task TestWhatTheReportCoversChangingWhileTheDialogWasOpenStopsItsRetirement(string what)
    {
        var (rig, f, prompter) = Approved();
        prompter.OnWrite = (_, _) =>
        {
            if (what == "renamed") f.Register.DpiaOf(1).Links[0].EntityName = "Year-end close";
            else f.Register.DpiaOf(1).Links.Add(new DpiaLinkDto { EntityId = 80, Kind = DpiaLinkKind.DataRecord, EntityName = "Payroll records" });
            return Task.FromResult(true);
        };

        var answer = await rig.CallAsync(RetireDpia, f.ArgumentsFor(RetireDpia));

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- never an approval (T654, S80 D5, D8) -------------------------------------------------------------------------------

    [Fact]
    public async Task TestNoToolApprovesAnImpactReport()
    {
        // Approving a report is a person's sign-off. The client has one method for it; no tool of the whole catalogue calls it, and no
        // argument of an impact-report tool names an approval or a state.
        var approvals = typeof(IDataCatalogueService).GetMethods().Select(m => m.Name).Where(n => n.Contains("Approv", StringComparison.Ordinal));
        Assert.Equal(new[] { nameof(IDataCatalogueService.ApproveDpiaAsync) }, approvals);
        foreach (var tool in new AgentEditFixtures().Catalog().Where(t => DpiaTools.Contains(t.Name)))
            Assert.DoesNotContain(tool.InputSchema()["properties"]!.AsObject().Select(p => p.Key),
                a => a.Contains("approv", StringComparison.Ordinal) || a.Contains("status", StringComparison.Ordinal));

        foreach (var name in new AgentEditFixtures().Catalog().Select(t => t.Name).ToList())
        {
            var f = new AgentEditFixtures();
            var (rig, _, _) = Approved(f);
            var answer = await rig.CallAsync(name, f.ArgumentsFor(name));

            Assert.False(answer.IsError, name + ": " + answer.Body);
            await f.Register.DataCatalogue.DidNotReceive().ApproveDpiaAsync(Arg.Any<int>());
            Assert.All(f.Register.Dpias.Where(d => d.Id != 2), d => Assert.NotEqual(DpiaStatus.Approved, d.Status));
            Assert.Equal((name, DpiaTools.Contains(name)), (name, f.Register.Writes.Any(w => w.Contains("dpia", StringComparison.Ordinal))));
        }
    }

    [Fact]
    public async Task TestNoDataCatalogueToolLinksARequirementToARisk()
    {
        // A risk cites a requirement in the section: no tool of this milestone writes it, and the texts that say so stay true.
        foreach (var name in new AgentEditFixtures().Catalog().Select(t => t.Name).ToList())
        {
            var f = new AgentEditFixtures();
            var (rig, _, _) = Approved(f);
            await rig.CallAsync(name, f.ArgumentsFor(name));

            Assert.DoesNotContain(f.Register.DataCatalogue.ReceivedCalls().Select(c => c.GetMethodInfo().Name),
                n => n is nameof(IDataCatalogueService.LinkRiskRequirementAsync) or nameof(IDataCatalogueService.UnlinkRiskRequirementAsync));
        }
    }
}
