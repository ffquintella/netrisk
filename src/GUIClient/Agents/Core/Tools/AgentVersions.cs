using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using Model.ExploitationSignals;

namespace GUIClient.Agents.ReadTools;

/// <summary>
/// The version (<see cref="AgentItemVersion"/>) of each item an edit tool can change, computed the same way by the read
/// tool that hands it out and by the edit tool that checks it. Only fields the agent can read go in — never a withheld
/// entity property, a host's free-form properties or anything credential-like — so the digest reveals nothing.
/// </summary>
public static class AgentVersions
{
    /// <summary>
    /// M72 D3: one token for update_risk and the review tools. It also covers the plan, the closure, the status id, the
    /// mitigation, the review request, the classic score and the entity linked through <c>GET /Risks/{id}/Entity</c>, so
    /// any of those moved by anyone makes the others stale. Widening it made every older version stale once: by design.
    /// </summary>
    public static string Risk(Risk r, RiskScoring? scoring, int? entityId) =>
        AgentItemVersion.Of(new AgentItemRef(AgentItemKinds.Risk, r.Id),
            r.Subject, r.Status, r.Notes, r.Assessment, r.ScenarioCause, r.ScenarioVulnerability, r.ScenarioCentralEvent,
            r.ScenarioConsequences, r.LastUpdate, r.Owner, r.Manager, r.Category, r.Source, r.EntityId,
            r.IncidentResponsePlanId, r.CloseId, (int?)r.StatusId, r.MitigationId, r.ReviewRequested,
            scoring?.ScoringMethod, scoring?.ClassicLikelihood, scoring?.ClassicImpact, entityId);

    /// <summary>
    /// M72 D3: the risk's <c>techniques_version</c> — a digest of its (association id, technique id) pairs, in a fixed
    /// order whatever order the server lists them in. Tagged, so it never equals the risk's own <see cref="Risk"/> token.
    /// </summary>
    public static string RiskTechniques(int riskId, IEnumerable<AttackTechniqueDto> techniques) =>
        AgentItemVersion.Of(new AgentItemRef(AgentItemKinds.Risk, riskId), new object?[] { "techniques" }
            .Concat(techniques
                .OrderBy(t => t.Id).ThenBy(t => t.TechniqueId, StringComparer.Ordinal)
                .SelectMany(t => new object?[] { t.Id, t.TechniqueId }))
            .ToArray());

    /// <summary>
    /// M77: a mitigation's version — every field update_risk_mitigation shows or keeps and the record's own update stamp,
    /// tagged so it never equals a risk's token. The risk's own <see cref="Risk"/> covers only which mitigation it has.
    /// </summary>
    public static string Mitigation(Mitigation m) =>
        AgentItemVersion.Of(new AgentItemRef("mitigation", m.Id), m.RiskId, m.LastUpdate, m.SubmissionDate,
            m.PlanningStrategy, m.MitigationEffort, m.MitigationCost, m.MitigationOwner, m.CurrentSolution,
            m.SecurityRequirements, m.SecurityRecommendations, m.SubmittedBy, m.PlanningDate, m.MitigationPercent);

    /// <summary>
    /// T628: a mitigation task's version — every field the task's PUT carries or keeps, its status and its stamps, tagged
    /// so it never equals a mitigation's or a risk's token. <c>cancel_mitigation_task</c> takes it.
    /// </summary>
    public static string MitigationTask(MitigationTask t) =>
        AgentItemVersion.Of(new AgentItemRef("mitigation_task", t.Id), t.MitigationId, t.Title, t.Description, t.OwnerId,
            t.DueDate, (int)t.Status, t.CompletedAt, t.UpdatedAt, t.AcceptanceCriterion, t.CompletionEvidence);

    /// <summary>
    /// M77: a risk's <c>flags_version</c> — each flag's declared and derived halves with their stamps, in code order, and
    /// whether Gate A holds. Tagged, so it never equals the risk's own token or its techniques'.
    /// </summary>
    public static string RiskFlags(int riskId, Model.RiskFlags.RiskFlagsStateDto state) =>
        AgentItemVersion.Of(new AgentItemRef(AgentItemKinds.Risk, riskId), new object?[] { "flags", state.GateA?.Holds }
            .Concat((state.Flags ?? new List<Model.RiskFlags.RiskFlagStateDto>())
                .Append(state.NoLegitimateAcceptance)
                .Where(f => f is not null && Model.RiskFlags.RiskFlagCatalogue.IsDefined(f.Code))
                .OrderBy(f => (int)f.Code)
                .SelectMany(f => new object?[] { (int)f.Code, f.Declared, f.DeclaredAt, f.Derived, f.DerivedChangedAt }))
            .ToArray());

    /// <summary>
    /// M78 (T501): a response plan's version — its text, its approval, review, test and exercise state with their stamps and
    /// people, its status and its own update stamp. Not its tasks: each task has its own <see cref="ResponsePlanTask"/>.
    /// </summary>
    public static string ResponsePlan(IncidentResponsePlan p) =>
        AgentItemVersion.Of(new AgentItemRef(AgentItemKinds.ResponsePlan, p.Id), p.Name, p.Description, p.Notes, p.Status,
            p.HasBeenTested, p.HasBeenUpdated, p.HasBeenExercised, p.HasBeenReviewed, p.HasBeenApproved, p.LastTestDate,
            p.LastExerciseDate, p.LastReviewDate, p.ApprovalDate, p.ApprovedById, p.LastTestedById, p.LastExercisedById,
            p.LastReviewedById, p.LastUpdate, p.UpdatedById);

    /// <summary>
    /// M78 (T501): one task's version — every field update_response_plan_task shows or keeps, its assignee, status and
    /// override stamp, and the tasks it waits on in a fixed order. Tagged, so it never equals its plan's token.
    /// </summary>
    public static string ResponsePlanTask(IncidentResponsePlanTask t, IEnumerable<int> dependsOn) =>
        AgentItemVersion.Of(new AgentItemRef("response_plan_task", t.Id), new object?[]
            {
                t.PlanId, t.Name, t.Description, t.Notes, t.Status, t.ExecutionOrder, t.Priority, t.TaskType, t.IsOptional,
                t.IsParallel, t.IsSequential, t.EstimatedDuration, t.AssignedToId, t.SuccessCriteria, t.FailureCriteria,
                t.CompletionCriteria, t.VerificationCriteria, t.ConditionToProceed, t.ConditionToSkip, t.HasBeenTested,
                t.LastUpdate, t.UpdatedById, t.OverrideReason, t.OverriddenAt, "depends_on"
            }
            .Concat(dependsOn.Distinct().OrderBy(d => d).Select(d => (object?)d)).ToArray());

    /// <summary>
    /// A finding's version: every field a tool changes on it and its last detection (T636: update_finding_fields writes the
    /// whole row, so every field it may write is here). Not the import markers: each tool asks about those on its own.
    /// </summary>
    public static string Finding(Vulnerability v) => AgentItemVersion.Of(new AgentItemRef(AgentItemKinds.Finding, v.Id),
        v.Status, (int)v.LifecycleStatus, v.FixTeamId, v.AnalystId, v.Comments, v.Title, v.Severity, v.LastDetection,
        v.Description, v.Solution, v.Score, v.Technology, (int)v.SourceType, v.HostId, v.EntityId);

    public static string Incident(Incident i) => AgentItemVersion.Of(new AgentItemRef(AgentItemKinds.Incident, i.Id),
        i.LastUpdate, i.Status, i.Name, i.Description, i.Impact, i.Cause, i.Solution, i.Recommendations, i.Notes, i.Report,
        i.AssignedToId, (int)i.Kind);

    /// <summary>
    /// T662: an incident timeline entry's version — its text, author and moment, all of which get_incident returns. Tagged, so
    /// it never equals its incident's token.
    /// </summary>
    public static string TimelineEntry(Model.DTO.IncidentTimelineEntryDto e) =>
        AgentItemVersion.Of(new AgentItemRef(AgentItemKinds.IncidentTimelineEntry, e.Id), e.IncidentId, e.At, e.UserId, e.Text);

    /// <summary>T660: a process document's version — its process and file name, which is all list_entity_documents returns.</summary>
    public static string EntityDocument(Model.Entities.EntityDocument d) =>
        AgentItemVersion.Of(new AgentItemRef(AgentItemKinds.EntityDocument, d.Id), d.EntityId, d.Name);

    /// <summary>T661: an evidence file's version — its run and every field list_assessment_evidence returns of it.</summary>
    public static string AssessmentEvidence(int runId, Model.Assessments.AssessmentAnswerEvidence e) =>
        AgentItemVersion.Of(new AgentItemRef(AgentItemKinds.AssessmentEvidence, e.Id), runId, e.QuestionId, e.Name, e.Type,
            e.Size, e.Timestamp);

    public static string AssessmentRun(AssessmentRun r) =>
        AgentItemVersion.Of(new AgentItemRef(AgentItemKinds.AssessmentRun, r.Id), r.Status, r.Comments, r.AnalystId,
            r.ProgressPercentage, r.RunDate);

    /// <summary>
    /// M88 (S74 D7): one version for a run's answers — its status, then per current answer (by question) its decoded value,
    /// option, entity (a constant when redacted: never digested), comment and evidence count, then per legacy row its
    /// question and option. Tagged, so it never equals the run's own token; progress, comments and analyst are left out.
    /// </summary>
    public static string AssessmentRunAnswers(AssessmentRun run, IEnumerable<AssessmentRunAnswer> current,
        IEnumerable<AssessmentRunsAnswer> legacy, IReadOnlyDictionary<int, int>? evidenceByQuestion)
    {
        var parts = new List<object?> { "answers", run.Status, evidenceByQuestion is null ? "evidence_unread" : "evidence" };
        foreach (var a in current.OrderBy(a => a.AssessmentQuestionId).ThenBy(a => a.Id))
            parts.AddRange(new object?[]
            {
                "a", a.AssessmentQuestionId, Model.Assessments.AssessmentAnswerLink.DecodeText(a.AnswerContentJson),
                a.AssessmentAnswerId, a.EntityRedacted ? "redacted" : a.EntityId, a.Comment,
                evidenceByQuestion?.GetValueOrDefault(a.AssessmentQuestionId)
            });
        foreach (var l in legacy.OrderBy(l => l.Id)) parts.AddRange(new object?[] { "l", l.QuestionId, l.AnswerId });
        return AgentItemVersion.Of(new AgentItemRef(AgentItemKinds.AssessmentRun, run.Id), parts.ToArray());
    }

    /// <summary>
    /// M87 (S73 D5): one version for the whole structure of an assessment — its name and entity, every question's returned
    /// fields and every option's, by id. Usage is not in it (D6); nor are an option's submit_risk, scoring id and risk owner,
    /// which no tool returns. A filter root in <paramref name="withheldRoots"/> is digested as a constant, never its id.
    /// </summary>
    public static string AssessmentStructure(Assessment a, IEnumerable<AssessmentQuestion> questions,
        IReadOnlySet<int> withheldRoots)
    {
        var ordered = questions.OrderBy(q => q.Id).ToList();
        var parts = new List<object?> { "structure", a.Name, a.EntityId };
        foreach (var q in ordered)
        {
            parts.AddRange(new object?[]
            {
                "q", q.Id, q.Question, q.Order, q.PageNumber, q.ParentQuestionId, q.ConditionJson, q.ExplanationMarkdown,
                (int)q.AnswerType, q.MinValue, q.MaxValue
            });
            parts.AddRange(EntityFilterParts(q.EntityFilterJson, withheldRoots));
        }
        foreach (var o in ordered.SelectMany(q => (q.AssessmentAnswers ?? new List<AssessmentAnswer>()).Where(o => o.QuestionId == q.Id))
                     .OrderBy(o => o.Id))
            parts.AddRange(new object?[]
            {
                "o", o.Id, o.QuestionId, o.Answer, o.RiskScore,
                o.RiskSubject is { Length: > 0 } subject ? System.Text.Encoding.UTF8.GetString(subject) : "", o.Order
            });
        return AgentItemVersion.Of(new AgentItemRef(AgentItemKinds.Assessment, a.Id), parts.ToArray());
    }

    /// <summary>A question's entity filter as the read tool returns it; a withheld or unreadable root is a constant.</summary>
    private static object?[] EntityFilterParts(string? json, IReadOnlySet<int> withheldRoots)
    {
        if (string.IsNullOrWhiteSpace(json)) return new object?[] { "filter", null };
        var filter = Model.Assessments.AssessmentEntityFilter.Parse(json, out _);
        if (filter is null) return new object?[] { "filter", "unreadable" };
        object? root = filter.RootEntityId is { } id && withheldRoots.Contains(id) ? "withheld" : filter.RootEntityId;
        return new object?[]
        {
            "filter", root, filter.IncludeRoot, string.Join("\u001f", filter.Types ?? new List<string>()), filter.Filter
        };
    }

    /// <summary>The entity's own stamp, status and parent, and only the properties the data policy lets an agent see.</summary>
    public static string Entity(Entity e)
    {
        var visible = (e.EntitiesProperties ?? System.Array.Empty<EntitiesProperty>())
            .Where(p => AgentDataPolicy.Screen(p.Type, p.Value) is null)
            .OrderBy(p => p.Type, System.StringComparer.Ordinal).ThenBy(p => p.Value, System.StringComparer.Ordinal)
            .SelectMany(p => new object?[] { p.Type, p.Value });
        return AgentItemVersion.Of(new AgentItemRef(AgentItemKinds.Entity, e.Id),
            new object?[] { e.Updated, e.Status, e.Parent, e.DefinitionName }.Concat(visible).ToArray());
    }

    public static string Host(Host h) => AgentItemVersion.Of(new AgentItemRef(AgentItemKinds.Host, h.Id),
        h.HostName, h.Ip, h.Fqdn, h.Os, h.MacAddress, h.Status, h.TeamId, h.EntityId, h.Comment, h.LastVerificationDate);

    // ---- M101 (T641, S80): the records of the Risk Governance workspace's editable sections. Each token is tagged with its
    // own kind, so it never equals another item's, and covers what the section's write would change; M102–M106's write
    // tools check the same token. Lists of rows go in id order, whatever order the server returns them in.

    public static string RiskCorrelation(Model.TailRisk.RiskCorrelationDto c) =>
        AgentItemVersion.Of(new AgentItemRef("risk_correlation", c.Id), c.RiskAId, c.RiskBId, c.Coefficient, c.Rationale,
            c.UpdatedAt);

    public static string Kri(Model.Monitoring.KriDto k) =>
        AgentItemVersion.Of(new AgentItemRef("kri", k.Id), k.Name, k.Description, (int)k.Category, k.Source, k.Unit,
            (int)k.Direction, k.ToleranceThreshold, k.WarningThreshold, k.ToleranceRationale, k.MaxReadingAgeDays, k.OwnerId,
            k.EntityId, k.RetiredAt, k.UpdatedAt);

    public static string ReassessmentEvent(Model.Monitoring.ReassessmentEventDto e) =>
        AgentItemVersion.Of(new AgentItemRef("reassessment_event", e.Id), new object?[]
            {
                (int)e.TriggerType, e.Title, e.Description, e.OccurredAt, e.IncidentId, e.KriId, e.KriReadingId
            }
            .Concat((e.Triggers ?? new()).OrderBy(t => t.Id).SelectMany(t => new object?[] { t.Id, t.RiskId }))
            .ToArray());

    public static string RiskArchive(Model.DecisionCycle.RiskArchiveDto a) =>
        AgentItemVersion.Of(new AgentItemRef("risk_archive", a.Id), new object?[]
            {
                a.RiskId, (int)a.Status, (int)a.State, a.Justification, a.ArchivedAt, a.NextReviewDueAt, a.LastReviewedAt,
                a.ReopenedAt
            }
            .Concat((a.Conditions ?? new()).SelectMany(c => new object?[] { (int)c.TriggerType, c.Description }))
            .ToArray());

    /// <summary>An incident's backtest: the assessment <c>assess_incident_backtest</c> records (keyed by the incident).</summary>
    public static string IncidentBacktest(Model.DecisionCycle.BacktestIncidentDto b) =>
        AgentItemVersion.Of(new AgentItemRef("incident_backtest", b.IncidentId), (int)b.Outcome, b.AssessedAt, b.AssessedById,
            b.Note);

    public static string Committee(Model.DecisionCycle.RiskCommitteeDto c) =>
        AgentItemVersion.Of(new AgentItemRef("risk_committee", c.Id), new object?[]
            {
                c.Name, c.Mandate, c.EntityId, c.RequiredApprovals, c.RetiredAt, c.UpdatedAt
            }
            .Concat((c.Members ?? new()).Select(m => m.UserId).OrderBy(id => id).Cast<object?>())
            .ToArray());

    /// <summary>A third party: its own fields and stamps, and its links, subprocessors and data locations by id.</summary>
    public static string ThirdParty(Model.ThirdParties.ThirdPartyDto t) =>
        AgentItemVersion.Of(new AgentItemRef("third_party", t.Id), new object?[]
            {
                t.Name, t.LegalName, t.Country, t.Description, t.Website, t.EntityId, t.OwnerId, (int)t.Status, t.IsCloudProvider,
                t.IsIdentityProvider, t.ProcessesPersonalData, t.SubprocessorsDeclaredAt, t.ContractReference, t.ContractStart,
                t.ContractEnd, t.SlaAvailabilityPercent, t.ContractedRtoMinutes, t.ContractedRpoMinutes, t.VulnerabilityFixDays,
                t.RightToAudit, t.AuditClauseReference, t.ExitPlan, t.ExitPlanReviewedAt, t.ExitPlanTestedAt, t.DataPortability,
                t.TerminatedAt, t.UpdatedAt
            }
            .Concat((t.Links ?? new()).OrderBy(l => l.EntityId).ThenBy(l => (int)l.Kind)
                .SelectMany(l => new object?[] { l.EntityId, (int)l.Kind }))
            .Concat((t.Subprocessors ?? new()).Select(p => p.Id).OrderBy(id => id).Cast<object?>())
            .Concat((t.DataLocations ?? new()).Select(d => d.Id).OrderBy(id => id).Cast<object?>())
            .ToArray());

    /// <summary>A data-catalogue record, keyed by its entity: what M105's save tool (T652) writes.</summary>
    public static string DataCatalogueRecord(Model.DataCatalogue.DataRecordDto r) =>
        AgentItemVersion.Of(new AgentItemRef("data_catalogue_record", r.EntityId), new object?[]
            {
                r.Catalogued, (int?)r.PersonalData, r.InvolvesMinors, r.LargeVolume, r.StrategicResearch, r.DataSubjects,
                r.DataCategories, r.RetentionPeriodMonths, r.RetentionTrigger, r.RetentionBasis, r.RetentionRequirement?.Id,
                r.RetentionReviewDueAt, r.RetentionReviewedAt, r.InternationalTransfer, (int?)r.TransferMechanism, r.Notes,
                r.UpdatedAt
            }
            .Concat((r.Purposes ?? new()).Select(p => p.Id).OrderBy(id => id).Cast<object?>())
            .Concat((r.Locations ?? new()).Select(l => l.Id).OrderBy(id => id).Cast<object?>())
            .ToArray());

    public static string LegalRequirement(Model.DataCatalogue.LegalRequirementDto r) =>
        AgentItemVersion.Of(new AgentItemRef("legal_requirement", r.Id), r.Code, r.Title, (int)r.Kind, r.Description,
            r.Reference, r.ThirdPartyId, r.UpdatedAt);

    public static string Dpia(Model.DataCatalogue.DpiaDto d) =>
        AgentItemVersion.Of(new AgentItemRef("dpia", d.Id), new object?[]
            {
                d.Title, (int)d.Status, d.Summary, d.DocumentReference, (int?)d.ResidualRisk, d.PerformedAt, d.NextReviewDueAt,
                d.ApprovedAt, d.RetiredAt, d.UpdatedAt
            }
            .Concat((d.Links ?? new()).OrderBy(l => l.EntityId).ThenBy(l => (int)l.Kind)
                .SelectMany(l => new object?[] { l.EntityId, (int)l.Kind }))
            .ToArray());

    public static string AiModel(Model.AiGovernance.AiModelDto m) =>
        AgentItemVersion.Of(new AgentItemRef("ai_model", m.Id), new object?[]
            {
                m.Name, m.Purpose, (int)m.Kind, (int)m.Source, m.ThirdPartyId, m.Version, (int)m.Status, (int?)m.RiskTier,
                (int?)m.HumanOversight, m.OwnerId, m.EntityId, m.MaxEvaluationAgeDays, m.DataDeclaredAt, m.Notes, m.RetiredAt,
                m.UpdatedAt
            }
            .Concat((m.Data ?? new()).Select(d => d.Id).OrderBy(id => id).Cast<object?>())
            .ToArray());
}

/// <summary>
/// The two reads beyond the risk row that its version covers (M72 D3), made the same way by <c>get_risk</c> and by every
/// risk edit tool so both compute the same token.
/// </summary>
public static class AgentRiskReads
{
    /// <summary>The risk's score; null when it has none (404). Any other failure fails the caller.</summary>
    public static async Task<RiskScoring?> ScoringAsync(IRisksService risks, int riskId)
    {
        try
        {
            return await risks.GetRiskScoringAsync(riskId);
        }
        catch (Exception ex) when (AgentToolErrors.From(ex).Status == AgentToolErrors.NotFound)
        {
            return null;
        }
    }

    /// <summary>The entity associated through <c>GET /Risks/{id}/Entity</c>; null when none (404).</summary>
    public static Task<int?> EntityIdAsync(IRisksService risks, int riskId) =>
        Task.Run(() => risks.GetEntityIdFromRisk(riskId));

    /// <summary>The risk's version as <c>get_risk</c> hands it out, read fresh.</summary>
    public static async Task<string> VersionAsync(IRisksService risks, Risk risk) =>
        AgentVersions.Risk(risk, await ScoringAsync(risks, risk.Id), await EntityIdAsync(risks, risk.Id));

    /// <summary>M72: the closure of a closed risk (<c>GET /Risks/{id}/Closure</c>); null when it has none (404).</summary>
    public static async Task<Closure?> ClosureAsync(IRisksService risks, int riskId)
    {
        try
        {
            return await Task.Run(() => risks.GetRiskClosure(riskId));
        }
        catch (Exception ex) when (AgentToolErrors.From(ex).Status == AgentToolErrors.NotFound)
        {
            return null;
        }
    }

    /// <summary>M72 D8: at most this many people in one answer of <c>list_risk_assignees</c>; narrow with a name.</summary>
    public const int AssigneeCap = 50;

    /// <summary>M72 D8: the longest name search <c>list_risk_assignees</c> takes.</summary>
    public const int AssigneeQueryLength = 64;

    /// <summary>
    /// M72 D8: the people a risk's owner or manager may be — <c>GET /Users/Listings</c>, the list the GUI's risk screen
    /// fills its pickers from — asked of the API every time: <c>UsersRestService</c> otherwise answers from a list it keeps
    /// for the whole process, which another session may have filled.
    /// </summary>
    public static async Task<List<Model.DTO.UserListing>> AssigneesAsync(IUsersService users) =>
        await users.GetAllAsync(ignoreCache: true) ?? throw AgentToolErrors.NoAnswerError();
}
