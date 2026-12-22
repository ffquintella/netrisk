using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using DAL.Entities;
using GUIClient.Agents.ReadTools;
using DAL.Enums;
using Model.Assessments;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// M87 (T552): update_assessment, create_assessment_questions, update_assessment_question and arrange_assessment_questions.
/// Each reads the structure fresh, refuses a stale version, checks S71's rules, the condition graph (D7) and ownership
/// before the user is asked, shows the run impact (D2), and checks the version and the counts again at the write (D10).
/// </summary>
public static partial class AgentAssessmentStructureTools
{
    /// <summary>Every write takes the assessment claim and refuses the third line (D1, AgentWritePermissions.Assessment).</summary>
    private static AgentToolPermission WritePermission => AgentWritePermissions.Assessment;

    private static readonly string[] WireNames =
        AssessmentAnswerTypeRules.All.Select(AssessmentAnswerTypeRules.WireName).ToArray();

    /// <summary>The eight edit tools (S73 D8), in the order the spec lists them.</summary>
    public static IEnumerable<IAgentTool> Edits(AgentEditServices s)
    {
        yield return UpdateAssessment(s);
        yield return CreateQuestions(s);
        yield return UpdateQuestion(s);
        yield return ArrangeQuestions(s);
        yield return DeleteQuestion(s);
        yield return AddOptions(s);
        yield return UpdateOption(s);
        yield return DeleteOption(s);
    }

    private static AgentItemRef Item(int assessmentId) => new(AgentItemKinds.Assessment, assessmentId);

    private static AgentEditPlan Unchanged(AgentStructureSnapshot structure) =>
        new(Item(structure.Id), structure.Label, Array.Empty<AgentFieldChange>(), "updated",
            _ => throw new InvalidOperationException("Nothing to write."), structure.Version);

    private static AgentToolException NothingToChange() =>
        new(AgentToolErrors.Invalid, "No field to change was given. Nothing was written.");

    private static bool SameText(string? a, string? b) =>
        string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

    // ---- update_assessment ------------------------------------------------------------------------------------------

    private static IAgentTool UpdateAssessment(AgentEditServices s) => new AgentEditTool("update_assessment",
        "Rename one assessment (questionnaire): its name only. Its entity, questions and runs are not changed; " +
        "create_assessment and delete_assessment create and delete a whole one, and copying or importing one stays with " +
        "the user. The user approves every rename on screen, with the runs the assessment has.",
        WritePermission,
        AgentSchema.Object(AssessmentArgument(), VersionArgument(),
            StoredText("name", AssessmentNameLength, "The new name, one line; no other assessment you can see may have it.", required: true)),
        async (call, args, ct) =>
        {
            var id = args.Id("assessment_id");
            var version = args.Version();
            var name = OneLine(args, "name", AssessmentNameLength, required: true)!;
            var structure = await PrepareReadAsync(s, call, id, version, ct);
            if (string.Equals(structure.Assessment.Name, name, StringComparison.Ordinal)) return Unchanged(structure);
            await EnsureNameFreeAsync(s, id, name);
            var usage = await AgentStructureUsage.ReadAsync(s.Assessments, id);

            var changes = new List<AgentFieldChange>
            {
                new(AssessmentFieldPrefix + "name", AgentStructureText.Line(structure.Assessment.Name), name)
            };
            changes.AddRange(RunImpact(usage));
            var shownRuns = usage.RunCounts();
            return new AgentEditPlan(Item(id), structure.Label, changes, "updated", async cancellation =>
            {
                var (fresh, _, _) = await WriteReadAsync(s, call, id, version, shownRuns, null, cancellation);
                await EnsureNameFreeAsync(s, id, name);
                // PUT /Assessments/{id} adapts the body onto the row: the fresh entity and creation date, the new name.
                await ServerAsync(() => s.Assessments.SaveAssessmentAsync(new Assessment
                {
                    Id = id, Name = name, Created = fresh.Assessment.Created, EntityId = fresh.Assessment.EntityId
                }));
                return await VersionAfterAsync(s, call, id, cancellation);
            }, version) { SideEffectsKey = StructureSideEffectsKey };
        }, alwaysConfirms: true);

    /// <summary>S73: a name another assessment the user can see has (trimmed, case aside) is refused — stricter than the screen.</summary>
    private static async Task EnsureNameFreeAsync(AgentEditServices s, int assessmentId, string name)
    {
        var all = await s.Assessments.GetAssessmentsAsync() ?? throw AgentToolErrors.NoAnswerError();
        if (all.Any(a => a.Id != assessmentId && SameText(a.Name, name)))
            throw RefusedByRule("Another assessment already has this name.");
    }

    // ---- create_assessment_questions --------------------------------------------------------------------------------

    private static JsonObject OptionSchema() => AgentSchema.Object(
        StoredText("text", OptionTextLength, "The option's text, one line; unique within its question, case aside.", required: true),
        AgentSchema.Int("risk_score", 0, MaxRiskScore, "The risk score of choosing it, 0 to 10 (default 0)."),
        StoredText("risk_subject", OptionSubjectLength, "The subject of the risk choosing it suggests, one line."));

    private static (string, JsonObject, bool) OptionsArgument(string description) => ("options", new JsonObject
    {
        ["type"] = "array", ["minItems"] = 1, ["maxItems"] = MaxOptionsPerQuestion, ["description"] = description,
        ["items"] = OptionSchema()
    }, false);

    private static (string, JsonObject, bool) AnswerTypeArgument(string description) => ("answer_type", new JsonObject
    {
        ["type"] = "string", ["enum"] = new JsonArray(WireNames.Select(w => (JsonNode?)w).ToArray()), ["description"] = description
    }, false);

    private static (string, JsonObject, bool)[] QuestionItemProperties() => new[]
    {
        ("ref", new JsonObject
        {
            ["type"] = "string", ["maxLength"] = RefLength, ["pattern"] = AgentEntityTools.IdentifierPattern,
            ["description"] = "Your own name for this item, so a later item's condition can name it as question_ref."
        }, false),
        StoredText("text", QuestionTextLength, "The question, one line.", required: true),
        AgentSchema.Int("page_number", 1, MaxPageNumber,
            "The page; absent for the last page. A new page must be the next one (no gaps). It goes to the end of its page."),
        StoredText("explanation", AgentEditLimits.TextLength, "An explanation shown under the question (markdown)."),
        AnswerTypeArgument("The answer type; absent for multiple_choice."),
        StoredText("min_value", NumberLength, "For a number question only: the lowest answer, an invariant number like 0 or 2.5."),
        StoredText("max_value", NumberLength, "For a number question only: the highest answer."),
        ("entity_filter", EntityFilterSchema(), false),
        OptionsArgument("For a multiple_choice or dropdown question only: its options, in order."),
        ("condition", ConditionSchema(withRef: true), false)
    };

    /// <summary>One batch item as the agent sent it, screened; nothing is looked up yet.</summary>
    private sealed record RequestedQuestion(int Index, string? Ref, string Text, int? Page, string? Explanation,
        AssessmentAnswerType Type, decimal? Min, decimal? Max, AssessmentEntityFilter? Filter,
        IReadOnlyList<RequestedOption> Options,
        (int? QuestionId, string? QuestionRef, string Operator, string? Value)? Condition);

    private sealed record RequestedOption(string Text, int Score, string Subject);

    private static IReadOnlyList<RequestedOption> ReadOptions(AgentEditArgs args, string name)
    {
        var options = args.Objects(name, 1, MaxOptionsPerQuestion, OptionSchema()).Select((o, i) =>
        {
            try
            {
                return new RequestedOption(OneLine(o, "text", OptionTextLength, required: true)!,
                    o.OptionalInt("risk_score", 0, MaxRiskScore) ?? 0, OneLine(o, "risk_subject", OptionSubjectLength) ?? "");
            }
            catch (AgentToolException ex)
            {
                throw new AgentToolException(ex.Status, $"Option {i + 1}: {ex.Message}");
            }
        }).ToList();
        if (options.Select(o => o.Text.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != options.Count)
            throw new AgentToolException(AgentToolErrors.Invalid,
                "Two options have the same text, case aside (the show/hide rules compare them so). Nothing was written.");
        return options;
    }

    /// <summary>A number bound as the agent sent it: "" clears (null), otherwise S71 D4's invariant form, or refused.</summary>
    private static (bool Given, decimal? Value) ReadBound(AgentEditArgs args, string name)
    {
        var text = args.Text(name, NumberLength, allowEmpty: true);
        if (text is null) return (false, null);
        if (text.Length == 0) return (true, null);
        if (!AssessmentAnswerValue.TryParseNumber(text, out var value))
            throw new AgentToolException(AgentToolErrors.Invalid,
                $"Argument '{name}' must be an invariant number like 0, -3 or 2.5. Nothing was written.");
        return (true, value);
    }

    private static AssessmentAnswerType ReadType(AgentEditArgs args)
    {
        var wire = args.Choice("answer_type", WireNames);
        AssessmentAnswerTypeRules.TryParseWireName(wire, out var type);
        return type;
    }

    private static RequestedQuestion ReadQuestionItem(AgentEditArgs a, int index)
    {
        try
        {
            var type = ReadType(a);
            var (minGiven, min) = ReadBound(a, "min_value");
            var (maxGiven, max) = ReadBound(a, "max_value");
            if ((minGiven || maxGiven) && type != AssessmentAnswerType.Number)
                throw new AgentToolException(AgentToolErrors.Invalid, "A number range is only for a number question. Nothing was written.");
            if (!AssessmentAnswerValue.IsValidRange(min, max))
                throw new AgentToolException(AgentToolErrors.Invalid,
                    "The number range is not valid: the minimum may not exceed the maximum. Nothing was written.");
            var filter = ReadEntityFilter(a);
            if (filter is not null && type != AssessmentAnswerType.Entity)
                throw new AgentToolException(AgentToolErrors.Invalid, "An entity filter is only for an entity question. Nothing was written.");
            var options = a.Has("options") ? ReadOptions(a, "options") : Array.Empty<RequestedOption>();
            if (options.Count > 0 && !AssessmentAnswerTypeRules.HasOptions(type))
                throw new AgentToolException(AgentToolErrors.RefusedByRule,
                    "Options are only for a multiple_choice or dropdown question (S71). Nothing was written.");
            return new RequestedQuestion(index, a.Identifier("ref", RefLength), OneLine(a, "text", QuestionTextLength, required: true)!,
                a.OptionalInt("page_number", 1, MaxPageNumber), a.Text("explanation", AgentEditLimits.TextLength), type, min, max,
                filter, options, a.Has("condition") ? ReadCondition(a, withRef: true) : null);
        }
        catch (AgentToolException ex)
        {
            throw new AgentToolException(ex.Status, $"Item {index + 1}: {ex.Message}");
        }
    }

    /// <summary>One batch item checked against the structure, ready to write (or already there).</summary>
    private sealed record PlannedQuestion(RequestedQuestion Request, int? ExistingId, int Page, int Order, string? FilterJson,
        AssessmentCondition? Rule, int? RuleRefIndex, int GraphId);

    private static IAgentTool CreateQuestions(AgentEditServices s) => new AgentEditTool("create_assessment_questions",
        $"Add 1 to {MaxBatchQuestions} questions to an existing assessment in one approval, in order: each with its text, " +
        "page, explanation, answer type, number range, entity filter, options and show/hide rule (naming an existing " +
        "question, or an earlier item of this call by its ref). Each new question goes to the end of its page; change " +
        "positions afterwards with arrange_assessment_questions. Every item is checked before anything is written; an " +
        "item whose text an existing question already has (case aside) is skipped as already_exists, so the same call " +
        "can be sent again safely. The user approves the whole batch on screen, with the open runs that will show the new " +
        "questions unanswered. If NetRisk refuses one write midway the call stops: the answer lists each item by position.",
        WritePermission,
        AgentSchema.Object(AssessmentArgument(), VersionArgument(), ("questions", new JsonObject
        {
            ["type"] = "array", ["minItems"] = 1, ["maxItems"] = MaxBatchQuestions,
            ["description"] = "The new questions, a rule's source before the question it shows.",
            ["items"] = AgentSchema.Object(QuestionItemProperties())
        }, true)),
        async (call, args, ct) =>
        {
            var id = args.Id("assessment_id");
            var version = args.Version();
            var items = args.Objects("questions", 1, MaxBatchQuestions, AgentSchema.Object(QuestionItemProperties()))
                .Select(ReadQuestionItem).ToList();
            var structure = await PrepareReadAsync(s, call, id, version, ct);
            var planned = await PlanQuestionsAsync(s, call.Classification, structure, items, ct);
            var usage = await AgentStructureUsage.ReadAsync(s.Assessments, id);
            return await QuestionBatchPlanAsync(s, call, structure, usage, planned, version, ct);
        }, createsItems: true, resultType: typeof(AgentStructureBatchResult));

    /// <summary>
    /// Checks every item before anything is written (S73): no two items alike, refs to earlier items only, pages without
    /// gaps, filters the policy and the server accept, and every rule sound in the condition graph with the new questions.
    /// </summary>
    private static async Task<IReadOnlyList<PlannedQuestion>> PlanQuestionsAsync(AgentEditServices s,
        AgentClassificationScope classification, AgentStructureSnapshot structure, IReadOnlyList<RequestedQuestion> items,
        CancellationToken ct)
    {
        var planned = new List<PlannedQuestion>(items.Count);
        var refs = new Dictionary<string, int>(StringComparer.Ordinal);
        var nodes = structure.Questions.Select(q => new AssessmentConditionNode(q.Id, q.AnswerType, q.ConditionJson,
            structure.OptionsOf(q.Id).Select(o => o.Answer).ToList())).ToList();
        var maxPage = structure.Questions.Count == 0 ? 0 : structure.LastPage;
        var nextOrder = structure.Questions.GroupBy(q => q.PageNumber).ToDictionary(g => g.Key, g => g.Max(q => q.Order) + 1);
        if (items.Select(i => i.Text.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != items.Count)
            throw new AgentToolException(AgentToolErrors.Invalid, "Two items have the same text, case aside. Nothing was written.");

        foreach (var item in items)
        {
            AgentToolException Problem(string status, string message) => new(status, $"Item {item.Index + 1}: {message} Nothing was written.");
            if (item.Ref is { } own && refs.ContainsKey(own)) throw Problem(AgentToolErrors.Invalid, "Another item already uses this ref.");
            var graphId = -(item.Index + 1);
            var existing = structure.Questions.Where(q => SameText(q.Question, item.Text)).OrderBy(q => q.Id).FirstOrDefault();
            if (existing is not null)
            {
                // M79 D12-c idempotence: the existing question is reported, its options and rule are not touched.
                if (item.Ref is { } existingRef) refs[existingRef] = planned.Count;
                planned.Add(new PlannedQuestion(item, existing.Id, existing.PageNumber, existing.Order, null, null, null, existing.Id));
                continue;
            }

            var page = item.Page ?? Math.Max(maxPage, 1);
            if (page > maxPage + 1)
                throw Problem(AgentToolErrors.RefusedByRule, $"Page {page} would leave an empty page: the next new page is {maxPage + 1}.");
            maxPage = Math.Max(maxPage, page);
            var order = nextOrder.GetValueOrDefault(page);
            nextOrder[page] = order + 1;

            string? filterJson = null;
            if (item.Filter is not null)
            {
                try
                {
                    filterJson = await CheckEntityFilterAsync(s, classification, item.Filter, ct);
                }
                catch (AgentToolException ex)
                {
                    throw new AgentToolException(ex.Status, $"Item {item.Index + 1}: {ex.Message}");
                }
            }

            AssessmentCondition? rule = null;
            int? refIndex = null;
            if (item.Condition is { } c)
            {
                int sourceId;
                if (c.QuestionRef is { } questionRef)
                {
                    if (!refs.TryGetValue(questionRef, out var at))
                        throw Problem(AgentToolErrors.Invalid, "question_ref names no earlier item of this call.");
                    refIndex = planned[at].ExistingId is null ? at : null;
                    sourceId = planned[at].GraphId;
                }
                else sourceId = c.QuestionId!.Value;
                rule = new AssessmentCondition(sourceId, c.Operator, c.Value);
                var graph = new AssessmentConditionGraph(nodes.Append(new AssessmentConditionNode(graphId, item.Type, null,
                    item.Options.Select(o => o.Text).ToList())));
                if (graph.Check(graphId, rule) is { } problem) throw RuleProblem(problem, $"Item {item.Index + 1}: ");
            }

            nodes.Add(new AssessmentConditionNode(graphId, item.Type, rule?.ToJson(), item.Options.Select(o => o.Text).ToList()));
            if (item.Ref is { } newRef) refs[newRef] = planned.Count;
            planned.Add(new PlannedQuestion(item, null, page, order, filterJson, rule, refIndex, graphId));
        }
        return planned;
    }

    private static async Task<AgentEditPlan> QuestionBatchPlanAsync(AgentEditServices s, AgentToolCall call,
        AgentStructureSnapshot structure, AgentStructureUsage usage, IReadOnlyList<PlannedQuestion> planned, string version,
        CancellationToken ct)
    {
        var id = structure.Id;
        var toCreate = planned.Where(p => p.ExistingId is null).ToList();
        if (toCreate.Count == 0)
        {
            var unchanged = AgentEditPlan.NewItems(AgentItemKinds.Assessment, structure.Label, Array.Empty<AgentFieldChange>(),
                (_, _) => throw new InvalidOperationException("Nothing to create."), itemId: id);
            unchanged.ReportResult(new AgentStructureBatchResult("unchanged", id, structure.Version, planned.Count, 0, planned.Count,
                planned.Select(p => new AgentStructureBatchItem(p.Request.Index + 1, p.Request.Ref, "already_exists", p.ExistingId)).ToList(),
                Message: "Every item already exists; nothing was written."));
            return unchanged;
        }

        var entities = planned.Any(p => p.Request.Filter?.RootEntityId is not null)
            ? await call.Classification.ReadEntitiesAsync(s.Entities, ct)
            : null;
        var changes = new List<AgentFieldChange>();
        foreach (var p in planned)
        {
            var prefix = BatchItemFieldPrefix + (p.Request.Index + 1).ToString(CultureInfo.InvariantCulture) + ".";
            if (p.ExistingId is { } existing)
            {
                changes.Add(new AgentFieldChange(prefix + "already_exists", null,
                    "skipped: question #" + AgentStructureText.Count(existing) + " already has this text"));
                continue;
            }
            changes.AddRange(QuestionRows(prefix, structure, planned, p, entities));
        }
        changes.AddRange(RunImpact(usage));
        if (usage.Runs.Open > 0)
            changes.Add(new AgentFieldChange(ImpactPrefix + "open_runs_unanswered", null,
                AgentStructureText.Count(usage.Runs.Open) + " open run(s) will show the new questions unanswered"));

        var shownRuns = usage.RunCounts();
        var label = $"{toCreate.Count} new question(s) in “{structure.Label}”, {planned.Count - toCreate.Count} already existing";
        return AgentEditPlan.NewItems(AgentItemKinds.Assessment, label, changes, async (plan, cancellation) =>
        {
            var (fresh, _, classification) = await WriteReadAsync(s, call, id, version, shownRuns, null, cancellation);
            // Classified while the dialog was open: every filter root again, with a fresh view.
            foreach (var root in toCreate.Select(p => p.Request.Filter?.RootEntityId).OfType<int>().Distinct())
                await classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(root), edit: true, cancellation);
            var result = await WriteQuestionsAsync(s, call, fresh, planned, cancellation);
            var createdPositions = result.Items.Where(i => i.Status.StartsWith("created", StringComparison.Ordinal))
                .Select(i => BatchItemFieldPrefix + i.Index.ToString(CultureInfo.InvariantCulture) + ".").ToList();
            var touched = changes.Select(c => c.Field)
                .Where(f => f.StartsWith(ImpactPrefix, StringComparison.Ordinal) || createdPositions.Any(f.StartsWith)).ToList();
            var ids = string.Join(",", result.Items.Where(i => i.Status.StartsWith("created", StringComparison.Ordinal))
                .Select(i => i.QuestionId?.ToString(CultureInfo.InvariantCulture)));
            plan.ReportResult(result, new[] { Item(id) },
                $"assessment #{id}: {result.Created} question(s) created ({ids}), {result.AlreadyExisting} already existing" +
                (result.FailedStatus is { } stopped ? $", stopped ({stopped})" : ""), touched);
        }, AddSideEffectsKey, itemId: id);
    }

    /// <summary>The dialog rows of one new question: one value per row, each one clean line but the explanation.</summary>
    private static IEnumerable<AgentFieldChange> QuestionRows(string prefix, AgentStructureSnapshot structure,
        IReadOnlyList<PlannedQuestion> planned, PlannedQuestion p, IReadOnlyList<Entity>? entities)
    {
        var r = p.Request;
        yield return new AgentFieldChange(prefix + "text", null, r.Text);
        yield return new AgentFieldChange(prefix + "page", null,
            "page " + AgentStructureText.Count(p.Page) + ", at the end (position " + AgentStructureText.Count(p.Order) + ")");
        yield return new AgentFieldChange(prefix + "answer_type", null, AssessmentAnswerTypeRules.WireName(r.Type));
        if (!string.IsNullOrEmpty(r.Explanation)) yield return new AgentFieldChange(prefix + "explanation", null, r.Explanation);
        if (r.Type == AssessmentAnswerType.Number)
            yield return new AgentFieldChange(prefix + "range", null, Range(r.Min, r.Max));
        if (r.Type == AssessmentAnswerType.Entity)
            yield return new AgentFieldChange(prefix + "entity_filter", null,
                AgentStructureText.Filter(p.FilterJson, structure.WithheldRoots, entities));
        for (var k = 0; k < r.Options.Count; k++)
            yield return new AgentFieldChange(prefix + "option_" + (k + 1).ToString(CultureInfo.InvariantCulture), null,
                AgentStructureText.Option(r.Options[k].Text, r.Options[k].Score, r.Options[k].Subject));
        if (p.Rule is { } rule)
        {
            var source = rule.QuestionId < 0
                ? "item " + AgentStructureText.Count(-rule.QuestionId) + " of this call “" +
                  AgentStructureText.Line(planned.First(x => x.GraphId == rule.QuestionId).Request.Text) + "”"
                : structure.Describe(rule.QuestionId);
            yield return new AgentFieldChange(prefix + "rule", null, AgentStructureText.Rule(structure, rule, source));
        }
    }

    private static string Range(decimal? min, decimal? max) =>
        (AgentStructureText.Number(min) ?? "no minimum") + " to " + (AgentStructureText.Number(max) ?? "no maximum");

    /// <summary>
    /// Writes a checked batch in order — each question, then its options in one call — stopping at the first refusal. Not
    /// atomic and nothing is undone (an undo would be a deletion nobody approved); what landed is read back, never assumed.
    /// </summary>
    private static async Task<AgentStructureBatchResult> WriteQuestionsAsync(AgentEditServices s, AgentToolCall call,
        AgentStructureSnapshot before, IReadOnlyList<PlannedQuestion> planned, CancellationToken ct)
    {
        var id = before.Id;
        var ids = new int?[planned.Count];
        var statuses = Enumerable.Repeat("not_attempted", planned.Count).ToArray();
        var created = 0;
        string? failedStatus = null;
        for (var i = 0; i < planned.Count; i++)
        {
            var p = planned[i];
            if (p.ExistingId is { } existing)
            {
                (ids[i], statuses[i]) = (existing, "already_exists");
                continue;
            }
            var rule = p.Rule is { } r && r.QuestionId < 0 ? r with { QuestionId = ids[-r.QuestionId - 1]!.Value } : p.Rule;
            var question = new AssessmentQuestion
            {
                AssessmentId = id, Question = p.Request.Text, PageNumber = p.Page, Order = p.Order,
                ExplanationMarkdown = string.IsNullOrEmpty(p.Request.Explanation) ? null : p.Request.Explanation,
                AnswerType = p.Request.Type, MinValue = p.Request.Min, MaxValue = p.Request.Max, EntityFilterJson = p.FilterJson,
                ConditionJson = rule?.ToJson()
            };
            try
            {
                var stored = await ServerAsync(() => s.Assessments.AddQuestionAsync(id, question));
                (ids[i], statuses[i]) = (stored.Id, "created");
                created++;
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
            {
                // Whether it landed is decided by what the read-back shows, never by the exception's type.
                var after = await TryReadBackAsync(s.Assessments, id, FreshClassification(call), ct);
                var landed = after?.Questions.FirstOrDefault(q => !before.ById.ContainsKey(q.Id) && SameText(q.Question, p.Request.Text));
                if (landed is null && created == 0) throw;
                failedStatus = AgentToolErrors.From(ex).Status;
                if (landed is null) statuses[i] = "failed";
                else
                {
                    (ids[i], statuses[i]) = (landed.Id, p.Request.Options.Count > 0 ? "created_without_options" : "created");
                    created++;
                }
                break;
            }
            if (p.Request.Options.Count == 0) continue;
            try
            {
                var questionId = ids[i]!.Value;
                await ServerAsync(() => s.Assessments.AddOptionsAsync(id, questionId,
                    p.Request.Options.Select((o, k) => new AssessmentAnswer
                    {
                        AssessmentId = id, QuestionId = questionId, Answer = o.Text, RiskScore = o.Score,
                        RiskSubject = Encoding.UTF8.GetBytes(o.Subject), Order = k
                    }).ToList()));
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
            {
                statuses[i] = "created_without_options";
                failedStatus = AgentToolErrors.From(ex).Status;
                break;
            }
        }

        var version = (await TryReadBackAsync(s.Assessments, id, FreshClassification(call), ct))?.Version;
        var items = planned.Select((p, i) => new AgentStructureBatchItem(p.Request.Index + 1, p.Request.Ref, statuses[i],
            statuses[i] is "failed" or "not_attempted" ? null : ids[i])).ToList();
        return new AgentStructureBatchResult(failedStatus is null ? "created" : "created_partially", id, version, planned.Count,
            created, planned.Count(p => p.ExistingId is not null), items, failedStatus,
            failedStatus is null ? null
                : "NetRisk refused one write, so the call stopped there. The items marked created exist and are not undone " +
                  "(created_without_options: the question exists, its options may not all); read get_assessment_structure, " +
                  "then send the rest again: what exists is skipped as already_exists.");
    }

    // ---- update_assessment_question ---------------------------------------------------------------------------------

    private static IAgentTool UpdateQuestion(AgentEditServices s) => new AgentEditTool("update_assessment_question",
        "Change one question of an assessment: its text, explanation, answer type, number range, entity filter or " +
        "show/hide rule. Its page and position are changed with arrange_assessment_questions, its options with the option " +
        "tools. A type change away from multiple_choice or dropdown is refused while the question has options or another " +
        "question's rule names it. The user approves every change on screen, with the answers and runs the question has.",
        WritePermission,
        AgentSchema.Object(AssessmentArgument(), AgentSchema.Id("question_id", "The question, from get_assessment_structure."),
            VersionArgument(),
            StoredText("text", QuestionTextLength, "The new question, one line."),
            StoredText("explanation", AgentEditLimits.TextLength, "The new explanation (markdown); \"\" clears it."),
            AnswerTypeArgument("The new answer type."),
            StoredText("min_value", NumberLength, "For a number question: the lowest answer, an invariant number; \"\" clears it."),
            StoredText("max_value", NumberLength, "For a number question: the highest answer; \"\" clears it."),
            ("entity_filter", EntityFilterSchema(), false),
            AgentSchema.Flag("clear_entity_filter", "True to remove the entity filter."),
            ("condition", ConditionSchema(withRef: false), false),
            AgentSchema.Flag("clear_condition", "True to remove the show/hide rule (the question is then always shown).")),
        async (call, args, ct) =>
        {
            var id = args.Id("assessment_id");
            var questionId = args.Id("question_id");
            var version = args.Version();
            var text = OneLine(args, "text", QuestionTextLength);
            var explanation = args.Text("explanation", AgentEditLimits.TextLength, allowEmpty: true);
            var typeGiven = args.Has("answer_type");
            var newTypeArg = ReadType(args);
            var (minGiven, min) = ReadBound(args, "min_value");
            var (maxGiven, max) = ReadBound(args, "max_value");
            var filter = ReadEntityFilter(args);
            var clearFilter = args.Flag("clear_entity_filter");
            (int? QuestionId, string? QuestionRef, string Operator, string? Value)? condition =
                args.Has("condition") ? ReadCondition(args, withRef: false) : null;
            var clearCondition = args.Flag("clear_condition");
            if (clearFilter == false || clearCondition == false)
                throw new AgentToolException(AgentToolErrors.Invalid, "A clear_ argument takes true, or is left out. Nothing was written.");
            if (filter is not null && clearFilter == true || condition is not null && clearCondition == true)
                throw new AgentToolException(AgentToolErrors.Invalid, "Give a value or clear it, not both. Nothing was written.");
            if (text is null && explanation is null && !typeGiven && !minGiven && !maxGiven && filter is null && clearFilter is null
                && condition is null && clearCondition is null) throw NothingToChange();

            var structure = await PrepareReadAsync(s, call, id, version, ct);
            var question = structure.Question(questionId);
            var type = typeGiven ? newTypeArg : question.AnswerType;

            if (type != question.AnswerType)
            {
                // D7: a type change away from a choice is refused while it has options (delete each with its own impact).
                if (!AssessmentAnswerTypeRules.HasOptions(type) && structure.OptionsOf(questionId).Count > 0)
                    throw RefusedByRule("This question still has options: delete them first with delete_assessment_option, " +
                                        "each with its own impact, then change its type.");
                // S71 D6 mirrored (EnsureNoConditionNames): a question another's rule names stays a choice.
                if (!AssessmentAnswerTypeRules.CanControlCondition(type) && structure.Graph.DependentsOf(questionId) is { Count: > 0 } dependents)
                    throw RefusedByRule("Question(s) " + string.Join(", ", dependents.Select(QuestionRef)) +
                                        " are shown or hidden by this one: change or clear their rules first.");
            }
            if ((minGiven || maxGiven) && type != AssessmentAnswerType.Number)
                throw new AgentToolException(AgentToolErrors.Invalid, "A number range is only for a number question. Nothing was written.");
            var keepRange = type == AssessmentAnswerType.Number && question.AnswerType == AssessmentAnswerType.Number;
            var newMin = minGiven ? min : keepRange ? question.MinValue : null;
            var newMax = maxGiven ? max : keepRange ? question.MaxValue : null;
            if (!AssessmentAnswerValue.IsValidRange(newMin, newMax))
                throw new AgentToolException(AgentToolErrors.Invalid,
                    "The number range is not valid: the minimum may not exceed the maximum. Nothing was written.");
            if (filter is not null && type != AssessmentAnswerType.Entity)
                throw new AgentToolException(AgentToolErrors.Invalid, "An entity filter is only for an entity question. Nothing was written.");
            var newFilter = filter is not null ? await CheckEntityFilterAsync(s, call.Classification, filter, ct)
                : clearFilter == true || type != AssessmentAnswerType.Entity ? null : question.EntityFilterJson;

            var newRule = condition is { } c ? new AssessmentCondition(c.QuestionId!.Value, c.Operator, c.Value) : null;
            if (newRule is not null && structure.Graph.Check(questionId, newRule) is { } problem) throw RuleProblem(problem);
            var newConditionJson = newRule is not null ? newRule.ToJson() : clearCondition == true ? null : question.ConditionJson;
            if (text is not null && structure.Questions.Any(q => q.Id != questionId && SameText(q.Question, text)))
                throw RefusedByRule("Another question of this assessment already has this text.");

            var sent = CopyQuestion(question);
            if (text is not null) sent.Question = text;
            if (explanation is not null) sent.ExplanationMarkdown = explanation.Length == 0 ? null : explanation;
            (sent.AnswerType, sent.MinValue, sent.MaxValue, sent.EntityFilterJson, sent.ConditionJson) =
                (type, newMin, newMax, newFilter, newConditionJson);

            var entities = AgentStructureText.RootOf(newFilter) is not null || AgentStructureText.RootOf(question.EntityFilterJson) is not null
                ? await call.Classification.ReadEntitiesAsync(s.Entities, ct)
                : null;
            var changes = QuestionDiff(structure, question, sent, entities);
            if (changes.Count == 0) return Unchanged(structure);

            var usage = await AgentStructureUsage.ReadAsync(s.Assessments, id);
            var questionUsage = usage.Question(questionId);
            changes.AddRange(RunImpact(usage));
            if (questionUsage.Answers > 0)
                changes.Add(new AgentFieldChange(ImpactPrefix + "question_answers", null,
                    $"{AgentStructureText.Count(questionUsage.Answers)} answer(s) in {AgentStructureText.Count(questionUsage.Runs)} " +
                    $"run(s), {AgentStructureText.Count(questionUsage.SubmittedRuns)} submitted"));
            var typeChanges = type != question.AnswerType;
            if (typeChanges && questionUsage.Answers > 0)
                changes.Add(new AgentFieldChange(ImpactPrefix + "stored_answers", null,
                    "the answers already given stay as they were given under the old type"));

            var shownRuns = usage.RunCounts();
            var shownQuestion = AgentStructureUsage.Counts(questionUsage);
            return new AgentEditPlan(Item(id), structure.Label, changes, "updated", async cancellation =>
            {
                var (fresh, _, classification) = await WriteReadAsync(s, call, id, version, shownRuns,
                    u => (shownQuestion, AgentStructureUsage.Counts(u.Question(questionId))), cancellation);
                if (filter?.RootEntityId is { } root)
                    await classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(root), edit: true, cancellation);
                // S71 D15: the PUT writes every authored field — the question read now, with only the named fields changed.
                var write = CopyQuestion(fresh.Question(questionId));
                if (text is not null) write.Question = text;
                if (explanation is not null) write.ExplanationMarkdown = explanation.Length == 0 ? null : explanation;
                (write.AnswerType, write.MinValue, write.MaxValue, write.EntityFilterJson, write.ConditionJson) =
                    (type, newMin, newMax, newFilter, newConditionJson);
                await ServerAsync(() => s.Assessments.SaveQuestionAsync(id, write));
                return await VersionAfterAsync(s, call, id, cancellation);
            }, version)
            {
                SideEffectsKey = StructureSideEffectsKey,
                AcknowledgementKeys = typeChanges && questionUsage.Answers > 0 ? new[] { AckTypeChangeKey } : Array.Empty<string>()
            };
        }, alwaysConfirms: true);

    private static AssessmentQuestion CopyQuestion(AssessmentQuestion q) => new()
    {
        Id = q.Id, AssessmentId = q.AssessmentId, Question = q.Question, Order = q.Order, PageNumber = q.PageNumber,
        ParentQuestionId = q.ParentQuestionId, ConditionJson = q.ConditionJson, ExplanationMarkdown = q.ExplanationMarkdown,
        AnswerType = q.AnswerType, MinValue = q.MinValue, MaxValue = q.MaxValue, EntityFilterJson = q.EntityFilterJson
    };

    /// <summary>The rows of a question's change: <c>question_&lt;id&gt;.&lt;field&gt;</c> and its rule, before and after.</summary>
    private static List<AgentFieldChange> QuestionDiff(AgentStructureSnapshot structure, AssessmentQuestion before,
        AssessmentQuestion after, IReadOnlyList<Entity>? entities)
    {
        var prefix = QuestionFieldPrefix + before.Id.ToString(CultureInfo.InvariantCulture) + ".";
        var rows = new List<AgentFieldChange>();
        void Row(string field, string? was, string? now)
        {
            if (!string.Equals(was ?? "", now ?? "", StringComparison.Ordinal)) rows.Add(new AgentFieldChange(prefix + field, was, now));
        }
        Row("text", AgentStructureText.Line(before.Question), AgentStructureText.Line(after.Question));
        Row("explanation", before.ExplanationMarkdown, after.ExplanationMarkdown);
        Row("answer_type", AssessmentAnswerTypeRules.WireName(before.AnswerType), AssessmentAnswerTypeRules.WireName(after.AnswerType));
        if (before.MinValue != after.MinValue || before.MaxValue != after.MaxValue)
            rows.Add(new AgentFieldChange(prefix + "range",
                before.AnswerType == AssessmentAnswerType.Number ? Range(before.MinValue, before.MaxValue) : null,
                after.AnswerType == AssessmentAnswerType.Number ? Range(after.MinValue, after.MaxValue) : null));
        if (!string.Equals(before.EntityFilterJson ?? "", after.EntityFilterJson ?? "", StringComparison.Ordinal))
            rows.Add(new AgentFieldChange(prefix + "entity_filter",
                AgentStructureText.Filter(before.EntityFilterJson, structure.WithheldRoots, entities),
                AgentStructureText.Filter(after.EntityFilterJson, structure.WithheldRoots, entities)));
        if (!string.Equals(before.ConditionJson ?? "", after.ConditionJson ?? "", StringComparison.Ordinal))
        {
            AssessmentCondition.TryParse(before.ConditionJson, out var was);
            AssessmentCondition.TryParse(after.ConditionJson, out var now);
            rows.Add(new AgentFieldChange(RuleFieldPrefix + before.Id.ToString(CultureInfo.InvariantCulture),
                string.IsNullOrEmpty(before.ConditionJson) ? null : was is null ? "(unreadable)" : AgentStructureText.Rule(structure, was),
                AgentStructureText.Rule(structure, now)));
        }
        return rows;
    }

    // ---- arrange_assessment_questions -------------------------------------------------------------------------------

    private static JsonObject PageSchema() => AgentSchema.Object(
        AgentSchema.Int("page_number", 1, MaxPageNumber, "The page.") with { Item3 = true },
        ("question_ids", new JsonObject
        {
            ["type"] = "array", ["minItems"] = 1, ["maxItems"] = MaxArrangedQuestions,
            ["items"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1 },
            ["description"] = "The questions this page holds, in order (position = index)."
        }, true));

    private static IAgentTool ArrangeQuestions(AgentEditServices s) => new AgentEditTool("arrange_assessment_questions",
        "Put questions of an assessment on pages and in order: each listed question ends on its page at its position. Every " +
        "page named must list all its current questions (somewhere in the call), and pages stay numbered 1..n without an " +
        "empty page between two. Nothing else of a question changes. The user approves the moves on screen; open runs " +
        "resume by page number.",
        WritePermission,
        AgentSchema.Object(AssessmentArgument(), VersionArgument(), ("pages", new JsonObject
        {
            ["type"] = "array", ["minItems"] = 1, ["maxItems"] = MaxArrangedPages,
            ["description"] = $"The pages to arrange, at most {MaxArrangedQuestions} question ids in all.",
            ["items"] = PageSchema()
        }, true)),
        async (call, args, ct) =>
        {
            var id = args.Id("assessment_id");
            var version = args.Version();
            var pages = args.Objects("pages", 1, MaxArrangedPages, PageSchema()).Select((p, i) =>
            {
                var page = p.OptionalInt("page_number", 1, MaxPageNumber)
                           ?? throw new AgentToolException(AgentToolErrors.Invalid, $"Page item {i + 1} needs page_number. Nothing was written.");
                var ids = p.IdList("question_ids", MaxArrangedQuestions)
                          ?? throw new AgentToolException(AgentToolErrors.Invalid, $"Page item {i + 1} needs question_ids. Nothing was written.");
                return (Page: page, Ids: ids);
            }).ToList();
            if (pages.Select(p => p.Page).Distinct().Count() != pages.Count)
                throw new AgentToolException(AgentToolErrors.Invalid, "A page is listed twice. Nothing was written.");
            var listed = pages.SelectMany(p => p.Ids).ToList();
            if (listed.Count > MaxArrangedQuestions)
                throw new AgentToolException(AgentToolErrors.Invalid, $"At most {MaxArrangedQuestions} question ids in all. Nothing was written.");
            if (listed.Distinct().Count() != listed.Count)
                throw new AgentToolException(AgentToolErrors.Invalid, "A question is listed twice. Nothing was written.");

            var structure = await PrepareReadAsync(s, call, id, version, ct);
            foreach (var questionId in listed) structure.Question(questionId);
            var named = pages.Select(p => p.Page).ToHashSet();
            var listedSet = listed.ToHashSet();
            if (structure.Questions.FirstOrDefault(q => named.Contains(q.PageNumber) && !listedSet.Contains(q.Id)) is { } left)
                throw RefusedByRule($"Page {left.PageNumber}'s question {QuestionRef(left.Id)} is not listed: a page " +
                                    "named in the call must list every question it holds now.");
            var target = structure.Questions.ToDictionary(q => q.Id, q => (Page: q.PageNumber, Order: q.Order));
            foreach (var (page, ids) in pages)
                for (var k = 0; k < ids.Count; k++) target[ids[k]] = (page, k);
            var resulting = target.Values.Select(t => t.Page).Distinct().OrderBy(p => p).ToList();
            if (resulting.Count > 0 && resulting.Last() != resulting.Count)
                throw RefusedByRule("The result would leave an empty page between two pages: pages stay numbered 1.." +
                                    AgentStructureText.Count(resulting.Count) + ".");

            var moves = structure.Questions.Where(q => target[q.Id] != (q.PageNumber, q.Order)).Select(q => q.Id).ToList();
            if (moves.Count == 0) return Unchanged(structure);
            var usage = await AgentStructureUsage.ReadAsync(s.Assessments, id);
            var changes = moves.Select(m => new AgentFieldChange(
                QuestionFieldPrefix + m.ToString(CultureInfo.InvariantCulture) + ".position",
                Position(structure.ById[m].PageNumber, structure.ById[m].Order) + ": " + AgentStructureText.Line(structure.ById[m].Question),
                Position(target[m].Page, target[m].Order))).ToList();
            changes.AddRange(RunImpact(usage));
            if (usage.Runs.Open > 0)
                changes.Add(new AgentFieldChange(ImpactPrefix + "open_runs", null,
                    AgentStructureText.Count(usage.Runs.Open) + " open run(s) resume by page number and may meet other questions there"));
            // A note, not a refusal: a question whose rule source ends on a later page is answered before its source.
            foreach (var q in structure.Questions)
                if (structure.Graph.RuleOf(q.Id) is { } rule && target.TryGetValue(rule.QuestionId, out var source)
                    && source.Page > target[q.Id].Page)
                    changes.Add(new AgentFieldChange(ImpactPrefix + "rule_source_later_" + q.Id.ToString(CultureInfo.InvariantCulture), null,
                        structure.Describe(q.Id) + " is shown only by " + structure.Describe(rule.QuestionId) + ", which ends on a later page"));

            var shownRuns = usage.RunCounts();
            AgentEditPlan? plan = null;
            plan = new AgentEditPlan(Item(id), structure.Label, changes, "updated", async cancellation =>
            {
                var (fresh, _, _) = await WriteReadAsync(s, call, id, version, shownRuns, null, cancellation);
                for (var i = 0; i < moves.Count; i++)
                {
                    var write = CopyQuestion(fresh.Question(moves[i]));
                    (write.PageNumber, write.Order) = target[moves[i]];
                    try
                    {
                        await ServerAsync(() => s.Assessments.SaveQuestionAsync(id, write));
                    }
                    catch (Exception) when (!cancellation.IsCancellationRequested)
                    {
                        // Decided by the read-back, not the exception: name exactly the questions not where they should be.
                        // The moves before this one are known to have landed, so only a failure on the first move can be clean.
                        var after = await TryReadBackAsync(s.Assessments, id, FreshClassification(call), cancellation);
                        IEnumerable<int> notMoved;
                        if (after is null)
                        {
                            if (i == 0) throw OutcomeUnknown("moves", "been moved");
                            notMoved = moves.Skip(i);
                        }
                        else
                        {
                            notMoved = moves.Where(m => !after.ById.TryGetValue(m, out var q) || (q.PageNumber, q.Order) != target[m]).ToList();
                            if (i == 0 && notMoved.Count() == moves.Count) throw;
                        }
                        plan!.ReportNotWritten(notMoved.Select(m => QuestionFieldPrefix + m.ToString(CultureInfo.InvariantCulture) + ".position"));
                        return after?.Version;
                    }
                }
                return await VersionAfterAsync(s, call, id, cancellation);
            }, version) { SideEffectsKey = StructureSideEffectsKey };
            return plan;
        }, alwaysConfirms: true);

    private static string Position(int page, int order) =>
        "page " + AgentStructureText.Count(page) + ", position " + AgentStructureText.Count(order);

    public const int MaxArrangedPages = 20;
    public const int MaxArrangedQuestions = 200;

    /// <summary>The longest number bound a tool takes as text (decimal(18,6) written out with a sign).</summary>
    public const int NumberLength = 40;
}
