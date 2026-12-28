using System;
using System.Collections.Generic;
using System.Linq;
using DAL.Entities;
using Model;
using Model.Assessments;
using Model.DTO;

namespace GUIClient.Agents.ReadTools;

// The result shapes of the read tools (T351, T352). Each is an allowlist: a record naming exactly the fields an agent
// may see, mapped by hand from the ClientServices answer. No member is an entity, an object, a dictionary or a byte
// array, and none is named like a credential — AgentResultShape checks every tool's ResultType at registration and
// every result before it is sent. Every string is clipped with a visible marker (AgentResultLimits); lists of long-text
// items inside one item are paged (AgentResultLimits.NestedPageSize). An item an edit tool can change also carries its
// Version (AgentVersions, M63): the token the edit tool checks so a stale write is refused.

public sealed record AgentWhoAmI(string UserName, IReadOnlyList<string> Roles);

public sealed record AgentRiskSummary(int Id, string Subject, string Status, string? ReferenceId, string? Category,
    int? OwnerId, string? OwnerName, DateTime SubmissionDate, DateTime LastUpdate, int? EntityId, bool ReviewRequested);

public sealed record AgentRiskScore(int ScoringMethod, double CalculatedRisk, double ClassicLikelihood,
    double ClassicImpact, double? ResidualRisk, double? ContributingScore);

/// <param name="CloseId">M72: the closure row of a closed risk; null while open.</param>
/// <param name="Closure">M72: why and when the risk was closed, and what supersedes it; null while open or unreadable.</param>
/// <param name="MitigationPercent">M72: how far its mitigation is (below 100 is open work for close_risk); null for none.</param>
public sealed record AgentRiskDetail(int Id, string Subject, string Status, string? ReferenceId, string? ControlNumber,
    string? Category, string? Source, int? OwnerId, string? OwnerName, int? ManagerId, string? ManagerName,
    DateTime SubmissionDate, DateTime LastUpdate, string? Assessment, string? Notes, string? ScenarioCause,
    string? ScenarioVulnerability, string? ScenarioCentralEvent, string? ScenarioConsequences, int? EntityId,
    int? MitigationId, int? IncidentResponsePlanId, bool ReviewRequested, string? ReviewRequestedReason,
    AgentRiskScore? Score, string Version, int? CloseId = null, AgentRiskClosure? Closure = null,
    int? MitigationPercent = null, int? TotalDependants = null, AgentRiskDependants? Dependants = null);

/// <summary>
/// T627 (S80 D1, D3): what delete_risk deletes with a risk, by count and id only — for a user who may delete risks, else
/// null. <see cref="Total"/> is delete_risk's expected_dependant_count; withheld findings are neither counted nor listed.
/// </summary>
public sealed record AgentRiskDependants(int Total, int Reviews, IReadOnlyList<int> ReviewIds, int? MitigationId,
    int MitigationTasks, IReadOnlyList<int> MitigationTaskIds, int Acceptances, IReadOnlyList<int> AcceptanceIds,
    int Decisions, IReadOnlyList<int> DecisionIds, int DeclaredFlags, int TechniqueLinks, int FindingLinks, int EntityLinks);

/// <summary>
/// M72: a closed risk's closure — the reason by id and name, the date, and the superseding risk. Not the closure's note,
/// and not who closed it.
/// </summary>
public sealed record AgentRiskClosure(int CloseReasonId, string? CloseReason, DateTime ClosureDate, int? SupersededByRiskId);

/// <summary>One entry of a NetRisk list an edit tool takes an id from (T354).</summary>
public sealed record AgentOption(int Id, string Name);

/// <summary>The risk categories and sources create_risk takes ids from (T354).</summary>
public sealed record AgentRiskOptions(IReadOnlyList<AgentOption> Categories, IReadOnlyList<AgentOption> Sources);

/// <summary>M72: the close reasons, likelihood levels and impact levels the risk-review tools take ids and values from.</summary>
public sealed record AgentRiskReviewOptions(IReadOnlyList<AgentOption> CloseReasons, IReadOnlyList<AgentOption> Likelihoods,
    IReadOnlyList<AgentOption> Impacts);

/// <summary>
/// M72 D8: the people who may own or manage a risk — an id and a display name each, nothing else (no login, e-mail, phone
/// or role). Capped (<see cref="Truncated"/> when more matched: narrow the query), never paged.
/// </summary>
public sealed record AgentRiskAssignees(IReadOnlyList<AgentOption> People, int Total, bool Truncated);

/// <summary>
/// M72: one MITRE ATT&amp;CK technique linked to a risk — its id and the name the link holds (third-party text), and what the
/// loaded catalogue says of it: <see cref="Seal"/> is <c>revoked</c>, <c>deprecated</c>, <c>outside_catalogue</c> or null;
/// <see cref="ReplacedBy"/> the replacement of a revoked one, when MITRE named one. Never who linked it.
/// </summary>
public sealed record AgentRiskTechnique(string TechniqueId, string? Name, string? Seal, string? ReplacedBy);

/// <summary>
/// M72 D3: a risk's techniques and its <see cref="TechniquesVersion"/> — the token add_risk_techniques and
/// unlink_risk_techniques take; the risk's own version does not cover its techniques.
/// </summary>
public sealed record AgentRiskTechniques(int RiskId, AgentCappedList<AgentRiskTechnique> Techniques, bool CatalogueLoaded,
    string? CatalogueVersion, string TechniquesVersion);

/// <summary>M72 (S62 §10): one entry of the loaded ATT&amp;CK catalogue. Third-party text, public data.</summary>
public sealed record AgentAttackTechnique(string TechniqueId, string Name, IReadOnlyList<string> Tactics, bool IsSubtechnique,
    bool Revoked, bool Deprecated, string? ReplacedBy);

/// <summary>M72: one page of a catalogue search and the version of the catalogue it searched.</summary>
public sealed record AgentAttackTechniqueSearch(string? CatalogueVersion, AgentPage<AgentAttackTechnique> Techniques);

/// <param name="Version">M77: the token update_risk_mitigation takes (<see cref="AgentVersions.Mitigation"/>).</param>
public sealed record AgentRiskMitigation(int Id, int RiskId, DateTime SubmissionDate, DateTime LastUpdate,
    string? PlanningStrategy, string? Effort, string? Cost, int OwnerId, string? OwnerName, string? CurrentSolution,
    string? SecurityRequirements, string? SecurityRecommendations, DateOnly PlanningDate, int PercentComplete,
    string Version, IReadOnlyList<AgentMitigationTask>? Tasks = null, int? TotalTasks = null);

/// <summary>T628: one task of a risk's mitigation and the version cancel_mitigation_task takes; null lists: unreadable.</summary>
public sealed record AgentMitigationTask(int Id, int MitigationId, string Title, string Status, DateTime? DueDate,
    int? OwnerId, bool HasCompletionEvidence, string Version);

/// <summary>M77: the strategies, efforts and costs plan_risk_mitigation and update_risk_mitigation take ids from.</summary>
public sealed record AgentRiskMitigationOptions(IReadOnlyList<AgentOption> Strategies, IReadOnlyList<AgentOption> Efforts,
    IReadOnlyList<AgentOption> Costs);

/// <summary>
/// M77: one flag of a risk (S46 §4.2), both halves. <see cref="DeclarationNote"/> is the declarer's reason while
/// <see cref="Declared"/> is true, and the reason of the last withdrawal once it is false. <see cref="Origin"/> is where its
/// derived half comes from (<c>declared_only</c> when nothing derives it).
/// </summary>
public sealed record AgentRiskFlag(int Code, int? Number, string Name, string? Description, string Origin,
    bool GateACondition, bool IsSet, bool Declared, string? DeclarationNote, DateTime? DeclaredAt, int? DeclaredById,
    bool Derived, string? DerivedBasis, string? DerivedNote);

/// <summary>M77: the Gate A predicate on one risk (S46 §4.7) and the codes that make it hold.</summary>
public sealed record AgentRiskGateA(bool Holds, IReadOnlyList<int> Conditions, string? Explanation);

/// <summary>M77: the Phase 4 decision in force — its kind and who recorded it (a person or Gate A), not its text.</summary>
public sealed record AgentRiskDecisionInForce(string Decision, string Source, DateTime DecidedAt);

/// <summary>M77: the flags, Gate A and the decision in force on one risk, and the <c>flags_version</c> declare_risk_flag takes.</summary>
public sealed record AgentRiskFlags(int RiskId, IReadOnlyList<AgentRiskFlag> Flags, AgentRiskGateA GateA,
    AgentRiskDecisionInForce? CurrentDecision, string FlagsVersion);

public sealed record AgentRiskReview(int Id, DateTime SubmissionDate, string? Review, int ReviewerId, string? ReviewerName,
    string? NextStep, DateOnly NextReview, string? Comments);

public sealed record AgentRiskReviews(int RiskId, AgentPage<AgentRiskReview> Reviews);

/// <param name="AssessmentRunId">T579 (S76 D13): the run whose submission raised it (T574); filter with assessmentRunId==N.</param>
public sealed record AgentFindingSummary(int Id, string Title, string? Severity, double? Score, int StatusId,
    string? Status, DateTime FirstDetection, DateTime LastDetection, int DetectionCount, int? HostId, int? EntityId,
    int? FixTeamId, string? Technology, string? Cves, int? AssessmentRunId = null);

/// <param name="RiskIds">T579 (S76 D12): the risks linked to it, as the server returns them (within the user's scope).</param>
/// <param name="TotalDependants">T635: delete_finding's expected_dependant_count, only for a user who may delete findings.</param>
/// <param name="SourceType">T636: whether it is in a server or an application, which update_finding_fields changes.</param>
public sealed record AgentFindingDetail(int Id, string Title, string? Severity, double? Score, int StatusId, string? Status,
    DateTime FirstDetection, DateTime LastDetection, int DetectionCount, int? HostId, int? HostServiceId, int? EntityId,
    int? FixTeamId, int? AnalystId, string? Technology, string? Cves, string? Description, string? Solution,
    string? Details, string? Comments, string? ImportSource, int? AssessmentRunId, double? Cvss3BaseScore, string? Cvss3Vector,
    double? CvssBaseScore, bool? ExploitAvailable, DateTime? PatchPublicationDate, DateTime? VulnerabilityPublicationDate,
    string? LifecycleStatus, string Version, AgentCappedList<int>? RiskIds = null, int? TotalDependants = null,
    AgentFindingDependants? Dependants = null, string? SourceType = null);

/// <summary>
/// T635 (S80 D1, D3): what delete_finding removes with a finding, by count only (the linked risks' ids are its risk_ids),
/// and whether an import keeps it, which refuses the deletion — for a user who may delete findings, else null.
/// </summary>
public sealed record AgentFindingDependants(int Total, int RiskLinks, int Notes, int LifecycleHistoryEntries, int FixRequests,
    int TechniqueLinks, bool KeptByImport);

public sealed record AgentFindingLifecycleEntry(DateTime ChangedAt, string? FromStatus, string ToStatus, string Source,
    int? UserId, string? Justification, int? DuplicateOfId);

public sealed record AgentFindingLifecycle(int FindingId, AgentPage<AgentFindingLifecycleEntry> History);

/// <param name="EntryId">
/// T662: the id of a recorded entry (event "action"), which update_ and delete_incident_timeline_entry take with its
/// <paramref name="Version"/>; null for what the incident's own dates say.
/// </param>
/// <param name="WrittenByYou">T662: whether the signed-in user wrote the entry: only its author changes or deletes it.</param>
public sealed record AgentTimelineEntry(DateTime At, string Event, int? UserId, string? Text, int? EntryId = null,
    string? Version = null, bool? WrittenByYou = null);

public sealed record AgentIncidentSummary(int Id, string Code, string Name, string? Category, string Kind, int Status,
    DateTime ReportDate, DateTime? StartDate, DateTime LastUpdate, int? AssignedToId, int? ImpactedEntityId);

public sealed record AgentIncidentDetail(int Id, string Code, string Name, string? Category, string Kind, int Status,
    DateTime ReportDate, DateTime? StartDate, DateTime CreationDate, DateTime LastUpdate, TimeSpan? Duration,
    int? AssignedToId, int? EntityId, int? ImpactedEntityId, int? ReportEntityId, string? ReportedBy, string? Description,
    string? Report, string? Impact, string? Cause, string? Solution, string? Recommendations, string? Notes,
    IReadOnlyList<int> ResponsePlanIds, AgentPage<AgentTimelineEntry> Timeline, string Version, int? TotalDependants = null,
    AgentIncidentDependants? Dependants = null, int? TotalTimelineEntries = null);

/// <summary>
/// T629 (S80 D1, D3): what delete_incident removes with an incident and what refuses it, by count and id only — for a user
/// who may delete incidents, else null. <see cref="Total"/> is delete_incident's expected_dependant_count.
/// </summary>
public sealed record AgentIncidentDependants(int Total, int ResponsePlanLinks, IReadOnlyList<int> ResponsePlanIds,
    int Attachments);

public sealed record AgentResponsePlanSummary(int Id, string Name, int Status, DateTime CreationDate, DateTime LastUpdate,
    bool? HasBeenTested, bool? HasBeenApproved, DateTime? LastTestDate, DateTime? ApprovalDate);

public sealed record AgentResponsePlanTask(int Id, string Name, string? Description, int Status, int ExecutionOrder,
    int Priority, string? TaskType, bool? IsOptional, TimeSpan? EstimatedDuration, int AssignedToId,
    string? SuccessCriteria, string? CompletionCriteria);

public sealed record AgentResponsePlanExecution(int Id, DateTime? ExecutionDate, int Status, TimeSpan Duration,
    bool? IsTest, bool? IsExercise, string? Trigger, string? Result, string? Notes);

public sealed record AgentResponsePlanDetail(int Id, string Name, int Status, string? Description, string? Notes,
    DateTime CreationDate, DateTime LastUpdate, bool? HasBeenTested, bool? HasBeenExercised, bool? HasBeenReviewed,
    bool? HasBeenApproved, DateTime? LastTestDate, DateTime? LastExerciseDate, DateTime? LastReviewDate,
    DateTime? ApprovalDate, AgentPage<AgentResponsePlanTask> Tasks, AgentPage<AgentResponsePlanExecution> Executions,
    string Version, int? TotalDependants = null, AgentResponsePlanDependants? Dependants = null);

/// <summary>
/// T630 (S80 D1, D3): what delete_response_plan deletes with a plan (tasks, executions) and what refuses it (the risks that
/// point to it, running executions, attachments), by count and id only — for a user who may delete plans, else null.
/// <see cref="Total"/> is delete_response_plan's expected_dependant_count; withheld tasks and risks are neither counted nor
/// listed.
/// </summary>
public sealed record AgentResponsePlanDependants(int Total, int Tasks, IReadOnlyList<int> TaskIds, int Executions,
    IReadOnlyList<int> ExecutionIds, IReadOnlyList<int> RunningExecutionIds, IReadOnlyList<int> RiskIds, int Attachments);

public sealed record AgentAssessmentSummary(int Id, string Name, DateTime Created, int? EntityId);

public sealed record AgentAssessmentRun(int Id, int AssessmentId, int EntityId, int? HostId, DateTime? RunDate, int Status,
    int ProgressPercentage, int? AnalystId, string? Comments, string Version);

public sealed record AgentAssessmentRuns(int AssessmentId, AgentPage<AgentAssessmentRun> Runs);

/// <summary>A legacy answer row (an option). <c>AnswerType</c> (M85, S71) is additive: the question's type wire name.</summary>
public sealed record AgentAssessmentAnswer(int QuestionId, string? Question, int AnswerId, string? Answer,
    string? AnswerType = null);

/// <summary>
/// One answer given in the run viewer (M85, S71), whatever its type: the stored value (option text, text, ISO date,
/// invariant number), the option or the entity it names. A file question's answer is its evidence (list_assessment_evidence).
/// </summary>
/// <remarks>M88 (T564, S74): <c>Comment</c> (clipped) and <c>EvidenceCount</c> are additive — the answers version digests both.</remarks>
public sealed record AgentAssessmentResponse(int QuestionId, string? Question, string AnswerType, string? Value,
    int? OptionId, int? EntityId, bool EntityRedacted = false, AgentRiskLinks? RiskLinks = null, string? Comment = null,
    int EvidenceCount = 0);

/// <summary>A risk an assessment run or answer is linked to (M86, S72 D8), within the signed-in user's risk scope.</summary>
public sealed record AgentLinkedRisk(int Id, string? Subject);

/// <summary>
/// The risk links of a run or of one answer (M86, S72 D8): the risks the user may see, and how many others the server
/// withheld — never their id or subject. Written by the S76 link tools (link_risk_to_assessment_run and the answer twin).
/// </summary>
public sealed record AgentRiskLinks(AgentCappedList<AgentLinkedRisk> Risks, int HiddenCount);

/// <summary>
/// <c>Responses</c> (M85, S71) is additive: the viewer's answers, which the legacy <c>Answers</c> never held.
/// <c>RiskLinks</c> (M86, S72 D8) is additive too: the run's own risk links; each response carries its answer's.
/// M88 (T564, S74 D7): <c>Version</c> — the answers version every run write takes — and <c>RunStatus</c> are additive.
/// </summary>
/// <remarks>T639 (S80 D3): <c>TotalDependants</c> and <c>Dependants</c> are additive — for a user who may delete the run only.</remarks>
public sealed record AgentAssessmentRunAnswers(int AssessmentId, int RunId, AgentPage<AgentAssessmentAnswer> Answers,
    AgentCappedList<AgentAssessmentResponse>? Responses = null, AgentRiskLinks? RiskLinks = null, string? Version = null,
    string? RunStatus = null, int? TotalDependants = null, AgentAssessmentRunDependants? Dependants = null);

/// <summary>
/// T639 (S80 D1, D3): what delete_assessment_run removes with a run — its answer rows, evidence files and risk links (the
/// run's and its answers', those the server withholds only counted) — by count and id only, for a user who may delete runs,
/// else null. <see cref="Total"/> is delete_assessment_run's expected_dependant_count.
/// </summary>
public sealed record AgentAssessmentRunDependants(int Total, int Answers, IReadOnlyList<int> AnswerIds, int LegacyAnswers,
    IReadOnlyList<int> LegacyAnswerIds, int EvidenceFiles, int RiskLinks, int HiddenRiskLinks, bool Submitted);

/// <summary>
/// T638 (S80 D1, D3): what delete_assessment deletes with an assessment — its questions, their options and its runs (the
/// count), with the answers, evidence files and answer risk links in those runs — by count and id only, for a user who may
/// delete assessments, else null. <see cref="Total"/> is delete_assessment's expected_dependant_count; withheld runs are
/// neither counted nor listed.
/// </summary>
public sealed record AgentAssessmentDependants(int Total, int Questions, IReadOnlyList<int> QuestionIds, int Options,
    int Runs, IReadOnlyList<int> RunIds, IReadOnlyList<int> SubmittedRunIds, int Answers, int EvidenceFiles,
    int AnswerRiskLinks);

/// <summary>
/// An evidence file: what it is called and its size, never its content. T661: <c>EvidenceId</c>, <c>Version</c> and
/// <c>AnswerFiles</c> — how many files its answer holds, delete_assessment_evidence's expected_file_count — are additive; the
/// first two are null from a server that does not name its files by id.
/// </summary>
public sealed record AgentAssessmentEvidence(int QuestionId, string Name, string? ContentType, int Size, DateTime UploadedAt,
    int? EvidenceId = null, string? Version = null, int? AnswerFiles = null);

public sealed record AgentAssessmentEvidenceList(int RunId, AgentCappedList<AgentAssessmentEvidence> Evidence);

/// <summary>
/// T660: one document of a business process — its id, its file name and the version delete_entity_document takes. Never its
/// content, its size, who attached it or its server file name. The id and version are null from a server that gives no id.
/// </summary>
public sealed record AgentEntityDocument(int? DocumentId, string Name, string? Version);

/// <summary>T660: a process's documents; <see cref="TotalDocuments"/> is delete_entity_document's expected_document_count.</summary>
public sealed record AgentEntityDocuments(int EntityId, int TotalDocuments, AgentCappedList<AgentEntityDocument> Documents);

public sealed record AgentEntitySummary(int Id, string Type, string? Name, string? Status, int? ParentId, DateTime Updated);

public sealed record AgentEntityProperty(string Name, string? Value);

/// <summary>
/// <see cref="WithheldProperties"/> counts the properties left out by <see cref="AgentDataPolicy.Screen"/>: not declared
/// safe, named or valued like a credential, or personal contact data.
/// </summary>
public sealed record AgentEntityDetail(int Id, string Type, string? Name, string? Status, int? ParentId, DateTime Created,
    DateTime Updated, AgentCappedList<AgentEntityProperty> Properties, int WithheldProperties, string Version);

public sealed record AgentEntityRef(int Id, string Type, string? Name);

/// <summary>
/// T632 (S80 D3, D5): one person's record as search_people lists it — the id, the name, the status and the unit the record
/// sits under. Never a login account, and never contact or employment data.
/// </summary>
public sealed record AgentPersonSummary(int Id, string? Name, string? Status, int? ParentId, DateTime Updated);

/// <summary>
/// T632 (S80 D3, D5): one person's record as get_person reads it. Only the name is returned: every other field (e-mail,
/// phone, employment link) is withheld and counted in <see cref="WithheldFields"/>. <see cref="Version"/> is what
/// update_person and delete_person take. <see cref="TotalDependants"/> and <see cref="Dependants"/> are filled only for a
/// user who may delete people.
/// </summary>
public sealed record AgentPersonDetail(int Id, string? Name, string? Status, int? ParentId, DateTime Created, DateTime Updated,
    int WithheldFields, string Version, int? TotalDependants = null, AgentPersonDependants? Dependants = null);

/// <summary>
/// T634 (S80 D1, D3): what delete_person removes with a person's record and what refuses the deletion, by count and id only.
/// <see cref="Total"/> is delete_person's expected_dependant_count (the record's fields other than its name, removed with
/// it). Any id in the other lists refuses the deletion (<see cref="DeletionRefused"/>): those records would be deleted with
/// the person or left pointing at nobody. Withheld entities and incidents are neither counted nor listed.
/// </summary>
public sealed record AgentPersonDependants(int Total, int PersonalFields, IReadOnlyList<int> ChildEntityIds,
    IReadOnlyList<int> NamedOnEntityIds, IReadOnlyList<AgentPersonTask> AssignedTasks, IReadOnlyList<int> IncidentIds,
    IReadOnlyList<int> ResponsePlanIds, bool DeletionRefused);

/// <summary>T634: a response plan task assigned to the person, by its plan's id and its own.</summary>
public sealed record AgentPersonTask(int PlanId, int TaskId);

public sealed record AgentEntityRelationships(int Id, AgentEntityRef? Parent, AgentCappedList<AgentEntityRef> Children);

public sealed record AgentHostSummary(int Id, string? HostName, string? Ip, string? Fqdn, string? Os, int Status,
    string? Source, int? TeamId, int? EntityId, DateTime RegistrationDate, DateTime? LastVerificationDate);

public sealed record AgentHostService(int Id, string Name, string? Protocol, int? Port);

public sealed record AgentSeverityCounts(int Critical, int High, int Medium, int Low, int None);

public sealed record AgentHostDetail(int Id, string? HostName, string? Ip, string? Fqdn, string? Os, string? MacAddress,
    int Status, string? Source, int? TeamId, int? EntityId, DateTime RegistrationDate, DateTime? LastVerificationDate,
    string? Comment, AgentCappedList<AgentHostService> Services, AgentSeverityCounts? OpenFindings, int? TotalFindings,
    string Version);

public sealed record AgentOverviewNode(string NodeRef, string Label, string NodeType);

public sealed record AgentOverviewHeadline(int? Displayed, string? Band, string DisplayState, int? Delta7dPoints,
    string? Delta7dDirection);

public sealed record AgentOverviewCategory(string Category, string State, int? Displayed, string? Band, double Weight);

public sealed record AgentOverviewQuality(double Coverage, double Freshness, double Quality, string? QualityBand);

public sealed record AgentRiskOverview(AgentOverviewNode Node, IReadOnlyList<AgentOverviewNode> Breadcrumb,
    DateOnly SnapshotDate, DateTime ComputedAtUtc, string Provenance, string Mode, AgentOverviewHeadline? Headline,
    IReadOnlyList<AgentOverviewCategory> Categories, AgentOverviewQuality? Quality, int ObjectCount);

public sealed record AgentOverviewChild(AgentOverviewNode Node, int? Displayed, string? Band, string State, int? Delta7d,
    double? Coverage, int ObjectCount, bool HasChildren);

public sealed record AgentOverviewChildren(AgentOverviewNode Parent, string Dimension,
    AgentCappedList<AgentOverviewChild> Children);

