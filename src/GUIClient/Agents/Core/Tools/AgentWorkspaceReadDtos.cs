using System;
using System.Collections.Generic;
using DAL.Enums;
using Model.AiGovernance;
using Model.DataCatalogue;
using Model.DecisionCycle;
using Model.Monitoring;
using Model.RiskFlags;
using Model.TailRisk;
using Model.ThirdParties;
using Model.TreatmentEconomics;

namespace GUIClient.Agents.ReadTools;

// M101 (T640, T641, S80): what the Risk Governance workspace's read tools return. Allowlist records, as every read tool's
// (T352): a field the record does not name never reaches the agent. People and records an item only points at are given by
// id (S80 D3) — an owner, a member, a voter, a linked risk, entity, third party or impact report — and the item's own text is
// clipped. Votes, archive reviews, impact-report approvals, third-party assessments and bills of materials and AI reading
// overrides are counted at most: they are sign-offs or held for the product owner (S80 D5, O5).

// ---- T640: the six computed sections -----------------------------------------------------------------------------------

/// <summary>The top risks (GET /RiskFlags/TopRisks): the ranking the section shows, the owner by id.</summary>
public sealed record AgentTopRisks(DateTime GeneratedAt, int Limit, int OpenRisks, IReadOnlyList<AgentTopRisk> Items);

public sealed record AgentTopRisk(int Rank, int RiskId, string? ReferenceId, string? Subject, string? Status, int? EntityId,
    int? OwnerId, bool GateA, IReadOnlyList<int> GateAConditions, IReadOnlyList<int> Flags, RiskDecisionKind? Decision,
    DateTime? DecidedAt, double? Inherent, double? Residual, double? ExpectedAnnualLoss, int? BusinessRank, AgentRiskTrend Trend,
    EvidenceConfidence? Confidence, AgentNextRiskDecision NextDecision);

public sealed record AgentRiskTrend(RiskTrendDirection Direction, double? Current, double? Baseline, double? Delta,
    DateTime? BaselineAt, int WindowDays, int Points);

public sealed record AgentNextRiskDecision(NextDecisionKind Kind, DateTime? DueAt, bool Overdue);

/// <summary>The flagged risks (GET /RiskFlags/Flagged) with the flag catalogue they are coded against.</summary>
public sealed record AgentFlaggedRisks(IReadOnlyList<AgentRiskFlagDescriptor> Catalogue, AgentPage<AgentFlaggedRisk> Risks);

public sealed record AgentRiskFlagDescriptor(int Code, int? Number, string Name, string? Description, string Origin,
    bool GateACondition);

public sealed record AgentFlaggedRisk(int RiskId, string? ReferenceId, string? Subject, string? Status, int? EntityId,
    IReadOnlyList<int> Flags, bool GateA);

/// <summary>The treatment portfolio Gate D selects (POST /TreatmentEconomics/Portfolio), a page of its candidates.</summary>
public sealed record AgentTreatmentPortfolio(DateTime GeneratedAt, decimal Budget, decimal BudgetUsed,
    decimal? PeopleCapacityPersonDays, decimal PeopleUsed, DateOnly StartDate, DateOnly? Deadline, double ExpectedReduction,
    int SelectedWithUnknownBenefit, int Considered, int Selected, bool GateAShortfall, bool ProtectedShortfall,
    int EscalationsRequired, AgentPage<AgentPortfolioItem> Items);

public sealed record AgentPortfolioItem(int MitigationId, int RiskId, TreatmentOption? Option, PortfolioTier Tier,
    PortfolioItemStatus Status, int? SelectionOrder, int? SelectedFor, IReadOnlyList<string> Reasons, GateCOutcome GateC,
    IReadOnlyList<GateCNotAssessableReason> GateCNotAssessable, double? ExpectedLossBefore, double? ExpectedLossAfter,
    decimal? FirstYearCost, decimal? EffortPersonDays, int? DurationDays, int? CompletionDay,
    IReadOnlyList<int> PrerequisiteMitigationIds, bool GateA, bool Systemic, bool Tail, bool? AboveAppetite,
    bool RequiresEscalation);

/// <summary>The portfolio exposure (POST /TailRisk/Portfolio), a page of its members.</summary>
public sealed record AgentPortfolioExposure(DateTime GeneratedAt, PortfolioBasis Basis, int Seed, int Iterations,
    decimal ConfidenceLevel, PortfolioDependence Dependence, int DeclaredPairs, double ExpectedLoss, double ExpectedLossCiLow,
    double ExpectedLossCiHigh, double P95, double P95CiLow, double P95CiHigh, double Cvar95, double Cvar95CiLow,
    double Cvar95CiHigh, double ProbabilityOfLoss, double SumOfExpectedLoss, double SumOfP95, double SumOfCvar95,
    double Diversification, AgentTailAppetite Appetite, AgentPage<AgentPortfolioMember> Members,
    AgentCappedList<AgentPortfolioUnquantified> NotQuantified);

public sealed record AgentPortfolioMember(int RiskId, int? EntityId, TailRun Run, int StoredIterations, double ExpectedLoss,
    double P95, double Cvar95, double Cvar95Contribution, TailAppetiteState ScenarioAppetite);

public sealed record AgentPortfolioUnquantified(int RiskId, PortfolioExclusionReason Reason);

public sealed record AgentTailAppetite(TailAppetiteState State, IReadOnlyList<TailAppetiteNotAssessableReason> Reasons,
    int? AppetiteId, double? ExpectedLoss, double? P95, double? Cvar95, double? MaxExpectedLoss, double? MaxP95,
    double? MaxCvar95, bool Marginal, int? QuantifiedRisks, int? TotalRisks, string? Explanation);

/// <summary>The methodology metrics panel (GET /Monitoring/Metrics), a page of its metrics.</summary>
public sealed record AgentMethodologyMetrics(DateTime ComputedAt, AgentKriHealth Kris, AgentReassessmentHealth Reassessment,
    AgentPage<AgentMethodologyMetric> Metrics);

public sealed record AgentMethodologyMetric(string? Code, MethodologyMetric Metric, string? Name, MetricAvailability Availability,
    double? Value, string? Unit, double? Numerator, double? Denominator, string? Detail, string? Source, string? Stage);

public sealed record AgentKriHealth(int Active, int WithinTolerance, int Warning, int Breached, int Stale, int NoReading,
    int Retired);

public sealed record AgentReassessmentHealth(int EventsLast90Days, int Pending, int Answered, int RiskClosed,
    double? MeanDaysToAnswer);

/// <summary>The supplier concentration (GET /ThirdParties/Concentration): critical processes by id.</summary>
public sealed record AgentSupplierConcentration(DateTime ComputedAt, int CriticalProcessCount, bool IsScopeRestricted,
    AgentConcentrationDimension Suppliers, AgentConcentrationDimension Cloud, AgentConcentrationDimension Identity);

public sealed record AgentConcentrationDimension(ConcentrationDimension Dimension, int ProviderCount, decimal? MaxShare,
    int? MostConcentratedThirdPartyId, AgentCappedList<AgentConcentrationEntry> Entries);

public sealed record AgentConcentrationEntry(int ThirdPartyId, string? Name, int DependentCriticalProcessCount, decimal? Share,
    AgentCappedList<int> CriticalProcessIds, bool ReachedThroughSubprocessing, int LinksWithoutDeclaredDependents);

// ---- T641: the records of the eleven editable sections -------------------------------------------------------------------

/// <summary>A declared correlation between two risks (GET /TailRisk/Correlations); its version is what M102 writes take.</summary>
/// <remarks>M102 (T642): <c>TotalDependants</c> is additive — for a user who may delete correlations only.</remarks>
public sealed record AgentRiskCorrelation(int Id, int RiskAId, int RiskBId, decimal Coefficient, string? Rationale,
    DateTime CreatedAt, DateTime? UpdatedAt, int? UpdatedById, string Version, int? TotalDependants = null);

public sealed record AgentKriSummary(int Id, string? Name, KriCategory Category, string? Source, string? Unit,
    KriDirection Direction, decimal ToleranceThreshold, decimal? WarningThreshold, int MaxReadingAgeDays, int? OwnerId,
    int? EntityId, DateTime? RetiredAt, KriState State, decimal? LatestValue, DateTime? LatestObservedAt,
    int? OpenBreachEventId, int LinkedRisks, string Version);

/// <summary>One indicator (GET /Monitoring/Kris/{id}) with its readings and the risks it is linked to, by id.</summary>
/// <remarks>M102 (T643): <c>TotalDependants</c> is additive — for a user who may retire indicators (an administrator) only.</remarks>
public sealed record AgentKriDetail(int Id, string? Name, string? Description, KriCategory Category, string? Source,
    string? Unit, KriDirection Direction, decimal ToleranceThreshold, decimal? WarningThreshold, string? ToleranceRationale,
    int MaxReadingAgeDays, int? OwnerId, int? EntityId, DateTime? RetiredAt, DateTime CreatedAt, DateTime? UpdatedAt,
    int? UpdatedById, AgentKriStatus Status, int? OpenBreachEventId, AgentCappedList<AgentKriReading> Readings,
    bool ReadingsTruncated, AgentCappedList<AgentKriRisk> Risks, string Version, int? TotalDependants = null);

public sealed record AgentKriStatus(KriState State, int? LatestReadingId, decimal? LatestValue, DateTime? LatestObservedAt,
    int? AgeDays, bool LastReadingBreached, DateTime EvaluatedAt, string? Explanation);

public sealed record AgentKriReading(int Id, decimal Value, DateTime ObservedAt, string? Note, int? RecordedById,
    DateTime CreatedAt, DateTime? VoidedAt, int? VoidedById, string? VoidReason, bool BeyondTolerance);

public sealed record AgentKriRisk(int RiskId, string? Status, DateTime LinkedAt, int? LinkedById);

/// <summary>A reassessment event (GET /Monitoring/Reassessment/Events) and the triggers it raised, in short.</summary>
public sealed record AgentReassessmentEvent(int Id, ReassessmentTriggerType TriggerType, ReassessmentEventOrigin Origin,
    string? Title, string? Description, DateTime OccurredAt, int? IncidentId, int? KriId, int? KriReadingId,
    DateTime? KriBreachEndedAt, int? DeclaredById, DateTime CreatedAt, AgentCappedList<AgentReassessmentEventTrigger> Triggers,
    string Version);

public sealed record AgentReassessmentEventTrigger(int Id, int RiskId, ReassessmentTriggerState State);

/// <summary>A reassessment trigger (GET /Monitoring/Reassessment/Triggers): which risk an event asks to be reassessed.</summary>
public sealed record AgentReassessmentTrigger(int Id, int EventId, ReassessmentTriggerType TriggerType,
    ReassessmentEventOrigin Origin, int RiskId, DateTime RaisedAt, ReassessmentTriggerState State, int? AnsweredByReviewId,
    DateTime? AnsweredAt);

/// <summary>An archive entry (GET /RiskArchive/Risks): its reviews are a sign-off, so only counted (S80 D9).</summary>
public sealed record AgentRiskArchive(int Id, int RiskId, RiskArchiveStatus Status, RiskArchiveState State,
    string? Justification, string? PreviousStatus, DateTime ArchivedAt, int? ArchivedById, DateTime NextReviewDueAt,
    bool ReviewOverdue, DateTime? LastReviewedAt, int ReviewCount, DateTime? ReopenedAt, RiskArchiveReopenOrigin? ReopenOrigin,
    int? ReopenedById, string? ReopenReason, int? ReopenEventId, AgentCappedList<AgentArchiveCondition> Conditions,
    string Version);

public sealed record AgentArchiveCondition(ReassessmentTriggerType TriggerType, string? Description);

/// <summary>The incident backtesting report (GET /Backtesting), a page of its incidents.</summary>
public sealed record AgentBacktestReport(DateTime From, DateTime To, int? EntityId, int Incidents, int NearMisses, int Assessed,
    int NotAssessed, int NotForeseen, int RegisteredAfterOccurrence, int ForeseenTreated, int ForeseenDismissed,
    double? UnforeseenRate, double? FalseNegativeRate, double? AssessedShare, bool Truncated,
    AgentPage<AgentIncidentBacktestSummary> Items);

public sealed record AgentIncidentBacktestSummary(int IncidentId, IncidentKind Kind, int? EntityId, DateTime OccurredAt,
    BacktestOutcome Outcome, DateTime? AssessedAt, int? AssessedById, int RiskCount, int HiddenRiskCount);

/// <summary>One incident's backtest (GET /Backtesting/Incidents/{id}); its version is what assess_incident_backtest takes.</summary>
public sealed record AgentIncidentBacktest(int IncidentId, IncidentKind Kind, int? EntityId, DateTime OccurredAt,
    BacktestOutcome Outcome, DateTime? AssessedAt, int? AssessedById, string? Note, AgentCappedList<AgentBacktestRisk> Risks,
    int HiddenRiskCount, string Version);

public sealed record AgentBacktestRisk(int RiskId, DateTime RegisteredAt, bool RegisteredBeforeOccurrence,
    bool DismissedAtOccurrence, IReadOnlyList<string> DismissalReasons);

public sealed record AgentCommitteeSummary(int Id, string? Name, int? EntityId, int RequiredApprovals, DateTime? RetiredAt,
    int MemberCount, DateTime CreatedAt, DateTime? UpdatedAt, string Version);

/// <summary>A risk committee (GET /RiskCommittees/{id}): members by user id, and a page of its decisions — tallies, never votes.</summary>
/// <param name="TotalDependants">T647: its members, for a user who may retire it; null for any other.</param>
public sealed record AgentCommittee(int Id, string? Name, string? Mandate, int? EntityId, int RequiredApprovals,
    DateTime? RetiredAt, DateTime CreatedAt, DateTime? UpdatedAt, int? UpdatedById, AgentCappedList<AgentCommitteeMember> Members,
    AgentPage<AgentCommitteeDecision> Decisions, string Version, int? TotalDependants);

public sealed record AgentCommitteeMember(int UserId, DateTime AddedAt, int? AddedById);

public sealed record AgentCommitteeDecision(int Id, int RiskId, RiskCommitteeDecisionKind Kind, int? RenewsAcceptanceId,
    RiskCommitteeDecisionStatus Status, int RequiredApprovals, string? Name, string? BusinessJustification,
    string? CompensatingControls, DateTime ExpiresAt, string? MinutesReference, int? OpenedById, DateTime OpenedAt,
    DateTime? ClosedAt, string? WithdrawalReason, int? AcceptanceId, int Approvals, int Rejections, int Abstentions,
    int EligibleVoters);

public sealed record AgentThirdPartySummary(int Id, string? Name, ThirdPartyStatus Status, int? EntityId, int? OwnerId,
    bool IsCloudProvider, bool IsIdentityProvider, DateTime? ContractEnd, HecvatState HecvatState,
    int DependentCriticalProcessCount, int FindingCount);

/// <summary>
/// One third party (GET /ThirdParties/{id}). Its tax id is not returned (it may identify a person); its assessments and
/// bills of materials are counted only (S80 O5, T651).
/// </summary>
/// <param name="TotalDependants">M104 (T649): what delete_third_party counts; only for a user who may delete one.</param>
public sealed record AgentThirdParty(int Id, string? Name, string? LegalName, string? Country, string? Description,
    string? Website, int? EntityId, int? OwnerId, ThirdPartyStatus Status, bool IsCloudProvider, bool IsIdentityProvider,
    bool? ProcessesPersonalData, DateTime? SubprocessorsDeclaredAt, string? ContractReference, DateTime? ContractStart,
    DateTime? ContractEnd, decimal? SlaAvailabilityPercent, int? ContractedRtoMinutes, int? ContractedRpoMinutes,
    int? VulnerabilityFixDays, bool? RightToAudit, string? AuditClauseReference, string? ExitPlan, DateTime? ExitPlanReviewedAt,
    DateTime? ExitPlanTestedAt, string? DataPortability, DateTime? TerminatedAt, DateTime CreatedAt, DateTime? UpdatedAt,
    AgentCappedList<AgentThirdPartyLink> Links, AgentCappedList<AgentThirdPartySubprocessor> Subprocessors,
    AgentCappedList<AgentThirdPartyDataLocation> DataLocations, AgentThirdPartyAssurance Hecvat, int AssessmentCount,
    int BillOfMaterialsCount, AgentCappedList<AgentRegisterFinding> Findings, string Version, int? TotalDependants);

public sealed record AgentThirdPartyLink(int EntityId, ThirdPartyLinkKind Kind, string? Description, DateTime CreatedAt);

/// <summary>A subprocessor: a registered third party by id only, a free-text one by its name.</summary>
public sealed record AgentThirdPartySubprocessor(int Id, string? Name, int? SubprocessorThirdPartyId, string? Service,
    string? Country, bool ProcessesPersonalData);

public sealed record AgentThirdPartyDataLocation(int Id, string? Country, string? Region, ThirdPartyDataLocationPurpose Purpose);

public sealed record AgentThirdPartyAssurance(HecvatState State, int ExpectedCount, int AnsweredCount, int NotApplicableCount,
    int UnansweredCount, decimal? Score, string? Explanation);

/// <summary>A register's own finding about an item (a missing contract date, an unapproved impact report…).</summary>
public sealed record AgentRegisterFinding(string Code, string? Message);

public sealed record AgentDataRecordSummary(int EntityId, string? Name, bool Catalogued, PersonalDataCategory? PersonalData,
    bool? InvolvesMinors, bool? LargeVolume, bool? StrategicResearch, int PurposeCount, int ApprovedDpiaCount,
    IReadOnlyList<DataCatalogueFindingCode> FindingCodes);

/// <summary>One data-catalogue record (GET /DataCatalogue/Records/{entityId}): processors and impact reports by id.</summary>
public sealed record AgentDataRecord(int EntityId, string? Name, bool Catalogued, PersonalDataCategory? PersonalData,
    bool? InvolvesMinors, bool LargeVolume, bool StrategicResearch, string? DataSubjects, string? DataCategories,
    int? RetentionPeriodMonths, string? RetentionTrigger, string? RetentionBasis, int? RetentionRequirementId,
    DateTime? RetentionReviewDueAt, DateTime? RetentionReviewedAt, bool? InternationalTransfer,
    InternationalTransferMechanism? TransferMechanism, string? Notes, AgentCappedList<AgentDataPurpose> Purposes,
    AgentCappedList<AgentDataLocation> Locations, AgentCappedList<AgentDataProcessor> Processors, int HiddenProcessorCount,
    AgentCappedList<string> TransferCountries, AgentCappedList<AgentDataRecordDpia> Dpias,
    AgentCappedList<AgentRegisterFinding> Findings, DateTime? CreatedAt, DateTime? UpdatedAt, string Version);

public sealed record AgentDataPurpose(int Id, string? Purpose, LgpdLegalBasis? LegalBasis, string? LegalBasisArticle,
    int? LegalRequirementId, string? BasisReference);

public sealed record AgentDataLocation(int Id, string? Country, string? Region, DataLocationPurpose Purpose);

public sealed record AgentDataProcessor(int ThirdPartyId, ThirdPartyStatus Status, bool ThroughGroup);

public sealed record AgentDataRecordDpia(int Id, DpiaStatus Status, DpiaResidualRisk? ResidualRisk, DateTime? ApprovedAt,
    DateTime? NextReviewDueAt);

/// <summary>A legal requirement (GET /DataCatalogue/Requirements); the third party it names by id.</summary>
/// <param name="TotalDependants">M105 (T653): what delete_legal_requirement counts; only for a user who may delete one.</param>
public sealed record AgentLegalRequirement(int Id, string? Code, string? Title, LegalRequirementKind Kind, string? Description,
    string? Reference, int? ThirdPartyId, bool ThirdPartyHidden, int RiskLinkCount, int PurposeCount, int RetentionCount,
    DateTime CreatedAt, DateTime? UpdatedAt, string Version, int? TotalDependants);

public sealed record AgentDpiaSummary(int Id, string? Title, DpiaStatus Status, DpiaResidualRisk? ResidualRisk,
    DateTime? ApprovedAt, DateTime? NextReviewDueAt, bool ReviewOverdue, int DataRecordCount, int ProcessCount);

/// <summary>One impact report (GET /DataCatalogue/Dpias/{id}): the records and processes it covers, by entity id.</summary>
/// <param name="TotalDependants">M105 (T654): what retire_dpia counts; only for a user who may retire one.</param>
public sealed record AgentDpia(int Id, string? Title, DpiaStatus Status, string? Summary, string? DocumentReference,
    DpiaResidualRisk? ResidualRisk, DateTime? PerformedAt, DateTime? NextReviewDueAt, bool ReviewOverdue, DateTime? ApprovedAt,
    int? ApprovedById, DateTime? RetiredAt, int? RetiredById, string? RetireReason, AgentCappedList<AgentDpiaLink> Links,
    DateTime CreatedAt, DateTime? UpdatedAt, string Version, int? TotalDependants);

public sealed record AgentDpiaLink(int EntityId, DpiaLinkKind Kind);

public sealed record AgentAiModelSummary(int Id, string? Name, AiModelKind Kind, AiModelSource Source, string? ModelVersion,
    AiModelStatus Status, AiModelRiskTier? RiskTier, int? EntityId, int? OwnerId, AiModelEvaluationState EvaluationState,
    int LinkedRiskCount, IReadOnlyList<AiModelFindingCode> FindingCodes);

/// <summary>
/// One AI model (GET /AiModels/{id}) and a page of its readings (GET /AiModels/{id}/Readings, voided ones included). Its
/// overrides are counted only (S80 O5, T656 note).
/// </summary>
/// <param name="TotalDependants">M106 (T655): what retire_ai_model counts; only for a user who may retire one.</param>
public sealed record AgentAiModel(int Id, string? Name, string? Purpose, AiModelKind Kind, AiModelSource Source,
    int? ThirdPartyId, bool ThirdPartyHidden, string? ModelVersion, DateTime? ModelVersionSince, AiModelStatus Status,
    AiModelRiskTier? RiskTier, AiHumanOversight? HumanOversight, int? OwnerId, int? EntityId, int MaxEvaluationAgeDays,
    DateTime? DataDeclaredAt, string? Notes, DateTime? RetiredAt, int? RetiredById, string? RetireReason,
    AgentCappedList<AgentAiModelData> Data, AgentAiModelEvaluation Evaluation, AgentCappedList<int> RiskIds,
    int HiddenRiskCount, int OverrideCount, AgentCappedList<AgentRegisterFinding> Findings,
    AgentPage<AgentAiModelReading> Readings, DateTime CreatedAt, DateTime? UpdatedAt, string Version, int? TotalDependants);

public sealed record AgentAiModelData(int Id, int EntityId, AiModelDataUsage Usage, bool Catalogued,
    PersonalDataCategory? PersonalData);

public sealed record AgentAiModelEvaluation(AiModelEvaluationState State, string? ModelVersion, DateTime? ModelVersionSince,
    IReadOnlyList<AiModelMetric> RequiredMetrics, IReadOnlyList<AgentAiModelMetricState> Metrics);

public sealed record AgentAiModelMetricState(AiModelMetric Metric, bool Required, AiMetricState State, decimal? Value,
    int? ReadingId, DateTime? MeasuredAt, int? AgeDays, string? LastEvaluatedVersion);

public sealed record AgentAiModelReading(int Id, AiModelMetric Metric, decimal Value, string? ModelVersion, DateTime MeasuredAt,
    DateTime? PeriodStart, DateTime? PeriodEnd, int? SampleSize, int? OverrideCount, string? Method, string? EvidenceReference,
    int? RecordedById, DateTime CreatedAt, DateTime? VoidedAt, int? VoidedById, string? VoidReason);
