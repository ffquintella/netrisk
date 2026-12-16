using DAL.Context;
using Microsoft.EntityFrameworkCore;
using Model.Assessments;
using Model.Exceptions;

namespace ServerServices.Assessments;

/// <summary>
/// The usage of an assessment's structure (M87, T549, S73 D6) — counts only. Every count goes through the context's
/// query filters, so it counts what the caller could read run by run: an assessment outside the caller's scope is not
/// found, and a pending risk or file the caller may not see is not counted.
/// </summary>
public static class AssessmentStructureUsageQuery
{
    /// <summary>Reads the usage of <paramref name="assessmentId"/> through <paramref name="db"/>'s query filters.</summary>
    /// <exception cref="DataNotFoundException">The assessment does not exist or is outside the caller's scope.</exception>
    public static async Task<AssessmentStructureUsage> ReadAsync(NRDbContext db, int assessmentId)
    {
        if (!await db.Assessments.AsNoTracking().AnyAsync(a => a.Id == assessmentId))
            throw new DataNotFoundException("assessments", assessmentId.ToString());

        var questionIds = await db.AssessmentQuestions.AsNoTracking()
            .Where(q => q.AssessmentId == assessmentId)
            .OrderBy(q => q.PageNumber).ThenBy(q => q.Order).ThenBy(q => q.Id)
            .Select(q => q.Id)
            .ToListAsync();

        var options = await db.AssessmentAnswers.AsNoTracking()
            .Where(o => questionIds.Contains(o.QuestionId))
            .OrderBy(o => o.Order).ThenBy(o => o.Id)
            .Select(o => new { o.Id, o.QuestionId })
            .ToListAsync();
        var optionIds = options.Select(o => o.Id).ToList();

        var runStatuses = await db.AssessmentRuns.AsNoTracking()
            .Where(r => r.AssessmentId == assessmentId)
            .Select(r => new { r.Id, r.Status })
            .ToListAsync();

        // Projections only: what deciding "answered" needs, never a file's content, and nothing of it leaves this class.
        var current = await db.AssessmentRunAnswers.AsNoTracking()
            .Where(a => questionIds.Contains(a.AssessmentQuestionId))
            .Select(a => new
            {
                a.Id, a.AssessmentRunId, a.AssessmentQuestionId, a.AssessmentAnswerId, a.EntityId, a.AnswerContentJson,
                a.Comment
            })
            .ToListAsync();

        var legacy = await db.AssessmentRunsAnswers.AsNoTracking()
            .Where(l => questionIds.Contains(l.QuestionId))
            .Select(l => new { l.RunId, l.QuestionId, l.AnswerId })
            .ToListAsync();

        var filesByAnswer = (await (from file in db.NrFiles.AsNoTracking()
                    join answer in db.AssessmentRunAnswers.AsNoTracking()
                        on file.AssessmentRunAnswerId equals (int?)answer.Id
                    where questionIds.Contains(answer.AssessmentQuestionId)
                    select answer.Id)
                .ToListAsync())
            .GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());

        var linksByAnswer = (await (from link in db.AssessmentRunAnswerRisks.AsNoTracking()
                    join answer in db.AssessmentRunAnswers.AsNoTracking()
                        on link.AssessmentRunAnswerId equals answer.Id
                    where questionIds.Contains(answer.AssessmentQuestionId)
                    select answer.Id)
                .ToListAsync())
            .GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());

        var pendingByOption = (await db.PendingRisks.AsNoTracking()
                .Where(p => p.AssessmentAnswerId != null && optionIds.Contains(p.AssessmentAnswerId.Value))
                .Select(p => p.AssessmentAnswerId!.Value)
                .ToListAsync())
            .GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());

        // An answer of these questions in a run of another assessment (inconsistent legacy data) still takes its run's status.
        var statusByRun = runStatuses.ToDictionary(r => r.Id, r => r.Status);
        var otherRunIds = current.Select(a => a.AssessmentRunId).Concat(legacy.Select(l => l.RunId))
            .Where(id => !statusByRun.ContainsKey(id)).Distinct().ToList();
        if (otherRunIds.Count > 0)
            foreach (var run in await db.AssessmentRuns.AsNoTracking().Where(r => otherRunIds.Contains(r.Id))
                         .Select(r => new { r.Id, r.Status }).ToListAsync())
                statusByRun[run.Id] = run.Status;

        bool IsSubmitted(int runId) =>
            statusByRun.TryGetValue(runId, out var status) && status == (int)AssessmentStatus.Submitted;

        // S73 T549: a current answer counts when it holds a value (text, option or entity), a comment or a file.
        var answered = current
            .Where(a => a.AssessmentAnswerId != null || a.EntityId != null ||
                        !string.IsNullOrWhiteSpace(AssessmentAnswerLink.DecodeText(a.AnswerContentJson)) ||
                        !string.IsNullOrWhiteSpace(a.Comment) || filesByAnswer.ContainsKey(a.Id))
            .ToList();

        var currentByQuestion = current.ToLookup(a => a.AssessmentQuestionId);
        var answeredByQuestion = answered.ToLookup(a => a.AssessmentQuestionId);
        var legacyByQuestion = legacy.ToLookup(l => l.QuestionId);
        var chosenByOption = current.Where(a => a.AssessmentAnswerId != null).ToLookup(a => a.AssessmentAnswerId!.Value);
        var legacyByOption = legacy.ToLookup(l => l.AnswerId);
        var optionsByQuestion = options.ToLookup(o => o.QuestionId);

        var usage = new AssessmentStructureUsage
        {
            AssessmentId = assessmentId,
            Runs = new AssessmentRunTotals
            {
                Total = runStatuses.Count,
                Open = runStatuses.Count(r => r.Status == (int)AssessmentStatus.Open),
                Submitted = runStatuses.Count(r => r.Status == (int)AssessmentStatus.Submitted),
                Cancelled = runStatuses.Count(r => r.Status == (int)AssessmentStatus.Cancelled)
            }
        };

        foreach (var questionId in questionIds)
        {
            var runs = answeredByQuestion[questionId].Select(a => a.AssessmentRunId)
                .Concat(legacyByQuestion[questionId].Select(l => l.RunId))
                .Distinct().ToList();
            var rows = currentByQuestion[questionId].ToList();

            usage.Questions.Add(new AssessmentQuestionUsage
            {
                QuestionId = questionId,
                Answers = answeredByQuestion[questionId].Count() + legacyByQuestion[questionId].Count(),
                Runs = runs.Count,
                SubmittedRuns = runs.Count(IsSubmitted),
                EvidenceFiles = rows.Sum(a => filesByAnswer.GetValueOrDefault(a.Id)),
                RiskLinks = rows.Sum(a => linksByAnswer.GetValueOrDefault(a.Id)),
                Options = optionsByQuestion[questionId].Select(option =>
                {
                    var optionRuns = chosenByOption[option.Id].Select(a => a.AssessmentRunId)
                        .Concat(legacyByOption[option.Id].Select(l => l.RunId))
                        .Distinct().ToList();
                    return new AssessmentOptionUsage
                    {
                        OptionId = option.Id,
                        Chosen = chosenByOption[option.Id].Count() + legacyByOption[option.Id].Count(),
                        Runs = optionRuns.Count,
                        SubmittedRuns = optionRuns.Count(IsSubmitted),
                        PendingRisks = pendingByOption.GetValueOrDefault(option.Id)
                    };
                }).ToList()
            });
        }

        return usage;
    }
}
