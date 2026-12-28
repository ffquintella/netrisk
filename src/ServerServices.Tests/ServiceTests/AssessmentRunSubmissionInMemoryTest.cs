using System;
using System.Collections.Generic;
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
using ServerServices.Services;
using Xunit;

namespace ServerServices.Tests.ServiceTests;

/// <summary>
/// M88 (T567, S74 Defect #3): a run is submitted by the server — score, findings and status written together — for the shown
/// choice answers with a positive risk score only, once, never twice for one answer, and never as a risk. The transaction
/// and the row lock need MariaDB: <c>DAL.IntegrationTests/AssessmentRunSubmissionTests</c>.
/// </summary>
[TestSubject(typeof(AssessmentRunSubmissionService))]
public class AssessmentRunSubmissionInMemoryTest : InMemoryServiceTestBase
{
    private const int Rio = 2, Sp = 3, Host = 30;
    private const int Assessment = 1, SpAssessment = 2;
    private const int RunId = 10, SubmittedRun = 11, CancelledRun = 12, SpTargetRun = 13, SpRun = 20, Missing = 999;
    private const int Creator = 6, Analyst = 7;

    // Q1 gates Hidden; Q1's and Q2's "No" options hash alike (see the collision test); Free takes text.
    private const int Q1 = 101, Q2 = 102, Hidden = 103, Zero = 104, Free = 105;
    private const int Q1No = 2, Q1Yes = 3, Q2No = 1, HiddenWeak = 6, ZeroOk = 8, ZeroNegative = 9, FreeStale = 12;

    private static readonly DateTime Created = new(2026, 3, 1, 9, 0, 0, DateTimeKind.Utc);
    private static readonly User Caller = new() { Value = Analyst, Name = "Assessor" };

    private readonly IAssessmentRunSubmissionService _svc;

    public AssessmentRunSubmissionInMemoryTest()
    {
        _svc = GetService<IAssessmentRunSubmissionService>();
        Seed(ctx =>
        {
            foreach (var id in new[] { Rio, Sp })
                ctx.Entities.Add(new Entity
                {
                    Id = id, DefinitionName = "unit", DefinitionVersion = "1", Status = "active", Created = Created, Updated = Created
                });
            foreach (var id in new[] { Creator, Analyst })
                ctx.Users.Add(new User
                {
                    Value = id, Enabled = true, Name = "user" + id, Login = "user" + id, Email = $"u{id}@example.invalid",
                    Type = "local", Password = "x"u8.ToArray(), RoleId = 1
                });
            ctx.Assessments.Add(new Assessment { Id = Assessment, Name = "Baseline", Created = Created, EntityId = Rio });
            ctx.Assessments.Add(new Assessment { Id = SpAssessment, Name = "Other", Created = Created, EntityId = Sp });

            ctx.AssessmentQuestions.Add(Question(Q1));
            ctx.AssessmentQuestions.Add(Question(Q2));
            ctx.AssessmentQuestions.Add(Question(Hidden, "{\"QuestionId\":101,\"Operator\":\"equals\",\"Value\":\"Yes\"}"));
            ctx.AssessmentQuestions.Add(Question(Zero));
            ctx.AssessmentQuestions.Add(Question(Free, type: AssessmentAnswerType.Text));

            ctx.AssessmentAnswers.Add(Option(Q1No, Q1, "No", 8, "No backups"));
            ctx.AssessmentAnswers.Add(Option(Q1Yes, Q1, "Yes", 0));
            ctx.AssessmentAnswers.Add(Option(Q2No, Q2, "No", 8, "No backups"));
            ctx.AssessmentAnswers.Add(Option(HiddenWeak, Hidden, "Weak", 5.5f));
            ctx.AssessmentAnswers.Add(Option(ZeroOk, Zero, "Fine", 0));
            ctx.AssessmentAnswers.Add(Option(ZeroNegative, Zero, "Better", -3));
            ctx.AssessmentAnswers.Add(Option(FreeStale, Free, "Left over", 9));

            ctx.AssessmentRuns.Add(NewRun(RunId, AssessmentStatus.Open, hostId: Host));
            ctx.AssessmentRuns.Add(NewRun(SubmittedRun, AssessmentStatus.Submitted));
            ctx.AssessmentRuns.Add(NewRun(CancelledRun, AssessmentStatus.Cancelled));
            ctx.AssessmentRuns.Add(NewRun(SpTargetRun, AssessmentStatus.Open, entity: Sp));
            ctx.AssessmentRuns.Add(NewRun(SpRun, AssessmentStatus.Open, SpAssessment, Sp));
        });
    }

    private static AssessmentQuestion Question(int id, string? condition = null,
        AssessmentAnswerType type = AssessmentAnswerType.MultipleChoice) => new()
    {
        Id = id, AssessmentId = Assessment, Question = $"Q{id}", Order = id, PageNumber = 1, ConditionJson = condition, AnswerType = type
    };

    private static AssessmentAnswer Option(int id, int question, string text, float score, string? subject = null) => new()
    {
        Id = id, AssessmentId = Assessment, QuestionId = question, Answer = text, RiskScore = score, Order = id,
        RiskSubject = subject is null ? [] : Encoding.UTF8.GetBytes(subject)
    };

    private static AssessmentRun NewRun(int id, AssessmentStatus status, int assessment = Assessment, int entity = Rio, int? hostId = null) => new()
    {
        Id = id, AssessmentId = assessment, EntityId = entity, AnalystId = Creator, RunDate = Created, Status = (int)status,
        HostId = hostId, Comments = "kept"
    };

    private void Answer(int run, int question, string text, int? option) => Seed(ctx => ctx.AssessmentRunAnswers.Add(new AssessmentRunAnswer
    {
        AssessmentRunId = run, AssessmentQuestionId = question, AnswerContentJson = $"\"{text}\"", AssessmentAnswerId = option,
        LastUpdatedAt = Created
    }));

    private AssessmentRun StoredRun(int id = RunId)
    {
        using var db = OpenContext();
        return db.AssessmentRuns.IgnoreQueryFilters().AsNoTracking().Single(r => r.Id == id);
    }

    private List<Vulnerability> Findings()
    {
        using var db = OpenContext();
        return db.Vulnerabilities.IgnoreQueryFilters().AsNoTracking().Include(v => v.Actions).OrderBy(v => v.Id).ToList();
    }

    private void AssertNothingWritten(int run = RunId, AssessmentStatus status = AssessmentStatus.Open)
    {
        Assert.Empty(Findings());
        var stored = StoredRun(run);
        Assert.Equal((int)status, stored.Status);
        Assert.Null(stored.SubmittedAt);
        Assert.Null(stored.Score);
        Assert.Equal(Creator, stored.AnalystId);
    }

    // --- what a submission writes -----------------------------------------------------------------------------------

    [Fact]
    public async Task TestASubmissionScoresTheRunRaisesItsFindingAndClosesItInOneSave()
    {
        Answer(RunId, Q1, "No", Q1No);
        var saves = SaveChangesCount;

        var done = await _svc.SubmitAsync(RunId, Caller, mayCreateFindings: true);

        Assert.Equal(saves + 1, SaveChangesCount);
        var run = StoredRun();
        Assert.Equal((int)AssessmentStatus.Submitted, run.Status);
        Assert.Equal(1d, run.Score);
        Assert.Equal(Analyst, run.AnalystId);
        Assert.Equal("kept", run.Comments);
        Assert.InRange(run.SubmittedAt!.Value, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(1));

        var finding = Assert.Single(Findings());
        Assert.Equal("No backups", finding.Title);
        Assert.Equal("8", finding.Severity);
        Assert.Equal(RunId, finding.AssessmentRunId);
        Assert.Equal(Rio, finding.EntityId);
        Assert.Equal(Host, finding.HostId);
        Assert.Equal(Analyst, finding.AnalystId);
        Assert.StartsWith("Created by assessment run: 10 - Baseline\n", finding.Description);
        var action = Assert.Single(finding.Actions);
        Assert.Equal("CREATED BY: Assessor", action.Message);
        Assert.Equal(Analyst, action.UserId);
        Assert.Equal("Vulnerability", action.ObjectType);

        Assert.Equal(RunId, done.RunId);
        Assert.Equal(1d, done.Score);
        Assert.Equal(new[] { finding.Id }, done.FindingIds);
        Assert.Equal(0, done.ExistingFindings);
    }

    /// <summary>
    /// Regression (S74 Defect #3): the desktop raised a finding for an answer its show/hide rule had hidden since, which the
    /// score does not count. A zero or negative score, a text question's left-over option link and an answer with no option raise none.
    /// </summary>
    [Fact]
    public async Task TestOnlyShownChoiceAnswersWithAPositiveScoreRaiseAFinding()
    {
        Answer(RunId, Q1, "No", Q1No); // hides Hidden
        Answer(RunId, Hidden, "Weak", HiddenWeak);
        Answer(RunId, Zero, "Better", ZeroNegative);
        Answer(RunId, Free, "Left over", FreeStale);
        Answer(RunId, Q2, "Something else", null);

        var done = await _svc.SubmitAsync(RunId, Caller, true);

        Assert.Single(done.FindingIds);
        Assert.Equal("No backups", Assert.Single(Findings()).Title);
    }

    [Fact]
    public async Task TestAQuestionItsRuleShowsRaisesItsFindingAndAnUnlinkedAnswerIsReadByItsText()
    {
        Answer(RunId, Q1, "Yes", Q1Yes); // shows Hidden
        Answer(RunId, Hidden, "weak", null);
        Answer(RunId, Zero, "Fine", ZeroOk);

        await _svc.SubmitAsync(RunId, Caller, true);

        var finding = Assert.Single(Findings());
        Assert.Equal("Weak", finding.Title);
        Assert.Equal(5.5, finding.Score);
    }

    /// <summary>S72 D4: an option's <c>submit_risk</c> flag is never read — a submission raises a finding, never a risk.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TestASubmissionRaisesFindingsOnlyNeverARiskWhateverSubmitRiskSays(bool submitRisk)
    {
        Seed(ctx => ctx.AssessmentAnswers.Single(a => a.Id == Q1No).SubmitRisk = submitRisk);
        Answer(RunId, Q1, "No", Q1No);

        await _svc.SubmitAsync(RunId, Caller, true);

        Assert.Single(Findings());
        using var db = OpenContext();
        Assert.Empty(db.Risks.IgnoreQueryFilters());
        Assert.Empty(db.PendingRisks.IgnoreQueryFilters());
        Assert.Empty(db.AssessmentRunRisks.IgnoreQueryFilters());
        Assert.Empty(db.AssessmentRunAnswerRisks.IgnoreQueryFilters());
    }

    // --- idempotence ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestASubmittedRunIsRefusedAndRaisesNothingAgain()
    {
        Answer(RunId, Q1, "No", Q1No);
        await _svc.SubmitAsync(RunId, Caller, true);
        var submittedAt = StoredRun().SubmittedAt;

        var refused = await Assert.ThrowsAsync<RuleBrokenException>(() =>
            _svc.SubmitAsync(RunId, new User { Value = Creator, Name = "Other" }, true));

        Assert.Equal("run_submitted", refused.RuleName);
        Assert.Single(Findings());
        Assert.Equal(submittedAt, StoredRun().SubmittedAt);
        Assert.Equal(Analyst, StoredRun().AnalystId);
    }

    [Fact]
    public async Task TestACancelledRunIsRefused()
    {
        Answer(CancelledRun, Q1, "No", Q1No);

        var refused = await Assert.ThrowsAsync<RuleBrokenException>(() => _svc.SubmitAsync(CancelledRun, Caller, true));

        Assert.Equal("run_cancelled", refused.RuleName);
        AssertNothingWritten(CancelledRun, AssessmentStatus.Cancelled);
    }

    private static Vulnerability Raised(AssessmentAnswer option, bool named, int run = RunId, bool comma = false)
    {
        var finding = AssessmentFindingDraft.Build(NewRun(run, AssessmentStatus.Open), "Baseline", option, Creator, Created);
        if (!named) finding.AssessmentRunId = null;
        if (comma) finding.ImportHash = AssessmentFindingDraft.KnownHashes(NewRun(run, AssessmentStatus.Open), option).Single(h => h != finding.ImportHash);
        return finding;
    }

    /// <summary>
    /// The desktop's submission could stop half-way: its findings are recognised by import hash — named by their run, or only
    /// in the description (an older client), or hashed with a comma-decimal score — and only the missing one is created.
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task TestAFindingTheRunAlreadyHasIsNotCreatedAgain(bool named, bool comma)
    {
        Answer(RunId, Q1, "Yes", Q1Yes);
        Answer(RunId, Q2, "No", Q2No);
        Answer(RunId, Hidden, "Weak", HiddenWeak);
        Seed(ctx => ctx.Vulnerabilities.Add(Raised(Option(HiddenWeak, Hidden, "Weak", 5.5f), named, comma: comma)));

        var done = await _svc.SubmitAsync(RunId, Caller, true);

        Assert.Equal(1, done.ExistingFindings);
        Assert.Single(done.FindingIds);
        Assert.Equal(new[] { "No backups", "Weak" }, Findings().Select(f => f.Title).Order());
    }

    /// <summary>Two options whose ids add up to the same number hash alike: each still gets its finding, and a retry sees both.</summary>
    [Fact]
    public async Task TestTwoAnswersThatShareAHashEachRaiseTheirFinding()
    {
        Answer(RunId, Q1, "No", Q1No);
        Answer(RunId, Q2, "No", Q2No);
        Seed(ctx => ctx.Vulnerabilities.Add(Raised(Option(Q1No, Q1, "No", 8, "No backups"), named: true)));

        var done = await _svc.SubmitAsync(RunId, Caller, true);

        Assert.Equal(1, done.ExistingFindings);
        Assert.Single(done.FindingIds);
        var findings = Findings();
        Assert.Equal(2, findings.Count);
        Assert.Single(findings.Select(f => f.ImportHash).Distinct());
    }

    /// <summary>A finding of the same hash that another run raised, or another importer wrote, is not this run's.</summary>
    [Fact]
    public async Task TestAnotherRunsOrImportersFindingIsNotTakenForThisRuns()
    {
        Answer(RunId, Q1, "No", Q1No);
        var option = Option(Q1No, Q1, "No", 8, "No backups");
        Seed(ctx =>
        {
            var otherRun = Raised(option, named: true);
            otherRun.AssessmentRunId = SubmittedRun;
            var described = Raised(option, named: false);
            described.Description = "Created by assessment run: 100 - Baseline\n";
            var imported = Raised(option, named: true);
            imported.ImportSource = "nessus";
            ctx.Vulnerabilities.AddRange(otherRun, described, imported);
        });

        var done = await _svc.SubmitAsync(RunId, Caller, true);

        Assert.Single(done.FindingIds);
        Assert.Equal(0, done.ExistingFindings);
    }

    // --- who may submit ---------------------------------------------------------------------------------------------

    /// <summary>Security (T567): whoever may not create a finding cannot have a submission create one.</summary>
    [Fact]
    public async Task TestARunThatRaisesAFindingNeedsThePermissionToCreateOne()
    {
        Answer(RunId, Q1, "No", Q1No);

        var refused = await Assert.ThrowsAsync<PermissionInvalidException>(() => _svc.SubmitAsync(RunId, Caller, mayCreateFindings: false));

        Assert.Equal("vulnerabilities_create", refused.Permission);
        AssertNothingWritten();
    }

    [Fact]
    public async Task TestARunThatRaisesNoNewFindingIsSubmittedWithoutThatPermission()
    {
        Answer(RunId, Q1, "Yes", Q1Yes);
        Assert.Empty((await _svc.SubmitAsync(RunId, Caller, false)).FindingIds);
        Assert.Equal((int)AssessmentStatus.Submitted, StoredRun().Status);

        ScopeToEverything();
        Answer(SpTargetRun, Q1, "No", Q1No);
        var run = NewRun(SpTargetRun, AssessmentStatus.Open, entity: Sp);
        Seed(ctx => ctx.Vulnerabilities.Add(AssessmentFindingDraft.Build(run, "Baseline", Option(Q1No, Q1, "No", 8, "No backups"), Creator, Created)));

        Assert.Equal(1, (await _svc.SubmitAsync(SpTargetRun, Caller, false)).ExistingFindings);
    }

    /// <summary>Security: a run of an assessment outside the caller's scope is answered as an unknown one, and stays open.</summary>
    [Fact]
    public async Task TestARunOutsideTheCallersScopeIsNotFound()
    {
        ScopeTo(Rio);

        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.SubmitAsync(SpRun, Caller, true));
        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.SubmitAsync(Missing, Caller, true));

        AssertNothingWritten(SpRun);
    }

    /// <summary>Security: a visible run on an entity outside the scope would file its findings there; refused, nothing written.</summary>
    [Fact]
    public async Task TestARunOnAnEntityOutsideTheScopeIsRefusedWhole()
    {
        Answer(SpTargetRun, Q1, "No", Q1No);
        ScopeTo(Rio);

        var refused = await Assert.ThrowsAsync<RuleBrokenException>(() => _svc.SubmitAsync(SpTargetRun, Caller, true));

        Assert.Equal("entity_outside_scope", refused.RuleName);
        AssertNothingWritten(SpTargetRun);
    }

    // --- what the caller approved -----------------------------------------------------------------------------------

    [Theory]
    [InlineData(new int[0])]
    [InlineData(new[] { Q2No })]
    [InlineData(new[] { Q1No, Q2No })]
    public async Task TestFindingsOtherThanTheOnesShownAreRefused(int[] expected)
    {
        Answer(RunId, Q1, "No", Q1No);

        var refused = await Assert.ThrowsAsync<RuleBrokenException>(() => _svc.SubmitAsync(RunId, Caller, true, expected));

        Assert.Equal("findings_changed", refused.RuleName);
        AssertNothingWritten();
    }

    [Fact]
    public async Task TestTheFindingsShownAreCreated()
    {
        Answer(RunId, Q1, "No", Q1No);
        Answer(RunId, Q2, "No", Q2No);

        Assert.Equal(2, (await _svc.SubmitAsync(RunId, Caller, true, [Q2No, Q1No])).FindingIds.Count);
    }
}
