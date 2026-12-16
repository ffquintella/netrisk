using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Model.Assessments;
using Model.Exceptions;
using ServerServices.Assessments;
using ServerServices.Interfaces;
using Xunit;

namespace ServerServices.Tests.ServiceTests;

/// <summary>
/// M87 (T549, S73 D6): the structure usage read — counts per question and option, runs by status — through the caller's
/// scope. The fixture holds each kind of row a question or option deletion touches, plus rows that must not count.
/// </summary>
[TestSubject(typeof(AssessmentStructureUsageQuery))]
public class AssessmentStructureUsageInMemoryTest : InMemoryServiceTestBase
{
    // FGV (1) ─┬─ Rio (2)
    //          └─ SP (3)
    private const int Fgv = 1, Rio = 2, Sp = 3;
    private const int Assessment = 1, SpAssessment = 2, Missing = 999;
    private const int QChoice = 301, QText = 302, QUnused = 303, QEntity = 304, QSp = 401;
    private const int OYes = 501, ONo = 502, OMaybe = 503;
    private const int OpenRun = 10, SubmittedRun = 11, CancelledRun = 12, SubmittedRun2 = 13, SpRun = 20;

    private static readonly DateTime Created = new(2026, 3, 1, 9, 0, 0, DateTimeKind.Utc);

    private readonly IAssessmentsService _svc;

    public AssessmentStructureUsageInMemoryTest()
    {
        _svc = GetService<IAssessmentsService>();
        Seed(ctx =>
        {
            AddEntity(ctx, Fgv, null, "FGV");
            AddEntity(ctx, Rio, Fgv, "Rio");
            AddEntity(ctx, Sp, Fgv, "SP");

            ctx.Assessments.Add(new DAL.Entities.Assessment { Id = Assessment, Name = "PENTEST", Created = Created, EntityId = Fgv });
            ctx.Assessments.Add(new DAL.Entities.Assessment { Id = SpAssessment, Name = "SP", Created = Created, EntityId = Sp });

            // Seeded out of display order: the read lists by page, order and id.
            ctx.AssessmentQuestions.Add(Question(QUnused, 2, 0, AssessmentAnswerType.Text));
            ctx.AssessmentQuestions.Add(Question(QText, 1, 1, AssessmentAnswerType.Text));
            ctx.AssessmentQuestions.Add(Question(QChoice, 1, 0, AssessmentAnswerType.MultipleChoice));
            ctx.AssessmentQuestions.Add(Question(QEntity, 2, 1, AssessmentAnswerType.Entity));
            ctx.AssessmentQuestions.Add(new AssessmentQuestion { Id = QSp, AssessmentId = SpAssessment, Question = "SP" });

            ctx.AssessmentAnswers.Add(Option(OMaybe, "Talvez", 2));
            ctx.AssessmentAnswers.Add(Option(OYes, "Sim", 0));
            ctx.AssessmentAnswers.Add(Option(ONo, "Não", 1));

            ctx.AssessmentRuns.Add(Run(OpenRun, Assessment, AssessmentStatus.Open));
            ctx.AssessmentRuns.Add(Run(SubmittedRun, Assessment, AssessmentStatus.Submitted));
            ctx.AssessmentRuns.Add(Run(CancelledRun, Assessment, AssessmentStatus.Cancelled));
            ctx.AssessmentRuns.Add(Run(SubmittedRun2, Assessment, AssessmentStatus.Submitted));
            ctx.AssessmentRuns.Add(Run(SpRun, SpAssessment, AssessmentStatus.Submitted));

            // The choice question: two chosen options, one row holding only a file, one row holding nothing.
            ctx.AssessmentRunAnswers.Add(Answer(100, OpenRun, QChoice, "\"Sim\"", option: OYes));
            ctx.AssessmentRunAnswers.Add(Answer(101, SubmittedRun, QChoice, "\"Não\"", option: ONo));
            ctx.AssessmentRunAnswers.Add(Answer(102, CancelledRun, QChoice, "\"\""));
            ctx.AssessmentRunAnswers.Add(Answer(103, SubmittedRun2, QChoice, "\"\""));
            // A legacy row naming "Sim" in the second submitted run.
            ctx.AssessmentRunsAnswers.Add(new AssessmentRunsAnswer { Id = 1, RunId = SubmittedRun2, QuestionId = QChoice, AnswerId = OYes });

            // The text question: a comment alone counts, a value counts.
            ctx.AssessmentRunAnswers.Add(Answer(104, OpenRun, QText, "\"\"", comment: "Observação"));
            ctx.AssessmentRunAnswers.Add(Answer(105, SubmittedRun, QText, "\"texto\""));

            // The entity question: the entity link counts, whitespace and an empty comment do not.
            ctx.AssessmentRunAnswers.Add(Answer(107, OpenRun, QEntity, "\"\"", entity: Rio));
            ctx.AssessmentRunAnswers.Add(Answer(108, SubmittedRun, QEntity, "\"   \"", comment: "  "));

            // Another assessment's answer, never counted here.
            ctx.AssessmentRunAnswers.Add(Answer(200, SpRun, QSp, "\"Sim\""));

            ctx.NrFiles.Add(EvidenceFile(900, 100));
            ctx.NrFiles.Add(EvidenceFile(901, 100));
            ctx.NrFiles.Add(EvidenceFile(902, 102));
            ctx.NrFiles.Add(EvidenceFile(903, 200));

            ctx.AssessmentRunAnswerRisks.Add(RiskLink(1, 100));
            ctx.AssessmentRunAnswerRisks.Add(RiskLink(2, 103));
            ctx.AssessmentRunAnswerRisks.Add(RiskLink(3, 200));

            ctx.PendingRisks.Add(PendingRisk(1, OYes, Fgv));
            ctx.PendingRisks.Add(PendingRisk(2, OYes, Rio));
            ctx.PendingRisks.Add(PendingRisk(3, ONo, Sp));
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

    private static AssessmentQuestion Question(int id, int page, int order, AssessmentAnswerType type) => new()
    {
        Id = id, AssessmentId = Assessment, Question = $"Q{id}", PageNumber = page, Order = order, AnswerType = type
    };

    private static AssessmentAnswer Option(int id, string text, int order) => new()
    {
        Id = id, AssessmentId = Assessment, QuestionId = QChoice, Answer = text, Order = order, RiskSubject = [],
        AssessmentScoringId = 1
    };

    private static AssessmentRun Run(int id, int assessment, AssessmentStatus status) => new()
    {
        Id = id, AssessmentId = assessment, EntityId = Rio, RunDate = Created, Status = (int)status
    };

    private static AssessmentRunAnswer Answer(int id, int run, int question, string content, int? option = null,
        string? comment = null, int? entity = null) => new()
    {
        Id = id, AssessmentRunId = run, AssessmentQuestionId = question, AnswerContentJson = content,
        AssessmentAnswerId = option, Comment = comment, EntityId = entity, LastUpdatedAt = Created
    };

    private static NrFile EvidenceFile(int id, int answerId) => new()
    {
        Id = id, Name = $"evidence-{id}.pdf", UniqueName = $"evidence-{id}", Type = "19", Size = 1, User = 1, Content = [1],
        Timestamp = Created, AssessmentRunAnswerId = answerId
    };

    private static AssessmentRunAnswerRisk RiskLink(int id, int answerId) => new()
    {
        Id = id, AssessmentRunAnswerId = answerId, RiskId = 700 + id, CreatedAt = Created
    };

    private static PendingRisk PendingRisk(int id, int optionId, int entityId) => new()
    {
        Id = id, AssessmentId = Assessment, AssessmentAnswerId = optionId, EntityId = entityId,
        Subject = Encoding.UTF8.GetBytes($"Pending {id}"), Comment = "", SubmissionDate = Created
    };

    [Fact]
    public async Task TestUsageCountsWhatADeletionRemoves()
    {
        var usage = await _svc.GetStructureUsageAsync(Assessment);
        var choice = usage.Questions.Single(q => q.QuestionId == QChoice);

        // Rows 100, 101 (a value), 102 (a file) and the legacy row; row 103 holds nothing and is not an answer.
        Assert.Equal(4, choice.Answers);
        Assert.Equal(4, choice.Runs);
        Assert.Equal(2, choice.SubmittedRuns);
        Assert.Equal(3, choice.EvidenceFiles);
        Assert.Equal(2, choice.RiskLinks);

        // The same numbers straight from the rows the question's foreign keys cascade onto.
        await using var db = OpenContext();
        var rows = await db.AssessmentRunAnswers.IgnoreQueryFilters().Where(a => a.AssessmentQuestionId == QChoice)
            .Select(a => a.Id).ToListAsync();
        Assert.Equal(await db.NrFiles.IgnoreQueryFilters()
            .CountAsync(f => f.AssessmentRunAnswerId != null && rows.Contains(f.AssessmentRunAnswerId.Value)), choice.EvidenceFiles);
        Assert.Equal(await db.AssessmentRunAnswerRisks.IgnoreQueryFilters()
            .CountAsync(l => rows.Contains(l.AssessmentRunAnswerId)), choice.RiskLinks);
        Assert.Equal(await db.AssessmentRunsAnswers.IgnoreQueryFilters().CountAsync(l => l.QuestionId == QChoice) + 3,
            choice.Answers);
    }

    [Fact]
    public async Task TestOptionUsageCountsTheAnswersThatChoseItAndItsPendingRisks()
    {
        var usage = await _svc.GetStructureUsageAsync(Assessment);
        var options = usage.Questions.Single(q => q.QuestionId == QChoice).Options;

        Assert.Equal(new[] { OYes, ONo, OMaybe }, options.Select(o => o.OptionId));

        var yes = options[0];
        Assert.Equal((2, 2, 1, 2), (yes.Chosen, yes.Runs, yes.SubmittedRuns, yes.PendingRisks));

        var no = options[1];
        Assert.Equal((1, 1, 1, 1), (no.Chosen, no.Runs, no.SubmittedRuns, no.PendingRisks));

        var maybe = options[2];
        Assert.Equal((0, 0, 0, 0), (maybe.Chosen, maybe.Runs, maybe.SubmittedRuns, maybe.PendingRisks));
    }

    [Fact]
    public async Task TestRunsAreTotalledByStatus()
    {
        var usage = await _svc.GetStructureUsageAsync(Assessment);

        Assert.Equal(Assessment, usage.AssessmentId);
        Assert.Equal((4, 1, 2, 1), (usage.Runs.Total, usage.Runs.Open, usage.Runs.Submitted, usage.Runs.Cancelled));
    }

    [Fact]
    public async Task TestEveryQuestionIsListedByPageAndOrderWithZerosWhenUnused()
    {
        var usage = await _svc.GetStructureUsageAsync(Assessment);

        Assert.Equal(new[] { QChoice, QText, QUnused, QEntity }, usage.Questions.Select(q => q.QuestionId));

        var unused = usage.Questions.Single(q => q.QuestionId == QUnused);
        Assert.Equal((0, 0, 0, 0, 0), (unused.Answers, unused.Runs, unused.SubmittedRuns, unused.EvidenceFiles, unused.RiskLinks));
        Assert.Empty(unused.Options);
    }

    [Fact]
    public async Task TestAnAnswerCountsByAValueACommentOrAnEntityAndNotByWhitespace()
    {
        var usage = await _svc.GetStructureUsageAsync(Assessment);

        var text = usage.Questions.Single(q => q.QuestionId == QText);
        Assert.Equal((2, 2, 1), (text.Answers, text.Runs, text.SubmittedRuns));

        var entity = usage.Questions.Single(q => q.QuestionId == QEntity);
        Assert.Equal((1, 1, 0), (entity.Answers, entity.Runs, entity.SubmittedRuns));
    }

    [Fact]
    public async Task TestUsageOfAnAssessmentOutsideTheCallersScopeIsNotFound()
    {
        ScopeTo(Sp);

        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.GetStructureUsageAsync(Assessment));
        Assert.Single((await _svc.GetStructureUsageAsync(SpAssessment)).Questions);
    }

    [Fact]
    public async Task TestUsageOfAMissingAssessmentIsNotFound()
    {
        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.GetStructureUsageAsync(Missing));
    }

    [Fact]
    public async Task TestAPendingRiskOutsideTheCallersScopeIsNotCounted()
    {
        ScopeTo(Fgv, Rio);

        var options = (await _svc.GetStructureUsageAsync(Assessment)).Questions.Single(q => q.QuestionId == QChoice).Options;

        Assert.Equal(2, options.Single(o => o.OptionId == OYes).PendingRisks);
        Assert.Equal(0, options.Single(o => o.OptionId == ONo).PendingRisks);
        // The answers themselves follow the assessment, which the caller sees.
        Assert.Equal(1, options.Single(o => o.OptionId == ONo).Chosen);
    }
}
