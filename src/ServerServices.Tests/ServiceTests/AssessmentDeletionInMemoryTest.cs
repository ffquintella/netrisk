using System;
using System.Linq;
using DAL.Entities;
using JetBrains.Annotations;
using Model.Exceptions;
using ServerServices.Interfaces;
using ServerServices.Services;
using Xunit;

namespace ServerServices.Tests.ServiceTests;

/// <summary>
/// M100 (T638, S80): <see cref="IAssessmentsService.DeleteAssessment"/> deletes one assessment the caller can see with its
/// questions (a nested one included), their options and its runs, in one save; another assessment's rows stay. One outside
/// the caller's scope, or none, is not found and nothing is deleted. The database's own cascades and the order a nested
/// question's restricting key needs are exercised on MariaDB by <c>DAL.IntegrationTests/AssessmentDeletionIntegrationTests</c>.
/// </summary>
[TestSubject(typeof(AssessmentsService))]
public class AssessmentDeletionInMemoryTest : InMemoryServiceTestBase
{
    private const int Acme = 7, Law = 8, Pentest = 1, Other = 2, LawAssessment = 3;
    private readonly IAssessmentsService _svc;

    public AssessmentDeletionInMemoryTest()
    {
        _svc = GetService<IAssessmentsService>();
        SeedUnscoped(ctx =>
        {
            foreach (var id in new[] { Acme, Law })
                ctx.Entities.Add(new Entity
                {
                    Id = id, DefinitionName = "organizationUnit", DefinitionVersion = "1", Status = "active",
                    Created = new DateTime(2026, 1, 1), Updated = new DateTime(2026, 1, 1)
                });
            ctx.Assessments.Add(NewAssessment(Pentest, "Pentest - external", Acme));
            ctx.Assessments.Add(NewAssessment(Other, "Backup review", Acme));
            ctx.Assessments.Add(NewAssessment(LawAssessment, "Supplier review", Law));
            // Question 11 is nested under 10; each assessment has an option and a run.
            ctx.AssessmentQuestions.Add(NewQuestion(10, Pentest));
            ctx.AssessmentQuestions.Add(NewQuestion(11, Pentest, parent: 10));
            ctx.AssessmentQuestions.Add(NewQuestion(20, Other));
            ctx.AssessmentQuestions.Add(NewQuestion(30, LawAssessment));
            ctx.AssessmentAnswers.Add(NewOption(100, Pentest, 10));
            ctx.AssessmentAnswers.Add(NewOption(101, Pentest, 11));
            ctx.AssessmentAnswers.Add(NewOption(200, Other, 20));
            ctx.AssessmentAnswers.Add(NewOption(300, LawAssessment, 30));
            ctx.AssessmentRuns.Add(NewRun(40, Pentest, Acme));
            ctx.AssessmentRuns.Add(NewRun(41, Pentest, Acme));
            ctx.AssessmentRuns.Add(NewRun(50, Other, Acme));
            ctx.AssessmentRuns.Add(NewRun(60, LawAssessment, Law));
        });
    }

    private static Assessment NewAssessment(int id, string name, int entity) =>
        new() { Id = id, Name = name, EntityId = entity, Created = new DateTime(2026, 1, 1) };

    private static AssessmentQuestion NewQuestion(int id, int assessmentId, int? parent = null) =>
        new() { Id = id, AssessmentId = assessmentId, Question = "Question " + id, Order = 1, ParentQuestionId = parent };

    private static AssessmentAnswer NewOption(int id, int assessmentId, int questionId) => new()
    {
        Id = id, AssessmentId = assessmentId, QuestionId = questionId, Answer = "Option " + id, RiskSubject = Array.Empty<byte>(),
        Order = 1
    };

    private static AssessmentRun NewRun(int id, int assessmentId, int entity) =>
        new() { Id = id, AssessmentId = assessmentId, EntityId = entity, Status = 0, RunDate = new DateTime(2026, 12, 1) };

    [Fact]
    public void TestTheAssessmentGoesWithItsQuestionsOptionsAndRunsAndNothingElse()
    {
        ScopeTo(Acme);
        var savesBefore = SaveChangesCount;

        _svc.DeleteAssessment(Pentest);

        // One save: the deletion lands whole or not at all.
        Assert.Equal(savesBefore + 1, SaveChangesCount);
        ScopeToEverything();
        using var ctx = OpenContext();
        Assert.DoesNotContain(ctx.Assessments.ToList(), a => a.Id == Pentest);
        Assert.Equal(new[] { 20, 30 }, ctx.AssessmentQuestions.Select(q => q.Id).OrderBy(i => i).ToArray());
        Assert.Equal(new[] { 200, 300 }, ctx.AssessmentAnswers.Select(o => o.Id).OrderBy(i => i).ToArray());
        Assert.Equal(new[] { 50, 60 }, ctx.AssessmentRuns.Select(r => r.Id).OrderBy(i => i).ToArray());
    }

    [Fact]
    public void TestAnAssessmentOutsideTheCallersScopeIsNotFoundAndNothingIsDeleted()
    {
        ScopeTo(Acme);
        var savesBefore = SaveChangesCount;

        Assert.Throws<DataNotFoundException>(() => _svc.DeleteAssessment(LawAssessment));

        Assert.Equal(savesBefore, SaveChangesCount);
        ScopeToEverything();
        using var ctx = OpenContext();
        Assert.Contains(ctx.Assessments.ToList(), a => a.Id == LawAssessment);
        Assert.Contains(ctx.AssessmentQuestions.ToList(), q => q.Id == 30);
        Assert.Contains(ctx.AssessmentRuns.ToList(), r => r.Id == 60);
    }

    [Fact]
    public void TestAMissingAssessmentIsNotFoundAndNothingIsDeleted()
    {
        var savesBefore = SaveChangesCount;

        Assert.Throws<DataNotFoundException>(() => _svc.DeleteAssessment(999));

        Assert.Equal(savesBefore, SaveChangesCount);
        using var ctx = OpenContext();
        Assert.Equal(3, ctx.Assessments.Count());
    }

    [Fact]
    public void TestAnAssessmentWithNoQuestionsOrRunsIsDeleted()
    {
        Seed(ctx => ctx.Assessments.Add(NewAssessment(4, "Empty", Acme)));

        _svc.DeleteAssessment(4);

        using var ctx = OpenContext();
        Assert.DoesNotContain(ctx.Assessments.ToList(), a => a.Id == 4);
        Assert.Equal(4, ctx.AssessmentRuns.Count());
    }
}
