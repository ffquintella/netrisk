using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DAL.Context;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.Services;
using Xunit;

namespace ServerServices.Tests.ServiceTests;

/// <summary>
/// M86 (S72 D10): linking is idempotent under concurrency too. Two identical <c>POST …/risks/{riskId}</c> both pass the
/// "already linked?" read; the loser's insert hits the pair's unique index and must answer the winner's link (200), not
/// a 500. The in-memory provider enforces no unique index, so a save interceptor writes the winner's row from another
/// context and then fails the service's save the way MariaDB's 1062 does, naming the index.
/// </summary>
[TestSubject(typeof(AssessmentRiskLinksService))]
public class AssessmentRiskLinksRaceTest
{
    private const int AssessmentId = 1, RunId = 10, QuestionId = 301, AnswerId = 100, RiskId = 500;
    private const int Loser = 7, Winner = 8;
    private const string RunIndex = "uq_assessment_run_risks_assessment_run_id_risk_id";
    private const string AnswerIndex = "uq_assessment_run_answer_risks_assessment_run_answer_id_risk_id";

    private static readonly DateTime WinnerAt = new(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc);
    private static readonly User LoserUser = new() { Value = Loser, Name = "loser", Login = "loser" };

    private readonly InMemoryDatabaseRoot _root = new();
    private readonly string _name = Guid.NewGuid().ToString();
    private readonly Racer _racer = new();
    private readonly AssessmentRiskLinksService _service;

    public AssessmentRiskLinksRaceTest()
    {
        _service = new AssessmentRiskLinksService(Substitute.For<Serilog.ILogger>(), new RacingDal(Options(_racer)),
            Substitute.For<IRisksService>());

        using var db = Plain();
        db.Assessments.Add(new Assessment { Id = AssessmentId, Name = "PENTEST", Created = WinnerAt, EntityId = 1 });
        db.AssessmentQuestions.Add(new AssessmentQuestion { Id = QuestionId, AssessmentId = AssessmentId, Question = "Q" });
        db.AssessmentRuns.Add(new AssessmentRun { Id = RunId, AssessmentId = AssessmentId, EntityId = 1, RunDate = WinnerAt });
        db.AssessmentRunAnswers.Add(new AssessmentRunAnswer
        {
            Id = AnswerId, AssessmentRunId = RunId, AssessmentQuestionId = QuestionId, LastUpdatedAt = WinnerAt
        });
        db.Risks.Add(new Risk
        {
            Id = RiskId, Status = "New", Subject = "S", ReferenceId = "R", Assessment = "", Notes = "",
            RiskCatalogMapping = "", ThreatCatalogMapping = "", EntityId = 1
        });
        db.SaveChanges();
    }

    private DbContextOptions<NRDbContext> Options(IInterceptor? interceptor = null)
    {
        var builder = new DbContextOptionsBuilder<NRDbContext>().UseInMemoryDatabase(_name, _root);
        if (interceptor is not null) builder.AddInterceptors(interceptor);
        return builder.Options;
    }

    /// <summary>A context with no racer: the concurrent writer's connection, and the test's eyes.</summary>
    private AuditableContext Plain() => new(Options());

    private void RaceOnRunLink(string message)
    {
        _racer.When = c => c.ChangeTracker.Entries<AssessmentRunRisk>().Any(e => e.State == EntityState.Added);
        _racer.Winner = () =>
        {
            using var db = Plain();
            db.AssessmentRunRisks.Add(new AssessmentRunRisk
            {
                AssessmentRunId = RunId, RiskId = RiskId, CreatedAt = WinnerAt, CreatedById = Winner
            });
            db.SaveChanges();
        };
        _racer.Message = message;
    }

    private void RaceOnAnswerLink(string message)
    {
        _racer.When = c => c.ChangeTracker.Entries<AssessmentRunAnswerRisk>().Any(e => e.State == EntityState.Added);
        _racer.Winner = () =>
        {
            using var db = Plain();
            db.AssessmentRunAnswerRisks.Add(new AssessmentRunAnswerRisk
            {
                AssessmentRunAnswerId = AnswerId, RiskId = RiskId, CreatedAt = WinnerAt, CreatedById = Winner
            });
            db.SaveChanges();
        };
        _racer.Message = message;
    }

    /// <summary>S72 D10: the loser of a race on the run link gets the winner's link back, and one link exists.</summary>
    [Fact]
    public async Task TestALinkToTheRunLostToAConcurrentRequestReturnsTheWinnersLink()
    {
        RaceOnRunLink($"Duplicate entry '{RunId}-{RiskId}' for key '{RunIndex}'");

        var linked = await _service.LinkRunRiskAsync(RunId, RiskId, LoserUser);

        Assert.Equal(1, _racer.Thrown);
        Assert.Equal((RiskId, Winner, WinnerAt), (linked.RiskId, linked.LinkedById, linked.LinkedAt));
        using var db = Plain();
        Assert.Equal(Winner, Assert.Single(db.AssessmentRunRisks.ToList()).CreatedById);
    }

    /// <summary>
    /// S72 D10: the same on an answer — the path create-from-answer writes its link through, too.
    /// </summary>
    [Fact]
    public async Task TestALinkToAnAnswerLostToAConcurrentRequestReturnsTheWinnersLink()
    {
        RaceOnAnswerLink($"Duplicate entry '{AnswerId}-{RiskId}' for key '{AnswerIndex}'");

        var linked = await _service.LinkAnswerRiskAsync(RunId, AnswerId, RiskId, LoserUser);

        Assert.Equal(1, _racer.Thrown);
        Assert.Equal((RiskId, Winner, WinnerAt), (linked.RiskId, linked.LinkedById, linked.LinkedAt));
        using var db = Plain();
        Assert.Equal(Winner, Assert.Single(db.AssessmentRunAnswerRisks.ToList()).CreatedById);
    }

    /// <summary>Only the pair's unique index is the race: any other save failure still fails, on both paths.</summary>
    [Fact]
    public async Task TestASaveFailureOnAnotherIndexIsNotTakenForTheRace()
    {
        RaceOnRunLink("Duplicate entry '1' for key 'PRIMARY'");
        _racer.Winner = null;
        await Assert.ThrowsAsync<DbUpdateException>(() => _service.LinkRunRiskAsync(RunId, RiskId, LoserUser));

        _racer.Reset();
        RaceOnAnswerLink("Cannot add or update a child row: a foreign key constraint fails");
        _racer.Winner = null;
        await Assert.ThrowsAsync<DbUpdateException>(() =>
            _service.LinkAnswerRiskAsync(RunId, AnswerId, RiskId, LoserUser));

        using var db = Plain();
        Assert.Empty(db.AssessmentRunRisks.ToList());
        Assert.Empty(db.AssessmentRunAnswerRisks.ToList());
    }

    private sealed class RacingDal(DbContextOptions<NRDbContext> options) : IDalService
    {
        public AuditableContext GetContext(bool withIdentity = true, bool bypassEntityScope = false) => new(options);

        public EntityScope GetCurrentEntityScope() => EntityScope.Unrestricted;
    }

    /// <summary>Fails the first matching save, after letting <see cref="Winner"/> write, the way MariaDB's 1062 does.</summary>
    private sealed class Racer : SaveChangesInterceptor
    {
        public Func<DbContext, bool>? When { get; set; }

        public Action? Winner { get; set; }

        public string Message { get; set; } = string.Empty;

        public int Thrown { get; private set; }

        public void Reset() => Thrown = 0;

        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            Race(eventData.Context);
            return base.SavingChanges(eventData, result);
        }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Race(eventData.Context);
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }

        private void Race(DbContext? context)
        {
            if (context is null || Thrown > 0 || When is null || !When(context)) return;

            Thrown++;
            Winner?.Invoke();
            throw new DbUpdateException("An error occurred while saving the entity changes.",
                new InvalidOperationException(Message));
        }
    }
}
