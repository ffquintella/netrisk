using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Agents.ReadTools;
using Model.Assessments;
using Model.Exceptions;

namespace GUIClient.Agents.EditTools;

// ---- the read tool's result (S73 get_assessment_structure) -----------------------------------------------------------

/// <summary>M87 (T551): how one assessment is built, by page, with the structure version every structure tool takes.</summary>
/// <remarks>T638 (S80 D3): <c>TotalDependants</c> and <c>Dependants</c> are additive — for a user who may delete it only.</remarks>
public sealed record AgentStructureResult(AgentStructureAssessment Assessment, string Version, AgentStructureRuns Runs,
    IReadOnlyList<AgentStructurePage> Pages, bool Truncated, int? TotalDependants = null,
    AgentAssessmentDependants? Dependants = null);

public sealed record AgentStructureAssessment(int Id, string? Name, int? EntityId);

/// <summary>The assessment's runs by status (usage, never part of the version).</summary>
public sealed record AgentStructureRuns(int Total, int Open, int Submitted, int Cancelled);

public sealed record AgentStructurePage(int PageNumber, IReadOnlyList<AgentStructureQuestion> Questions);

/// <summary>
/// One question: its authored fields as wire names and invariant numbers, its rule and what is wrong with it, the
/// questions its rule-source shows or hides, the nesting it has (read-only) and how many answers use it.
/// </summary>
public sealed record AgentStructureQuestion(int Id, int Order, string? Text, string? Explanation, string AnswerType,
    string? MinValue, string? MaxValue, AgentStructureEntityFilter? EntityFilter, AgentStructureCondition? Condition,
    string? ConditionProblem, int? NestedUnder, IReadOnlyList<int> ShowsOrHides, AgentStructureQuestionUsage Usage,
    IReadOnlyList<AgentStructureOption> Options);

/// <summary>An entity question's filter; a root the classification policy withholds reads as null with RootWithheld.</summary>
public sealed record AgentStructureEntityFilter(int? RootEntityId, bool RootWithheld, bool IncludeRoot,
    IReadOnlyList<string> Types, string? Filter);

public sealed record AgentStructureCondition(int QuestionId, string Operator, string? Value);

public sealed record AgentStructureQuestionUsage(int Answers, int Runs, int SubmittedRuns, int EvidenceFiles, int RiskLinks);

/// <summary>An option of a choice question (an <c>assessment_answers</c> row), never a run's answer.</summary>
public sealed record AgentStructureOption(int Id, string? Text, double RiskScore, string? RiskSubject, int Order,
    AgentStructureOptionUsage Usage);

public sealed record AgentStructureOptionUsage(int Chosen, int Runs, int SubmittedRuns, int PendingRisks);

/// <summary>One item of a <c>create_assessment_questions</c> answer: its position, the agent's ref, what happened, the id.</summary>
/// <param name="Status">created, created_without_options, already_exists, failed or not_attempted.</param>
public sealed record AgentStructureBatchItem(int Index, string? Ref, string Status, int? QuestionId);

/// <summary>
/// The answer of <c>create_assessment_questions</c> (S73): counts, every item by position, the structure version read back
/// after the writes (null when that read fails) and the status of the write that stopped the batch.
/// </summary>
/// <param name="Outcome">created, unchanged (every item already existed) or created_partially.</param>
public sealed record AgentStructureBatchResult(string Outcome, int AssessmentId, string? Version, int Requested, int Created,
    int AlreadyExisting, IReadOnlyList<AgentStructureBatchItem> Items, string? FailedStatus = null, string? Message = null);

/// <summary>
/// One assessment's structure as the API answers it for this session (M87, S73): the assessment, its questions by page,
/// order and id, each with only its own options, the filter roots the classification policy withholds, the condition
/// graph and the version. Read fresh at prepare and again at the write; never cached.
/// </summary>
internal sealed class AgentStructureSnapshot
{
    private AgentStructureSnapshot(Assessment assessment, List<AssessmentQuestion> questions, IReadOnlySet<int> withheldRoots)
    {
        Assessment = assessment;
        Questions = questions.OrderBy(q => q.PageNumber).ThenBy(q => q.Order).ThenBy(q => q.Id).ToList();
        ById = Questions.ToDictionary(q => q.Id);
        WithheldRoots = withheldRoots;
        Options = Questions.ToDictionary(q => q.Id, q => (IReadOnlyList<AssessmentAnswer>)(q.AssessmentAnswers ?? new List<AssessmentAnswer>())
            .Where(o => o.QuestionId == q.Id).OrderBy(o => o.Order).ThenBy(o => o.Id).ToList());
        Graph = new AssessmentConditionGraph(Questions.Select(q =>
            new AssessmentConditionNode(q.Id, q.AnswerType, q.ConditionJson, Options[q.Id].Select(o => o.Answer).ToList())));
        Version = AgentVersions.AssessmentStructure(assessment, Questions, withheldRoots);
    }

    public Assessment Assessment { get; }
    public IReadOnlyList<AssessmentQuestion> Questions { get; }
    public IReadOnlyDictionary<int, AssessmentQuestion> ById { get; }
    public IReadOnlySet<int> WithheldRoots { get; }
    public IReadOnlyDictionary<int, IReadOnlyList<AssessmentAnswer>> Options { get; }
    public AssessmentConditionGraph Graph { get; }
    public string Version { get; }

    public int Id => Assessment.Id;

    /// <summary>The assessment's name, clipped: the dialog's item label.</summary>
    public string Label => AgentStructureText.Label(Assessment.Name);

    /// <summary>The last page holding a question; 1 for an assessment with none.</summary>
    public int LastPage => Questions.Count == 0 ? 1 : Questions.Max(q => q.PageNumber);

    public IReadOnlyList<AssessmentAnswer> OptionsOf(int questionId) =>
        Options.TryGetValue(questionId, out var options) ? options : Array.Empty<AssessmentAnswer>();

    /// <summary>A question of this assessment, from this read; any other id is not found (S73 ownership).</summary>
    public AssessmentQuestion Question(int id) =>
        ById.TryGetValue(id, out var question) ? question : throw AgentToolErrors.NotFoundError("question in this assessment");

    /// <summary>An option of that question, from this read; any other id is not found (S73 ownership).</summary>
    public AssessmentAnswer Option(int questionId, int optionId) =>
        OptionsOf(questionId).FirstOrDefault(o => o.Id == optionId)
        ?? throw AgentToolErrors.NotFoundError("option of this question in this assessment");

    /// <summary>"#id “text”": how a dialog names a question.</summary>
    public string Describe(int questionId) =>
        "#" + questionId.ToString(CultureInfo.InvariantCulture) +
        (ById.TryGetValue(questionId, out var q) ? " “" + AgentStructureText.Line(q.Question) + "”" : "");

    /// <summary>The questions nested under <paramref name="questionId"/> (<c>parent_question_id</c>), by id.</summary>
    public IReadOnlyList<int> NestedUnder(int questionId) =>
        Questions.Where(q => q.ParentQuestionId == questionId).Select(q => q.Id).OrderBy(id => id).ToList();

    /// <summary>
    /// Reads the questions (options included), then the assessment and its classification, then which filter roots the
    /// policy withholds. 404 on the questions is not found; a withheld assessment is withheld, nothing returned or written.
    /// </summary>
    public static async Task<AgentStructureSnapshot> ReadAsync(IAssessmentsService s, int assessmentId,
        AgentClassificationScope classification, bool edit, CancellationToken ct)
    {
        var questions = (await s.GetStructureQuestionsAsync(assessmentId) ?? throw AgentToolErrors.NoAnswerError())
            .Where(q => q.AssessmentId == assessmentId).ToList();
        var assessment = (await s.GetAssessmentsAsync() ?? throw AgentToolErrors.NoAnswerError())
                         .FirstOrDefault(a => a.Id == assessmentId) ?? throw AgentToolErrors.NotFoundError("assessment");
        await classification.EnsureVisibleAsync(AgentItemLinks.ForAssessment(assessmentId), edit, ct);
        var withheld = new HashSet<int>();
        if (classification.IsActive)
            foreach (var root in questions.Select(q => AgentStructureText.RootOf(q.EntityFilterJson)).OfType<int>().Distinct())
                if (await classification.IsEntityExcludedAsync(root, ct)) withheld.Add(root);
        return new AgentStructureSnapshot(assessment, questions, withheld);
    }

    /// <summary>
    /// T638: the same reads with no classification, for delete_assessment — the deletion contract checks the assessment and
    /// every filter root itself and refuses a withheld one before comparing versions, so none is withheld here.
    /// </summary>
    public static async Task<AgentStructureSnapshot> ReadUnclassifiedAsync(IAssessmentsService s, int assessmentId)
    {
        var questions = (await s.GetStructureQuestionsAsync(assessmentId) ?? throw AgentToolErrors.NoAnswerError())
            .Where(q => q.AssessmentId == assessmentId).ToList();
        var assessment = (await s.GetAssessmentsAsync() ?? throw AgentToolErrors.NoAnswerError())
                         .FirstOrDefault(a => a.Id == assessmentId) ?? throw AgentToolErrors.NotFoundError("assessment");
        return new AgentStructureSnapshot(assessment, questions, new HashSet<int>());
    }
}

/// <summary>The usage of one assessment's structure (S73 D6), indexed for the dialogs and the write's re-read (D10).</summary>
internal sealed class AgentStructureUsage
{
    private readonly Dictionary<int, AssessmentQuestionUsage> _questions;
    private readonly Dictionary<int, AssessmentOptionUsage> _options;

    private AgentStructureUsage(AssessmentStructureUsage usage)
    {
        Runs = usage.Runs ?? new AssessmentRunTotals();
        _questions = (usage.Questions ?? new List<AssessmentQuestionUsage>()).GroupBy(q => q.QuestionId)
            .ToDictionary(g => g.Key, g => g.First());
        _options = _questions.Values.SelectMany(q => q.Options ?? new List<AssessmentOptionUsage>()).GroupBy(o => o.OptionId)
            .ToDictionary(g => g.Key, g => g.First());
    }

    public AssessmentRunTotals Runs { get; }

    public AssessmentQuestionUsage Question(int id) => _questions.GetValueOrDefault(id) ?? new AssessmentQuestionUsage { QuestionId = id };

    public AssessmentOptionUsage Option(int id) => _options.GetValueOrDefault(id) ?? new AssessmentOptionUsage { OptionId = id };

    public static async Task<AgentStructureUsage> ReadAsync(IAssessmentsService s, int assessmentId) =>
        new(await s.GetStructureUsageAsync(assessmentId) ?? throw AgentToolErrors.NoAnswerError());

    /// <summary>The run totals the dialogs show, as numbers in a fixed order (D10 compares them).</summary>
    public int[] RunCounts() => new[] { Runs.Total, Runs.Open, Runs.Submitted, Runs.Cancelled };

    public static int[] Counts(AssessmentQuestionUsage q) => new[] { q.Answers, q.Runs, q.SubmittedRuns, q.EvidenceFiles, q.RiskLinks };

    public static int[] Counts(AssessmentOptionUsage o) => new[] { o.Chosen, o.Runs, o.SubmittedRuns, o.PendingRisks };

    /// <summary>D10: whether any count shown grew since the dialog (a fall is fine: nothing more is removed).</summary>
    public static bool Grew(int[] shown, int[] now) => shown.Zip(now).Any(p => p.Second > p.First);
}

/// <summary>The words the structure tools show the user and the agent: clean, one line, clipped, never an id alone.</summary>
internal static class AgentStructureText
{
    public static string Label(string? value) => AgentResultLimits.Clip(value, AgentResultLimits.TitleLength) ?? "";

    /// <summary>One clean dialog line (AgentWriteDisplay.Line) of a clipped value.</summary>
    public static string Line(string? value) => AgentWriteDisplay.Line(Label(value));

    public static string Count(int n) => n.ToString(CultureInfo.InvariantCulture);

    public static int? RootOf(string? entityFilterJson) => AssessmentEntityFilter.Parse(entityFilterJson, out _)?.RootEntityId;

    public static string Subject(byte[]? subject) => subject is { Length: > 0 } ? Encoding.UTF8.GetString(subject) : "";

    public static string? Number(decimal? value) => value is { } v ? AssessmentAnswerValue.FormatNumber(v) : null;

    public static string Runs(AssessmentRunTotals runs) =>
        $"{Count(runs.Total)} run(s): {Count(runs.Open)} open, {Count(runs.Submitted)} submitted, {Count(runs.Cancelled)} cancelled";

    /// <summary>A rule as the dialog shows it: the source question by text, the operator in words, the value.</summary>
    public static string Rule(AgentStructureSnapshot structure, AssessmentCondition? rule, string? sourceLabel = null)
    {
        if (rule is null) return "(none: always shown)";
        var source = sourceLabel ?? structure.Describe(rule.QuestionId);
        return "shown only if " + source + " " + rule.Operator switch
        {
            AssessmentConditionOperators.EqualsOperator => "equals “" + Line(rule.Value) + "”",
            AssessmentConditionOperators.In => "is one of “" + Line(rule.Value) + "”",
            AssessmentConditionOperators.GreaterThan => "is greater than " + Line(rule.Value),
            AssessmentConditionOperators.LessThan => "is less than " + Line(rule.Value),
            _ => "is answered"
        };
    }

    /// <summary>An entity filter as the dialog shows it; the root by name with its id, a withheld root as withheld.</summary>
    public static string Filter(string? json, IReadOnlySet<int> withheldRoots, IReadOnlyList<Entity>? entities)
    {
        if (string.IsNullOrWhiteSpace(json)) return "(none: any entity in the assessor's scope)";
        var filter = AssessmentEntityFilter.Parse(json, out _);
        if (filter is null) return "(unreadable)";
        var parts = new List<string>();
        if (filter.RootEntityId is { } root)
            parts.Add((withheldRoots.Contains(root) ? "under a withheld entity"
                          : "under " + (entities is null ? "#" + Count(root) : AgentEntityTools.Describe(entities, root))) +
                      (filter.IncludeRoot ? " (itself included)" : ""));
        if (filter.Types is { Count: > 0 } types) parts.Add("types " + Line(string.Join(", ", types)));
        if (!string.IsNullOrWhiteSpace(filter.Filter)) parts.Add("filter " + Line(filter.Filter));
        return parts.Count == 0 ? "(none: any entity in the assessor's scope)" : string.Join("; ", parts);
    }

    /// <summary>A choice option as the dialog shows it, one line: text, score and subject.</summary>
    public static string Option(string text, double score, string subject) =>
        "“" + Line(text) + "”, risk score " + score.ToString("0.##", CultureInfo.InvariantCulture) +
        (subject.Length > 0 ? ", risk subject “" + Line(subject) + "”" : "");
}

/// <summary>
/// M87 (T551–T553, S73): the agent tools for the structure of an assessment — one read tool and eight edit tools, through
/// the awaited ClientServices structure calls with the user's session. The builder's and the server's rules are mirrored
/// first and the stricter D7 rules added, so the user is only asked to approve what can land and leaves no question that
/// can never be shown. Every write waits for the user, whatever the lease.
/// </summary>
public static partial class AgentAssessmentStructureTools
{
    public const string ReadToolName = "get_assessment_structure";

    /// <summary>At most this many questions in one answer of the read tool, and options per question (S73).</summary>
    public const int MaxReadQuestions = 200;
    public const int MaxReadOptions = 50;

    /// <summary>The longest page number a tool takes: far past any real questionnaire, so it is a bound, not a rule.</summary>
    public const int MaxPageNumber = 1000;

    // RequireAssessmentAccess on every AssessmentsController action: the claim, no role (D1). Reads may be the third line's.
    private static readonly AgentToolPermission ReadPermission = AgentToolPermission.Claim("assessments");

    /// <summary>The read tool, over the GUI's own assessments service.</summary>
    public static IEnumerable<IAgentTool> Reads(IAssessmentsService assessments)
    {
        yield return new AgentReadTool<AgentStructureResult>(ReadToolName,
            "How one assessment (questionnaire) is built: its pages; each question's text, explanation, answer type " +
            "(multiple_choice, dropdown, text, date, number, file, entity), number range, entity filter, show/hide rule and " +
            "what is wrong with that rule, the questions it shows or hides, and its options (the choices of a " +
            "multiple_choice or dropdown question); how many runs and answers use each; and the 'version' every " +
            "assessment structure tool takes. At most " + MaxReadQuestions + " questions and " + MaxReadOptions +
            " options per question per answer: past that, truncated is true and you ask for one page_number at a time.",
            ReadPermission,
            AgentSchema.Object(AgentSchema.Id("assessment_id", "The assessment id (from list_assessments)."),
                AgentSchema.Int("page_number", 1, MaxPageNumber,
                    "Only this page (the version still covers the whole structure).")),
            async (call, args, ct) =>
            {
                var id = args.Id("assessment_id");
                var page = args.OptionalInt("page_number", 1, MaxPageNumber);
                var structure = await AgentStructureSnapshot.ReadAsync(assessments, id, call.Classification, edit: false, ct);
                var usage = await AgentStructureUsage.ReadAsync(assessments, id);
                var dependants = await DependantsAsync(assessments, call, structure, ct);
                return MapStructure(call, structure, usage, page) with
                {
                    TotalDependants = dependants?.Total, Dependants = dependants
                };
            });
    }

    /// <summary>
    /// T638 (S80 D3): what delete_assessment counts, read only for a user who holds its rule; only the runs the user may see
    /// are counted (a withheld one refuses the deletion). Null when any read fails.
    /// </summary>
    private static async Task<AgentAssessmentDependants?> DependantsAsync(IAssessmentsService assessments, AgentToolCall call,
        AgentStructureSnapshot structure, CancellationToken ct)
    {
        if (!AgentWritePermissions.DeleteAssessment.IsHeldBy(call.User)) return null;
        try
        {
            var all = await AssessmentDependants.ReadAsync(assessments, structure);
            return all.ToResult(await call.Classification.KeepAsync(all.Runs, AgentItemLinks.ForRun, ct));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return null;
        }
    }

    private static AgentStructureResult MapStructure(AgentToolCall call, AgentStructureSnapshot structure,
        AgentStructureUsage usage, int? page)
    {
        var questions = structure.Questions.Where(q => page is null || q.PageNumber == page).ToList();
        var truncated = questions.Count > MaxReadQuestions;
        var mapped = new List<(int Page, AgentStructureQuestion Question)>();
        var spent = 0;
        foreach (var q in questions.Take(MaxReadQuestions))
        {
            var options = structure.OptionsOf(q.Id);
            if (options.Count > MaxReadOptions) truncated = true;
            // The answer stays within the result cap whatever the texts are: past the budget, the agent asks by page.
            var cost = QuestionOverhead + Clipped(q.Question, AgentResultLimits.TitleLength) +
                       Clipped(q.ExplanationMarkdown, AgentResultLimits.TextLength) + Clipped(q.EntityFilterJson, 2 * AgentResultLimits.TitleLength) +
                       options.Take(MaxReadOptions).Sum(o => OptionOverhead + Clipped(o.Answer, AgentResultLimits.TitleLength) +
                                                             Clipped(AgentStructureText.Subject(o.RiskSubject), AgentResultLimits.TitleLength));
            if (mapped.Count > 0 && spent + cost > CharacterBudget)
            {
                truncated = true;
                break;
            }
            spent += cost;
            if (AgentStructureText.RootOf(q.EntityFilterJson) is { } root && structure.WithheldRoots.Contains(root))
                call.Withheld.Add(AgentWithheldKind.Classified);
            var qUsage = usage.Question(q.Id);
            AssessmentCondition.TryParse(q.ConditionJson, out var rule);
            mapped.Add((q.PageNumber, new AgentStructureQuestion(q.Id, q.Order, AgentReadMap.Title(q.Question),
                AgentReadMap.Text(q.ExplanationMarkdown), AssessmentAnswerTypeRules.WireName(q.AnswerType),
                AgentStructureText.Number(q.MinValue), AgentStructureText.Number(q.MaxValue),
                EntityFilter(q.EntityFilterJson, structure.WithheldRoots),
                rule is null ? null : new AgentStructureCondition(rule.QuestionId, rule.Operator, AgentReadMap.Title(rule.Value)),
                structure.Graph.ProblemOf(q.Id), q.ParentQuestionId, structure.Graph.DependentsOf(q.Id),
                new AgentStructureQuestionUsage(qUsage.Answers, qUsage.Runs, qUsage.SubmittedRuns, qUsage.EvidenceFiles,
                    qUsage.RiskLinks),
                options.Take(MaxReadOptions).Select(o =>
                {
                    var oUsage = usage.Option(o.Id);
                    return new AgentStructureOption(o.Id, AgentReadMap.Title(o.Answer), o.RiskScore,
                        AgentReadMap.Title(AgentStructureText.Subject(o.RiskSubject)), o.Order,
                        new AgentStructureOptionUsage(oUsage.Chosen, oUsage.Runs, oUsage.SubmittedRuns, oUsage.PendingRisks));
                }).ToList())));
        }
        return new AgentStructureResult(
            new AgentStructureAssessment(structure.Id, AgentReadMap.Title(structure.Assessment.Name), structure.Assessment.EntityId),
            structure.Version,
            new AgentStructureRuns(usage.Runs.Total, usage.Runs.Open, usage.Runs.Submitted, usage.Runs.Cancelled),
            mapped.GroupBy(m => m.Page).OrderBy(g => g.Key)
                .Select(g => new AgentStructurePage(g.Key, g.Select(m => m.Question).ToList())).ToList(),
            truncated);
    }

    /// <summary>The characters of item text one answer of the read tool may carry, well inside the result cap.</summary>
    private const int CharacterBudget = AgentResultLimits.MaxResultCharacters / 3;
    private const int QuestionOverhead = 600;
    private const int OptionOverhead = 200;

    private static int Clipped(string? value, int max) => Math.Min(value?.Length ?? 0, max + 60);

    private static AgentStructureEntityFilter? EntityFilter(string? json, IReadOnlySet<int> withheldRoots)
    {
        var filter = AssessmentEntityFilter.Parse(json, out _);
        if (filter is null) return null;
        var withheld = filter.RootEntityId is { } root && withheldRoots.Contains(root);
        return new AgentStructureEntityFilter(withheld ? null : filter.RootEntityId, withheld, filter.IncludeRoot,
            (filter.Types ?? new List<string>()).Select(t => AgentReadMap.Title(t) ?? "").ToList(), AgentReadMap.Title(filter.Filter));
    }

    // ---- shared by the edit tools ----------------------------------------------------------------------------------

    private static (string, JsonObject, bool) VersionArgument() =>
        (AgentEditArgs.VersionArgument, new JsonObject
        {
            ["type"] = "string", ["maxLength"] = AgentEditLimits.VersionLength,
            ["description"] = "The structure 'version' from get_assessment_structure (or from your last structure write). " +
                              "Any change to the assessment, a question or an option makes it stale: read again."
        }, true);

    private static (string, JsonObject, bool) AssessmentArgument() =>
        AgentSchema.Id("assessment_id", "The assessment id (from list_assessments).");

    /// <summary>A text argument stored as the user's own (the schema says so, as every edit tool's does).</summary>
    private static (string, JsonObject, bool) StoredText(string name, int max, string description, bool required = false) =>
        (name, new JsonObject
        {
            ["type"] = "string", ["maxLength"] = max,
            ["description"] = description + " " + AgentEditToolCatalog.StoredAsUserText
        }, required);

    /// <summary>Text that must be one line (a question, an option, a name): refused with a line break or a tab.</summary>
    private static string? OneLine(AgentEditArgs args, string name, int max, bool required = false)
    {
        var text = args.Text(name, max, required: required);
        if (text is not null && text.Any(c => c is '\n' or '\r' or '\t'))
            throw new AgentToolException(AgentToolErrors.Invalid, $"Argument '{name}' must be one line. Nothing was written.");
        return text;
    }

    /// <summary>The fresh snapshot of a step after the user's approval: a classification view of its own (S73 withheld).</summary>
    private static AgentClassificationScope FreshClassification(AgentToolCall call) => call.ClassificationAfterApproval();

    /// <summary>
    /// "#id": how an error names a question. Errors leave through the dispatcher without the untrusted-data envelope or the
    /// vault-reference redaction a read gets, so stored text (a question's, an option's) is never put in one; only the
    /// dialog rows may use <see cref="AgentStructureSnapshot.Describe"/>.
    /// </summary>
    private static string QuestionRef(int questionId) => "#" + questionId.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// A write that failed whose effect cannot be read back (S73): it may have landed in part, so the answer says the outcome
    /// is unknown, never a plain failure the agent would retry.
    /// </summary>
    private static AgentToolException OutcomeUnknown(string what, string done) =>
        new(AgentToolErrors.ServerError,
            $"NetRisk did not confirm the {what} and the structure could not be read back, so some may have {done}. Read " +
            "get_assessment_structure again before anything else, and tell the user.") { MayHaveLanded = true };

    private static AgentToolException RefusedByRule(string message) =>
        new(AgentToolErrors.RefusedByRule, message + " Nothing was written.");

    private static AgentToolException Stale() => AgentEditArgs.Stale(ReadToolName);

    private static AgentToolException ChangedSincePrepared() => AgentEditArgs.ChangedSincePrepared(ReadToolName);

    /// <summary>D10 at the write: a count the dialog showed grew while it was open.</summary>
    private static AgentToolException UsageGrew() =>
        new(AgentToolErrors.Stale,
            "Runs or answers that this change affects grew after the user was shown them (for example an answer given while " +
            "the dialog was open). Nothing was written. Read get_assessment_structure again and retry only if the change still applies.");

    /// <summary>The server's argument names, as the agent's (S73 Errors).</summary>
    private static string AgentArgument(string? parameter) => parameter switch
    {
        "answerType" => "answer_type",
        "minValue" or "maxValue" => "min_value",
        "entityFilterJson" => "entity_filter",
        "conditionJson" => "condition",
        "question" or "Question" => "text",
        _ => "request"
    };

    /// <summary>
    /// One structure request: the server's typed refusals as the agent's errors (an argument, a rule), never the server's
    /// own text; anything else as AgentToolErrors maps it (refused, not_found, server_error, server_unavailable).
    /// </summary>
    private static async Task<T> ServerAsync<T>(Func<Task<T>> request)
    {
        try
        {
            return await request();
        }
        catch (InvalidParameterException ex)
        {
            throw new AgentToolException(AgentToolErrors.Invalid,
                $"NetRisk's server did not accept argument '{AgentArgument(ex.ParameterName)}'. Nothing was written.");
        }
        catch (RuleBrokenException ex) when (ex.RuleName == AssessmentStructureRules.QuestionHasNoOptionsRule)
        {
            throw RefusedByRule("NetRisk's server refused options for a question that is not multiple_choice or dropdown.");
        }
        catch (RuleBrokenException)
        {
            throw RefusedByRule("NetRisk's server refused the write as conflicting with what it holds (a text the " +
                                "assessment or question already has, or a question or option that moved).");
        }
    }

    private static Task ServerAsync(Func<Task> request) => ServerAsync<bool>(async () =>
    {
        await request();
        return true;
    });

    /// <summary>The structure read after a write; any failure is "not read back" (null), never a failed call.</summary>
    private static async Task<AgentStructureSnapshot?> TryReadBackAsync(IAssessmentsService s, int assessmentId,
        AgentClassificationScope classification, CancellationToken ct)
    {
        try
        {
            return await AgentStructureSnapshot.ReadAsync(s, assessmentId, classification, edit: true, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// The prepare-time read every edit tool starts with: the structure (assessment visible, ids owned) and the agent's
    /// version compared with it, refused as stale before anything else is checked or the user is asked.
    /// </summary>
    private static async Task<AgentStructureSnapshot> PrepareReadAsync(AgentEditServices s, AgentToolCall call,
        int assessmentId, string version, CancellationToken ct)
    {
        var structure = await AgentStructureSnapshot.ReadAsync(s.Assessments, assessmentId, call.Classification, edit: true, ct);
        if (structure.Version != version) throw Stale();
        return structure;
    }

    /// <summary>
    /// The write-time read (review M63 #2, S73 D10): the structure again with a fresh classification view, the version the
    /// user approved, and — where the dialog showed counts — none of them grown. Throws, writing nothing, otherwise.
    /// </summary>
    private static async Task<(AgentStructureSnapshot Structure, AgentStructureUsage Usage, AgentClassificationScope Classification)>
        WriteReadAsync(AgentEditServices s, AgentToolCall call, int assessmentId, string version, int[]? shownRuns,
            Func<AgentStructureUsage, (int[] Shown, int[] Now)>? shownCounts, CancellationToken ct)
    {
        var classification = FreshClassification(call);
        var structure = await AgentStructureSnapshot.ReadAsync(s.Assessments, assessmentId, classification, edit: true, ct);
        if (structure.Version != version) throw ChangedSincePrepared();
        var usage = await AgentStructureUsage.ReadAsync(s.Assessments, assessmentId);
        if (shownRuns is not null && AgentStructureUsage.Grew(shownRuns, usage.RunCounts())) throw UsageGrew();
        if (shownCounts?.Invoke(usage) is { } counts && AgentStructureUsage.Grew(counts.Shown, counts.Now)) throw UsageGrew();
        return (structure, usage, classification);
    }

    /// <summary>S73 D2: the impact rows every dialog of an assessment that has runs starts with.</summary>
    private static List<AgentFieldChange> RunImpact(AgentStructureUsage usage)
    {
        var rows = new List<AgentFieldChange>();
        if (usage.Runs.Total > 0) rows.Add(new AgentFieldChange(ImpactPrefix + "runs", null, AgentStructureText.Runs(usage.Runs)));
        return rows;
    }

    /// <summary>The version read back after a write, or null when that read fails (TryVersion).</summary>
    private static async Task<string?> VersionAfterAsync(AgentEditServices s, AgentToolCall call, int assessmentId,
        CancellationToken ct) =>
        (await TryReadBackAsync(s.Assessments, assessmentId, FreshClassification(call), ct))?.Version;

    /// <summary>
    /// S73 Validation reuse: an entity filter checked by <c>AssessmentEntityFilter.Parse</c>, its root by the classification
    /// policy, then by the server's own preview in the author's scope. Returns the canonical JSON (null for no filter).
    /// </summary>
    private static async Task<string?> CheckEntityFilterAsync(AgentEditServices s, AgentClassificationScope classification,
        AssessmentEntityFilter filter, CancellationToken ct)
    {
        var json = filter.ToJson();
        if (json is null) return null;
        if (AssessmentEntityFilter.Parse(json, out _) is null)
            throw new AgentToolException(AgentToolErrors.Invalid, "Argument 'entity_filter' is not a valid entity filter. Nothing was written.");
        if (filter.RootEntityId is { } root) await classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(root), edit: true, ct);
        try
        {
            await s.Assessments.PreviewEntityFilterAsync(json);
        }
        catch (InvalidParameterException)
        {
            // The server's reason is not relayed: it is its own text (S55).
            throw new AgentToolException(AgentToolErrors.Invalid,
                "NetRisk's server did not accept this entity filter in the signed-in user's scope (a root outside it, an " +
                "unknown type or a filter field it does not allow). Nothing was written.");
        }
        return json;
    }

    /// <summary>An entity_filter argument as the model's filter (screened, its text bounded); null when absent.</summary>
    private static AssessmentEntityFilter? ReadEntityFilter(AgentEditArgs args)
    {
        var item = args.Object("entity_filter", EntityFilterSchema());
        if (item is null) return null;
        var types = item.Has("types") ? item.Strings("types", 0, AssessmentEntityFilter.MaxTypes, AssessmentEntityFilter.MaxTypeLength) : null;
        return new AssessmentEntityFilter
        {
            RootEntityId = item.OptionalId("root_entity_id"),
            IncludeRoot = item.Flag("include_root") ?? false,
            Types = types?.ToList(),
            Filter = item.Text("filter", AssessmentEntityFilter.MaxFilterLength, allowEmpty: true)
        };
    }

    private static JsonObject EntityFilterSchema() => AgentSchema.Object(
        AgentSchema.OptionalId("root_entity_id", "Only this entity's subtree (an entity id); absent for the whole map in scope."),
        AgentSchema.Flag("include_root", "Offer the root entity itself too (default false)."),
        ("types", new JsonObject
        {
            ["type"] = "array", ["maxItems"] = AssessmentEntityFilter.MaxTypes,
            ["items"] = new JsonObject { ["type"] = "string", ["maxLength"] = AssessmentEntityFilter.MaxTypeLength },
            ["description"] = "Only entities of these types (definition names, e.g. application)."
        }, false),
        AgentSchema.Text("filter", AssessmentEntityFilter.MaxFilterLength,
            "A filter over id, name, type, status, parent in the list screens' syntax, e.g. status==active."));

    /// <summary>The fields of a rule argument; <paramref name="withRef"/> adds question_ref (an earlier batch item).</summary>
    private static JsonObject ConditionSchema(bool withRef)
    {
        var properties = new List<(string, JsonObject, bool)>
        {
            AgentSchema.OptionalId("question_id", "The existing question whose answer shows this one (multiple_choice or dropdown).")
        };
        if (withRef)
            properties.Add(("question_ref", new JsonObject
            {
                ["type"] = "string", ["maxLength"] = RefLength, ["pattern"] = AgentEntityTools.IdentifierPattern,
                ["description"] = "Instead of question_id: the ref of an earlier item of this call."
            }, false));
        properties.Add(("operator", new JsonObject
        {
            ["type"] = "string", ["enum"] = new JsonArray(AssessmentConditionOperators.All.Select(o => (JsonNode?)o).ToArray()),
            ["description"] = "equals (one option's text), in (option texts separated by commas), gt / lt (a number), notempty (answered)."
        }, true));
        properties.Add(AgentSchema.Text("value", RuleValueLength,
            "The option text(s) or the number; required except for notempty, which takes none."));
        return AgentSchema.Object(properties.ToArray());
    }

    /// <summary>A rule argument, screened: an operator the builder offers, a value exactly when it takes one.</summary>
    private static (int? QuestionId, string? QuestionRef, string Operator, string? Value) ReadCondition(AgentEditArgs args, bool withRef)
    {
        var item = args.Object("condition", ConditionSchema(withRef))!;
        var questionId = item.OptionalId("question_id");
        var questionRef = withRef ? item.Identifier("question_ref", RefLength) : null;
        if ((questionId is null) == (questionRef is null))
            throw new AgentToolException(AgentToolErrors.Invalid,
                withRef ? "Argument 'condition' takes exactly one of question_id and question_ref. Nothing was written."
                        : "Argument 'condition' needs question_id. Nothing was written.");
        var op = item.Choice("operator", AssessmentConditionOperators.All)
                 ?? throw new AgentToolException(AgentToolErrors.Invalid, "Argument 'condition' needs an operator. Nothing was written.");
        var value = item.Text("value", RuleValueLength);
        if (value is not null && value.Any(c => c is '\n' or '\r' or '\t'))
            throw new AgentToolException(AgentToolErrors.Invalid, "The rule's value must be one line. Nothing was written.");
        if (op == AssessmentConditionOperators.NotEmpty && value is not null)
            throw new AgentToolException(AgentToolErrors.Invalid, "A notempty rule takes no value. Nothing was written.");
        if (op != AssessmentConditionOperators.NotEmpty && value is null)
            throw new AgentToolException(AgentToolErrors.Invalid, $"A {op} rule needs a value. Nothing was written.");
        return (questionId, questionRef, op, value);
    }

    /// <summary>A refusal of a rule the condition graph finds wrong (D7), naming why, before the user is asked.</summary>
    private static AgentToolException RuleProblem(string problem, string where = "") => RefusedByRule(where + (problem switch
    {
        AssessmentConditionProblems.Cycle => "The rule would close a cycle (a question shown only through itself), so it could never be shown.",
        AssessmentConditionProblems.MissingSource => "The rule names a question this assessment does not have.",
        AssessmentConditionProblems.SourceNotChoice =>
            "The rule names a question that is not multiple_choice or dropdown; only those can show or hide another (S71).",
        AssessmentConditionProblems.ValueMatchesNoOption => "The rule's value is not the text of an option of its source question.",
        AssessmentConditionProblems.ValueNotANumber => "A gt or lt rule needs a number as its value.",
        _ => "The rule cannot be read."
    }));

    /// <summary>The impact-row prefix and the other dialog row prefixes the builder's notice names (T554).</summary>
    public const string ImpactPrefix = "impact.";
    public const string AssessmentFieldPrefix = "assessment.";
    public const string QuestionFieldPrefix = "question_";
    public const string BatchItemFieldPrefix = "item_";
    public const string OptionFieldPrefix = "option_";
    public const string RuleFieldPrefix = "rule_of_question_";

    /// <summary>Every row prefix the structure tools write: the builder's highlight screen names each in its notice.</summary>
    public static IReadOnlyList<string> FieldPrefixes { get; } = new[]
    {
        ImpactPrefix, AssessmentFieldPrefix, QuestionFieldPrefix, BatchItemFieldPrefix, OptionFieldPrefix, RuleFieldPrefix
    };

    public const int RefLength = 40;
    public const int RuleValueLength = 1000;

    /// <summary><c>assessment_questions.question</c>, <c>assessments.name</c>; an option's text and subject (S73).</summary>
    public const int QuestionTextLength = 1000;
    public const int AssessmentNameLength = 200;
    public const int OptionTextLength = 200;
    public const int OptionSubjectLength = 300;
    public const int MaxOptionsPerQuestion = 20;
    public const int MaxBatchQuestions = 50;
    public const int MaxRiskScore = 10;

    /// <summary>Dialog lines (three <c>Localization*.resx</c>): what NetRisk does when each kind of structure change lands.</summary>
    public const string StructureSideEffectsKey = "AgentAssessmentStructureSideEffectsMSG";
    public const string AddSideEffectsKey = "AgentAssessmentStructureAddSideEffectsMSG";
    public const string DeleteQuestionSideEffectsKey = "AgentDeleteAssessmentQuestionSideEffectsMSG";
    public const string DeleteOptionSideEffectsKey = "AgentDeleteAssessmentOptionSideEffectsMSG";

    /// <summary>Boxes the user ticks before Approve arms (S73 D9, D11).</summary>
    public const string AckPermanentKey = "AgentAckDeleteAssessmentStructurePermanentMSG";
    public const string AckAnswersDeletedKey = "AgentAckDeleteAssessmentQuestionAnswersMSG";
    public const string AckAnswersUnlinkedKey = "AgentAckDeleteAssessmentOptionAnswersMSG";
    public const string AckTypeChangeKey = "AgentAckAssessmentQuestionTypeChangeMSG";
    public const string AckOptionTextKey = "AgentAckAssessmentOptionTextChangeMSG";

    /// <summary>Every dialog key the structure tools use (T554: each resolves in the three cultures).</summary>
    public static IReadOnlyList<string> DialogKeys { get; } = new[]
    {
        StructureSideEffectsKey, AddSideEffectsKey, DeleteQuestionSideEffectsKey, DeleteOptionSideEffectsKey,
        AckPermanentKey, AckAnswersDeletedKey, AckAnswersUnlinkedKey, AckTypeChangeKey, AckOptionTextKey
    };
}
