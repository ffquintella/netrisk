using System;
using System.Collections.Generic;
using System.Linq;
using DAL.Entities;
using GUIClient.Agents.EditTools;
using Model;
using Model.Assessments;
using Model.DTO;
using Model.Entities;

namespace GUIClient.Agents.ReadTools;

/// <summary>
/// The hand-written mappings from ClientServices answers to the result DTOs. Every string goes through
/// <see cref="Title"/> or <see cref="Text"/>; entity properties go through <see cref="AgentDataPolicy.Screen"/>.
/// </summary>
public static class AgentReadMap
{
    public static string? Title(string? value) => AgentResultLimits.Clip(value, AgentResultLimits.TitleLength);

    public static string? Text(string? value) => AgentResultLimits.Clip(value, AgentResultLimits.TextLength);

    private static string Required(string? value) => Title(value) ?? "";

    public static AgentRiskSummary RiskSummary(Risk r) => new(r.Id, Required(r.Subject), Required(r.Status),
        Title(r.ReferenceId), Title(r.CategoryNavigation?.Name), r.Owner, Title(r.OwnerUser?.Name), r.SubmissionDate,
        r.LastUpdate, r.EntityId, r.ReviewRequested);

    /// <param name="entityId">The entity associated through <c>GET /Risks/{id}/Entity</c>: part of the version only.</param>
    /// <param name="closure">M72: the closed risk's closure, already mapped; null while open.</param>
    /// <param name="mitigationPercent">M72: the progress of the risk's mitigation; null when it has none.</param>
    public static AgentRiskDetail RiskDetail(Risk r, RiskScoring? s, int? entityId, AgentRiskClosure? closure = null,
        int? mitigationPercent = null) => new(r.Id, Required(r.Subject), Required(r.Status),
        Title(r.ReferenceId), Title(r.ControlNumber), Title(r.CategoryNavigation?.Name), Title(r.SourceNavigation?.Name),
        r.Owner, Title(r.OwnerUser?.Name), r.Manager, Title(r.ManagerUser?.Name), r.SubmissionDate, r.LastUpdate,
        Text(r.Assessment), Text(r.Notes), Text(r.ScenarioCause), Text(r.ScenarioVulnerability),
        Text(r.ScenarioCentralEvent), Text(r.ScenarioConsequences), r.EntityId, r.MitigationId, r.IncidentResponsePlanId,
        r.ReviewRequested, Text(r.ReviewRequestedReason),
        s is null ? null : new AgentRiskScore(s.ScoringMethod, s.CalculatedRisk, s.ClassicLikelihood, s.ClassicImpact,
            s.ResidualRisk, s.ContributingScore), AgentVersions.Risk(r, s, entityId), r.CloseId, closure, mitigationPercent);

    public static AgentRiskMitigation Mitigation(Mitigation m) => new(m.Id, m.RiskId, m.SubmissionDate, m.LastUpdate,
        Title(m.PlanningStrategyNavigation?.Name), Title(m.MitigationEffortNavigation?.Name),
        Title(m.MitigationCostNavigation?.Name), m.MitigationOwner, Title(m.MitigationOwnerNavigation?.Name),
        Text(m.CurrentSolution), Text(m.SecurityRequirements), Text(m.SecurityRecommendations), m.PlanningDate,
        m.MitigationPercent, AgentVersions.Mitigation(m));

    /// <summary>T628: a mitigation task by id, its title clipped, never its description, criterion or evidence text.</summary>
    public static AgentMitigationTask MitigationTask(MitigationTask t) => new(t.Id, t.MitigationId, Required(t.Title),
        EditTools.AgentMitigationTaskTools.StatusName(t.Status), t.DueDate, t.OwnerId,
        !string.IsNullOrWhiteSpace(t.CompletionEvidence), AgentVersions.MitigationTask(t));

    public static AgentRiskReview Review(MgmtReview r) => new(r.Id, r.SubmissionDate, Title(r.ReviewNavigation?.Name),
        r.Reviewer, Title(r.ReviewerNavigation?.Name), Title(r.NextStepNavigation?.Name), r.NextReview, Text(r.Comments));

    public static string? StatusName(int status) =>
        Enum.IsDefined(typeof(IntStatus), status) ? ((IntStatus)status).ToString() : null;

    public static AgentFindingSummary FindingSummary(Vulnerability v) => new(v.Id, Required(v.Title), Title(v.Severity),
        v.Score, v.Status, StatusName(v.Status), v.FirstDetection, v.LastDetection, v.DetectionCount, v.HostId, v.EntityId,
        v.FixTeamId, Title(v.Technology), Title(v.Cves), v.AssessmentRunId);

    public static AgentFindingDetail FindingDetail(Vulnerability v) => new(v.Id, Required(v.Title), Title(v.Severity),
        v.Score, v.Status, StatusName(v.Status), v.FirstDetection, v.LastDetection, v.DetectionCount, v.HostId,
        v.HostServiceId, v.EntityId, v.FixTeamId, v.AnalystId, Title(v.Technology), Title(v.Cves), Text(v.Description),
        Text(v.Solution), Text(v.Details), Text(v.Comments), Title(v.ImportSource), v.AssessmentRunId, v.Cvss3BaseScore,
        Title(v.Cvss3Vector),
        v.CvssBaseScore, v.ExploitAvaliable, v.PatchPublicationDate, v.VulnerabilityPublicationDate,
        AgentEditNames.Lifecycle(v.LifecycleStatus), AgentVersions.Finding(v),
        AgentCappedList<int>.Of((v.Risks ?? Array.Empty<Risk>()).Select(r => r.Id).Distinct().OrderBy(id => id), id => id),
        SourceType: AgentSchema.ChoiceName(v.SourceType));

    public static AgentFindingLifecycleEntry LifecycleEntry(FindingStatusHistory h) => new(h.ChangedAt,
        h.FromStatus?.ToString(), h.ToStatus.ToString(), h.Source.ToString(), h.UserId, Text(h.Justification),
        h.DuplicateOfId);

    public static string IncidentCode(Incident i) => $"{i.Year}-{i.Sequence}";

    public static AgentIncidentSummary IncidentSummary(Incident i) => new(i.Id, IncidentCode(i), Required(i.Name),
        Title(i.Category), i.Kind.ToString(), i.Status, i.ReportDate, i.StartDate, i.LastUpdate, i.AssignedToId,
        i.ImpactedEntityId);

    /// <param name="recorded">T662: the timeline entries people recorded; null when they could not be read.</param>
    public static AgentIncidentDetail IncidentDetail(Incident i, IReadOnlyList<int> planIds,
        IReadOnlyList<IncidentTimelineEntryDto>? recorded, int? userId, int timelinePage, int perPage) =>
        new(i.Id, IncidentCode(i), Required(i.Name), Title(i.Category), i.Kind.ToString(), i.Status, i.ReportDate,
            i.StartDate, i.CreationDate, i.LastUpdate, i.Duration, i.AssignedToId, i.EntityId, i.ImpactedEntityId,
            i.ReportEntityId, Title(i.ReportedBy), Text(i.Description), Text(i.Report), Text(i.Impact), Text(i.Cause),
            Text(i.Solution), Text(i.Recommendations), Text(i.Notes), planIds.Take(AgentResultLimits.MaxNestedItems).ToList(),
            AgentPage<AgentTimelineEntry>.Of(IncidentTimeline(i, recorded, userId), timelinePage, perPage, e => e),
            AgentVersions.Incident(i), TotalTimelineEntries: recorded?.Count);

    /// <summary>The incident's dated events and the entries recorded on it, oldest first.</summary>
    private static List<AgentTimelineEntry> IncidentTimeline(Incident i, IReadOnlyList<IncidentTimelineEntryDto>? recorded,
        int? userId)
    {
        var entries = new List<AgentTimelineEntry>
        {
            new(i.CreationDate, "created", i.CreatedById, null),
            new(i.ReportDate, "reported", i.ReportedById, null)
        };
        if (i.StartDate is { } start) entries.Add(new AgentTimelineEntry(start, "started", null, null));
        if (i.LastUpdate != default) entries.Add(new AgentTimelineEntry(i.LastUpdate, "updated", i.UpdatedById, null));
        entries.AddRange((recorded ?? Array.Empty<IncidentTimelineEntryDto>())
            .Select(e => new AgentTimelineEntry(e.At, "action", e.UserId, Text(e.Text), e.Id, AgentVersions.TimelineEntry(e),
                e.UserId is { } author && author == userId)));
        return entries.OrderBy(e => e.At).ToList();
    }

    public static AgentResponsePlanSummary PlanSummary(IncidentResponsePlan p) => new(p.Id, Required(p.Name), p.Status,
        p.CreationDate, p.LastUpdate, p.HasBeenTested, p.HasBeenApproved, p.LastTestDate, p.ApprovalDate);

    public static AgentResponsePlanDetail PlanDetail(IncidentResponsePlan p,
        IEnumerable<IncidentResponsePlanExecution>? runs, int taskPage, int executionPage, int perPage) =>
        new(p.Id, Required(p.Name), p.Status, Text(p.Description), Text(p.Notes), p.CreationDate, p.LastUpdate,
            p.HasBeenTested, p.HasBeenExercised, p.HasBeenReviewed, p.HasBeenApproved, p.LastTestDate, p.LastExerciseDate,
            p.LastReviewDate, p.ApprovalDate,
            AgentPage<AgentResponsePlanTask>.Of((p.Tasks ?? Array.Empty<IncidentResponsePlanTask>())
                .OrderBy(t => t.ExecutionOrder).ThenBy(t => t.Id), taskPage, perPage, PlanTask),
            AgentPage<AgentResponsePlanExecution>.Of((runs ?? Array.Empty<IncidentResponsePlanExecution>())
                .OrderByDescending(e => e.ExecutionDate).ThenBy(e => e.Id), executionPage, perPage,
                PlanExecution),
            AgentVersions.ResponsePlan(p)); // M78 (T501): the version update_response_plan takes

    private static AgentResponsePlanTask PlanTask(IncidentResponsePlanTask t) => new(t.Id, Required(t.Name),
        Text(t.Description), t.Status, t.ExecutionOrder, t.Priority, Title(t.TaskType), t.IsOptional, t.EstimatedDuration,
        t.AssignedToId, Text(t.SuccessCriteria), Text(t.CompletionCriteria));

    private static AgentResponsePlanExecution PlanExecution(IncidentResponsePlanExecution e) => new(e.Id, e.ExecutionDate,
        e.Status, e.Duration, e.IsTest, e.IsExercise, Title(e.ExecutionTrigger), Text(e.ExecutionResult), Text(e.Notes));

    public static AgentAssessmentSummary Assessment(Assessment a) => new(a.Id, Required(a.Name), a.Created, a.EntityId);

    public static AgentAssessmentRun AssessmentRun(AssessmentRun r) => new(r.Id, r.AssessmentId, r.EntityId, r.HostId,
        r.RunDate, r.Status, r.ProgressPercentage, r.AnalystId, Text(r.Comments), AgentVersions.AssessmentRun(r));

    public static AgentAssessmentAnswer RunAnswer(AssessmentRunsAnswer a) => new(a.QuestionId,
        Text(a.Question?.Question), a.AnswerId, Text(a.Answer?.Answer),
        a.Question is null ? null : AssessmentAnswerTypeRules.WireName(a.Question.AnswerType));

    /// <summary>
    /// M85 (S71): a viewer answer. An entity answer carries the entity's id only — its stored label is the entity's
    /// name, which the agent reads through get_entity under the data policy, never here.
    /// </summary>
    public static AgentAssessmentResponse Response(AssessmentRunAnswer a, AssessmentQuestion? q,
        AssessmentRiskLinkList? riskLinks = null, int evidenceCount = 0)
    {
        var type = q?.AnswerType ?? DAL.Enums.AssessmentAnswerType.MultipleChoice;
        var links = riskLinks is null ? null : RiskLinks(riskLinks);
        // M88 (T564): the answer's comment (clipped; untrusted like every result) and its evidence count, additive.
        var comment = string.IsNullOrWhiteSpace(a.Comment) ? null : Text(a.Comment);
        // S71 D16: an entity the server withheld from this user stays withheld — whatever else the row still carries.
        if (a.EntityRedacted)
            return new AgentAssessmentResponse(a.AssessmentQuestionId, Text(q?.Question), AssessmentAnswerTypeRules.WireName(type),
                null, null, null, EntityRedacted: true, RiskLinks: links, Comment: comment, EvidenceCount: evidenceCount);
        var value = type == DAL.Enums.AssessmentAnswerType.Entity ? null : AssessmentAnswerLink.DecodeText(a.AnswerContentJson);
        return new AgentAssessmentResponse(a.AssessmentQuestionId, Text(q?.Question), AssessmentAnswerTypeRules.WireName(type),
            string.IsNullOrEmpty(value) ? null : Text(value), a.AssessmentAnswerId, a.EntityId, RiskLinks: links,
            Comment: comment, EvidenceCount: evidenceCount);
    }

    /// <summary>M88 (T564): a run's status as the run tools name it — open, submitted or cancelled.</summary>
    public static string RunStatus(int status) => status switch
    {
        (int)AssessmentStatus.Open => "open",
        (int)AssessmentStatus.Submitted => "submitted",
        (int)AssessmentStatus.Cancelled => "cancelled",
        _ => "unknown"
    };

    /// <summary>
    /// M86 (S72 D8): the risk links the server returned, already narrowed to the user's risk scope. The hidden ones were
    /// never sent, so only their count can reach the agent.
    /// </summary>
    public static AgentRiskLinks RiskLinks(AssessmentRiskLinkList links) => new(
        AgentCappedList<AgentLinkedRisk>.Of(links.Risks, r => new AgentLinkedRisk(r.RiskId, Text(r.Subject))),
        Math.Max(0, links.HiddenCount));

    /// <param name="answerFiles">T661: how many files the answer this one belongs to holds.</param>
    public static AgentAssessmentEvidence Evidence(int runId, AssessmentAnswerEvidence e, int answerFiles) => new(e.QuestionId,
        Required(e.Name), Title(e.Type), e.Size, e.Timestamp, e.Id > 0 ? e.Id : null,
        e.Id > 0 ? AgentVersions.AssessmentEvidence(runId, e) : null, answerFiles);

    /// <summary>T660: a process document by id and file name — nothing else of it, and never its content.</summary>
    public static AgentEntityDocument Document(EntityDocument d) => new(d.Id > 0 ? d.Id : null, Required(d.Name),
        d.Id > 0 ? AgentVersions.EntityDocument(d) : null);

    /// <summary>The entity's name, unless the data policy withholds it (a name that reads like a secret).</summary>
    public static string? EntityName(Entity e) => ScreenedName(e.EntitiesProperties?.FirstOrDefault(p => p.Type == "name")?.Value);

    /// <summary>T678: the same screen, over a row of the entity skeleton.</summary>
    public static string? EntityName(EntitySkeletonRow row) => ScreenedName(row.Name);

    private static string? ScreenedName(string? name) => AgentDataPolicy.Screen("name", name) is null ? Title(name) : null;

    /// <param name="row">A row read with <see cref="EntitySkeletonFields.Summary"/>, so it says when it was updated.</param>
    public static AgentEntitySummary EntitySummary(EntitySkeletonRow row) => new(row.Id, Required(row.Type), EntityName(row),
        Title(row.Status), row.ParentId, row.UpdatedAt!.Value);

    public static AgentEntityRef EntityRef(EntitySkeletonRow row) => new(row.Id, Required(row.Type), EntityName(row));

    /// <param name="hiddenReferences">
    /// T362: ids of withheld entities. A reference property (<see cref="AgentDataPolicy.EntityReferenceProperties"/>)
    /// pointing at one is withheld and counted as classified, so a visible entity never names a withheld one.
    /// </param>
    public static AgentEntityDetail EntityDetail(Entity e, AgentWithholding withheld, IReadOnlySet<int>? hiddenReferences = null)
    {
        var properties = (e.EntitiesProperties ?? Array.Empty<EntitiesProperty>()).ToList();
        var kept = new List<EntitiesProperty>();
        foreach (var property in properties)
        {
            if (hiddenReferences is { Count: > 0 } && AgentDataPolicy.EntityReferenceProperties.Contains(property.Type ?? "") &&
                int.TryParse(property.Value?.Trim(), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var target) && hiddenReferences.Contains(target))
                withheld.Add(AgentWithheldKind.Classified);
            else if (AgentDataPolicy.Screen(property.Type, property.Value) is { } kind) withheld.Add(kind);
            else kept.Add(property);
        }
        return new AgentEntityDetail(e.Id, Required(e.DefinitionName), EntityName(e), Title(e.Status), e.Parent, e.Created,
            e.Updated, AgentCappedList<AgentEntityProperty>.Of(kept, p => new AgentEntityProperty(Required(p.Type), Text(p.Value))),
            properties.Count - kept.Count, AgentVersions.Entity(e));
    }

    public static AgentHostSummary HostSummary(Host h) => new(h.Id, Title(h.HostName), Title(h.Ip), Title(h.Fqdn),
        Title(h.Os), h.Status, Title(h.Source), h.TeamId, h.EntityId, h.RegistrationDate, h.LastVerificationDate);

    public static AgentHostDetail HostDetail(Host h, IEnumerable<HostsService>? services, HostVulnerabilitySummaryDto? summary) =>
        new(h.Id, Title(h.HostName), Title(h.Ip), Title(h.Fqdn), Title(h.Os), Title(h.MacAddress), h.Status, Title(h.Source),
            h.TeamId, h.EntityId, h.RegistrationDate, h.LastVerificationDate, Text(h.Comment),
            AgentCappedList<AgentHostService>.Of(services,
                s => new AgentHostService(s.Id, Required(s.Name), Title(s.Protocol), s.Port)),
            summary?.Open is { } open
                ? new AgentSeverityCounts(open.Critical, open.High, open.Medium, open.Low, open.None)
                : null,
            summary?.Total, AgentVersions.Host(h));
}
