using DAL;
using DAL.Context;
using DAL.Entities;
using DAL.Exceptions;
using Microsoft.EntityFrameworkCore;
using Model.Assessments;
using Model.Exceptions;
using ServerServices.Assessments;
using ServerServices.Interfaces;
using ServerServices.Security;
using ILogger = Serilog.ILogger;

namespace ServerServices.Services;

/// <summary>
/// <see cref="IAssessmentRunSubmissionService"/>. Until T567 the run viewer did this from the desktop, one request per
/// finding and then the status, so a failure half-way left findings on an open run and a retry raised them twice.
///
/// Logs carry ids and counts only: an answer can carry personal data.
/// </summary>
public class AssessmentRunSubmissionService(ILogger logger, IDalService dalService)
    : ServiceBase(logger, dalService), IAssessmentRunSubmissionService
{
    public async Task<AssessmentRunSubmission> SubmitAsync(int runId, User user, bool mayCreateFindings,
        IReadOnlyCollection<int>? expectedOptionIds = null)
    {
        ArgumentNullException.ThrowIfNull(user);

        await using var db = DalService.GetContext();
        // Outside the transaction: a plain read there would fix MariaDB's snapshot before the run is locked.
        if (!await db.AssessmentRuns.AsNoTracking().AnyAsync(r => r.Id == runId))
            throw new DataNotFoundException("assessment_runs", runId.ToString());

        try
        {
            // The in-memory provider has no transactions; everything is in one SaveChanges there too.
            var submission = db.Database.IsRelational()
                ? await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    // A context per attempt, so a retry starts from what the database holds then.
                    await using var attempt = DalService.GetContext();
                    await using var transaction = await attempt.Database.BeginTransactionAsync();
                    var done = await SubmitLockedAsync(attempt, runId, user, mayCreateFindings, expectedOptionIds);
                    await transaction.CommitAsync();
                    return done;
                })
                : await SubmitLockedAsync(db, runId, user, mayCreateFindings, expectedOptionIds);

            Logger.Information("User:{User} submitted assessment run {RunId}: {Created} finding(s) created, {Existing} already there",
                user.Value, runId, submission.FindingIds.Count, submission.ExistingFindings);
            return submission;
        }
        catch (EntityScopeViolationException ex)
        {
            Logger.Warning("User:{User} may not create findings in entity {EntityId}; assessment run {RunId} was not submitted",
                user.Value, ex.EntityId, runId);
            throw new RuleBrokenException("The run's entity is outside your entity scope, so its findings cannot be created.",
                AssessmentRunSubmissionRules.EntityOutsideScope);
        }
    }

    private async Task<AssessmentRunSubmission> SubmitLockedAsync(AuditableContext db, int runId, User user, bool mayCreateFindings,
        IReadOnlyCollection<int>? expectedOptionIds)
    {
        var run = await LockRunAsync(db, runId);
        if (run.Status == (int)AssessmentStatus.Submitted)
            throw new RuleBrokenException("The run is already submitted.", AssessmentRunSubmissionRules.RunSubmitted);
        if (run.Status != (int)AssessmentStatus.Open)
            throw new RuleBrokenException("The run is cancelled.", AssessmentRunSubmissionRules.RunCancelled);

        var answers = await db.AssessmentRunAnswers.AsNoTracking().Where(a => a.AssessmentRunId == runId).ToListAsync();
        var questions = await db.AssessmentQuestions.AsNoTracking().Where(q => q.AssessmentId == run.AssessmentId).ToListAsync();
        var options = await db.AssessmentAnswers.AsNoTracking().Where(a => a.AssessmentId == run.AssessmentId).ToListAsync();

        var raised = AssessmentRunFindings.Raised(answers, questions, options).Select(r => r.Option).ToList();
        if (expectedOptionIds is not null && !raised.Select(o => o.Id).ToHashSet().SetEquals(expectedOptionIds))
            throw new RuleBrokenException("The findings this run raises changed since they were shown.",
                AssessmentRunSubmissionRules.FindingsChanged);

        var missing = await WithoutFindingAsync(db, run, raised);
        if (missing.Count > 0 && !mayCreateFindings)
            throw new PermissionInvalidException(AssessmentSubmissionAccess.CreateVulnerabilities, user.Value, "submit an assessment run");

        var now = DateTime.UtcNow;
        var assessmentName = await db.Assessments.AsNoTracking().Where(a => a.Id == run.AssessmentId).Select(a => a.Name)
            .FirstOrDefaultAsync();
        var findings = missing.Select(option =>
        {
            var finding = AssessmentFindingDraft.Build(run, assessmentName, option, user.Value, now);
            finding.Actions.Add(new NrAction
            {
                DateTime = now, Message = "CREATED BY: " + user.Name, UserId = user.Value, ObjectType = nameof(Vulnerability)
            });
            return finding;
        }).ToList();
        db.Vulnerabilities.AddRange(findings);

        run.Status = (int)AssessmentStatus.Submitted;
        run.SubmittedAt = now;
        run.Score = AssessmentRunScore.OfRun(answers, questions, options);
        run.AnalystId = user.Value;
        await db.SaveChangesAsync();

        return new AssessmentRunSubmission
        {
            RunId = runId, SubmittedAt = now, Score = run.Score, FindingIds = findings.Select(f => f.Id).ToList(),
            ExistingFindings = raised.Count - missing.Count
        };
    }

    /// <summary>
    /// The run, its row locked on MariaDB until the transaction ends: a second submission waits here and then reads it
    /// submitted. The caller's scope was checked before; a composed scope filter would move the lock into a subquery.
    /// </summary>
    private static async Task<AssessmentRun> LockRunAsync(AuditableContext db, int runId)
    {
        var runs = db.Database.IsRelational()
            ? db.AssessmentRuns.FromSql($"SELECT * FROM assessment_runs WHERE id = {runId} FOR UPDATE")
            : db.AssessmentRuns.Where(r => r.Id == runId);
        var rows = await runs.IgnoreQueryFilters().ToListAsync();
        return rows.FirstOrDefault() ?? throw new DataNotFoundException("assessment_runs", runId.ToString());
    }

    /// <summary>
    /// The options the run has no finding for yet, by import hash — each stored finding answers for one option, as two
    /// options may share a hash. Read without the caller's scope: a finding the caller cannot see still exists.
    /// </summary>
    private static async Task<List<AssessmentAnswer>> WithoutFindingAsync(AuditableContext db, AssessmentRun run,
        IReadOnlyList<AssessmentAnswer> raised)
    {
        if (raised.Count == 0) return [];

        var runId = run.Id;
        var start = AssessmentFindingDraft.DescriptionStart(runId);
        var stored = await db.Vulnerabilities.IgnoreQueryFilters().AsNoTracking()
            .Where(v => v.ImportSource == AssessmentFindingDraft.ImportSource && v.ImportHash != null &&
                        (v.AssessmentRunId == runId ||
                         // An older desktop names the run only in the description.
                         (v.AssessmentRunId == null && v.Description != null && v.Description.StartsWith(start))))
            .Select(v => v.ImportHash!)
            .ToListAsync();

        var missing = new List<AssessmentAnswer>();
        foreach (var option in raised)
        {
            var known = AssessmentFindingDraft.KnownHashes(run, option);
            var match = stored.FindIndex(known.Contains);
            if (match >= 0) stored.RemoveAt(match);
            else missing.Add(option);
        }

        return missing;
    }
}
