using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Agents.ReadTools;
using Microsoft.Extensions.DependencyInjection;
using Model.DTO;
using Model.Entities;

namespace GUIClient.Agents.EditTools;

/// <summary>The ClientServices the edit tools wrap — the same instances the GUI's screens use.</summary>
/// <param name="Mitigations">M72: <c>close_risk</c> reads whether the risk's mitigation is still active.</param>
/// <param name="ResponsePlans">M72: <c>set_risk_response_plan</c> reads the plan it links, as <c>get_response_plan</c> does.</param>
/// <param name="Users">M72: the owner and manager ids come from the same list as <c>list_risk_assignees</c>.</param>
/// <param name="RiskFlags">M72: <c>close_risk</c> reads Gate A, so a closing the server refuses is never put to the user.</param>
/// <param name="Signals">M72: the technique tools read the risk's links and the ATT&amp;CK catalogue, and add and unlink.</param>
/// <param name="Governance">M77: <c>request_risk_review</c> flags a risk for an out-of-cadence review.</param>
public sealed record AgentEditServices(
    IRisksService Risks,
    IVulnerabilitiesService Findings,
    ITeamsService Teams,
    IIncidentsService Incidents,
    IAssessmentsService Assessments,
    IEntitiesService Entities,
    IHostsService Hosts,
    IMitigationService Mitigations,
    IIncidentResponsePlansService ResponsePlans,
    IUsersService Users,
    IRiskFlagsService RiskFlags,
    IExploitationSignalsService Signals,
    IRiskGovernanceService Governance)
{
    /// <summary>T521: the documents of a business process (<c>attach_entity_document</c>); absent, the tool answers unavailable.</summary>
    public IAgentEntityDocumentStore? Documents { get; init; }

    /// <summary>T521: where an agent may name a PDF (any local path, or a name in the intake folder); off unless composed.</summary>
    public AgentIntakeFolder Intake { get; init; } = AgentIntakeFolder.Disabled;

    /// <summary>T521: the PDF check; replaced by tests only, to make it fail in a way the inspector does not foresee.</summary>
    internal Func<byte[], CancellationToken, AgentPdfReport> InspectPdf { get; init; } = AgentPdfInspector.Inspect;

    /// <summary>
    /// M88 (S74 D7, D9, D10): a run's evidence list (the answers version's evidence counts), the comments the answers tool
    /// writes and the bytes <c>attach_assessment_evidence</c> uploads — the narrow store, never the evidence client (T565).
    /// Absent: no answers version, and the comment and evidence writes answer unavailable.
    /// </summary>
    public IAgentAssessmentEvidenceStore? AssessmentEvidence { get; init; }

    /// <summary>M102 (S80): the Risk Governance workspace's sections; absent, their write tools are not composed (as the reads).</summary>
    public AgentWorkspaceServices? Workspace { get; init; }

    /// <summary>T636: the technologies a finding names one of (<c>GET /Technologies</c>); absent, the finding edits answer unavailable.</summary>
    public ITechnologiesService? Technologies { get; init; }
}

/// <summary>How lifecycle states are named to an agent, and the only ones it may set (T354).</summary>
public static class AgentEditNames
{
    /// <summary>
    /// The open-work states. Every other one carries a decision the agent may not take: FalsePositive and OutOfScope
    /// suppress, Duplicate merges, RiskAccepted needs an authorized acceptance, Mitigated closes the finding.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, FindingStatus> SettableLifecycle =
        new Dictionary<string, FindingStatus>(StringComparer.Ordinal)
        {
            ["active"] = FindingStatus.Active,
            ["verified"] = FindingStatus.Verified
        };

    public static string Lifecycle(FindingStatus status) =>
        System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(status.ToString());
}

/// <summary>
/// The write rules of the edit tools (T354), each the mirror of every endpoint the tool calls, including the read it
/// makes first; and, because every policy the API builds carries <c>ThirdLineReadOnlyRequirement</c>, never the third line.
/// </summary>
public static class AgentWritePermissions
{
    // GET /Risks (RequireRiskmanagement) + GET /Risks/Exists and PUT /Risks/{id} (RequireSubmitRisk: the claim alone).
    public static AgentToolPermission UpdateRisk { get; } = AgentToolPermission.RoleOrPermission("Administrator", "riskmanagement")
        .And(AgentToolPermission.Claim("submit_risks")).And(AgentToolPermission.NotThirdLine);

    // Class [PermissionAuthorize("vulnerabilities")] + PUT {id}/status [PermissionAuthorize("vulnerabilities_update")].
    public static AgentToolPermission FindingStatus { get; } = AgentToolPermission.Granted("vulnerabilities")
        .And(AgentToolPermission.Granted("vulnerabilities_update")).And(AgentToolPermission.NotThirdLine);

    // PUT /Vulnerabilities/{id} and POST {id}/RisksAssociate: vulnerabilities + vulnerabilities_create (GET /Teams: any user).
    public static AgentToolPermission FindingAssignment { get; } = AgentToolPermission.Granted("vulnerabilities")
        .And(AgentToolPermission.Granted("vulnerabilities_create")).And(AgentToolPermission.NotThirdLine);

    // POST /Vulnerabilities/{id}/Actions: the class rule only.
    public static AgentToolPermission FindingNote { get; } =
        AgentToolPermission.Granted("vulnerabilities").And(AgentToolPermission.NotThirdLine);

    // T354: GET /Risks/Categories and /Sources (valid user), GET /Risks/Exists and POST /Risks, POST /Risks/{id}/Scoring
    // (RequireSubmitRisk), GET /Risks/ScoreValue-1-1 and GET /Risks (RequireRiskmanagement): the update_risk rule exactly.
    public static AgentToolPermission CreateRisk { get; } = UpdateRisk;

    // M72: GET /Risks, /Risks/{id}/Entity, /Scoring and /ScoreValue (RequireRiskmanagement), PUT /Risks/{id} and
    // PUT /Risks/{id}/Scoring (RequireSubmitRisk), PUT /Risks/{id}/Entity (RequireRiskmanagement), GET /Risks/Categories,
    // /Sources, /Probabilities, /Impacts, /Users/Listings and /Entities (valid user): the update_risk rule exactly.
    public static AgentToolPermission RiskClassification { get; } = UpdateRisk;

    // M72: GET /Risks, /Risks/{id}/Mitigation and /RiskFlags/Risks/{id} (RequireRiskmanagement: the Administrator role or
    // riskmanagement), GET /Risks/CloseReasons (valid user), POST /Risks/{id}/Closure (RequireCloseRisk: the Admin role
    // claim or close_risks — Granted mirrors it); GET /Risks/{id}/MgmtReviews only for a user its policy admits.
    public static AgentToolPermission CloseRisk { get; } = AgentToolPermission.RoleOrPermission("Administrator", "riskmanagement")
        .And(AgentToolPermission.Granted("close_risks")).And(AgentToolPermission.NotThirdLine);

    // M72: PATCH and DELETE /Risks/{id}/IncidentResponsePlan (RequireRiskmanagement + [PermissionAuthorize(irp)]) and
    // GET /IncidentResponsePlans/{id} (irp). Spec D1 also asks for submit_risks (the update_risk rule): stricter than the server.
    public static AgentToolPermission RiskResponsePlan { get; } = AgentToolPermission.RoleOrPermission("Administrator", "riskmanagement")
        .And(AgentToolPermission.Claim("submit_risks"))
        .And(AgentToolPermission.Granted(ReadTools.AgentReadToolCatalog.ResponsePlansPermission))
        .And(AgentToolPermission.NotThirdLine);

    // M72: GET /Risks and GET, POST, DELETE /ExploitationSignals/Risks/{id}/Techniques (RequireRiskmanagement), GET
    // Attack/Status and Attack/Techniques/{id} (valid user). Spec M72: the update_risk rule — stricter than the server,
    // which asks only RequireRiskmanagement (gap D9-b), on purpose.
    public static AgentToolPermission RiskTechniques { get; } = UpdateRisk;

    /// <summary>M77: <c>RequireMitigation</c> (MitigationsController's class policy), mirrored exactly.</summary>
    public static AgentToolPermission MitigationAudience { get; } =
        AgentToolPermission.RoleOrAnyOf("Administrator", "accept_mitigation", "plan_mitigations");

    // M77 (T498): GET /Risks, /Risks/{id}/Scoring, /Entity and /Mitigation (RequireRiskmanagement), GET /Mitigations/Strategies,
    // /Efforts and /Costs (the class's RequireMitigation, which plan_mitigations satisfies) and POST /Mitigations (the class's
    // RequireMitigation + RequirePlanMitigations: the Administrator role or plan_mitigations).
    public static AgentToolPermission PlanMitigation { get; } = AgentToolPermission.RoleOrPermission("Administrator", "riskmanagement")
        .And(AgentToolPermission.RoleOrPermission("Administrator", "plan_mitigations")).And(AgentToolPermission.NotThirdLine);

    // M77 (T498): GET /Risks and /Risks/{id}/Mitigation (RequireRiskmanagement), the lists and PUT /Mitigations/{id} (the class's
    // RequireMitigation only: the Administrator role, accept_mitigation or plan_mitigations).
    public static AgentToolPermission UpdateMitigation { get; } = AgentToolPermission.RoleOrPermission("Administrator", "riskmanagement")
        .And(MitigationAudience).And(AgentToolPermission.NotThirdLine);

    // M77 (T499): GET /Risks, GET /RiskFlags/Risks/{id} and PUT /RiskFlags/Risks/{id}/Flags/{code} — all three
    // RequireRiskmanagement (RiskFlagsController.ReadPolicy, which also guards declaring).
    public static AgentToolPermission DeclareRiskFlag { get; } =
        AgentToolPermission.RoleOrPermission("Administrator", "riskmanagement").And(AgentToolPermission.NotThirdLine);

    // M77 (T499): GET /Risks, /Risks/{id}/Scoring and /Entity (the version) and POST /Risks/{id}/RequestReview
    // (RiskGovernanceController: RequireRiskmanagement).
    public static AgentToolPermission RequestRiskReview { get; } = DeclareRiskFlag;

    // M78 (T501): GET /IncidentResponsePlans/{id}, /{id}/Tasks and /{id}/Dependencies, PUT /{id}, POST and PUT /{id}/Tasks,
    // POST and DELETE /{id}/Tasks/{taskId}/Dependencies/{dependsOnTaskId}: the class's [PermissionAuthorize(irp)] only.
    public static AgentToolPermission ResponsePlan { get; } =
        AgentToolPermission.Granted(ReadTools.AgentReadToolCatalog.ResponsePlansPermission).And(AgentToolPermission.NotThirdLine);

    // M78 (T501): create_response_plan reads and links the risk as set_risk_response_plan does (GET /Risks, /Scoring and
    // /Entity, PATCH /Risks/{id}/IncidentResponsePlan/{planId}) and POSTs the plan (irp): that tool's rule, submit_risks
    // included — stricter than the server, as the GUI creates a plan only from the risk screen.
    public static AgentToolPermission CreateResponsePlan { get; } = RiskResponsePlan;

    // M78 (T501): GET /Incidents and GET and POST /Incidents/{id}/IncidentResponsePlans (incident_management), GET
    // /IncidentResponsePlans/Approved and /{id}/Tasks (irp), GET /Entities (valid user).
    public static AgentToolPermission StartResponsePlan { get; } = AgentToolPermission.Granted("incident_management")
        .And(AgentToolPermission.Granted(ReadTools.AgentReadToolCatalog.ResponsePlansPermission))
        .And(AgentToolPermission.NotThirdLine);

    // Class [PermissionAuthorize("incident_management")] (GET /Incidents also needs FaceID when on, invisible here).
    public static AgentToolPermission Incident { get; } =
        AgentToolPermission.Granted("incident_management").And(AgentToolPermission.NotThirdLine);

    // T354: GET /Incidents/NextSequence, POST /Incidents and POST /Incidents/{id}/Timeline: the class rule, as PUT has.
    public static AgentToolPermission CreateIncident { get; } = Incident;
    public static AgentToolPermission IncidentTimeline { get; } = Incident;

    // RequireAssessmentAccess on every AssessmentsController action: the claim, no role.
    public static AgentToolPermission Assessment { get; } =
        AgentToolPermission.Claim("assessments").And(AgentToolPermission.NotThirdLine);

    // T568 (S74 O1): the run, structure, answer and evidence reads and POST /Assessments/runs/{runId}/submit
    // (RequireAssessmentAccess). The server asks for POST /Vulnerabilities' rule (vulnerabilities + vulnerabilities_create)
    // once the run raises a finding; the tool asks for it always, so nobody is shown a submission that cannot land.
    public static AgentToolPermission SubmitAssessmentRun { get; } = AgentToolPermission.Claim("assessments")
        .And(AgentToolPermission.Granted("vulnerabilities")).And(AgentToolPermission.Granted("vulnerabilities_create"))
        .And(AgentToolPermission.NotThirdLine);

    // PUT /Entities/{id}: [PermissionAuthorize(entities_manage)]; the read needs only a valid user.
    public static AgentToolPermission Entity { get; } =
        AgentToolPermission.Granted(EntityPermissions.Manage).And(AgentToolPermission.NotThirdLine);

    // M79 (T506): GET /Entities and /Entities/Configuration (valid user) and POST /Entities ([PermissionAuthorize(entities_manage)]);
    // the server then checks the parent's subtree scope, a root's global scope and the risk-context rule (T241/T292).
    public static AgentToolPermission CreateEntity { get; } = Entity;

    // M79 (T507): the reads and PUT /Entities/{id} (entities_manage); the server re-checks scope and the parent cycle.
    public static AgentToolPermission MoveEntity { get; } = Entity;

    // M79 (T508): the reads and DELETE /Entities/{id} (entities_manage, the entity inside the caller's subtree). GET /Risks
    // (RequireRiskmanagement) is read only for a user who holds it, to count the risks; it adds nothing to the rule.
    public static AgentToolPermission DeleteEntity { get; } = Entity;

    // M79 (T521): GET /Entities, GET /Entities/{id}/Documents and GET /Files/{name} (valid user, the server's scope check),
    // GET /Files/Types, /Files/local/id and POST /Files/local/chunk (valid user), POST /Entities/{id}/Documents (entities_manage).
    public static AgentToolPermission AttachEntityDocument { get; } = Entity;

    // T559: GET /Entities and /Entities/Configuration (valid user) and PUT /Entities/{id} ([PermissionAuthorize(entities_manage)]);
    // the server re-checks the entity's subtree scope (EntitiesService.AuthorizeEntityWrite). The Entities screen's own rule.
    public static AgentToolPermission LinkEntityApplications { get; } = Entity;

    // T573 (S75 D7): the same routes as T559 — GET /Entities and /Entities/Configuration (valid user) and PUT /Entities/{id}
    // ([PermissionAuthorize(entities_manage)]); the server re-checks the entity's subtree scope. The screen's own rule.
    public static AgentToolPermission EntityResponsible { get; } = Entity;

    // T575 (S75 amendment): create_entity's routes — GET /Entities and /Entities/Configuration (valid user) and POST /Entities
    // ([PermissionAuthorize(entities_manage)]); the server checks the parent's subtree scope. The Entities screen's own rule.
    public static AgentToolPermission CreatePerson { get; } = Entity;

    // T576 (S76 D3): set_risk_entity — GET /Risks, /Risks/{id}/Entity and /Scoring (RequireRiskmanagement), PUT /Risks/{id}
    // (RequireSubmitRisk) and PUT /Risks/{id}/Entity (RequireRiskmanagement), GET /Entities/{id} (valid user): the
    // update_risk rule exactly. unlink_risk_from_entity takes the same rule although DELETE /Risks/{id}/Entity asks only
    // RequireRiskmanagement — one rule for the pair, stricter than the server for clear, on purpose.
    public static AgentToolPermission RiskEntity { get; } = UpdateRisk;

    // T577 (S76 D3, S72 D9): GET /Assessments/{id}/runs, runs/{runId}/risk-links and the run's answers
    // (RequireAssessmentAccess), GET /Risks, /Scoring and /Entity (RequireRiskmanagement), POST and DELETE
    // runs/{runId}[/answers/{answerId}]/risks/{riskId} (RequireAssessmentAccess + RequireRiskmanagement), mirrored exactly.
    public static AgentToolPermission AssessmentRiskLink { get; } = AgentToolPermission.Claim("assessments")
        .And(AgentToolPermission.RoleOrPermission("Administrator", "riskmanagement")).And(AgentToolPermission.NotThirdLine);

    // T578 (S76 D3, D4): GET /Vulnerabilities/{id} (class vulnerabilities), GET /Risks, /Scoring and /Entity
    // (RequireRiskmanagement), POST and DELETE /Vulnerabilities/{id}/Risks/{riskId} (class vulnerabilities +
    // vulnerabilities_create + RequireRiskmanagement), mirrored exactly.
    public static AgentToolPermission FindingRiskLink { get; } = AgentToolPermission.Granted("vulnerabilities")
        .And(AgentToolPermission.Granted("vulnerabilities_create"))
        .And(AgentToolPermission.RoleOrPermission("Administrator", "riskmanagement")).And(AgentToolPermission.NotThirdLine);

    // Class [PermissionAuthorize("hosts")] + PUT /Hosts/{id} [PermissionAuthorize("hosts_create")].
    public static AgentToolPermission Host { get; } = AgentToolPermission.Granted("hosts")
        .And(AgentToolPermission.Granted("hosts_create")).And(AgentToolPermission.NotThirdLine);

    // T597 (S78 D3): GET /Hosts (class hosts), GET /Teams and GET /Entities/{id} (valid user) and POST /Hosts
    // ([PermissionAuthorize(hosts_create)]); the server files the host under a sole claim and refuses an entity out of scope.
    public static AgentToolPermission CreateHost { get; } = Host;

    // T598 (S78 D3): the same reads and PUT /Hosts/{id} (hosts_create) — update_host_fields' rule exactly.
    public static AgentToolPermission UpdateHost { get; } = Host;

    // T599 (S78 D3): GET /Hosts, /Hosts/{id}/Services and /Hosts/{id}/VulnerabilitySummary (class hosts) and DELETE /Hosts/{id}
    // ([PermissionAuthorize(hosts_delete)]); the server's scope filter answers 404 for a host outside the caller's scope.
    public static AgentToolPermission DeleteHost { get; } = AgentToolPermission.Granted("hosts")
        .And(AgentToolPermission.Granted("hosts_delete")).And(AgentToolPermission.NotThirdLine);

    // T627 (S80 D4): GET /Risks, /Scoring, /Entity, /Mitigation, /MitigationTasks, /Acceptances, /Vulnerabilities, the risk's
    // flags, decisions and techniques (RequireRiskmanagement), GET /Risks/{id}/MgmtReviews (RequireMgmtReviewAccess: read,
    // never skipped — what goes must be counted) and DELETE /Risks/{id} and /Scoring (RequireDeleteRisk: the Admin role claim
    // or delete_risk, which Granted mirrors).
    public static AgentToolPermission DeleteRisk { get; } = AgentToolPermission.RoleOrPermission("Administrator", "riskmanagement")
        .And(AgentToolPermission.Granted("delete_risk"))
        .And(AgentToolPermission.AnyOf(ReadTools.AgentReadToolCatalog.ReviewPermissions))
        .And(AgentToolPermission.NotThirdLine);

    // T628 (S80 D8): GET /Risks and /Risks/{id}/MitigationTasks (RequireRiskmanagement) and PUT /MitigationTasks/{id}
    // (RequirePlanMitigations: the Administrator role or plan_mitigations) — plan_risk_mitigation's rule exactly.
    public static AgentToolPermission CancelMitigationTask { get; } = PlanMitigation;

    // T629 (S80 D4): GET /Incidents, /Incidents/{id}/IncidentResponsePlans and /Incidents/{id}/Attachments and DELETE
    // /Incidents/{id}: the class's [PermissionAuthorize(incident_management)] only — the Incidents screen's delete.
    public static AgentToolPermission DeleteIncident { get; } = Incident;

    // T630 (S80 D4): GET /IncidentResponsePlans/{id}, /{id}/Tasks, /{id}/Executions, /{id}/Attachments and
    // /{id}/Tasks/{taskId}/Attachments (irp), GET /Risks (RequireRiskmanagement: the risks that point to the plan are read,
    // and the only screen that deletes a plan is the Risks screen) and DELETE /IncidentResponsePlans/{id} (irp + irp-delete).
    public static AgentToolPermission DeleteResponsePlan { get; } = AgentToolPermission.RoleOrPermission("Administrator", "riskmanagement")
        .And(AgentToolPermission.Granted(ReadTools.AgentReadToolCatalog.ResponsePlansPermission))
        .And(AgentToolPermission.Granted("irp-delete")).And(AgentToolPermission.NotThirdLine);

    // T631 (S80 D4): GET /IncidentResponsePlans/{id}, /{id}/Tasks, /{id}/Dependencies, /{id}/Executions and
    // /{id}/Tasks/{taskId}/Attachments (irp) and DELETE /{id}/Tasks/{taskId} (irp + irp-delete since T658): the plan
    // window's task delete, with the route's own rule.
    public static AgentToolPermission DeleteResponsePlanTask { get; } =
        AgentToolPermission.Granted(ReadTools.AgentReadToolCatalog.ResponsePlansPermission)
            .And(AgentToolPermission.Granted("irp-delete")).And(AgentToolPermission.NotThirdLine);

    // T633 (S80): GET /Entities and /Entities/Configuration (valid user) and PUT /Entities/{id} ([PermissionAuthorize(
    // entities_manage)]; the server re-checks the record's scope): the Entities screen's own rule, update_entity_fields' too.
    public static AgentToolPermission UpdatePerson { get; } = Entity;

    // T634 (S80 D4, D5): GET /Entities and /Entities/Configuration (valid user), GET /Incidents (class incident_management),
    // GET /IncidentResponsePlans, /{id}/Tasks and /{id}/Executions (irp) and DELETE /Entities/{id} (entities_manage).
    // Stricter than the route, which asks entities_manage only: the reads establish the refusals, and they are never skipped.
    public static AgentToolPermission DeletePerson { get; } = AgentToolPermission.Granted(EntityPermissions.Manage)
        .And(AgentToolPermission.Granted("incident_management"))
        .And(AgentToolPermission.Granted(ReadTools.AgentReadToolCatalog.ResponsePlansPermission))
        .And(AgentToolPermission.NotThirdLine);

    // T635 (S80 D4): GET /Vulnerabilities/{id}, /{id}/history and /Filtered and GET /ExploitationSignals/Vulnerabilities/{id}/
    // Techniques (vulnerabilities) and DELETE /Vulnerabilities/{id} ([PermissionAuthorize(vulnerabilities_delete)]): the
    // Findings screen's delete. The linked risks come with the finding, filtered to the user's scope, so no risk read is made.
    public static AgentToolPermission DeleteFinding { get; } = AgentToolPermission.Granted("vulnerabilities")
        .And(AgentToolPermission.Granted("vulnerabilities_delete")).And(AgentToolPermission.NotThirdLine);

    // T636 (S80 O2, D4): GET /Vulnerabilities/Filtered and /{id} (vulnerabilities), GET /Technologies, /Teams and /Entities/{id}
    // (valid user) and POST /Vulnerabilities ([PermissionAuthorize(vulnerabilities_create)]): the Findings screen's Add. A host
    // named is read with GET /Hosts (class hosts), which the server refuses to a user without it.
    public static AgentToolPermission CreateFinding { get; } = FindingAssignment;

    // T636: the same reads and PUT /Vulnerabilities/{id}, which asks for vulnerabilities_create too: the screen's Edit.
    public static AgentToolPermission UpdateFindingFields { get; } = FindingAssignment;

    // T637 (S80 D4): GET and POST /Assessments (RequireAssessmentAccess): the Assessments screen's create.
    public static AgentToolPermission CreateAssessment { get; } = Assessment;

    // T638 (S80 D4): GET /Assessments, /{id}/questions, /{id}/structure/usage and /{id}/runs and DELETE
    // /Assessments/{id}: RequireAssessmentAccess only — the Assessments screen's delete, now one transaction server side.
    public static AgentToolPermission DeleteAssessment { get; } = Assessment;

    // T639 (S80 D4): GET /Assessments/{id}/runs, the run's answers, /runs/{runId}/risk-links and /runs/{runId}/evidence
    // (RequireAssessmentAccess) and DELETE /Assessments/{id}/runs/{runId}: the runs list's delete, same policy.
    public static AgentToolPermission DeleteAssessmentRun { get; } = Assessment;

    // T642, T644, T645, T646 (S80 D4): the reads of the risk-level registers and GET /Risks (RequireRiskmanagement) and their
    // writes (RequireSubmitRisk: the claim alone) — the update_risk rule exactly, and the one the workspace enables them by.
    public static AgentToolPermission RiskRegisterWrite { get; } = UpdateRisk;

    // T643 (S80 D4, D8): GET /Monitoring/Kris (RequireRiskmanagement) and POST, PUT and …/Retire (RequireAdminOnly).
    public static AgentToolPermission KriDefinition { get; } = AgentToolPermission.RoleOrPermission("Administrator", "riskmanagement")
        .And(AgentToolPermission.AdministratorOnly).And(AgentToolPermission.NotThirdLine);

    // T647, T648 (S80 D4, D8): GET /RiskCommittees, /RiskCommittees/{id} and /RiskCommittees/Decisions (RequireRiskmanagement)
    // and POST /RiskCommittees, PUT /{id}, POST /{id}/Retire, PUT and DELETE /{id}/Members/{userId} (ConstitutePolicy =
    // RequireAdminOnly).
    public static AgentToolPermission CommitteeDefinition { get; } = AgentToolPermission.RoleOrPermission("Administrator", "riskmanagement")
        .And(AgentToolPermission.AdministratorOnly).And(AgentToolPermission.NotThirdLine);

    // T649, T650 (S80 D4): GET /ThirdParties and /ThirdParties/{id} (RequireThirdPartyRead, which this permission opens by
    // itself), GET /Entities/{id} and /Users/Listings (valid user), and POST /ThirdParties, PUT and DELETE /{id}, PUT and
    // DELETE /{id}/Links/{entityId} ([PermissionAuthorize(third_party_manage)]).
    public static AgentToolPermission ThirdPartyWrite { get; } = AgentToolPermission.Granted("third_party_manage")
        .And(AgentToolPermission.NotThirdLine);

    // T652–T654 (S80 D4): the reads of /DataCatalogue (RequireDataCatalogueRead, which this permission opens by itself), GET
    // /Entities/{id} (valid user) and the writes of its records, requirements and impact reports, approval apart
    // ([PermissionAuthorize(data_catalogue_manage)]). A call that names a counterparty also reads GET /ThirdParties/{id}
    // (RequireThirdPartyRead), which this permission does not open: the server refuses that call for who may not read it.
    public static AgentToolPermission DataCatalogueWrite { get; } = AgentToolPermission.Granted("data_catalogue_manage")
        .And(AgentToolPermission.NotThirdLine);

    // T655, T656 (S80 D4): the reads of /AiModels (RequireAiGovernanceRead, which this permission opens by itself), GET
    // /Entities/{id} and /Users/Listings (valid user) and the writes of a model's record, data and readings, overrides apart
    // ([PermissionAuthorize(ai_governance_manage)]). A call that names a vendor also reads GET /ThirdParties/{id}
    // (RequireThirdPartyRead), which this permission does not open: the server refuses that call for who may not read it.
    public static AgentToolPermission AiModelWrite { get; } = AgentToolPermission.Granted("ai_governance_manage")
        .And(AgentToolPermission.NotThirdLine);

    // T656 (S80 D4): GET /Risks, PUT and DELETE /AiModels/{id}/Risks/{riskId} (RequireRiskmanagement): linking edits the risk.
    // The inventory's own permission is asked too, so no user links through an agent a model they may not maintain.
    public static AgentToolPermission AiModelRiskLink { get; } = AgentToolPermission.RoleOrPermission("Administrator", "riskmanagement")
        .And(AgentToolPermission.Granted("ai_governance_manage")).And(AgentToolPermission.NotThirdLine);

    // T659 (S80 D9): GET /RiskArchive/Risks/{riskId}, POST /RiskArchive/Risks/{riskId} and …/Reopen (RequireCloseRisk): the
    // same effect as close_risk, under the same rule.
    public static AgentToolPermission RiskArchive { get; } = CloseRisk;

    // T660 (S80 D4): GET /Entities and GET /Entities/{id}/Documents (valid user, the server's scope check) and DELETE
    // /Entities/{id}/Documents/{name} ([PermissionAuthorize(entities_manage)]): the documents panel's delete.
    public static AgentToolPermission DeleteEntityDocument { get; } = Entity;

    // T661 (S80 D4): GET /Assessments/{id}/runs and /questions, the run's answers and evidence and DELETE
    // runs/{runId}/questions/{qid}/evidence/{name} (RequireAssessmentAccess); the server then asks for the uploader or an
    // administrator, which the tool checks before the user is asked.
    public static AgentToolPermission DeleteAssessmentEvidence { get; } = Assessment;

    // T662 (S80 D4): GET /Incidents, GET /Incidents/{id}/Timeline and PUT and DELETE /Incidents/{id}/Timeline/{entryId}: the
    // class's [PermissionAuthorize(incident_management)]; the server then asks for the entry's author, administrator or not.
    public static AgentToolPermission IncidentTimelineEntry { get; } = Incident;

    // T663 (S80 D4): GET /Risks and /RiskFlags/Risks/{id} (RequireRiskmanagement) and POST /RiskFlags/Risks/{id}/Flags/{code}/
    // Withdraw (DecisionPolicy = RequireMgmtReviewAccess: any review_* claim, no role) — more than declaring asks.
    public static AgentToolPermission RetractRiskFlag { get; } = AgentToolPermission.RoleOrPermission("Administrator", "riskmanagement")
        .And(AgentToolPermission.AnyOf(ReadTools.AgentReadToolCatalog.ReviewPermissions)).And(AgentToolPermission.NotThirdLine);
}

/// <summary>
/// The M63 edit tools (T354, S55 tool surface): single-item changes through existing ClientServices calls, each reading the
/// item fresh, refusing a stale version, validating as the GUI does, and preparing an exact diff for the confirmation gate.
/// What each may and may not set is listed in the spec's "Implementation notes (M63)".
/// </summary>
public static class AgentEditToolCatalog
{
    /// <summary>The entity properties an agent may write: plain descriptive text, never risk context, links or flags.</summary>
    /// <remarks>The shared list (T588, S77 D5): the systemic API's <c>PATCH /Systemic/v1/Entities</c> writes the same set.</remarks>
    public static readonly IReadOnlyDictionary<string, int> EditableEntityProperties =
        SharedServices.DataPolicy.EntityPropertyPolicy.EditableEntityProperties;

    /// <summary>
    /// Entity definitions no generic entity tool creates, edits, moves, deletes or links from: a person's record is personal
    /// data (LGPD). T575: <c>create_person</c> is the one tool that creates one — its name only, approved on screen.
    /// </summary>
    public static readonly IReadOnlySet<string> ProtectedDefinitions =
        SharedServices.DataPolicy.EntityPropertyPolicy.ProtectedDefinitions;

    public static IReadOnlyList<IAgentTool> Create(IServiceProvider services) =>
        Create(new AgentEditServices(
            services.GetRequiredService<IRisksService>(),
            services.GetRequiredService<IVulnerabilitiesService>(),
            services.GetRequiredService<ITeamsService>(),
            services.GetRequiredService<IIncidentsService>(),
            services.GetRequiredService<IAssessmentsService>(),
            services.GetRequiredService<IEntitiesService>(),
            services.GetRequiredService<IHostsService>(),
            services.GetRequiredService<IMitigationService>(),
            services.GetRequiredService<IIncidentResponsePlansService>(),
            services.GetRequiredService<IUsersService>(),
            services.GetRequiredService<IRiskFlagsService>(),
            services.GetRequiredService<IExploitationSignalsService>(),
            services.GetRequiredService<IRiskGovernanceService>())
        {
            // T521: read once, when the GUI composes its tools: no tool, and no agent, can set or change it later.
            Documents = AgentEntityDocumentStore.From(services),
            Intake = AgentIntakeFolder.FromEnvironment(),
            AssessmentEvidence = AgentAssessmentEvidenceStore.From(services),
            Workspace = AgentReadToolCatalog.WorkspaceOf(services),
            Technologies = services.GetRequiredService<ITechnologiesService>()
        });

    public static IReadOnlyList<IAgentTool> Create(AgentEditServices s) =>
        Risks(s).Concat(AgentRiskReviewTools.Create(s)).Concat(AgentRiskTechniqueTools.Edits(s))
            .Concat(AgentRiskMitigationTools.Edits(s)).Concat(AgentRiskFlagTools.Edits(s)).Concat(Findings(s))
            .Concat(Incidents(s)).Concat(AgentResponsePlanTools.Edits(s)).Concat(Assessments(s))
            .Concat(AgentAssessmentStructureTools.Edits(s)).Concat(Inventory(s))
            .Concat(AgentEntityTools.Edits(s)).Concat(AgentEntityDocumentTools.Edits(s)).Concat(AgentEntityLinkTools.Edits(s))
            .Concat(AgentEntityResponsibleTools.Edits(s))
            // T576–T578 (S76): a risk's entity, and its links to assessment runs, run answers and findings.
            .Concat(AgentRiskEntityTools.Edits(s)).Concat(AgentRiskLinkTools.Edits(s))
            // T667, T668: findings changed, and risks linked to findings, in batches of up to 50 under one approval.
            .Concat(AgentFindingBatchTools.Edits(s)).Concat(AgentRiskLinkTools.BatchEdits(s))
            // T597–T599 (S78): a host's whole life — create, update, delete.
            .Concat(AgentHostTools.Edits(s))
            // T627, T628 (S80): a risk deleted on the deletion contract; a mitigation task cancelled, never deleted.
            .Concat(AgentRiskDeletionTools.Edits(s)).Concat(AgentMitigationTaskTools.Edits(s))
            // T629–T631 (S80): an incident, a response plan and a plan's task deleted on the deletion contract.
            .Concat(AgentIncidentDeletionTools.Edits(s)).Concat(AgentResponsePlanDeletionTools.Edits(s))
            // T633, T634 (S80): a person's record changed and deleted — never a login account.
            .Concat(AgentPersonTools.Edits(s))
            // T635 (S80): a finding deleted on the deletion contract — never one an import keeps.
            .Concat(AgentFindingDeletionTools.Edits(s))
            // T636 (S80 O2): a finding registered by hand, and its fields changed, as the Findings screen does.
            .Concat(AgentFindingEditTools.Edits(s))
            // T637–T639 (S80): an assessment created, and an assessment or a run deleted on the deletion contract.
            .Concat(AgentAssessmentLifecycleTools.Edits(s))
            // M102 (T642–T646, T659, S80): the risk-level registers of the Risk Governance workspace.
            .Concat(AgentRiskCorrelationTools.Edits(s)).Concat(AgentKriTools.Edits(s)).Concat(AgentReassessmentTools.Edits(s))
            .Concat(AgentBacktestTools.Edits(s)).Concat(AgentRiskArchiveTools.Edits(s))
            // M103 (T647, T648, S80): a risk committee and who sits on it — never a vote nor a decision.
            .Concat(AgentCommitteeTools.Edits(s))
            // M104 (T649, T650, S80): a third party and what it supplies — never its assessments nor its bills of materials.
            .Concat(AgentThirdPartyTools.Edits(s))
            // M105 (T652–T654, S80): a data-catalogue record, a legal requirement and an impact report — never its approval.
            .Concat(AgentDataCatalogueTools.Edits(s)).Concat(AgentLegalRequirementTools.Edits(s)).Concat(AgentDpiaTools.Edits(s))
            // M106 (T655, T656, S80): an AI model, its data, readings and risk links — never an override of its output.
            .Concat(AgentAiModelTools.Edits(s))
            // M108 (T662, S80): an incident's timeline entry corrected and deleted by who wrote it. A process document's delete
            // (T660), an evidence file's (T661) and a flag's retraction (T663) live with the tools that make them, above.
            .Concat(AgentIncidentTimelineTools.Edits(s))
            .ToList();

    private static readonly (string, System.Text.Json.Nodes.JsonObject, bool) VersionArgument =
        (AgentEditArgs.VersionArgument, new System.Text.Json.Nodes.JsonObject
        {
            ["type"] = "string", ["maxLength"] = AgentEditLimits.VersionLength,
            ["description"] = "The item's 'version' from its read tool. A stale version is refused: read again."
        }, true);

    private static (string, System.Text.Json.Nodes.JsonObject, bool) Text(string name, int max, string description) =>
        AgentSchema.Text(name, max, description + " " + StoredAsUserText);

    /// <summary>
    /// What is true for every edit (review M63 #9): the text is stored as the user's own; the server logs the request as made
    /// through an agent. The field itself carries no marker.
    /// </summary>
    public const string StoredAsUserText =
        "Stored as the signed-in user's text; NetRisk's server log records that the request came through an agent " +
        "(the text itself carries no marker).";

    // ---- Risks -----------------------------------------------------------------------------------------------------

    private static IEnumerable<IAgentTool> Risks(AgentEditServices s)
    {
        yield return new AgentEditTool("update_risk",
            "Change the descriptive text of one risk: subject, notes and the four scenario fields. Never its status, owner, " +
            "category, score, review or closure — those stay with the user.",
            AgentWritePermissions.UpdateRisk,
            AgentSchema.Object(AgentSchema.Id("risk_id", "The risk id."), VersionArgument,
                Text("subject", AgentEditLimits.TitleLength, "New subject; must stay unique."),
                Text("notes", AgentEditLimits.TextLength, "New notes."),
                Text("scenario_cause", AgentEditLimits.TextLength, "New scenario cause."),
                Text("scenario_vulnerability", AgentEditLimits.TextLength, "New scenario vulnerability."),
                Text("scenario_central_event", AgentEditLimits.TextLength, "New scenario central event."),
                Text("scenario_consequences", AgentEditLimits.TextLength, "New scenario consequences.")),
            async (call, args, ct) =>
            {
                var id = args.Id("risk_id");
                var version = args.Version();
                var subject = args.Text("subject", AgentEditLimits.TitleLength);
                var updates = new (string Field, string? Value, Func<Risk, string?> Get, Action<Risk, string?> Set)[]
                {
                    ("subject", subject, r => r.Subject, (r, v) => r.Subject = v!),
                    ("notes", args.Text("notes", AgentEditLimits.TextLength, allowEmpty: true), r => r.Notes, (r, v) => r.Notes = v ?? ""),
                    ("scenario_cause", args.Text("scenario_cause", AgentEditLimits.TextLength, allowEmpty: true),
                        r => r.ScenarioCause, (r, v) => r.ScenarioCause = Blank(v)),
                    ("scenario_vulnerability", args.Text("scenario_vulnerability", AgentEditLimits.TextLength, allowEmpty: true),
                        r => r.ScenarioVulnerability, (r, v) => r.ScenarioVulnerability = Blank(v)),
                    ("scenario_central_event", args.Text("scenario_central_event", AgentEditLimits.TextLength, allowEmpty: true),
                        r => r.ScenarioCentralEvent, (r, v) => r.ScenarioCentralEvent = Blank(v)),
                    ("scenario_consequences", args.Text("scenario_consequences", AgentEditLimits.TextLength, allowEmpty: true),
                        r => r.ScenarioConsequences, (r, v) => r.ScenarioConsequences = Blank(v))
                };
                if (updates.All(u => u.Value is null)) throw NothingToChange();

                var risk = await FreshRisk(s, id);
                // T362: a withheld item is refused before anything else is compared or validated.
                await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForRisk(risk), edit: true, ct);
                if (await AgentRiskReads.VersionAsync(s.Risks, risk) != version) throw AgentEditArgs.Stale("get_risk");

                // EditRiskViewModel's rules: a subject is required (Text refuses blank) and unique, compared trimmed.
                if (subject is not null && !string.Equals(risk.Subject?.TrimEnd(), subject.TrimEnd(), StringComparison.Ordinal)
                    && await Task.Run(() => s.Risks.RiskSubjectExists(subject)))
                    throw new AgentToolException(AgentToolErrors.Invalid,
                        "Another risk already has this subject. Nothing was written.");

                var changes = Diff(risk, updates.Where(u => u.Value is not null).Select(u => (u.Field, u.Value, u.Get)));
                return new AgentEditPlan(new AgentItemRef(AgentItemKinds.Risk, id), Label(risk.Subject), changes, "updated",
                    async _ =>
                    {
                        // Review M63 #2: the user may have taken a while to approve. Write onto a copy read now, and only
                        // if nobody changed the risk since the plan was made — the PUT carries the whole record.
                        var fresh = await FreshRisk(s, id);
                        if (await AgentRiskReads.VersionAsync(s.Risks, fresh) != version)
                            throw AgentEditArgs.ChangedSincePrepared("get_risk");
                        foreach (var u in updates.Where(u => u.Value is not null)) u.Set(fresh, u.Value);
                        await Task.Run(() => s.Risks.SaveRisk(fresh));
                        return await TryVersion(async () => await AgentRiskReads.VersionAsync(s.Risks, await FreshRisk(s, id)));
                    }, version);
            });

        yield return new AgentEditTool("create_risk",
            "Create one new risk with a subject, notes and the four scenario fields, filed under a category and a source " +
            "from NetRisk's own lists (ids from list_risk_categories_and_sources). The signed-in user becomes its owner and " +
            "submitter; it starts as New with the screen's default score (likelihood 1, impact 1) and no manager, entity, " +
            "catalog, mitigation or review: those stay with the user. NetRisk sends its risk-created notification to its " +
            "subscribers. The user approves every new risk on screen first.",
            AgentWritePermissions.CreateRisk,
            AgentSchema.Object(
                Text("subject", AgentEditLimits.TitleLength, "The subject; required and unique."),
                Text("notes", AgentEditLimits.TextLength, "Notes."),
                Text("scenario_cause", AgentEditLimits.TextLength, "Scenario cause."),
                Text("scenario_vulnerability", AgentEditLimits.TextLength, "Scenario vulnerability."),
                Text("scenario_central_event", AgentEditLimits.TextLength, "Scenario central event."),
                Text("scenario_consequences", AgentEditLimits.TextLength, "Scenario consequences."),
                AgentSchema.Id("category_id", "A risk category from NetRisk's list; the user sees it by name before approving."),
                AgentSchema.Id("source_id", "A risk source from NetRisk's list; the user sees it by name before approving.")),
            async (call, args, ct) =>
            {
                var userId = call.User?.UserId ?? throw new AgentToolException("unavailable", "Nobody is signed in to NetRisk.");
                var subject = args.Text("subject", AgentEditLimits.TitleLength, required: true)!;
                var texts = new (string Field, string? Value)[]
                {
                    ("notes", args.Text("notes", AgentEditLimits.TextLength, allowEmpty: true)),
                    ("scenario_cause", args.Text("scenario_cause", AgentEditLimits.TextLength, allowEmpty: true)),
                    ("scenario_vulnerability", args.Text("scenario_vulnerability", AgentEditLimits.TextLength, allowEmpty: true)),
                    ("scenario_central_event", args.Text("scenario_central_event", AgentEditLimits.TextLength, allowEmpty: true)),
                    ("scenario_consequences", args.Text("scenario_consequences", AgentEditLimits.TextLength, allowEmpty: true))
                };
                var categoryId = args.Id("category_id");
                var sourceId = args.Id("source_id");

                // EditRiskViewModel's pickers are these lists; an id that is not on them is refused the same way.
                var category = (await s.Risks.GetRiskCategoriesAsync() ?? throw AgentToolErrors.NoAnswerError())
                               .FirstOrDefault(c => c.Value == categoryId) ?? throw AgentToolErrors.NotFoundError("risk category");
                var sources = s.Risks.GetRiskSourcesAsync() is { } pending ? await pending : null;
                var source = (sources ?? throw AgentToolErrors.NoAnswerError())
                             .FirstOrDefault(x => x.Value == sourceId) ?? throw AgentToolErrors.NotFoundError("risk source");
                // EditRiskViewModel's rules: a subject is required (Text refuses blank) and unique.
                if (await Task.Run(() => s.Risks.RiskSubjectExists(subject))) throw SubjectTaken();
                // The screen's default for a new risk: likelihood 1, impact 1, classic scoring. A score NetRisk cannot
                // compute is refused here rather than saved as 0 (the screen would save 0).
                var score = await Task.Run(() => s.Risks.GetRiskScore(1, 1));
                if (!(score > 0)) throw AgentToolErrors.NoAnswerError();

                var changes = new List<AgentFieldChange> { new("subject", null, subject) };
                changes.AddRange(texts.Where(t => !string.IsNullOrEmpty(t.Value)).Select(t => new AgentFieldChange(t.Field, null, t.Value)));
                changes.Add(new AgentFieldChange("category", null, Label(category.Name) + " (#" + categoryId + ")"));
                changes.Add(new AgentFieldChange("source", null, Label(source.Name) + " (#" + sourceId + ")"));
                changes.Add(new AgentFieldChange("status", null, "New"));
                changes.Add(new AgentFieldChange("owner", null, "#" + userId + " (" + AgentSessionUserLabel(call) + ")"));
                changes.Add(new AgentFieldChange("score", null,
                    "classic: likelihood 1 x impact 1 = " + score.ToString("0.##", CultureInfo.InvariantCulture)));
                string? Value(string field) => texts.First(t => t.Field == field).Value;

                return AgentEditPlan.NewItem(AgentItemKinds.Risk, Label(subject), changes, async cancellation =>
                {
                    // Review M63 #2 for a creation: still unique now, not only when the plan was made.
                    if (await Task.Run(() => s.Risks.RiskSubjectExists(subject)))
                        throw new AgentToolException(AgentToolErrors.Stale,
                            "Another risk with this subject was created after your change was prepared. Nothing was written.");
                    var now = DateTime.Now;
                    var created = await Task.Run(() => s.Risks.CreateRisk(new Risk
                    {
                        Subject = subject, Notes = Value("notes") ?? "", ScenarioCause = Blank(Value("scenario_cause")),
                        ScenarioVulnerability = Blank(Value("scenario_vulnerability")),
                        ScenarioCentralEvent = Blank(Value("scenario_central_event")),
                        ScenarioConsequences = Blank(Value("scenario_consequences")),
                        Category = categoryId, Source = sourceId, Status = "New", Owner = userId, SubmittedBy = userId,
                        SubmissionDate = now, LastUpdate = now,
                        Assessment = "", RiskCatalogMapping = "", ThreatCatalogMapping = "", ReferenceId = ""
                    })) ?? throw AgentToolErrors.NoAnswerError();

                    var notWritten = new List<string>();
                    try
                    {
                        // As the screen does, right after the risk: its own row, so it can fail on its own.
                        await Task.Run(() => s.Risks.CreateRiskScoring(new RiskScoring
                        {
                            Id = created.Id, ScoringMethod = 1, ClassicLikelihood = 1, ClassicImpact = 1, CalculatedRisk = score
                        }));
                    }
                    catch (Exception)
                    {
                        notWritten.Add("score");
                    }
                    // The version update_risk will check (M72 D3): the new risk's score and entity are part of it.
                    return await CreatedAsync(call, created.Id, () => FreshRisk(s, created.Id), AgentItemLinks.ForRisk,
                        r => AgentRiskReads.VersionAsync(s.Risks, r), notWritten, cancellation);
                }, RiskCreationSideEffectsKey);
            }, createsItems: true);
    }

    private static AgentToolException SubjectTaken() =>
        new(AgentToolErrors.Invalid, "Another risk already has this subject. Nothing was written.");

    /// <summary>
    /// T354, T362: what a creation made, read back fresh. The server may file a new item under the user's only entity
    /// (Track 2 scope); one the policy withholds — or one that cannot be read back to tell — is reported without its id.
    /// </summary>
    internal static async Task<AgentCreatedItem> CreatedAsync<T>(AgentToolCall call, int id, Func<Task<T>> fresh,
        Func<T, AgentItemLinks> links, Func<T, Task<string>> version, IReadOnlyList<string> notWritten,
        System.Threading.CancellationToken ct)
    {
        T item;
        try
        {
            item = await fresh();
        }
        catch (Exception)
        {
            return new AgentCreatedItem(id, null, Withheld: call.Classification.IsActive, notWritten);
        }
        var withheld = await call.Classification.IsExcludedAsync(links(item), ct);
        // A version read that fails after the item exists is no version, never a failed creation.
        return new AgentCreatedItem(id, withheld ? null : await TryVersion(() => version(item)), withheld, notWritten);
    }

    private static async Task<Risk> FreshRisk(AgentEditServices s, int id)
    {
        // IRisksService has no single-risk read; the register list (closed included) is what EditRiskViewModel edits.
        var all = await s.Risks.GetAllRisksAsync(includeClosed: true) ?? throw AgentToolErrors.NoAnswerError();
        return all.FirstOrDefault(r => r.Id == id) ?? throw AgentToolErrors.NotFoundError("risk");
    }

    // ---- Findings --------------------------------------------------------------------------------------------------

    private static IEnumerable<IAgentTool> Findings(AgentEditServices s)
    {
        yield return new AgentEditTool("update_finding_status",
            "Move one finding between the open-work lifecycle states 'active' and 'verified', with an optional " +
            "justification. Suppressing, accepting, marking duplicate or closing a finding stays with the user.",
            AgentWritePermissions.FindingStatus,
            AgentSchema.Object(AgentSchema.Id("finding_id", "The finding (vulnerability) id."), VersionArgument,
                ("status", new System.Text.Json.Nodes.JsonObject
                {
                    ["type"] = "string", ["enum"] = new System.Text.Json.Nodes.JsonArray("active", "verified"),
                    ["description"] = "The new lifecycle state."
                }, true),
                Text("justification", AgentEditLimits.NoteLength, "Why; recorded in the finding's lifecycle history.")),
            async (call, args, ct) =>
            {
                var id = args.Id("finding_id");
                var version = args.Version();
                var target = AgentEditNames.SettableLifecycle[args.Choice("status", AgentEditNames.SettableLifecycle.Keys.ToList())
                                                              ?? throw new AgentToolException(AgentToolErrors.Invalid,
                                                                  "Argument 'status' is required. Nothing was written.")];
                var justification = args.Text("justification", AgentEditLimits.NoteLength);

                var finding = await FreshFinding(s, id);
                await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForFinding(finding), edit: true, ct);
                if (AgentVersions.Finding(finding) != version) throw AgentEditArgs.Stale("get_finding");

                var changes = finding.LifecycleStatus == target
                    ? new List<AgentFieldChange>()
                    : new List<AgentFieldChange>
                    {
                        new("lifecycle_status", AgentEditNames.Lifecycle(finding.LifecycleStatus), AgentEditNames.Lifecycle(target))
                    };
                if (changes.Count > 0 && justification is not null) changes.Add(new AgentFieldChange("justification", null, justification));
                return new AgentEditPlan(new AgentItemRef(AgentItemKinds.Finding, id), Label(finding.Title), changes, "updated",
                    async _ =>
                    {
                        if (AgentVersions.Finding(await FreshFinding(s, id)) != version)
                            throw AgentEditArgs.ChangedSincePrepared("get_finding");
                        var updated = await s.Findings.UpdateLifecycleStatusAsync(id, target, justification);
                        return updated is null ? null : AgentVersions.Finding(updated);
                    }, version);
            });

        yield return new AgentEditTool("update_finding_assignment",
            "Assign one finding to a fix team (a team id). Assigning an analyst, and every other field, stays with the user.",
            AgentWritePermissions.FindingAssignment,
            AgentSchema.Object(AgentSchema.Id("finding_id", "The finding (vulnerability) id."), VersionArgument,
                AgentSchema.Id("fix_team_id", "The team that should fix it.")),
            async (call, args, ct) =>
            {
                var id = args.Id("finding_id");
                var version = args.Version();
                var teamId = args.Id("fix_team_id");

                var finding = await FreshFinding(s, id);
                await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForFinding(finding), edit: true, ct);
                if (AgentVersions.Finding(finding) != version) throw AgentEditArgs.Stale("get_finding");

                // The GUI picks the team from the team list; an id that is not on it is refused the same way.
                var teams = await s.Teams.GetAllAsync() ?? throw AgentToolErrors.NoAnswerError();
                var team = teams.FirstOrDefault(t => t.Value == teamId) ?? throw AgentToolErrors.NotFoundError("team");

                var changes = finding.FixTeamId == teamId
                    ? new List<AgentFieldChange>()
                    : new List<AgentFieldChange>
                    {
                        new("fix_team", TeamLabel(teams.FirstOrDefault(t => t.Value == finding.FixTeamId), finding.FixTeamId),
                            TeamLabel(team, teamId))
                    };
                return new AgentEditPlan(new AgentItemRef(AgentItemKinds.Finding, id), Label(finding.Title), changes, "updated",
                    async _ =>
                    {
                        var fresh = await FreshFinding(s, id);
                        if (AgentVersions.Finding(fresh) != version) throw AgentEditArgs.ChangedSincePrepared("get_finding");
                        fresh.FixTeamId = teamId;
                        fresh.FixTeam = null;
                        await s.Findings.UpdateAsync(fresh);
                        return await TryVersion(async () => AgentVersions.Finding(await FreshFinding(s, id)));
                    }, version);
            });

        yield return new AgentEditTool("add_finding_note",
            "Add a note to one finding's action log. Notes are appended; existing notes are never changed.",
            AgentWritePermissions.FindingNote,
            AgentSchema.Object(AgentSchema.Id("finding_id", "The finding (vulnerability) id."),
                (("note"), new System.Text.Json.Nodes.JsonObject
                {
                    ["type"] = "string", ["maxLength"] = AgentEditLimits.ActionNoteLength,
                    ["description"] = "The note. " + StoredAsUserText
                }, true)),
            async (call, args, ct) =>
            {
                var id = args.Id("finding_id");
                // T354 fix: the note lands in nr_actions.Message (varchar(255)); a longer one was refused by the server
                // only after the user had approved it. Refused here instead, never cut.
                var note = args.Text("note", AgentEditLimits.ActionNoteLength, required: true)!;
                var finding = await FreshFinding(s, id);
                await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForFinding(finding), edit: true, ct);
                var userId = call.User?.UserId ?? throw new AgentToolException("unavailable", "Nobody is signed in to NetRisk.");
                return new AgentEditPlan(new AgentItemRef(AgentItemKinds.Finding, id), Label(finding.Title),
                    new[] { new AgentFieldChange("note", null, note) }, "created",
                    async _ =>
                    {
                        await s.Findings.AddActionAsync(id, userId, new NrAction
                        {
                            DateTime = DateTime.Now, Message = note, ObjectType = nameof(Vulnerability), UserId = userId
                        });
                        return null;
                    }) { MovesVersion = false }; // T356 review: an append; the finding's record and version are as they were
            });
    }

    private static async Task<Vulnerability> FreshFinding(AgentEditServices s, int id) =>
        await s.Findings.GetOneAsync(id) ?? throw AgentToolErrors.NotFoundError("finding");

    internal static string TeamLabel(Team? team, int? id) =>
        id is null ? "" : (Label(team?.Name) is { Length: > 0 } name ? name + " (#" + id + ")" : "#" + id);

    // ---- Incidents -------------------------------------------------------------------------------------------------

    private static IEnumerable<IAgentTool> Incidents(AgentEditServices s)
    {
        yield return new AgentEditTool("update_incident",
            "Change the descriptive text of one incident: description, report, impact, cause, solution, recommendations and " +
            "notes. Status, kind, assignment, people, dates and response plans stay with the user.",
            AgentWritePermissions.Incident,
            AgentSchema.Object(AgentSchema.Id("incident_id", "The incident id."), VersionArgument,
                Text("description", AgentEditLimits.TextLength, "New description; must not be empty."),
                Text("report", AgentEditLimits.TextLength, "New report text."),
                Text("impact", AgentEditLimits.TextLength, "New impact."),
                Text("cause", AgentEditLimits.TextLength, "New cause."),
                Text("solution", AgentEditLimits.TextLength, "New solution."),
                Text("recommendations", AgentEditLimits.TextLength, "New recommendations."),
                Text("notes", AgentEditLimits.TextLength, "New notes.")),
            async (call, args, ct) =>
            {
                var id = args.Id("incident_id");
                var version = args.Version();
                var updates = new (string Field, string? Value, Func<Incident, string?> Get, Action<Incident, string?> Set)[]
                {
                    // EditIncidentViewModel refuses to save without a description.
                    ("description", args.Text("description", AgentEditLimits.TextLength), i => i.Description, (i, v) => i.Description = v!),
                    ("report", args.Text("report", AgentEditLimits.TextLength, allowEmpty: true), i => i.Report, (i, v) => i.Report = Blank(v)),
                    ("impact", args.Text("impact", AgentEditLimits.TextLength, allowEmpty: true), i => i.Impact, (i, v) => i.Impact = Blank(v)),
                    ("cause", args.Text("cause", AgentEditLimits.TextLength, allowEmpty: true), i => i.Cause, (i, v) => i.Cause = Blank(v)),
                    ("solution", args.Text("solution", AgentEditLimits.TextLength, allowEmpty: true), i => i.Solution, (i, v) => i.Solution = Blank(v)),
                    ("recommendations", args.Text("recommendations", AgentEditLimits.TextLength, allowEmpty: true),
                        i => i.Recommendations, (i, v) => i.Recommendations = Blank(v)),
                    ("notes", args.Text("notes", AgentEditLimits.TextLength, allowEmpty: true), i => i.Notes, (i, v) => i.Notes = Blank(v))
                };
                if (updates.All(u => u.Value is null)) throw NothingToChange();

                var incident = await FreshIncident(s, id);
                await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForIncident(incident), edit: true, ct);
                if (AgentVersions.Incident(incident) != version) throw AgentEditArgs.Stale("get_incident");

                var changes = Diff(incident, updates.Where(u => u.Value is not null).Select(u => (u.Field, u.Value, u.Get)));
                return new AgentEditPlan(new AgentItemRef(AgentItemKinds.Incident, id), Label(incident.Name), changes, "updated",
                    async _ =>
                    {
                        var fresh = await FreshIncident(s, id);
                        if (AgentVersions.Incident(fresh) != version) throw AgentEditArgs.ChangedSincePrepared("get_incident");
                        foreach (var u in updates.Where(u => u.Value is not null)) u.Set(fresh, u.Value);
                        var saved = await s.Incidents.UpdateAsync(fresh);
                        return saved is null ? null : await TryVersion(async () => AgentVersions.Incident(await FreshIncident(s, id)));
                    }, version);
            });

        yield return new AgentEditTool("create_incident",
            "Create one new incident with its description (required), report, impact, cause, solution, recommendations and " +
            "notes. NetRisk names it SI-<year>-<next number> as the screen does; it starts as New, category " +
            "'not_specified', kind Incident, reported now by the signed-in user, with no assignee and no reporting or " +
            "impacted entity: those stay with the user. On creation NetRisk itself may start the response plans whose " +
            "automation templates match the incident, and notifies incident-created subscribers. The user approves every " +
            "new incident on screen first, with that stated.",
            AgentWritePermissions.CreateIncident,
            AgentSchema.Object(
                Text("description", AgentEditLimits.TextLength, "The description; required."),
                Text("report", AgentEditLimits.TextLength, "Report text."),
                Text("impact", AgentEditLimits.TextLength, "Impact."),
                Text("cause", AgentEditLimits.TextLength, "Cause."),
                Text("solution", AgentEditLimits.TextLength, "Solution."),
                Text("recommendations", AgentEditLimits.TextLength, "Recommendations."),
                Text("notes", AgentEditLimits.TextLength, "Notes.")),
            async (call, args, ct) =>
            {
                var userId = call.User?.UserId ?? throw new AgentToolException("unavailable", "Nobody is signed in to NetRisk.");
                // EditIncidentViewModel refuses to save without a description.
                var description = args.Text("description", AgentEditLimits.TextLength, required: true)!;
                var texts = new (string Field, string? Value)[]
                {
                    ("report", args.Text("report", AgentEditLimits.TextLength, allowEmpty: true)),
                    ("impact", args.Text("impact", AgentEditLimits.TextLength, allowEmpty: true)),
                    ("cause", args.Text("cause", AgentEditLimits.TextLength, allowEmpty: true)),
                    ("solution", args.Text("solution", AgentEditLimits.TextLength, allowEmpty: true)),
                    ("recommendations", args.Text("recommendations", AgentEditLimits.TextLength, allowEmpty: true)),
                    ("notes", args.Text("notes", AgentEditLimits.TextLength, allowEmpty: true))
                };
                string? Value(string field) => Blank(texts.First(t => t.Field == field).Value);

                // The screen's naming: the next number of this year, read now and again at the write.
                var year = DateTime.Now.Year;
                var sequence = await s.Incidents.GetNextSequenceAsync(year);
                if (sequence < 1) throw AgentToolErrors.NoAnswerError();
                var name = IncidentName(year, sequence);

                var changes = new List<AgentFieldChange> { new("name", null, name), new("description", null, description) };
                changes.AddRange(texts.Where(t => !string.IsNullOrEmpty(t.Value)).Select(t => new AgentFieldChange(t.Field, null, t.Value)));
                changes.Add(new AgentFieldChange("status", null, "New"));
                changes.Add(new AgentFieldChange("category", null, NewIncidentCategory));
                changes.Add(new AgentFieldChange("kind", null, nameof(IncidentKind.Incident)));
                changes.Add(new AgentFieldChange("reported_by", null, "#" + userId + " (" + AgentSessionUserLabel(call) + ")"));
                changes.Add(new AgentFieldChange("duration", null, "1 h"));

                return AgentEditPlan.NewItem(AgentItemKinds.Incident, name, changes, async cancellation =>
                {
                    // Review M63 #2 for a creation: the name the user approved must still be the one NetRisk gives it.
                    if (await s.Incidents.GetNextSequenceAsync(year) != sequence)
                        throw new AgentToolException(AgentToolErrors.Stale,
                            "Another incident was created after your change was prepared, so this one would get another " +
                            "number. Nothing was written; send it again to prepare it with the new number.");
                    var now = DateTime.Now;
                    var created = await s.Incidents.CreateAsync(new Incident
                    {
                        Year = year, Sequence = sequence, Name = name, Description = description,
                        Report = Value("report"), Impact = Value("impact"), Cause = Value("cause"),
                        Solution = Value("solution"), Recommendations = Value("recommendations"), Notes = Value("notes"),
                        Status = 0, Category = NewIncidentCategory, Kind = IncidentKind.Incident,
                        CreationDate = now, LastUpdate = now, ReportDate = now, Duration = TimeSpan.FromHours(1),
                        CreatedById = userId, ReportedById = userId
                    }) ?? throw AgentToolErrors.NoAnswerError();
                    return await CreatedAsync(call, created.Id, () => FreshIncident(s, created.Id), AgentItemLinks.ForIncident,
                        i => Task.FromResult(AgentVersions.Incident(i)), Array.Empty<string>(), cancellation);
                }, IncidentCreationSideEffectsKey);
            }, createsItems: true);

        yield return new AgentEditTool("add_incident_timeline_entry",
            "Append one dated entry to an incident's timeline: text only, stamped now as the signed-in user. Entries are " +
            "appended; nothing else of the incident changes and no existing entry is touched (update_incident_timeline_entry " +
            "corrects one).",
            AgentWritePermissions.IncidentTimeline,
            AgentSchema.Object(AgentSchema.Id("incident_id", "The incident id."),
                ("text", new System.Text.Json.Nodes.JsonObject
                {
                    ["type"] = "string", ["maxLength"] = AgentEditLimits.ActionNoteLength,
                    ["description"] = "The entry. " + StoredAsUserText
                }, true)),
            async (call, args, ct) =>
            {
                var id = args.Id("incident_id");
                var text = args.Text("text", AgentEditLimits.ActionNoteLength, required: true)!;
                var incident = await FreshIncident(s, id);
                await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForIncident(incident), edit: true, ct);
                return new AgentEditPlan(new AgentItemRef(AgentItemKinds.Incident, id), Label(incident.Name),
                    new[] { new AgentFieldChange(TimelineEntryField, null, text) }, "created",
                    async _ =>
                    {
                        // Append-only (POST /Incidents/{id}/Timeline): the incident row and its version are not touched.
                        await s.Incidents.AddTimelineEntryAsync(id, text);
                        return null;
                    }) { MovesVersion = false };
            });
    }

    /// <summary>
    /// T354 review: what the server does itself when a new incident lands — IncidentsService.CreateAsync runs the IRP
    /// automation (TriggerForIncidentAsync) and the incident.created notification. Shown in the confirmation dialog.
    /// </summary>
    public const string IncidentCreationSideEffectsKey = "AgentCreateIncidentSideEffectsMSG";

    /// <summary>T354 review: RisksService.CreateRiskAsync sends the risk.created notification. Shown in the dialog.</summary>
    public const string RiskCreationSideEffectsKey = "AgentCreateRiskSideEffectsMSG";

    /// <summary>The diff line of an appended incident timeline entry (T354).</summary>
    public const string TimelineEntryField = "timeline_entry";

    /// <summary>A new incident's category on the screen until the user picks one (<c>Incident.Category</c>'s default).</summary>
    public const string NewIncidentCategory = "not_specified";

    /// <summary>EditIncidentViewModel.AdjustIncidentName: <c>SI-&lt;year&gt;-&lt;sequence:0000&gt;</c>.</summary>
    public static string IncidentName(int year, int sequence) =>
        "SI-" + year.ToString(CultureInfo.InvariantCulture) + "-" + sequence.ToString("0000.##", CultureInfo.InvariantCulture);

    internal static async Task<Incident> FreshIncident(AgentEditServices s, int id)
    {
        // IIncidentsService has no single-incident read; the list is what EditIncidentViewModel edits.
        var all = await s.Incidents.GetAllAsync() ?? throw AgentToolErrors.NoAnswerError();
        return all.FirstOrDefault(i => i.Id == id) ?? throw AgentToolErrors.NotFoundError("incident");
    }

    // ---- Assessments -----------------------------------------------------------------------------------------------

    private static IEnumerable<IAgentTool> Assessments(AgentEditServices s)
    {
        // M88 (T562–T565, T568, S74): answering writes where the run viewer reads (PATCH runs/{runId}/answers), a run can be
        // opened, answered in batches, given a PDF as evidence and submitted; all live with the other run tools.
        yield return AgentAssessmentRunTools.AnswerQuestion(s);
        yield return AgentAssessmentRunTools.CreateRun(s);
        yield return AgentAssessmentRunTools.AnswerQuestions(s);
        yield return AgentAssessmentRunTools.AttachEvidence(s);
        // T661 (S80): one evidence file deleted on the deletion contract.
        yield return AgentAssessmentRunTools.DeleteEvidence(s);
        yield return AgentAssessmentRunTools.SubmitRun(s);

        yield return new AgentEditTool("comment_assessment_run",
            "Replace the comments of one assessment run. The run's status, progress and answers are not changed. NetRisk " +
            "records the signed-in user as the run's analyst on every save, as the GUI does; the user sees that change too.",
            AgentWritePermissions.Assessment,
            AgentSchema.Object(AgentSchema.Id("assessment_id", "The assessment id."), AgentSchema.Id("run_id", "The run id."),
                VersionArgument,
                (("comments"), new System.Text.Json.Nodes.JsonObject
                {
                    ["type"] = "string", ["maxLength"] = AgentEditLimits.NoteLength,
                    ["description"] = "The new comments. " + StoredAsUserText
                }, true)),
            async (call, args, ct) =>
            {
                var userId = call.User?.UserId ?? throw new AgentToolException("unavailable", "Nobody is signed in to NetRisk.");
                var assessmentId = args.Id("assessment_id");
                var runId = args.Id("run_id");
                var version = args.Version();
                var comments = args.Text("comments", AgentEditLimits.NoteLength, required: true)!;

                var run = FreshRun(s, assessmentId, runId);
                await EnsureRunVisibleAsync(call, run, ct);
                if (AgentVersions.AssessmentRun(run) != version) throw AgentEditArgs.Stale("list_assessment_runs");

                var changes = string.Equals(run.Comments, comments, StringComparison.Ordinal)
                    ? new List<AgentFieldChange>()
                    : new List<AgentFieldChange> { new("comments", run.Comments, comments) };
                // Review M63 #3: PUT /Assessments/{a}/runs/{r} sets the caller as the run's analyst (AssessmentsController),
                // a people field. When that changes it, the user approves it explicitly, as one more line of the diff.
                if (changes.Count > 0 && run.AnalystId != userId)
                    changes.Add(new AgentFieldChange(AnalystField, run.AnalystId is { } before ? "#" + before : null,
                        "#" + userId + " (" + AgentSessionUserLabel(call) + ")"));
                return await Task.FromResult(new AgentEditPlan(new AgentItemRef(AgentItemKinds.AssessmentRun, runId),
                    "#" + runId.ToString(CultureInfo.InvariantCulture), changes, "updated",
                    _ =>
                    {
                        var fresh = FreshRun(s, assessmentId, runId);
                        if (AgentVersions.AssessmentRun(fresh) != version)
                            throw AgentEditArgs.ChangedSincePrepared("list_assessment_runs");
                        s.Assessments.UpdateAssessmentRun(new AssessmentRunDto
                        {
                            Id = fresh.Id, AssessmentId = fresh.AssessmentId, EntityId = fresh.EntityId, HostId = fresh.HostId,
                            RunDate = fresh.RunDate, AnalystId = fresh.AnalystId, Status = fresh.Status,
                            ProgressPercentage = fresh.ProgressPercentage, CurrentPageIndex = fresh.CurrentPageIndex,
                            Comments = comments
                        });
                        // UpdateAssessmentRun logs and swallows a refusal: read back, and say so when it did not land.
                        var after = FreshRun(s, assessmentId, runId);
                        if (!string.Equals(after.Comments, comments, StringComparison.Ordinal))
                            throw AgentToolErrors.NoAnswerError();
                        return Task.FromResult<string?>(AgentVersions.AssessmentRun(after));
                    }, version));
            });
    }

    /// <summary>The diff line naming the run's analyst change the server makes on every run save (review M63 #3).</summary>
    public const string AnalystField = "analyst";

    private static string AgentSessionUserLabel(AgentToolCall call) =>
        AgentResultLimits.Clip(call.User?.UserName ?? call.User?.UserAccount, 80) ?? "";

    /// <summary>T362: the run's own entity or host, and its assessment's entity (<see cref="AgentItemLinks.ForRun"/>).</summary>
    private static Task EnsureRunVisibleAsync(AgentToolCall call, AssessmentRun run, System.Threading.CancellationToken ct) =>
        call.Classification.EnsureVisibleAsync(AgentItemLinks.ForRun(run), edit: true, ct);

    private static AssessmentRun FreshRun(AgentEditServices s, int assessmentId, int runId) =>
        (s.Assessments.GetAssessmentRuns(assessmentId) ?? throw AgentToolErrors.NoAnswerError())
        .FirstOrDefault(r => r.Id == runId) ?? throw AgentToolErrors.NotFoundError("run of this assessment");

    // ---- Entities and hosts ----------------------------------------------------------------------------------------

    private static IEnumerable<IAgentTool> Inventory(AgentEditServices s)
    {
        yield return new AgentEditTool("update_entity_fields",
            "Change the descriptive text of one entity: name, description, objective or technology, where its type has " +
            "them. Risk context (criticality, internet exposure, classification), parent, status, links and people's " +
            "records stay with the user (application links: link_entity_applications and unlink_entity_applications).",
            AgentWritePermissions.Entity,
            AgentSchema.Object(AgentSchema.Id("entity_id", "The entity id."), VersionArgument,
                Text("name", AgentEditLimits.TitleLength, "New name; must not be empty."),
                Text("description", AgentEditLimits.TextLength, "New description."),
                Text("objective", AgentEditLimits.TextLength, "New objective."),
                Text("technology", AgentEditLimits.TitleLength, "New technology.")),
            async (call, args, ct) =>
            {
                var id = args.Id("entity_id");
                var version = args.Version();
                var values = EditableEntityProperties
                    .Select(p => (Key: p.Key, Value: args.Text(p.Key, p.Value, allowEmpty: p.Key != "name")))
                    .Where(p => p.Value is not null).ToList();
                if (values.Count == 0) throw NothingToChange();

                // Always from the API with this session; IEntitiesService.GetEntity reads a process-wide cache. The call's
                // classification takes the same download.
                var entity = (await call.Classification.ReadEntitiesAsync(s.Entities, ct))
                             .FirstOrDefault(e => e.Id == id) ?? throw AgentToolErrors.NotFoundError("entity");
                await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(entity.Id), edit: true, ct);
                if (AgentVersions.Entity(entity) != version) throw AgentEditArgs.Stale("get_entity");
                if (ProtectedDefinitions.Contains(entity.DefinitionName))
                    throw new AgentToolException(AgentToolErrors.Refused,
                        "A person's record is personal data and is edited only by the user. Nothing was written.");

                var properties = (entity.EntitiesProperties ?? new List<EntitiesProperty>()).ToList();
                var changes = new List<AgentFieldChange>();
                foreach (var (key, value) in values)
                {
                    var rows = properties.Where(p => p.Type == key).ToList();
                    if (rows.Count > 1)
                        throw new AgentToolException(AgentToolErrors.Invalid,
                            $"Argument '{key}' holds several values on this entity; ask the user. Nothing was written.");
                    if (rows.Count == 1 && AgentDataPolicy.Screen(key, rows[0].Value) is not null)
                        throw new AgentToolException(AgentToolErrors.Refused,
                            $"The current '{key}' is withheld from agents, so it is not changed by one. Nothing was written.");
                    var before = rows.FirstOrDefault()?.Value;
                    if (!string.Equals(before ?? "", value, StringComparison.Ordinal)) changes.Add(new AgentFieldChange(key, before, value));
                }

                var name = properties.FirstOrDefault(p => p.Type == "name")?.Value;
                return new AgentEditPlan(new AgentItemRef(AgentItemKinds.Entity, id), Label(name), changes, "updated",
                    async _ =>
                    {
                        // Review M63 #2: the PUT carries the complete property set, so it is built from a copy read now,
                        // and only if the entity has not changed since the plan was made (Updated moves on every save).
                        // T572: this one entity from the API, not the whole map.
                        var fresh = await s.Entities.GetByIdFromServerAsync(id) ?? throw AgentToolErrors.NotFoundError("entity");
                        if (AgentVersions.Entity(fresh) != version) throw AgentEditArgs.ChangedSincePrepared("get_entity");
                        var current = (fresh.EntitiesProperties ?? new List<EntitiesProperty>()).ToList();
                        var dto = new EntityDto
                        {
                            Id = fresh.Id, DefinitionName = fresh.DefinitionName, Status = fresh.Status,
                            Parent = fresh.Parent,
                            EntitiesProperties = current.Select(p => new EntitiesPropertyDto
                            {
                                Id = p.Id, Name = p.Name, Type = p.Type,
                                Value = changes.FirstOrDefault(c => c.Field == p.Type) is { } c ? c.After! : p.Value
                            }).ToList()
                        };
                        foreach (var added in changes.Where(c => current.All(p => p.Type != c.Field)))
                            dto.EntitiesProperties.Add(new EntitiesPropertyDto
                            {
                                Type = added.Field, Name = $"{added.Field}-{fresh.Id}", Value = added.After!
                            });
                        if (await s.Entities.SaveEntityAsync(dto) is null) throw AgentToolErrors.NoAnswerError();
                        return await TryVersion(async () => AgentVersions.Entity(
                            await s.Entities.GetByIdFromServerAsync(id) ?? throw AgentToolErrors.NotFoundError("entity")));
                    }, version);
            });

        yield return new AgentEditTool("update_host_fields",
            "Change the comment or the operating-system text of one host. Name, addresses, status, team and entity: " +
            "update_host (S78); scanner properties stay with the user and the imports.",
            AgentWritePermissions.Host,
            AgentSchema.Object(AgentSchema.Id("host_id", "The host id."), VersionArgument,
                Text("comment", AgentEditLimits.NoteLength, "New comment."),
                Text("os", 255, "New operating-system text.")),
            async (call, args, ct) =>
            {
                var id = args.Id("host_id");
                var version = args.Version();
                var comment = args.Text("comment", AgentEditLimits.NoteLength, allowEmpty: true);
                var os = args.Text("os", 255, allowEmpty: true);
                if (comment is null && os is null) throw NothingToChange();

                var host = await FreshHost(s, id);
                await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForHost(host), edit: true, ct);
                if (AgentVersions.Host(host) != version) throw AgentEditArgs.Stale("get_host");

                var changes = new List<AgentFieldChange>();
                if (comment is not null && !string.Equals(host.Comment ?? "", comment, StringComparison.Ordinal))
                    changes.Add(new AgentFieldChange("comment", host.Comment, comment));
                if (os is not null && !string.Equals(host.Os ?? "", os, StringComparison.Ordinal))
                    changes.Add(new AgentFieldChange("os", host.Os, os));
                return new AgentEditPlan(new AgentItemRef(AgentItemKinds.Host, id), Label(host.HostName ?? host.Ip), changes,
                    "updated",
                    async _ =>
                    {
                        var fresh = await FreshHost(s, id);
                        if (AgentVersions.Host(fresh) != version) throw AgentEditArgs.ChangedSincePrepared("get_host");
                        if (comment is not null) fresh.Comment = Blank(comment);
                        if (os is not null) fresh.Os = Blank(os);
                        await s.Hosts.UpdateHostAsync(fresh);
                        return await TryVersion(async () => AgentVersions.Host(await FreshHost(s, id)));
                    }, version);
            });
    }

    internal static async Task<Host> FreshHost(AgentEditServices s, int id)
    {
        // The filtered list endpoint, by id: always the API with this session (IHostsService.GetOne reads a cache).
        var (items, _) = await s.Hosts.GetFilteredAsync(1, 1, Tools.Navigation.RecordNavigation.HostFilter(id), null);
        return items?.FirstOrDefault(h => h.Id == id) ?? throw AgentToolErrors.NotFoundError("host");
    }

    // ---- shared ----------------------------------------------------------------------------------------------------

    private static List<AgentFieldChange> Diff<T>(T item, IEnumerable<(string Field, string? Value, Func<T, string?> Get)> updates) =>
        updates.Where(u => !string.Equals(u.Get(item) ?? "", u.Value ?? "", StringComparison.Ordinal))
            .Select(u => new AgentFieldChange(u.Field, u.Get(item), u.Value)).ToList();

    private static string? Blank(string? value) => string.IsNullOrEmpty(value) ? null : value;

    private static string Label(string? value) => AgentResultLimits.Clip(value, AgentResultLimits.TitleLength) ?? "";

    private static AgentToolException NothingToChange() =>
        new(AgentToolErrors.Invalid, "No field to change was given. Nothing was written.");

    /// <summary>The item's version after the write; null (not a failure) when the read-back itself fails.</summary>
    internal static async Task<string?> TryVersion(Func<Task<string>> read)
    {
        try
        {
            return await read();
        }
        catch (Exception)
        {
            return null;
        }
    }
}

/// <summary>The whole reviewed tool surface the GUI composes: the M62 read tools and the M63 edit tools.</summary>
public static class AgentToolCatalog
{
    public static IReadOnlyList<IAgentTool> Create(IServiceProvider services) =>
        AgentReadToolCatalog.Create(services).Concat(AgentEditToolCatalog.Create(services)).ToList();
}
