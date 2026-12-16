using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using DAL;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Model.Assessments;
using Model.Exceptions;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using ServerServices.Interfaces;
using ServerServices.Services;
using Xunit;

namespace ServerServices.Tests.ServiceTests;

/// <summary>
/// M86 (T545, S72): risk links of an assessment run and of its answers. The risk scope is the one every risk read
/// applies (the <c>Risks</c> filter), so these tests seed risks on both sides of a scope and read as each side.
/// </summary>
[TestSubject(typeof(AssessmentRiskLinksService))]
public class AssessmentRiskLinksInMemoryTest : InMemoryServiceTestBase
{
    // FGV (1) ─┬─ Rio (2)
    //          └─ SP (3)
    private const int Fgv = 1, Rio = 2, Sp = 3;
    private const int Assessment = 1, SpAssessment = 2;
    private const int QFindings = 301, QNotes = 302, QSp = 303;
    private const int OpenRun = 10, SubmittedRun = 11, SpRun = 20;
    private const int FindingsAnswer = 100, NotesAnswer = 101, SubmittedAnswer = 110, SpAnswer = 200;
    private const int RioRisk = 500, RioRisk2 = 501, SpRisk = 600, Missing = 999;
    private const int Caller = 7;

    private const string QuestionText = "Houveram achados críticos?";
    private const string Comment = "Dois achados críticos na VPN";
    private const string SpSubject = "Exposição do SP";

    private static readonly DateTime Created = new(2026, 3, 1, 9, 0, 0, DateTimeKind.Utc);
    private static readonly User User = new() { Value = Caller, Name = "assessor", Login = "assessor" };

    private readonly IAssessmentRiskLinksService _svc;

    public AssessmentRiskLinksInMemoryTest()
    {
        _svc = GetService<IAssessmentRiskLinksService>();
        Seed(ctx =>
        {
            AddEntity(ctx, Fgv, null, "FGV");
            AddEntity(ctx, Rio, Fgv, "Rio");
            AddEntity(ctx, Sp, Fgv, "SP");
            ctx.Users.Add(new User
            {
                Value = Caller, Enabled = true, Name = "assessor", Login = "assessor", Email = "a@example.invalid",
                Type = "local", Password = "x"u8.ToArray(), RoleId = 1
            });
            ctx.Categories.Add(new Category { Value = 1, Name = "Operational" });
            ctx.Sources.Add(new Source { Value = 1, Name = "Assessment" });

            ctx.Assessments.Add(new DAL.Entities.Assessment { Id = Assessment, Name = "PENTEST", Created = Created, EntityId = Fgv });
            ctx.Assessments.Add(new DAL.Entities.Assessment { Id = SpAssessment, Name = "SP only", Created = Created, EntityId = Sp });
            ctx.AssessmentQuestions.Add(new AssessmentQuestion { Id = QFindings, AssessmentId = Assessment, Question = QuestionText });
            ctx.AssessmentQuestions.Add(new AssessmentQuestion { Id = QNotes, AssessmentId = Assessment, Question = "Notas" });
            ctx.AssessmentQuestions.Add(new AssessmentQuestion { Id = QSp, AssessmentId = SpAssessment, Question = "SP" });

            ctx.AssessmentRuns.Add(Run(OpenRun, Assessment, Rio, AssessmentStatus.Open));
            ctx.AssessmentRuns.Add(Run(SubmittedRun, Assessment, Rio, AssessmentStatus.Submitted));
            ctx.AssessmentRuns.Add(Run(SpRun, SpAssessment, Sp, AssessmentStatus.Open));

            ctx.AssessmentRunAnswers.Add(Answer(FindingsAnswer, OpenRun, QFindings, Comment));
            ctx.AssessmentRunAnswers.Add(Answer(NotesAnswer, OpenRun, QNotes, null));
            ctx.AssessmentRunAnswers.Add(Answer(SubmittedAnswer, SubmittedRun, QFindings, null));
            ctx.AssessmentRunAnswers.Add(Answer(SpAnswer, SpRun, QSp, null));

            ctx.Risks.Add(NewRisk(RioRisk, Rio, "Risco do Rio"));
            ctx.Risks.Add(NewRisk(RioRisk2, Rio, "Outro risco do Rio"));
            ctx.Risks.Add(NewRisk(SpRisk, Sp, SpSubject));
        });
    }

    private static void AddEntity(DAL.Context.NRDbContext ctx, int id, int? parent, string name)
    {
        ctx.Entities.Add(new Entity
        {
            Id = id, Parent = parent, DefinitionName = "unit", DefinitionVersion = "1", Status = "active", Created = Created,
            Updated = Created
        });
        ctx.EntitiesProperties.Add(new EntitiesProperty { Id = id, Entity = id, Type = "name", Value = name, OldValue = "", Name = "name" });
    }

    private static AssessmentRun Run(int id, int assessment, int entity, AssessmentStatus status) => new()
    {
        Id = id, AssessmentId = assessment, EntityId = entity, RunDate = Created.AddDays(id), Status = (int)status
    };

    private static AssessmentRunAnswer Answer(int id, int run, int question, string? comment) => new()
    {
        Id = id, AssessmentRunId = run, AssessmentQuestionId = question, AnswerContentJson = "\"Sim\"", Comment = comment,
        LastUpdatedAt = Created
    };

    private static Risk NewRisk(int id, int entity, string subject) => new()
    {
        Id = id, Status = "New", Subject = subject, ReferenceId = $"REF-{id}", Assessment = "", Notes = "",
        RiskCatalogMapping = "", ThreatCatalogMapping = "", EntityId = entity, SubmissionDate = Created, LastUpdate = Created
    };

    private List<AssessmentRunRisk> RunLinks()
    {
        using var db = OpenContext();
        return db.AssessmentRunRisks.AsNoTracking().IgnoreQueryFilters().ToList();
    }

    private List<AssessmentRunAnswerRisk> AnswerLinks()
    {
        using var db = OpenContext();
        return db.AssessmentRunAnswerRisks.AsNoTracking().IgnoreQueryFilters().ToList();
    }

    private int RiskCount()
    {
        using var db = OpenContext();
        return db.Risks.IgnoreQueryFilters().Count();
    }

    /// <summary>A reader of the Rio unit: sees the assessment (FGV) and Rio's risks, not SP's.</summary>
    private void ScopeToRio() => ScopeTo(Fgv, Rio);

    // --- linking ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestARiskIsLinkedToTheRunAndListed()
    {
        var linked = await _svc.LinkRunRiskAsync(OpenRun, RioRisk, User);

        Assert.Equal(RioRisk, linked.RiskId);
        Assert.Equal("Risco do Rio", linked.Subject);
        Assert.Equal(Caller, linked.LinkedById);

        var list = await _svc.GetRunRisksAsync(OpenRun);
        Assert.Equal(new[] { RioRisk }, list.Risks.Select(r => r.RiskId));
        Assert.Equal(0, list.HiddenCount);

        var stored = Assert.Single(RunLinks());
        Assert.Equal(Caller, stored.CreatedById);
        Assert.Equal(DateTimeKind.Utc, stored.CreatedAt.Kind);
    }

    [Fact]
    public async Task TestARiskIsLinkedToAnAnswerAndListed()
    {
        await _svc.LinkAnswerRiskAsync(OpenRun, FindingsAnswer, RioRisk, User);

        var list = await _svc.GetAnswerRisksAsync(OpenRun, FindingsAnswer);
        Assert.Equal(new[] { RioRisk }, list.Risks.Select(r => r.RiskId));
        Assert.Equal(FindingsAnswer, Assert.Single(AnswerLinks()).AssessmentRunAnswerId);
    }

    [Fact]
    public async Task TestLinkingTheSameRiskTwiceKeepsOneLink()
    {
        await _svc.LinkRunRiskAsync(OpenRun, RioRisk, User);
        await _svc.LinkRunRiskAsync(OpenRun, RioRisk, User);
        await _svc.LinkAnswerRiskAsync(OpenRun, FindingsAnswer, RioRisk, User);
        await _svc.LinkAnswerRiskAsync(OpenRun, FindingsAnswer, RioRisk, User);

        Assert.Single(RunLinks());
        Assert.Single(AnswerLinks());
    }

    /// <summary>Security (S72 D2): a risk outside the caller's scope cannot be linked, to the run or to an answer.</summary>
    [Fact]
    public async Task TestARiskOutsideTheCallersScopeCannotBeLinked()
    {
        ScopeToRio();

        var run = await Assert.ThrowsAsync<InvalidParameterException>(() => _svc.LinkRunRiskAsync(OpenRun, SpRisk, User));
        var answer = await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.LinkAnswerRiskAsync(OpenRun, FindingsAnswer, SpRisk, User));

        Assert.Equal("riskId", run.ParameterName);
        Assert.Equal("riskId", answer.ParameterName);
        Assert.Empty(RunLinks());
        Assert.Empty(AnswerLinks());
    }

    /// <summary>Security (S72 D2): a risk that does not exist gets the very refusal an out-of-scope one gets.</summary>
    [Fact]
    public async Task TestANonexistentRiskIsRefusedLikeAnOutOfScopeOne()
    {
        ScopeToRio();

        var missing = await Assert.ThrowsAsync<InvalidParameterException>(() => _svc.LinkRunRiskAsync(OpenRun, Missing, User));
        var outside = await Assert.ThrowsAsync<InvalidParameterException>(() => _svc.LinkRunRiskAsync(OpenRun, SpRisk, User));

        Assert.Equal(missing.ParameterName, outside.ParameterName);
        Assert.Equal(missing.Message, outside.Message);
    }

    /// <summary>S72 D5: the run's links and an answer's links are independent of each other.</summary>
    [Fact]
    public async Task TestTheRunAndAnswerLinksAreIndependent()
    {
        await _svc.LinkAnswerRiskAsync(OpenRun, FindingsAnswer, RioRisk, User);
        Assert.Empty((await _svc.GetRunRisksAsync(OpenRun)).Risks);

        await _svc.LinkRunRiskAsync(OpenRun, RioRisk2, User);
        Assert.Equal(new[] { RioRisk }, (await _svc.GetAnswerRisksAsync(OpenRun, FindingsAnswer)).Risks.Select(r => r.RiskId));

        await _svc.UnlinkRunRiskAsync(OpenRun, RioRisk2);
        Assert.Equal(new[] { RioRisk }, (await _svc.GetAnswerRisksAsync(OpenRun, FindingsAnswer)).Risks.Select(r => r.RiskId));
        Assert.Empty((await _svc.GetAnswerRisksAsync(OpenRun, NotesAnswer)).Risks);
    }

    /// <summary>Security (S72 D3): a submitted run's answers are read-only, but its links are not.</summary>
    [Fact]
    public async Task TestALinkIsAllowedOnASubmittedRun()
    {
        await _svc.LinkRunRiskAsync(SubmittedRun, RioRisk, User);
        await _svc.LinkAnswerRiskAsync(SubmittedRun, SubmittedAnswer, RioRisk, User);
        Assert.Single(RunLinks());
        Assert.Single(AnswerLinks());

        await _svc.UnlinkRunRiskAsync(SubmittedRun, RioRisk);
        await _svc.UnlinkAnswerRiskAsync(SubmittedRun, SubmittedAnswer, RioRisk);
        Assert.Empty(RunLinks());
        Assert.Empty(AnswerLinks());
    }

    /// <summary>A run outside the caller's scope, or an answer that is not the run's, is not found for every route.</summary>
    [Fact]
    public async Task TestARunOrAnswerOutsideTheCallersScopeIsNotFound()
    {
        ScopeToRio();

        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.GetRunRisksAsync(SpRun));
        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.GetRunRiskLinksAsync(SpRun));
        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.LinkRunRiskAsync(SpRun, RioRisk, User));
        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.UnlinkRunRiskAsync(SpRun, RioRisk));
        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.GetAnswerRisksAsync(OpenRun, SpAnswer));
        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.LinkAnswerRiskAsync(OpenRun, SpAnswer, RioRisk, User));
        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.LinkAnswerRiskAsync(OpenRun, SubmittedAnswer, RioRisk, User));
        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.UnlinkAnswerRiskAsync(OpenRun, Missing, RioRisk));
        await Assert.ThrowsAsync<DataNotFoundException>(() =>
            _svc.CreateRiskFromAnswerAsync(SpRun, SpAnswer, Request(), User));
        Assert.Empty(RunLinks());
        Assert.Empty(AnswerLinks());
    }

    // --- reading ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// Security (S72 D6): a read never lists a risk outside the reader's scope — neither its id nor its subject — and
    /// counts it in <c>hiddenCount</c>, on the run, on the answer and in the whole-run read.
    /// </summary>
    [Fact]
    public async Task TestAReadNeverListsARiskOutsideTheReadersScope()
    {
        await _svc.LinkRunRiskAsync(OpenRun, RioRisk, User);
        await _svc.LinkRunRiskAsync(OpenRun, SpRisk, User);
        await _svc.LinkAnswerRiskAsync(OpenRun, FindingsAnswer, RioRisk, User);
        await _svc.LinkAnswerRiskAsync(OpenRun, FindingsAnswer, SpRisk, User);
        await _svc.LinkAnswerRiskAsync(OpenRun, NotesAnswer, SpRisk, User);

        ScopeToRio();

        var run = await _svc.GetRunRisksAsync(OpenRun);
        Assert.Equal(new[] { RioRisk }, run.Risks.Select(r => r.RiskId));
        Assert.Equal(1, run.HiddenCount);

        var answer = await _svc.GetAnswerRisksAsync(OpenRun, FindingsAnswer);
        Assert.Equal(new[] { RioRisk }, answer.Risks.Select(r => r.RiskId));
        Assert.Equal(1, answer.HiddenCount);

        var all = await _svc.GetRunRiskLinksAsync(OpenRun);
        Assert.Equal(new[] { RioRisk }, all.Run.Risks.Select(r => r.RiskId));
        Assert.Equal(1, all.Run.HiddenCount);
        Assert.Equal(new[] { FindingsAnswer, NotesAnswer }, all.Answers.Select(a => a.AnswerId));
        Assert.Equal(new[] { QFindings, QNotes }, all.Answers.Select(a => a.QuestionId));
        Assert.Equal(new[] { 1, 1 }, all.Answers.Select(a => a.HiddenCount));
        Assert.Empty(all.Answers.Single(a => a.AnswerId == NotesAnswer).Risks);

        foreach (var json in new[] { JsonSerializer.Serialize(run), JsonSerializer.Serialize(answer), JsonSerializer.Serialize(all) })
        {
            Assert.DoesNotContain(SpSubject, json);
            Assert.DoesNotContain(SpRisk.ToString(), json);
        }
    }

    [Fact]
    public async Task TestAGlobalReaderSeesEveryLink()
    {
        await _svc.LinkRunRiskAsync(OpenRun, RioRisk, User);
        await _svc.LinkRunRiskAsync(OpenRun, SpRisk, User);

        var run = await _svc.GetRunRisksAsync(OpenRun);
        Assert.Equal(new[] { RioRisk, SpRisk }, run.Risks.Select(r => r.RiskId).Order());
        Assert.Equal(0, run.HiddenCount);
    }

    // --- unlinking --------------------------------------------------------------------------------------------------

    /// <summary>Security (S72 D6): a write over a link whose risk the caller cannot see is refused 409, and the link stays.</summary>
    [Fact]
    public async Task TestUnlinkingARiskOutsideTheCallersScopeIsRefused()
    {
        await _svc.LinkRunRiskAsync(OpenRun, SpRisk, User);
        await _svc.LinkAnswerRiskAsync(OpenRun, FindingsAnswer, SpRisk, User);
        ScopeToRio();

        var run = await Assert.ThrowsAsync<RuleBrokenException>(() => _svc.UnlinkRunRiskAsync(OpenRun, SpRisk));
        var answer = await Assert.ThrowsAsync<RuleBrokenException>(() =>
            _svc.UnlinkAnswerRiskAsync(OpenRun, FindingsAnswer, SpRisk));

        Assert.Equal(AssessmentRiskLinkRules.RiskOutsideScopeRule, run.RuleName);
        Assert.Equal(AssessmentRiskLinkRules.RiskOutsideScopeRule, answer.RuleName);
        Assert.Single(RunLinks());
        Assert.Single(AnswerLinks());
    }

    /// <summary>Security (S72 D6): the refusal is the same whether the hidden risk exists, is linked, or neither.</summary>
    [Fact]
    public async Task TestTheUnlinkRefusalIsTheSameWhetherTheHiddenRiskExistsOrNot()
    {
        await _svc.LinkRunRiskAsync(OpenRun, SpRisk, User);
        ScopeToRio();

        var linked = await Assert.ThrowsAsync<RuleBrokenException>(() => _svc.UnlinkRunRiskAsync(OpenRun, SpRisk));
        var unlinked = await Assert.ThrowsAsync<RuleBrokenException>(() => _svc.UnlinkAnswerRiskAsync(OpenRun, NotesAnswer, SpRisk));
        var missing = await Assert.ThrowsAsync<RuleBrokenException>(() => _svc.UnlinkRunRiskAsync(OpenRun, Missing));

        Assert.All(new[] { linked, unlinked, missing }, ex =>
        {
            Assert.Equal(AssessmentRiskLinkRules.RiskOutsideScopeRule, ex.RuleName);
            Assert.Equal(AssessmentRiskLinkRules.RiskOutsideScopeMessage, ex.Message);
        });
    }

    [Fact]
    public async Task TestUnlinkingAVisibleRiskThatIsNotLinkedIsNotFound()
    {
        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.UnlinkRunRiskAsync(OpenRun, RioRisk));
        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.UnlinkAnswerRiskAsync(OpenRun, FindingsAnswer, RioRisk));
    }

    // --- create from an answer --------------------------------------------------------------------------------------

    private static AssessmentRiskFromAnswerRequest Request(string? subject = null, int? category = 1, int? source = 1) =>
        new() { Subject = subject, CategoryId = category, SourceId = source };

    /// <summary>S72 D4: the risk is created by the risk service, pre-filled from the answer, and linked to the answer only.</summary>
    [Fact]
    public async Task TestCreatingARiskFromAnAnswerLinksIt()
    {
        var linked = await _svc.CreateRiskFromAnswerAsync(OpenRun, FindingsAnswer, Request(), User);

        using var db = OpenContext();
        var risk = db.Risks.AsNoTracking().IgnoreQueryFilters().Include(r => r.Entities).Single(r => r.Id == linked.RiskId);
        Assert.Equal(QuestionText, risk.Subject);
        Assert.Equal(Comment, risk.Notes);
        Assert.Equal(Rio, risk.EntityId);
        Assert.Equal(new[] { Rio }, risk.Entities.Select(e => e.Id));
        Assert.Equal(Caller, risk.SubmittedBy);
        Assert.Equal("New", risk.Status);
        Assert.Equal(1, risk.Category);
        Assert.Equal(1, risk.Source);

        var link = Assert.Single(AnswerLinks());
        Assert.Equal((FindingsAnswer, risk.Id, Caller), (link.AssessmentRunAnswerId, link.RiskId, link.CreatedById));
        Assert.Empty(RunLinks());
        Assert.Equal(QuestionText, linked.Subject);
    }

    [Fact]
    public async Task TestASubjectGivenInTheRequestReplacesTheQuestionText()
    {
        var linked = await _svc.CreateRiskFromAnswerAsync(OpenRun, NotesAnswer, Request("  VPN sem MFA  "), User);

        Assert.Equal("VPN sem MFA", linked.Subject);
        using var db = OpenContext();
        Assert.Equal("", db.Risks.IgnoreQueryFilters().Single(r => r.Id == linked.RiskId).Notes);
    }

    [Fact]
    public async Task TestCreatingARiskFromAnAnswerIsAllowedOnASubmittedRun()
    {
        await _svc.CreateRiskFromAnswerAsync(SubmittedRun, SubmittedAnswer, Request(), User);

        Assert.Equal(SubmittedAnswer, Assert.Single(AnswerLinks()).AssessmentRunAnswerId);
    }

    [Fact]
    public async Task TestCreatingARiskRequiresACategoryASourceAndABoundedSubject()
    {
        var category = await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.CreateRiskFromAnswerAsync(OpenRun, FindingsAnswer, Request(category: null), User));
        var source = await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.CreateRiskFromAnswerAsync(OpenRun, FindingsAnswer, Request(source: 0), User));
        var subject = await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.CreateRiskFromAnswerAsync(OpenRun, FindingsAnswer,
                Request(new string('x', AssessmentRiskLinkRules.MaxSubjectLength + 1)), User));

        Assert.Equal("categoryId", category.ParameterName);
        Assert.Equal("sourceId", source.ParameterName);
        Assert.Equal("subject", subject.ParameterName);
        Assert.Equal(3, RiskCount());
        Assert.Empty(AnswerLinks());
    }

    /// <summary>
    /// Security (S72 D4): when the risk creation service refuses — an unknown category or source, or a risk the caller's
    /// scope could not hold (the write guard) — no risk is created and nothing is linked.
    /// </summary>
    [Fact]
    public async Task TestCreatingARiskWritesNoLinkWhenTheRiskServiceRefuses()
    {
        var category = await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.CreateRiskFromAnswerAsync(OpenRun, FindingsAnswer, Request(category: 77), User));
        var source = await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.CreateRiskFromAnswerAsync(OpenRun, FindingsAnswer, Request(source: 77), User));
        Assert.Equal("categoryId", category.ParameterName);
        Assert.Equal("sourceId", source.ParameterName);

        // Sees the run (its assessment is FGV's) but not the run's entity, Rio, where the risk would be filed.
        ScopeTo(Fgv, Sp);
        var scope = await Assert.ThrowsAsync<RuleBrokenException>(() =>
            _svc.CreateRiskFromAnswerAsync(OpenRun, FindingsAnswer, Request(), User));
        Assert.Equal(AssessmentRiskLinkRules.RiskOutsideScopeRule, scope.RuleName);

        Assert.Equal(3, RiskCount());
        Assert.Empty(AnswerLinks());
        Assert.Empty(RunLinks());
    }

    // --- deletion ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// Security (S72 D1): a link goes with its run, its answer or its risk, and never takes the other side with it. The
    /// EF model's cascade is exercised here; the database's ON DELETE CASCADE is <c>AssessmentRiskLinksSchemaTest</c>.
    /// </summary>
    [Fact]
    public async Task TestALinkIsRemovedWithItsRunItsAnswerOrItsRiskWithoutTouchingTheOtherSide()
    {
        await _svc.LinkRunRiskAsync(OpenRun, RioRisk, User);
        await _svc.LinkRunRiskAsync(SubmittedRun, RioRisk2, User);
        await _svc.LinkAnswerRiskAsync(OpenRun, FindingsAnswer, RioRisk2, User);
        await _svc.LinkAnswerRiskAsync(OpenRun, NotesAnswer, RioRisk, User);

        DeleteTracked(db => db.Risks.Single(r => r.Id == RioRisk));
        Assert.Equal(new[] { RioRisk2, RioRisk2 }, RunLinks().Select(l => l.RiskId).Concat(AnswerLinks().Select(l => l.RiskId)));
        Assert.True(RowExists(db => db.AssessmentRuns.Any(r => r.Id == OpenRun)));
        Assert.True(RowExists(db => db.AssessmentRunAnswers.Any(a => a.Id == NotesAnswer)));

        DeleteTracked(db => db.AssessmentRunAnswers.Single(a => a.Id == FindingsAnswer));
        Assert.Empty(AnswerLinks());
        Assert.True(RowExists(db => db.Risks.Any(r => r.Id == RioRisk2)));

        DeleteTracked(db => db.AssessmentRuns.Single(r => r.Id == SubmittedRun));
        Assert.Empty(RunLinks());
        Assert.True(RowExists(db => db.Risks.Any(r => r.Id == RioRisk2)));
    }

    /// <summary>Deletes one row with every link loaded, so EF applies the model's delete behaviour to them.</summary>
    private void DeleteTracked(Func<DAL.Context.AuditableContext, object> row)
    {
        using var db = OpenContext();
        db.AssessmentRunRisks.Load();
        db.AssessmentRunAnswerRisks.Load();
        db.AssessmentRunAnswers.Load();
        db.Remove(row(db));
        db.SaveChanges();
    }

    private bool RowExists(Func<DAL.Context.AuditableContext, bool> probe)
    {
        using var db = OpenContext();
        return probe(db);
    }

    // --- the risk's side --------------------------------------------------------------------------------------------

    /// <summary>
    /// S72 D7: the runs citing a risk, through the run or an answer, are those the reader may see; the others are only
    /// counted (S72 D6).
    /// </summary>
    [Fact]
    public async Task TestTheRunsCitingARiskAreOnlyThoseTheReaderMaySee()
    {
        await _svc.LinkRunRiskAsync(OpenRun, RioRisk, User);
        await _svc.LinkAnswerRiskAsync(OpenRun, FindingsAnswer, RioRisk, User);
        await _svc.LinkAnswerRiskAsync(SubmittedRun, SubmittedAnswer, RioRisk, User);
        await _svc.LinkRunRiskAsync(SpRun, RioRisk, User);

        var global = await _svc.GetRunsCitingRiskAsync(RioRisk);
        Assert.Equal(new[] { SpRun, SubmittedRun, OpenRun }, global.Runs.Select(r => r.RunId));
        Assert.Equal(0, global.HiddenCount);

        ScopeToRio();
        var scoped = await _svc.GetRunsCitingRiskAsync(RioRisk);
        Assert.Equal(new[] { SubmittedRun, OpenRun }, scoped.Runs.Select(r => r.RunId));
        Assert.Equal(1, scoped.HiddenCount);

        var open = scoped.Runs.Single(r => r.RunId == OpenRun);
        Assert.True(open.CitedByRun);
        Assert.Equal(new[] { QFindings }, open.CitingQuestionIds);
        Assert.Equal("PENTEST", open.AssessmentName);
        Assert.Equal("Rio", open.EntityName);
        var submitted = scoped.Runs.Single(r => r.RunId == SubmittedRun);
        Assert.False(submitted.CitedByRun);
        Assert.Equal((int)AssessmentStatus.Submitted, submitted.Status);
    }

    /// <summary>
    /// Security (S72 D14): a run is visible through its assessment's entity, not its own, so a reader of FGV and Rio sees
    /// the run of the FGV assessment on SP — but not SP: the citation carries neither its id nor its name, only the flag.
    /// The reader's own entities, and a global reader, still get both.
    /// </summary>
    [Fact]
    public async Task TestTheEntityOfACitingRunOutsideTheReadersScopeIsRedacted()
    {
        const int FgvRunOnSp = 12;
        Seed(ctx => ctx.AssessmentRuns.Add(Run(FgvRunOnSp, Assessment, Sp, AssessmentStatus.Open)));
        await _svc.LinkRunRiskAsync(FgvRunOnSp, RioRisk, User);
        await _svc.LinkRunRiskAsync(OpenRun, RioRisk, User);

        var global = (await _svc.GetRunsCitingRiskAsync(RioRisk)).Runs.Single(r => r.RunId == FgvRunOnSp);
        Assert.Equal((Sp, "SP", false), (global.EntityId, global.EntityName, global.EntityRedacted));

        ScopeToRio();
        var scoped = await _svc.GetRunsCitingRiskAsync(RioRisk);

        var onSp = scoped.Runs.Single(r => r.RunId == FgvRunOnSp);
        Assert.True(onSp.EntityRedacted);
        Assert.Null(onSp.EntityId);
        Assert.Null(onSp.EntityName);
        Assert.Equal("PENTEST", onSp.AssessmentName);

        var onRio = scoped.Runs.Single(r => r.RunId == OpenRun);
        Assert.Equal((Rio, "Rio", false), (onRio.EntityId, onRio.EntityName, onRio.EntityRedacted));

        Assert.DoesNotContain("\"SP\"", JsonSerializer.Serialize(scoped));
    }

    /// <summary>
    /// S72 D11: when a step after the risk's creation fails — here the run's entity no longer exists, so the risk service's
    /// association refuses it — the answer is the typed refusal carrying the new risk's id, never a not-found that invites
    /// a retry creating a second risk. The risk stays (the documented orphan); no link is written; the log names ids only.
    /// </summary>
    [Fact]
    public async Task TestACreatedRiskThatCannotBeLinkedIsReportedWithItsIdNotAsNotFound()
    {
        const int GoneEntity = 98, OrphanRun = 13, OrphanAnswer = 130;
        Seed(ctx =>
        {
            ctx.AssessmentRuns.Add(Run(OrphanRun, Assessment, GoneEntity, AssessmentStatus.Open));
            ctx.AssessmentRunAnswers.Add(Answer(OrphanAnswer, OrphanRun, QFindings, Comment));
        });
        var sink = new CapturingSink();
        var logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(sink).CreateLogger();
        var svc = new AssessmentRiskLinksService(logger, GetService<IDalService>(), GetService<IRisksService>());

        var refused = await Assert.ThrowsAsync<AssessmentRiskCreatedNotLinkedException>(() =>
            svc.CreateRiskFromAnswerAsync(OrphanRun, OrphanAnswer, Request(), User));

        Assert.Equal(AssessmentRiskLinkRules.RiskCreatedNotLinkedRule, refused.RuleName);
        Assert.Equal(4, RiskCount());
        using (var db = OpenContext())
            Assert.Equal(QuestionText, db.Risks.IgnoreQueryFilters().Single(r => r.Id == refused.RiskId).Subject);
        Assert.Empty(AnswerLinks());

        var logged = Assert.Single(sink.Events, e => e.Level == LogEventLevel.Error);
        Assert.Contains(refused.RiskId.ToString(), logged.RenderMessage());
        Assert.All(logged.Properties.Values, v => Assert.Matches("^-?[0-9]+$", v.ToString()));
        Assert.DoesNotContain(QuestionText, logged.RenderMessage());
        Assert.DoesNotContain(Comment, logged.RenderMessage());
    }

    [Fact]
    public async Task TestTheRunsCitingARiskOutsideTheCallersScopeAreNotFound()
    {
        ScopeToRio();

        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.GetRunsCitingRiskAsync(SpRisk));
        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.GetRunsCitingRiskAsync(Missing));
    }

    // --- logs -------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Security (S72): the service's log lines carry ids only — never a risk subject, a question or an answer's comment.
    /// Asserted on log output on purpose: the claim is about the log.
    /// </summary>
    [Fact]
    public async Task TestTheLogLinesCarryIdsOnly()
    {
        var sink = new CapturingSink();
        var logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(sink).CreateLogger();
        var svc = new AssessmentRiskLinksService(logger, GetService<IDalService>(), GetService<IRisksService>());

        await svc.LinkRunRiskAsync(OpenRun, RioRisk, User);
        await svc.LinkAnswerRiskAsync(OpenRun, FindingsAnswer, RioRisk, User);
        var created = await svc.CreateRiskFromAnswerAsync(OpenRun, FindingsAnswer, Request(), User);
        await svc.UnlinkAnswerRiskAsync(OpenRun, FindingsAnswer, created.RiskId);
        await svc.UnlinkRunRiskAsync(OpenRun, RioRisk);

        Assert.True(sink.Events.Count >= 5);
        foreach (var e in sink.Events)
        {
            var text = e.RenderMessage();
            Assert.DoesNotContain("Risco do Rio", text);
            Assert.DoesNotContain(QuestionText, text);
            Assert.DoesNotContain(Comment, text);
            Assert.All(e.Properties.Values, v => Assert.Matches("^-?[0-9]+$", v.ToString()));
        }
    }

    private sealed class CapturingSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];

        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }
}
