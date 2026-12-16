using DAL;
using DAL.Context;
using DAL.Entities;
using DAL.Exceptions;
using Microsoft.EntityFrameworkCore;
using Model.Assessments;
using Model.Exceptions;
using ServerServices.Governance;
using ServerServices.Interfaces;
using ILogger = Serilog.ILogger;

namespace ServerServices.Services;

/// <summary>
/// Risk links of an assessment run and of each run answer (M86, T545, S72). Runs and answers come through their scope
/// filters; every risk is judged through <c>Risks</c>, which carries the caller's risk scope, so a read names only the
/// visible risks and counts the rest (S72 D6). Saves go through the auditable context like the neighbouring saves.
/// Logs carry ids only — never a risk subject, a question or a comment.
/// </summary>
public class AssessmentRiskLinksService(ILogger logger, IDalService dalService, IRisksService risksService)
    : ServiceBase(logger, dalService), IAssessmentRiskLinksService
{
    private sealed record LinkRow(int RiskId, DateTime CreatedAt, int? CreatedById);

    public async Task<AssessmentRiskLinkList> GetRunRisksAsync(int runId)
    {
        await using var db = DalService.GetContext();
        await EnsureRunAsync(db, runId);

        var rows = await db.AssessmentRunRisks.AsNoTracking().Where(l => l.AssessmentRunId == runId)
            .Select(l => new LinkRow(l.RiskId, l.CreatedAt, l.CreatedById)).ToListAsync();

        return Partition(rows, await VisibleRisksAsync(db, rows.Select(r => r.RiskId)));
    }

    public async Task<AssessmentLinkedRisk> LinkRunRiskAsync(int runId, int riskId, User user)
    {
        ArgumentNullException.ThrowIfNull(user);
        await using var db = DalService.GetContext();
        await EnsureRunAsync(db, runId);
        var risk = await LinkableRiskAsync(db, riskId);

        var link = await db.AssessmentRunRisks.FirstOrDefaultAsync(l => l.AssessmentRunId == runId && l.RiskId == riskId);
        if (link is null)
        {
            var inserted = await InsertOrReadExistingAsync(db, new AssessmentRunRisk
            {
                AssessmentRunId = runId, RiskId = riskId, CreatedAt = DateTime.UtcNow, CreatedById = user.Value
            }, RunLinkUniqueIndex, () => db.AssessmentRunRisks.AsNoTracking()
                .FirstOrDefaultAsync(l => l.AssessmentRunId == runId && l.RiskId == riskId));
            link = inserted.Link;
            if (inserted.Inserted)
                Logger.Information("User:{User} linked risk {RiskId} to assessment run {RunId}", user.Value, riskId, runId);
            else
                Logger.Information("User:{User} lost the race to link risk {RiskId} to assessment run {RunId}; " +
                                   "answering the existing link", user.Value, riskId, runId);
        }

        return Linked(risk, link.CreatedAt, link.CreatedById);
    }

    public async Task UnlinkRunRiskAsync(int runId, int riskId)
    {
        await using var db = DalService.GetContext();
        await EnsureRunAsync(db, runId);
        await EnsureRiskWritableAsync(db, riskId);

        var link = await db.AssessmentRunRisks.FirstOrDefaultAsync(l => l.AssessmentRunId == runId && l.RiskId == riskId)
                   ?? throw new DataNotFoundException("assessment_run_risks", $"{runId}/{riskId}");
        db.AssessmentRunRisks.Remove(link);
        await db.SaveChangesAsync();
        Logger.Information("Unlinked risk {RiskId} from assessment run {RunId}", riskId, runId);
    }

    public async Task<AssessmentRiskLinkList> GetAnswerRisksAsync(int runId, int answerId)
    {
        await using var db = DalService.GetContext();
        await EnsureAnswerAsync(db, runId, answerId);

        var rows = await db.AssessmentRunAnswerRisks.AsNoTracking().Where(l => l.AssessmentRunAnswerId == answerId)
            .Select(l => new LinkRow(l.RiskId, l.CreatedAt, l.CreatedById)).ToListAsync();

        return Partition(rows, await VisibleRisksAsync(db, rows.Select(r => r.RiskId)));
    }

    public async Task<AssessmentLinkedRisk> LinkAnswerRiskAsync(int runId, int answerId, int riskId, User user)
    {
        ArgumentNullException.ThrowIfNull(user);
        await using var db = DalService.GetContext();
        await EnsureAnswerAsync(db, runId, answerId);
        var risk = await LinkableRiskAsync(db, riskId);

        var link = await LinkAnswerAsync(db, runId, answerId, riskId, user);
        return Linked(risk, link.CreatedAt, link.CreatedById);
    }

    public async Task UnlinkAnswerRiskAsync(int runId, int answerId, int riskId)
    {
        await using var db = DalService.GetContext();
        await EnsureAnswerAsync(db, runId, answerId);
        await EnsureRiskWritableAsync(db, riskId);

        var link = await db.AssessmentRunAnswerRisks
                       .FirstOrDefaultAsync(l => l.AssessmentRunAnswerId == answerId && l.RiskId == riskId)
                   ?? throw new DataNotFoundException("assessment_run_answer_risks", $"{answerId}/{riskId}");
        db.AssessmentRunAnswerRisks.Remove(link);
        await db.SaveChangesAsync();
        Logger.Information("Unlinked risk {RiskId} from answer {AnswerId} of assessment run {RunId}", riskId, answerId,
            runId);
    }

    public async Task<AssessmentLinkedRisk> CreateRiskFromAnswerAsync(int runId, int answerId,
        AssessmentRiskFromAnswerRequest request, User user)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (request is null) throw new InvalidParameterException("request", "The risk description is missing.");
        if (request.CategoryId is not > 0) throw new InvalidParameterException("categoryId", "A category is required.");
        if (request.SourceId is not > 0) throw new InvalidParameterException("sourceId", "A source is required.");

        await using var db = DalService.GetContext();
        var run = await db.AssessmentRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == runId)
                  ?? throw new DataNotFoundException("assessment_runs", runId.ToString());
        var answer = await db.AssessmentRunAnswers.AsNoTracking()
                         .FirstOrDefaultAsync(a => a.Id == answerId && a.AssessmentRunId == runId)
                     ?? throw new DataNotFoundException("assessment_run_answers", answerId.ToString());
        var question = await db.AssessmentQuestions.AsNoTracking().Where(q => q.Id == answer.AssessmentQuestionId)
            .Select(q => q.Question).FirstOrDefaultAsync();

        var subject = (string.IsNullOrWhiteSpace(request.Subject) ? question : request.Subject)?.Trim();
        if (string.IsNullOrEmpty(subject)) throw new InvalidParameterException("subject", "The risk needs a subject.");
        if (subject.Length > AssessmentRiskLinkRules.MaxSubjectLength)
        {
            // An explicit subject that is too long is the caller's error; the question's own text is only cut.
            if (!string.IsNullOrWhiteSpace(request.Subject))
                throw new InvalidParameterException("subject",
                    $"The subject may be at most {AssessmentRiskLinkRules.MaxSubjectLength} characters.");
            subject = subject[..AssessmentRiskLinkRules.MaxSubjectLength];
        }

        // S72 D4: the same risk the risk screen would submit — the run's entity, the answer's comment, the caller.
        var risk = new Risk
        {
            Subject = subject, Notes = answer.Comment ?? "", Category = request.CategoryId, Source = request.SourceId,
            EntityId = run.EntityId, SubmittedBy = user.Value, Status = "New", Assessment = "", ReferenceId = "",
            RiskCatalogMapping = "", ThreatCatalogMapping = ""
        };

        Risk created;
        try
        {
            created = await risksService.CreateRiskAsync(risk)
                      ?? throw new InvalidOperationException("The risk service created no risk.");
        }
        catch (EntityScopeViolationException)
        {
            throw new RuleBrokenException(AssessmentRiskLinkRules.RiskOutsideScopeMessage,
                AssessmentRiskLinkRules.RiskOutsideScopeRule);
        }
        catch (DataNotFoundException ex) when (ex.DatabaseName is "Source" or "Category")
        {
            throw new InvalidParameterException(ex.DatabaseName == "Source" ? "sourceId" : "categoryId",
                $"No such {ex.DatabaseName.ToLowerInvariant()}.");
        }

        // The risk screen's own create sequence: the risk, then its entity (risk_to_entity and the chain mirror), then the
        // link. S72 D11: the risk now exists, so whatever fails from here on is answered as "created, not linked" with its
        // id (409) — never the cause's own 404 or 500, which invites a retry that creates the risk a second time.
        AssessmentRunAnswerRisk link;
        try
        {
            risksService.AssociateRiskWithEntity(created.Id, run.EntityId);
            link = await LinkAnswerAsync(db, runId, answerId, created.Id, user);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "User:{User} created risk {RiskId} from answer {AnswerId} of assessment run {RunId} but it " +
                             "was not linked", user.Value, created.Id, answerId, runId);
            throw new AssessmentRiskCreatedNotLinkedException(created.Id, ex);
        }

        Logger.Information("User:{User} created risk {RiskId} from answer {AnswerId} of assessment run {RunId}", user.Value,
            created.Id, answerId, runId);

        return Linked(new VisibleRisk(created.Id, created.Subject, created.Status), link.CreatedAt, link.CreatedById);
    }

    public async Task<AssessmentRunRiskLinks> GetRunRiskLinksAsync(int runId)
    {
        await using var db = DalService.GetContext();
        await EnsureRunAsync(db, runId);

        var runRows = await db.AssessmentRunRisks.AsNoTracking().Where(l => l.AssessmentRunId == runId)
            .Select(l => new LinkRow(l.RiskId, l.CreatedAt, l.CreatedById)).ToListAsync();

        var answerRows = await (from l in db.AssessmentRunAnswerRisks.AsNoTracking()
                join a in db.AssessmentRunAnswers.AsNoTracking() on l.AssessmentRunAnswerId equals a.Id
                where a.AssessmentRunId == runId
                select new { l.AssessmentRunAnswerId, a.AssessmentQuestionId, l.RiskId, l.CreatedAt, l.CreatedById })
            .ToListAsync();

        var visible = await VisibleRisksAsync(db, runRows.Select(r => r.RiskId).Concat(answerRows.Select(r => r.RiskId)));

        return new AssessmentRunRiskLinks
        {
            RunId = runId,
            Run = Partition(runRows, visible),
            Answers = answerRows
                .GroupBy(r => new { r.AssessmentRunAnswerId, r.AssessmentQuestionId })
                .OrderBy(g => g.Key.AssessmentQuestionId).ThenBy(g => g.Key.AssessmentRunAnswerId)
                .Select(g =>
                {
                    var list = Partition(g.Select(r => new LinkRow(r.RiskId, r.CreatedAt, r.CreatedById)).ToList(), visible);
                    return new AssessmentAnswerRiskLinks
                    {
                        AnswerId = g.Key.AssessmentRunAnswerId, QuestionId = g.Key.AssessmentQuestionId,
                        Risks = list.Risks, HiddenCount = list.HiddenCount
                    };
                })
                .ToList()
        };
    }

    public async Task<AssessmentRunCitationList> GetRunsCitingRiskAsync(int riskId)
    {
        await using var db = DalService.GetContext();
        if (!await db.Risks.AnyAsync(r => r.Id == riskId))
            throw new DataNotFoundException("risks", riskId.ToString());

        // Through the run and answer filters: only runs the caller may see.
        var byRun = await db.AssessmentRunRisks.AsNoTracking().Where(l => l.RiskId == riskId)
            .Select(l => l.AssessmentRunId).ToListAsync();
        var byAnswer = await (from l in db.AssessmentRunAnswerRisks.AsNoTracking()
                join a in db.AssessmentRunAnswers.AsNoTracking() on l.AssessmentRunAnswerId equals a.Id
                where l.RiskId == riskId
                select new { a.AssessmentRunId, a.AssessmentQuestionId })
            .ToListAsync();

        var runIds = byRun.Concat(byAnswer.Select(a => a.AssessmentRunId)).Distinct().ToList();
        var runs = await db.AssessmentRuns.AsNoTracking().Where(r => runIds.Contains(r.Id))
            .Select(r => new
            {
                r.Id, r.AssessmentId, AssessmentName = r.Assessment.Name, r.RunDate, r.EntityId, r.Status
            })
            .ToListAsync();

        // S72 D14: a run is visible through its assessment's entity, not its own, so the run's entity may be outside the
        // reader's scope. Such an entity is withheld — no id, no name, only EntityRedacted (the S71 D16 rule) — and its
        // name is never read.
        var scope = DalService.GetCurrentEntityScope();
        var entityIds = runs.Select(r => r.EntityId).Where(id => scope.Allows(id)).Distinct().ToList();
        var names = (await db.EntitiesProperties.AsNoTracking()
                .Where(p => entityIds.Contains(p.Entity) && p.Type == "name")
                .Select(p => new { p.Entity, p.Value }).ToListAsync())
            .GroupBy(p => p.Entity).ToDictionary(g => g.Key, g => g.First().Value);

        // S72 D6 from the risk's side: the other runs are counted, never named. Counting reads past the run filters
        // and returns nothing but the number.
        var allByRun = await db.AssessmentRunRisks.IgnoreQueryFilters().Where(l => l.RiskId == riskId)
            .Select(l => l.AssessmentRunId).ToListAsync();
        var allByAnswer = await (from l in db.AssessmentRunAnswerRisks.IgnoreQueryFilters()
                join a in db.AssessmentRunAnswers.IgnoreQueryFilters() on l.AssessmentRunAnswerId equals a.Id
                where l.RiskId == riskId
                select a.AssessmentRunId)
            .ToListAsync();
        var hidden = allByRun.Concat(allByAnswer).Distinct().Count(id => runs.All(r => r.Id != id));

        return new AssessmentRunCitationList
        {
            HiddenCount = hidden,
            Runs = runs
                .OrderByDescending(r => r.RunDate).ThenByDescending(r => r.Id)
                .Select(r => new AssessmentRunCitation
                {
                    RunId = r.Id, AssessmentId = r.AssessmentId, AssessmentName = r.AssessmentName, RunDate = r.RunDate,
                    EntityId = scope.Allows(r.EntityId) ? r.EntityId : null,
                    EntityName = scope.Allows(r.EntityId) ? names.GetValueOrDefault(r.EntityId) : null,
                    EntityRedacted = !scope.Allows(r.EntityId),
                    Status = r.Status,
                    CitedByRun = byRun.Contains(r.Id),
                    CitingQuestionIds = byAnswer.Where(a => a.AssessmentRunId == r.Id).Select(a => a.AssessmentQuestionId)
                        .Distinct().Order().ToList()
                })
                .ToList()
        };
    }

    // --- helpers ------------------------------------------------------------------------------------------------------

    private sealed record VisibleRisk(int Id, string Subject, string? Status);

    private static async Task EnsureRunAsync(AuditableContext db, int runId)
    {
        if (!await db.AssessmentRuns.AnyAsync(r => r.Id == runId))
            throw new DataNotFoundException("assessment_runs", runId.ToString());
    }

    private static async Task EnsureAnswerAsync(AuditableContext db, int runId, int answerId)
    {
        await EnsureRunAsync(db, runId);
        if (!await db.AssessmentRunAnswers.AnyAsync(a => a.Id == answerId && a.AssessmentRunId == runId))
            throw new DataNotFoundException("assessment_run_answers", answerId.ToString());
    }

    /// <summary>S72 D2: a risk that does not exist and one outside the scope are refused alike, as <c>riskId</c>.</summary>
    private static async Task<VisibleRisk> LinkableRiskAsync(AuditableContext db, int riskId) =>
        (await VisibleRisksAsync(db, [riskId])).GetValueOrDefault(riskId)
        ?? throw new InvalidParameterException("riskId", AssessmentRiskLinkRules.RiskNotLinkableMessage);

    /// <summary>S72 D6: a write naming a risk the caller cannot see is refused alike, whether it exists or is linked.</summary>
    private static async Task EnsureRiskWritableAsync(AuditableContext db, int riskId)
    {
        if (!await db.Risks.AnyAsync(r => r.Id == riskId))
            throw new RuleBrokenException(AssessmentRiskLinkRules.RiskOutsideScopeMessage,
                AssessmentRiskLinkRules.RiskOutsideScopeRule);
    }

    private async Task<AssessmentRunAnswerRisk> LinkAnswerAsync(AuditableContext db, int runId, int answerId, int riskId,
        User user)
    {
        var link = await db.AssessmentRunAnswerRisks
            .FirstOrDefaultAsync(l => l.AssessmentRunAnswerId == answerId && l.RiskId == riskId);
        if (link is not null) return link;

        var inserted = await InsertOrReadExistingAsync(db, new AssessmentRunAnswerRisk
        {
            AssessmentRunAnswerId = answerId, RiskId = riskId, CreatedAt = DateTime.UtcNow, CreatedById = user.Value
        }, AnswerLinkUniqueIndex, () => db.AssessmentRunAnswerRisks.AsNoTracking()
            .FirstOrDefaultAsync(l => l.AssessmentRunAnswerId == answerId && l.RiskId == riskId));
        if (inserted.Inserted)
            Logger.Information("User:{User} linked risk {RiskId} to answer {AnswerId} of assessment run {RunId}", user.Value,
                riskId, answerId, runId);
        else
            Logger.Information("User:{User} lost the race to link risk {RiskId} to answer {AnswerId} of assessment run " +
                               "{RunId}; answering the existing link", user.Value, riskId, answerId, runId);
        return inserted.Link;
    }

    /// <summary>The pair indexes whose MariaDB 1062 means "a concurrent request linked this first" (S72 D10).</summary>
    public const string RunLinkUniqueIndex = "uq_assessment_run_risks_assessment_run_id_risk_id";

    public const string AnswerLinkUniqueIndex = "uq_assessment_run_answer_risks_assessment_run_answer_id_risk_id";

    /// <summary>
    /// S72 D10 under concurrency: two identical POSTs both pass the "already linked?" read, and the loser's insert hits the
    /// pair's unique index. That loser answers the winner's link, as the idempotent POST promises, instead of a 500: the
    /// failed row is detached and the pair read again. Only that index is the race — any other failure still fails, and
    /// so does a collision whose winning row cannot be read back.
    /// </summary>
    private async Task<(TLink Link, bool Inserted)> InsertOrReadExistingAsync<TLink>(AuditableContext db, TLink link,
        string uniqueIndex, Func<Task<TLink?>> readExisting) where TLink : class
    {
        db.Add(link);
        try
        {
            await db.SaveChangesAsync();
            return (link, true);
        }
        catch (DbUpdateException ex) when (ContinuityService.Mentions(ex, uniqueIndex))
        {
            db.Entry(link).State = EntityState.Detached;
            var existing = await readExisting();
            if (existing is null) throw;
            return (existing, false);
        }
    }

    /// <summary>The risks among <paramref name="ids"/> the caller's risk scope holds.</summary>
    private static async Task<Dictionary<int, VisibleRisk>> VisibleRisksAsync(AuditableContext db, IEnumerable<int> ids)
    {
        var wanted = ids.Distinct().ToList();
        if (wanted.Count == 0) return [];
        return await db.Risks.AsNoTracking().Where(r => wanted.Contains(r.Id))
            .Select(r => new VisibleRisk(r.Id, r.Subject, r.Status))
            .ToDictionaryAsync(r => r.Id);
    }

    private static AssessmentRiskLinkList Partition(IReadOnlyCollection<LinkRow> rows, IReadOnlyDictionary<int, VisibleRisk> visible) =>
        new()
        {
            Risks = rows.Where(r => visible.ContainsKey(r.RiskId))
                .OrderBy(r => r.CreatedAt).ThenBy(r => r.RiskId)
                .Select(r => Linked(visible[r.RiskId], r.CreatedAt, r.CreatedById))
                .ToList(),
            HiddenCount = rows.Count(r => !visible.ContainsKey(r.RiskId))
        };

    private static AssessmentLinkedRisk Linked(VisibleRisk risk, DateTime linkedAt, int? linkedById) => new()
    {
        RiskId = risk.Id, Subject = risk.Subject, Status = risk.Status, LinkedAt = linkedAt, LinkedById = linkedById
    };
}
