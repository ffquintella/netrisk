using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.Agents.ReadTools;
using Model.Assessments;
using Model.DTO;
using Model.Exceptions;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// The answer of <c>create_assessment_run</c> (M88, T563, S74 D8): what happened, the run, its version and its answers
/// version. Ids and versions only; no value the agent sent is echoed.
/// </summary>
/// <param name="Outcome">created or already_exists.</param>
public sealed record AgentAssessmentRunResult(string Outcome, string ItemType, int ItemId, string? Version, string? AnswersVersion);

/// <summary>
/// M88 (T562, T563, S74): the agent tools that conduct an assessment run — <c>answer_assessment_question</c>, re-pointed to
/// the table the run viewer reads (D3), and <c>create_assessment_run</c> (D8). Every write always waits for the user (D2);
/// only the creation spends one write of the lease's budget (O3). The run record is never written by an answer (D11).
/// </summary>
public static partial class AgentAssessmentRunTools
{
    /// <summary>The run is submitted: its answers are read-only (S71 D17), before the dialog or at the write.</summary>
    public const string RunSubmitted = "run_submitted";

    /// <summary>The creation did not answer and no new run is listed: it may still land (S74 "Writes").</summary>
    public const string WriteUnconfirmed = "write_unconfirmed";

    public const string Answered = "answered";
    public const string AlreadyAnswered = "already_answered";
    public const string Created = "created";
    public const string AlreadyExists = "already_exists";

    /// <summary>The dialog row prefixes (the run dialog's notice names each, AgentHighlightScreens.AssessmentRunDialog).</summary>
    public const string RunFieldPrefix = "run.";
    public const string ItemFieldPrefix = "item_";
    public const string ImpactPrefix = "impact.";

    /// <summary>M88 (T565): the evidence tool's rows (<c>evidence.file</c>, <c>evidence.sha256</c>, …).</summary>
    public const string EvidenceFieldPrefix = "evidence.";

    public static IReadOnlyList<string> FieldPrefixes { get; } = new[] { RunFieldPrefix, ItemFieldPrefix, ImpactPrefix, EvidenceFieldPrefix };

    // answer_assessment_question's rows.
    public const string RunTargetField = RunFieldPrefix + "target";
    public const string QuestionField = ItemFieldPrefix + "1.question";
    public const string AnswerField = ItemFieldPrefix + "1.answer";
    public const string FindingsOnSubmitField = ImpactPrefix + "findings_on_submit";

    // create_assessment_run's rows.
    public const string AssessmentField = RunFieldPrefix + "assessment";
    public const string EntityField = RunFieldPrefix + "entity";
    public const string HostField = RunFieldPrefix + "host";
    public const string AnalystField = RunFieldPrefix + "analyst";
    public const string StatusField = RunFieldPrefix + "status";
    public const string CommentsField = RunFieldPrefix + "comments";
    public const string QuestionsImpactField = ImpactPrefix + "questions";
    public const string VisibilityImpactField = ImpactPrefix + "visibility";

    private const string AnswersReadTool = "get_assessment_run_answers";

    // ---- answer_assessment_question (T562) ---------------------------------------------------------------------------

    public static IAgentTool AnswerQuestion(AgentEditServices s) => new AgentEditTool("answer_assessment_question",
        "Answer one unanswered multiple-choice or drop-down question of an open assessment run with one of the question's " +
        "options, saved where the run viewer reads it (shown, scored and driving the show/hide rules). A question its rule " +
        "hides is refused; an answered one is never changed — the same option is reported as already_answered, another " +
        "is refused and the user changes it in the run viewer. The user approves every answer on screen. Returns the " +
        "run's answers version.",
        AgentWritePermissions.Assessment,
        AgentSchema.Object(AgentSchema.Id("assessment_id", "The assessment id."), AgentSchema.Id("run_id", "The run id."),
            AgentSchema.Id("question_id", "The question id."), AgentSchema.Id("answer_id", "The chosen answer option id.")),
        async (call, args, ct) =>
        {
            var assessmentId = args.Id("assessment_id");
            var runId = args.Id("run_id");
            var questionId = args.Id("question_id");
            var optionId = args.Id("answer_id");

            var run = FreshRun(s, assessmentId, runId);
            // T362: a withheld run is refused before anything else is read or compared.
            await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForRun(run), edit: true, ct);
            EnsureOpen(run);
            var question = (s.Assessments.GetAssessmentQuestions(assessmentId) ?? throw AgentToolErrors.NoAnswerError())
                           .FirstOrDefault(q => q.Id == questionId) ?? throw AgentToolErrors.NotFoundError("question in this assessment");
            // M85 (S71 D14): this tool picks an option; a text, date, number, file or entity question has none.
            if (!AssessmentAnswerTypeRules.HasOptions(question.AnswerType))
                throw new AgentToolException(AgentToolErrors.Invalid,
                    "This question takes a " + AssessmentAnswerTypeRules.WireName(question.AnswerType) +
                    " answer, not an option. Nothing was written; the user answers it in the run viewer.");
            var option = (s.Assessments.GetAssessmentAnswers(assessmentId) ?? throw AgentToolErrors.NoAnswerError())
                         .FirstOrDefault(a => a.Id == optionId && a.QuestionId == questionId)
                         ?? throw AgentToolErrors.NotFoundError("answer option for this question");

            var answers = await ReadAnswersAsync(s, run);
            // D5: the server's own visibility function over the answers it stores.
            if (!IsVisible(question, answers.Current))
                throw RefusedByRule($"Question #{questionId} is hidden by its show/hide rule in this run, so it takes no answer.");
            // D4: answered in the viewer (a current row with a value) or before it (a legacy row) is never overwritten.
            if (Stored(answers, questionId) is { } stored)
            {
                if (!SameOption(stored, option))
                    throw RefusedByRule($"Question #{questionId} is already answered in this run; an agent never changes an " +
                                        "answer. The user changes it in the run viewer.");
                var unchanged = new AgentEditPlan(Item(runId), RunLabel(runId), Array.Empty<AgentFieldChange>(), AlreadyAnswered,
                    _ => throw new InvalidOperationException("Nothing to write."), answers.Version);
                unchanged.ReportResult(new AgentEditResult(AlreadyAnswered, AgentItemKinds.AssessmentRun, runId, answers.Version,
                    Array.Empty<string>()));
                return unchanged;
            }

            var changes = new List<AgentFieldChange>
            {
                new(RunTargetField, null, await RunTargetAsync(s, call, run, ct)),
                new(QuestionField, null, "p" + Count(question.PageNumber) + " · " + Count(question.Order) + " — " +
                                         AgentStructureText.Line(question.Question) + " (#" + Count(questionId) + ")"),
                new(AnswerField, null, AgentStructureText.Line(option.Answer) + " (#" + Count(option.Id) + "), risk score " +
                                       Score(option.RiskScore))
            };
            // Defect #3: the viewer's submission raises a finding for a chosen option with a positive risk score.
            if (option.RiskScore > 0)
                changes.Add(new AgentFieldChange(FindingsOnSubmitField, null,
                    "submitting in the run viewer creates a finding titled '" + FindingTitle(option) + "', severity " +
                    Math.Round(option.RiskScore, 0).ToString(CultureInfo.InvariantCulture)));

            var shown = answers.Digest;
            var shownCondition = question.ConditionJson;
            return new AgentEditPlan(Item(runId), RunLabel(runId), changes, Answered, async cancellation =>
            {
                // Review M63 #2 and S74 "Version and stale check": the run, its visibility and its answers again, with a
                // classification view of its own; nothing answered, submitted or withheld while the dialog was open.
                var classification = new AgentClassificationScope(call.ClassificationOptions, call.Withheld);
                var fresh = FreshRun(s, assessmentId, runId);
                await classification.EnsureVisibleAsync(AgentItemLinks.ForRun(fresh), edit: true, cancellation);
                EnsureOpen(fresh);
                var now = await ReadAnswersAsync(s, fresh);
                if (now.Digest != shown) throw AgentEditArgs.ChangedSincePrepared(AnswersReadTool);
                var stillQuestion = (s.Assessments.GetAssessmentQuestions(assessmentId) ?? throw AgentToolErrors.NoAnswerError())
                    .FirstOrDefault(q => q.Id == questionId);
                var stillOption = (s.Assessments.GetAssessmentAnswers(assessmentId) ?? throw AgentToolErrors.NoAnswerError())
                    .Any(a => a.Id == optionId && a.QuestionId == questionId);
                if (stillQuestion is null || !AssessmentAnswerTypeRules.HasOptions(stillQuestion.AnswerType) || !stillOption
                    || stillQuestion.ConditionJson != shownCondition)
                    throw AgentEditArgs.ChangedSincePrepared("get_assessment_structure");

                await SaveChoiceAsync(s, fresh, questionId, option);
                return (await TryReadAnswersAsync(s, fresh))?.Version;
            }, answers.Version)
            {
                // D11: the run record is not written; T566: the run viewer holds its drafts back while the answer lands.
                MovesVersion = false, GuardsInFlight = true, SideEffectsKey = AnswersSideEffectsKey
            };
        }, alwaysConfirms: true);

    /// <summary>"#run · assessment · entity (· host)": the run as the dialog names it, every part with its id.</summary>
    private static async Task<string> RunTargetAsync(AgentEditServices s, AgentToolCall call, AssessmentRun run,
        CancellationToken ct)
    {
        var assessment = (await s.Assessments.GetAssessmentsAsync())?.FirstOrDefault(a => a.Id == run.AssessmentId);
        string entity;
        try
        {
            entity = AgentEntityTools.Describe(await call.Classification.ReadEntitiesAsync(s.Entities, ct), run.EntityId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Skipped("the run's entity name", ex);
            entity = "entity #" + Count(run.EntityId);
        }
        return "#" + Count(run.Id) + " · " +
               (assessment is null ? "assessment #" + Count(run.AssessmentId)
                   : AgentStructureText.Line(assessment.Name) + " (#" + Count(run.AssessmentId) + ")") +
               " · " + entity + (run.HostId is { } host ? " · host #" + Count(host) : "");
    }

    /// <summary>
    /// The PATCH the viewer's auto-save sends, with the option's id; the server's typed refusals as the agent's errors (the
    /// server's text never relayed). Any other failure is decided by the read-back, never by the exception's type.
    /// </summary>
    private static async Task SaveChoiceAsync(AgentEditServices s, AssessmentRun run, int questionId, AssessmentAnswer option)
    {
        try
        {
            await s.Assessments.SaveRunAnswerAsync(run.Id, questionId, AssessmentAnswerValue.Encode(option.Answer), option.Id);
        }
        catch (InvalidParameterException ex)
        {
            var argument = ex.ParameterName == "questionId" ? "question_id" : "answer_id";
            throw new AgentToolException(AgentToolErrors.Invalid,
                $"NetRisk's server did not accept argument '{argument}'. Nothing was written.");
        }
        catch (RuleBrokenException ex) when (ex.RuleName == RunSubmitted)
        {
            throw RunSubmittedError();
        }
        catch (RuleBrokenException)
        {
            throw RefusedByRule("NetRisk's server refused to write over this question's answer.");
        }
        catch (DataNotFoundException)
        {
            throw AgentToolErrors.NotFoundError("run of this assessment");
        }
        catch (Exception ex) when (ex is not AgentToolException)
        {
            if (await AnswerLandedAsync(s, run.Id, questionId, option.Id)) return;
            throw;
        }
    }

    private static async Task<bool> AnswerLandedAsync(AgentEditServices s, int runId, int questionId, int optionId)
    {
        try
        {
            return (await s.Assessments.GetDraftAnswersAsync(runId) ?? new List<AssessmentRunAnswer>())
                .Any(a => a.AssessmentQuestionId == questionId && a.AssessmentAnswerId == optionId);
        }
        catch (Exception ex)
        {
            Skipped("the answers read back", ex);
            return false;
        }
    }

    // ---- create_assessment_run (T563) --------------------------------------------------------------------------------

    public static IAgentTool CreateRun(AgentEditServices s) => new AgentEditTool("create_assessment_run",
        "Open one new run of an existing assessment (from list_assessments) on an entity get_entity returns — never a " +
        "person's record — and optionally on one host (get_host), with optional comments. The signed-in user becomes the " +
        "run's analyst; the run starts Open with no answer and stays open for the user to review and submit in the run " +
        "viewer. An open run of the same assessment on the same entity and host is not opened again (outcome " +
        "already_exists, with its id). The user approves every new run on screen first; each one spends one write of " +
        "your access.",
        AgentWritePermissions.Assessment,
        AgentSchema.Object(
            AgentSchema.Id("assessment_id", "The assessment (from list_assessments)."),
            AgentSchema.Id("entity_id", "The entity the run assesses: one get_entity returns, never a person's record."),
            AgentSchema.OptionalId("host_id", "Optionally, the host the run assesses (from search_hosts or get_host)."),
            AgentSchema.Text("comments", AgentEditLimits.NoteLength,
                "The run's comments, at most " + AgentEditLimits.MaxLines + " lines. " + AgentEditToolCatalog.StoredAsUserText)),
        async (call, args, ct) =>
        {
            var userId = call.User?.UserId ?? throw new AgentToolException("unavailable", "Nobody is signed in to NetRisk.");
            var assessmentId = args.Id("assessment_id");
            var entityId = args.Id("entity_id");
            var hostId = args.OptionalId("host_id");
            var comments = args.Text("comments", AgentEditLimits.NoteLength, allowEmpty: true) is { Length: > 0 } text ? text : null;

            var assessment = (await s.Assessments.GetAssessmentsAsync() ?? throw AgentToolErrors.NoAnswerError())
                             .FirstOrDefault(a => a.Id == assessmentId) ?? throw AgentToolErrors.NotFoundError("assessment");
            await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForAssessment(assessmentId), edit: true, ct);
            // D8: an entity or host the reads do not return, withheld, or a person's record — one answer, no name.
            var entities = await TargetEntityAsync(call.Classification, s, entityId, ct);
            var host = hostId is { } h ? await TargetHostAsync(call.Classification, s, h, ct) : null;
            var label = AgentStructureText.Label(assessment.Name);

            var runs = s.Assessments.GetAssessmentRuns(assessmentId) ?? throw AgentToolErrors.NoAnswerError();
            if (OpenRunOn(runs, entityId, hostId) is { } open)
            {
                // The agent can list runs, so naming this one tells it nothing new; a retry after a time-out lands here.
                var existing = AgentEditPlan.NewItems(AgentItemKinds.AssessmentRun, label, Array.Empty<AgentFieldChange>(),
                    (_, _) => throw new InvalidOperationException("Nothing to create."));
                existing.ReportResult(new AgentAssessmentRunResult(AlreadyExists, AgentItemKinds.AssessmentRun, open.Id,
                    AgentVersions.AssessmentRun(open), (await TryReadAnswersAsync(s, open))?.Version));
                return existing;
            }

            var questions = s.Assessments.GetAssessmentQuestions(assessmentId) ?? throw AgentToolErrors.NoAnswerError();
            var changes = new List<AgentFieldChange>
            {
                new(AssessmentField, null, AgentStructureText.Line(assessment.Name) + " (#" + Count(assessmentId) + ")"),
                new(EntityField, null, AgentEntityTools.Describe(entities, entityId)),
                new(HostField, null, host is null ? "none" : AgentStructureText.Line(host.HostName ?? host.Ip) + " (#" + Count(host.Id) + ")"),
                new(AnalystField, null, "#" + Count(userId) + " (" + UserLabel(call) + "), the signed-in user"),
                new(StatusField, null, "Open")
            };
            if (comments is not null) changes.Add(new AgentFieldChange(CommentsField, null, comments));
            changes.Add(new AgentFieldChange(QuestionsImpactField, null,
                Count(questions.Count) + " question(s) on " + Count(questions.Select(q => q.PageNumber).Distinct().Count()) +
                " page(s), " + Count(questions.Count(q => !string.IsNullOrWhiteSpace(q.ConditionJson))) +
                " shown only when a rule holds; the run starts with none answered"));
            changes.Add(new AgentFieldChange(VisibilityImpactField, null,
                "whoever may see this assessment sees the run: it is filed through the assessment's entity, not the run's"));

            return AgentEditPlan.NewItems(AgentItemKinds.AssessmentRun, label, changes, async (plan, cancellation) =>
            {
                // Review M63 #2 for a creation: the assessment and the target still as the user saw them, with a
                // classification view of its own, and still no open run on that target.
                var classification = new AgentClassificationScope(call.ClassificationOptions, call.Withheld);
                if ((await s.Assessments.GetAssessmentsAsync() ?? throw AgentToolErrors.NoAnswerError()).All(a => a.Id != assessmentId))
                    throw AgentToolErrors.NotFoundError("assessment");
                await classification.EnsureVisibleAsync(AgentItemLinks.ForAssessment(assessmentId), edit: true, cancellation);
                await TargetEntityAsync(classification, s, entityId, cancellation);
                if (hostId is { } again) await TargetHostAsync(classification, s, again, cancellation);
                var before = s.Assessments.GetAssessmentRuns(assessmentId) ?? throw AgentToolErrors.NoAnswerError();
                if (OpenRunOn(before, entityId, hostId) is not null)
                    throw new AgentToolException(AgentToolErrors.Stale,
                        "An open run of this assessment on the same target was opened after your change was prepared. Nothing " +
                        "was written; call again — it is reported as already_exists.");
                var known = before.Select(r => r.Id).ToHashSet();

                AssessmentRun created;
                try
                {
                    created = await s.Assessments.CreateAssessmentRunAsync(new AssessmentRunDto
                    {
                        AssessmentId = assessmentId, EntityId = entityId, HostId = hostId, Comments = comments,
                        RunDate = DateTime.Now, Status = (int)AssessmentStatus.Open
                    }) ?? throw AgentToolErrors.NoAnswerError();
                }
                catch (InvalidParameterException ex)
                {
                    var argument = ex.ParameterName == "hostId" ? "host_id" : "entity_id";
                    throw new AgentToolException(AgentToolErrors.Invalid,
                        $"NetRisk's server did not accept argument '{argument}'. Nothing was written.");
                }
                catch (RuleBrokenException)
                {
                    throw RefusedByRule("NetRisk's server refused to open this run.");
                }
                catch (DataNotFoundException)
                {
                    throw AgentToolErrors.NotFoundError("assessment");
                }
                catch (Exception ex) when (ex is not AgentToolException)
                {
                    // No answer is not "nothing happened": a new open run on the target, with the user as analyst, landed.
                    var landed = LandedRun(s, assessmentId, entityId, hostId, userId, known);
                    if (landed is null && IsUnconfirmed(ex))
                        throw new AgentToolException(WriteUnconfirmed,
                            "NetRisk did not answer and no new run is listed, so it cannot tell whether the run was opened. " +
                            "Do not assume nothing changed: call again — if it landed, it is reported as already_exists.");
                    if (landed is null) throw;
                    created = landed;
                }

                var fresh = TryFreshRun(s, assessmentId, created.Id) ?? created;
                plan.ReportResult(new AgentAssessmentRunResult(Created, AgentItemKinds.AssessmentRun, created.Id,
                        AgentVersions.AssessmentRun(fresh), (await TryReadAnswersAsync(s, fresh))?.Version),
                    new[] { new AgentItemRef(AgentItemKinds.AssessmentRun, created.Id) },
                    $"assessment {assessmentId} run {created.Id}: opened on entity {entityId}" +
                    (hostId is { } shownHost ? $" host {shownHost}" : ""),
                    changes.Select(c => c.Field).ToList());
            });
        }, createsItems: true, resultType: typeof(AgentAssessmentRunResult));

    /// <summary>The entity map, once entity <paramref name="entityId"/> is known to be one this tool may open a run on.</summary>
    private static async Task<List<Entity>> TargetEntityAsync(AgentClassificationScope classification, AgentEditServices s,
        int entityId, CancellationToken ct)
    {
        var all = await classification.ReadEntitiesAsync(s.Entities, ct);
        var entity = all.FirstOrDefault(e => e.Id == entityId);
        if (entity is null || AgentEditToolCatalog.ProtectedDefinitions.Contains(entity.DefinitionName)
            || await classification.IsExcludedAsync(AgentItemLinks.ForEntity(entityId), ct))
            throw NoTarget("entity", entityId);
        return all;
    }

    /// <summary>The host as get_host reads it (the filtered list, by id), once it is one this tool may name.</summary>
    private static async Task<Host> TargetHostAsync(AgentClassificationScope classification, AgentEditServices s, int hostId,
        CancellationToken ct)
    {
        Host? host;
        try
        {
            var (items, _) = await s.Hosts.GetFilteredAsync(1, 1, Tools.Navigation.RecordNavigation.HostFilter(hostId), null);
            host = items?.FirstOrDefault(h => h.Id == hostId);
        }
        catch (Exception ex) when (AgentToolErrors.From(ex).Status is AgentToolErrors.NotFound or AgentToolErrors.Refused)
        {
            Skipped("the host", ex);
            host = null;
        }
        if (host is null || await classification.IsExcludedAsync(AgentItemLinks.ForHost(host), ct)) throw NoTarget("host", hostId);
        return host;
    }

    /// <summary>D8: the one open run of the assessment on (entity, host), if any.</summary>
    private static AssessmentRun? OpenRunOn(IEnumerable<AssessmentRun> runs, int entityId, int? hostId) =>
        runs.Where(r => r.Status == (int)AssessmentStatus.Open && r.EntityId == entityId && r.HostId == hostId)
            .OrderBy(r => r.Id).FirstOrDefault();

    /// <summary>A run that was not listed before the request, open on the target, with the user as analyst.</summary>
    private static AssessmentRun? LandedRun(AgentEditServices s, int assessmentId, int entityId, int? hostId, int userId,
        IReadOnlySet<int> known)
    {
        try
        {
            return (s.Assessments.GetAssessmentRuns(assessmentId) ?? new List<AssessmentRun>())
                .Where(r => !known.Contains(r.Id) && r.Status == (int)AssessmentStatus.Open && r.EntityId == entityId
                            && r.HostId == hostId && r.AnalystId == userId)
                .OrderByDescending(r => r.Id).FirstOrDefault();
        }
        catch (Exception ex)
        {
            Skipped("a read back", ex);
            return null;
        }
    }

    /// <summary>A failure that is not the server's answer: no status, a dropped connection, a time-out.</summary>
    private static bool IsUnconfirmed(Exception ex)
    {
        if (ex is TimeoutException or OperationCanceledException || ex is HttpRequestException { StatusCode: null }) return true;
        if (ex is not RestComunicationException) return false;
        for (var current = ex.InnerException; current is not null; current = current.InnerException)
            if (current is HttpRequestException { StatusCode: not null }) return false;
        return true;
    }

    private static AssessmentRun? TryFreshRun(AgentEditServices s, int assessmentId, int runId)
    {
        try
        {
            return s.Assessments.GetAssessmentRuns(assessmentId)?.FirstOrDefault(r => r.Id == runId);
        }
        catch (Exception ex)
        {
            Skipped("a read back", ex);
            return null;
        }
    }

    // ---- shared --------------------------------------------------------------------------------------------------------

    /// <summary>A run's answers as the server holds them: the current rows, the legacy ones and their digest (D7).</summary>
    private sealed record RunAnswers(IReadOnlyList<AssessmentRunAnswer> Current, IReadOnlyList<AssessmentRunsAnswer> Legacy,
        string Digest, bool EvidenceRead, IReadOnlyDictionary<int, int>? Evidence = null)
    {
        /// <summary>The answers version handed to the agent: only when the evidence counts it digests could be read.</summary>
        public string? Version => EvidenceRead ? Digest : null;
    }

    private static async Task<RunAnswers> ReadAnswersAsync(AgentEditServices s, AssessmentRun run)
    {
        var current = await s.Assessments.GetDraftAnswersAsync(run.Id) ?? throw AgentToolErrors.NoAnswerError();
        var legacy = s.Assessments.GetAssessmentRunAnsers(run.AssessmentId, run.Id) ?? throw AgentToolErrors.NoAnswerError();
        IReadOnlyDictionary<int, int>? evidence = null;
        if (s.AssessmentEvidence is { } store)
        {
            try
            {
                evidence = (await store.ListAsync(run.Id)).GroupBy(e => e.QuestionId)
                    .ToDictionary(g => g.Key, g => g.Count());
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Skipped("the run's evidence list", ex);
                evidence = null;
            }
        }
        return new RunAnswers(current, legacy, AgentVersions.AssessmentRunAnswers(run, current, legacy, evidence), evidence is not null,
            evidence);
    }

    private static async Task<RunAnswers?> TryReadAnswersAsync(AgentEditServices s, AssessmentRun run)
    {
        try
        {
            return await ReadAnswersAsync(s, run);
        }
        catch (Exception ex)
        {
            Skipped("a read back", ex);
            return null;
        }
    }

    /// <summary>D4: the question's stored answer — a current row with a value, else a legacy row — or null.</summary>
    private static object? Stored(RunAnswers answers, int questionId) =>
        (object?)answers.Current.FirstOrDefault(a => a.AssessmentQuestionId == questionId && HasValue(a))
        ?? answers.Legacy.FirstOrDefault(a => a.QuestionId == questionId);

    private static bool HasValue(AssessmentRunAnswer a) =>
        a.AssessmentAnswerId is not null || a.EntityId is not null || a.EntityRedacted ||
        !string.IsNullOrEmpty(AssessmentAnswerLink.DecodeText(a.AnswerContentJson));

    private static bool SameOption(object stored, AssessmentAnswer option) => stored switch
    {
        AssessmentRunAnswer current => current.AssessmentAnswerId == option.Id ||
                                       (current.AssessmentAnswerId is null && current.EntityId is null && !current.EntityRedacted &&
                                        string.Equals(AssessmentAnswerLink.DecodeText(current.AnswerContentJson), option.Answer,
                                            StringComparison.Ordinal)),
        AssessmentRunsAnswer legacy => legacy.AnswerId == option.Id,
        _ => false
    };

    /// <summary>D5: <see cref="AssessmentQuestionVisibility"/> over the stored contents, as the server evaluates its pages.</summary>
    private static bool IsVisible(AssessmentQuestion question, IEnumerable<AssessmentRunAnswer> current)
    {
        var content = current.GroupBy(a => a.AssessmentQuestionId).ToDictionary(g => g.Key, g => g.First().AnswerContentJson);
        return AssessmentQuestionVisibility.IsVisible(question.ConditionJson, id => content.GetValueOrDefault(id));
    }

    private static AssessmentRun FreshRun(AgentEditServices s, int assessmentId, int runId) =>
        (s.Assessments.GetAssessmentRuns(assessmentId) ?? throw AgentToolErrors.NoAnswerError())
        .FirstOrDefault(r => r.Id == runId) ?? throw AgentToolErrors.NotFoundError("run of this assessment");

    /// <summary>S71 D17: only an open run takes answers; a submitted one is read-only, a cancelled one is closed.</summary>
    private static void EnsureOpen(AssessmentRun run)
    {
        if (run.Status == (int)AssessmentStatus.Submitted) throw RunSubmittedError();
        if (run.Status != (int)AssessmentStatus.Open) throw RefusedByRule("This run is cancelled, so it takes no answer.");
    }

    private static AgentToolException RunSubmittedError() =>
        new(RunSubmitted, "This run is submitted, so its answers are read-only. Nothing was written.");

    private static AgentToolException RefusedByRule(string message) =>
        new(AgentToolErrors.RefusedByRule, message + " Nothing was written.");

    private static AgentToolException NoTarget(string what, int id) =>
        new(AgentToolErrors.NotFound, $"NetRisk has no {what} #{Count(id)} this tool can open a run on. Nothing was written.");

    private static AgentItemRef Item(int runId) => new(AgentItemKinds.AssessmentRun, runId);

    private static string RunLabel(int runId) => "#" + Count(runId);

    private static string Count(int n) => n.ToString(CultureInfo.InvariantCulture);

    private static string Score(float score) => score.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>The title the viewer's submission gives a finding: the option's risk subject, else its text (Defect #3).</summary>
    private static string FindingTitle(AssessmentAnswer option) =>
        AgentStructureText.Line(AgentStructureText.Subject(option.RiskSubject) is { Length: > 0 } subject ? subject : option.Answer);

    /// <summary>A read whose failure is an answer of its own (no version, no landed item): logged locally, kind only.</summary>
    private static void Skipped(string what, Exception ex) =>
        Serilog.Log.Warning("Assessment run tool: {What} could not be read ({Error})", what, ex.GetType().Name);

    private static string UserLabel(AgentToolCall call) =>
        AgentResultLimits.Clip(call.User?.UserName ?? call.User?.UserAccount, 80) ?? "";
}
