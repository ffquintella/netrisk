using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text.RegularExpressions;
using GUIClient.Models;
using GUIClient.Tools;
using GUIClient.Tools.Navigation;
using Model.Authentication;

namespace GUIClient.Agents;

/// <summary>
/// What the signed-in user must hold for an agent tool to be listed and to run (T350, S55). Built only from the GUI's
/// own access rules — <see cref="ModuleAccess"/> and <see cref="AdminRoleClaim"/> — over the permission list the client
/// already holds for the session (<c>IAuthenticationService.AuthenticatedUserInfo</c>); there is no parallel source.
/// A restriction, never an authority: the API decides every call a tool makes. It fails closed.
/// </summary>
public sealed class AgentToolPermission
{
    private readonly Func<AuthenticatedUserInfo, bool> _isHeldBy;

    private AgentToolPermission(string description, IReadOnlyList<string> keys, Func<AuthenticatedUserInfo, bool> isHeldBy)
    {
        Description = description;
        Keys = keys;
        _isHeldBy = isHeldBy;
    }

    /// <summary>Human-readable rule, for the inventory test and the spec.</summary>
    public string Description { get; }

    /// <summary>
    /// Every permission key the rule reads. A user holding all of them passes; a non-administrator holding none of them
    /// fails (except under <see cref="SignedIn"/>, which reads none, and where <see cref="RequiresAdministrator"/> is true:
    /// no permission stands in for the role).
    /// </summary>
    public IReadOnlyList<string> Keys { get; }

    /// <summary>M102: the rule holds only for an administrator (<see cref="AdministratorOnly"/>), whatever keys a user holds.</summary>
    public bool RequiresAdministrator { get; private init; }

    public bool IsHeldBy(AuthenticatedUserInfo? user) => user is not null && _isHeldBy(user);

    /// <summary>Any signed-in user: only for tools that describe the session itself (<c>whoami</c>).</summary>
    public static AgentToolPermission SignedIn { get; } = new("signed-in user", Array.Empty<string>(), _ => true);

    /// <summary>The navigation bar's rule for <paramref name="view"/> (<see cref="ModuleAccess.CanOpen"/>).</summary>
    public static AgentToolPermission Module(AvaliableViews view)
    {
        var key = ModuleAccess.RequiredPermission(view)
                  ?? throw new ArgumentException($"Module {view} has no permission to gate an agent tool on.", nameof(view));
        return new AgentToolPermission($"module {view} ({key})", new[] { key }, user => ModuleAccess.CanOpen(view, user));
    }

    /// <summary>
    /// The read mirror of <c>[PermissionAuthorize(key)]</c>: the permission or the <c>Admin</c> role claim, which
    /// <c>PermissionAuthorizationHandler</c> admits for any permission (the rule of <c>RiskIndexAccess.CanView</c>).
    /// </summary>
    public static AgentToolPermission Granted(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("A permission key is required.", nameof(key));
        return new AgentToolPermission($"permission {key}", new[] { key },
            user => AdminRoleClaim.IsHeldBy(user) || Holds(user, key));
    }

    /// <summary>
    /// The mirror of <c>RequireClaim("Permission", key)</c> (e.g. <c>RequireAssessmentAccess</c>): the permission itself,
    /// with no administrator shortcut, because the server grants none.
    /// </summary>
    public static AgentToolPermission Claim(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("A permission key is required.", nameof(key));
        return new AgentToolPermission($"claim {key}", new[] { key }, user => Holds(user, key));
    }

    /// <summary>
    /// The mirror of a policy admitting one role by name or one permission (e.g. <c>RequireRiskmanagement</c>: the
    /// <c>Administrator</c> role or <c>riskmanagement</c>). The admin flag's <c>Admin</c> claim is not that role.
    /// </summary>
    public static AgentToolPermission RoleOrPermission(string role, string key)
    {
        if (string.IsNullOrWhiteSpace(role) || string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("A role and a permission key are required.");
        return new AgentToolPermission($"role {role} or permission {key}", new[] { key },
            user => string.Equals(user.UserRole, role, StringComparison.Ordinal) || Holds(user, key));
    }

    /// <summary>
    /// M77: the mirror of a policy admitting one role by name or any of several permissions (<c>RequireMitigation</c>: the
    /// <c>Administrator</c> role, <c>accept_mitigation</c> or <c>plan_mitigations</c>). The admin flag's <c>Admin</c> claim
    /// is not that role, as in <see cref="RoleOrPermission"/>.
    /// </summary>
    public static AgentToolPermission RoleOrAnyOf(string role, params string[] keys)
    {
        if (string.IsNullOrWhiteSpace(role) || keys.Length == 0 || keys.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("A role and at least one permission key are required.");
        var copy = keys.ToArray();
        return new AgentToolPermission($"role {role} or any of {string.Join(", ", copy)}", copy,
            user => string.Equals(user.UserRole, role, StringComparison.Ordinal) || copy.Any(key => Holds(user, key)));
    }

    /// <summary>
    /// M101 (S80 D4): the mirror of a register's read policy — <c>RequireThirdPartyRead</c>, <c>RequireDataCatalogueRead</c>
    /// and <c>RequireAiGovernanceRead</c> (<c>PermissionPolicyProvider</c>): the <c>Admin</c> or <c>Administrator</c> role
    /// claim, <c>riskmanagement</c> (the risk register's audience) or the register's own manage permission. The same rule
    /// the workspace applies to the section (<c>Track9WorkspaceAccess.CanReadRegister</c>).
    /// </summary>
    public static AgentToolPermission RegisterRead(string managePermission)
    {
        if (string.IsNullOrWhiteSpace(managePermission))
            throw new ArgumentException("A permission key is required.", nameof(managePermission));
        const string risk = "riskmanagement";
        return new AgentToolPermission($"role Admin or Administrator or any of {risk}, {managePermission}",
            new[] { risk, managePermission },
            user => AdminRoleClaim.InAdminOnlyAudience(user) || Holds(user, risk) || Holds(user, managePermission));
    }

    /// <summary>
    /// The mirror of a claims requirement listing several permissions (e.g. <c>RequireMgmtReviewAccess</c>): any one of
    /// them, with no administrator shortcut, because the server grants none.
    /// </summary>
    public static AgentToolPermission AnyOf(params string[] keys)
    {
        if (keys.Length == 0 || keys.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("At least one permission key is required.", nameof(keys));
        var copy = keys.ToArray();
        return new AgentToolPermission("any of " + string.Join(", ", copy), copy,
            user => copy.Any(key => Holds(user, key)));
    }

    /// <summary>
    /// The mirror of <c>ThirdLineReadOnlyRequirement</c>, which every policy the API builds carries: the third line
    /// (internal audit) is refused every write, administrators included. Reads no key a user must hold, so it adds none.
    /// </summary>
    public static AgentToolPermission NotThirdLine { get; } = new("not the third line", Array.Empty<string>(),
        user => !Holds(user, Model.DecisionCycle.ThirdLineAssurance.PermissionKey));

    /// <summary>
    /// M102 (S80 D4, D8): the mirror of <c>RequireAdminOnly</c> — the <c>Admin</c> role claim (the admin flag, or a role so
    /// named) or the <c>Administrator</c> role (<see cref="AdminRoleClaim.InAdminOnlyAudience"/>); no permission opens it.
    /// </summary>
    public static AgentToolPermission AdministratorOnly { get; } =
        new("role Admin or Administrator", Array.Empty<string>(), AdminRoleClaim.InAdminOnlyAudience) { RequiresAdministrator = true };

    /// <summary>Both rules.</summary>
    public AgentToolPermission And(AgentToolPermission other) =>
        new(Description + " and " + other.Description, Keys.Concat(other.Keys).Distinct(StringComparer.Ordinal).ToArray(),
            user => IsHeldBy(user) && other.IsHeldBy(user))
        { RequiresAdministrator = RequiresAdministrator || other.RequiresAdministrator };

    public override string ToString() => Description;

    private static bool Holds(AuthenticatedUserInfo user, string permission) =>
        user.UserPermissions?.Any(p => string.Equals(p, permission, StringComparison.Ordinal)) ?? false;
}

/// <summary>
/// The signed-in user for the agent gate: <c>AuthenticatedUserInfo</c> only while the session is authenticated. Logout
/// and an expired token clear <c>IsAuthenticated</c> but leave the user info set (M62 security review).
/// </summary>
public static class AgentSessionUser
{
    public static AuthenticatedUserInfo? Of(ClientServices.Interfaces.IAuthenticationService authentication) =>
        authentication.IsAuthenticated ? authentication.AuthenticatedUserInfo : null;
}

/// <summary>
/// One entry of the reviewed tool surface: the name, the permission rule it is gated on, its read/edit kind and — M72 D1 —
/// whether every write of it waits for the user (<see cref="IAgentEditTool.AlwaysConfirms"/>). A read tool is never
/// reviewed as always confirming.
/// </summary>
public sealed record ReviewedAgentTool(string Name, string Permission, bool RequiresEdit, bool AlwaysConfirms = false);

/// <summary>
/// The reviewed tool surface (T353, S55 "Never exposed"). The registry refuses any tool that is not here, or whose rule
/// or read/edit kind differs, so a tool composed anywhere — catalog, bootstrapper, plugin — fails closed until it is
/// reviewed. Each rule mirrors the API policy of the endpoints the tool calls (cited per group).
/// </summary>
public static class AgentToolInventory
{
    private const string RiskRule = "role Administrator or permission riskmanagement"; // RequireRiskmanagement
    private const string AssessmentRule = "claim assessments";                           // RequireAssessmentAccess
    private const string NotThirdLine = " and not the third line";                         // ThirdLineReadOnlyRequirement
    private const string SubmitRiskRule = RiskRule + " and claim submit_risks" + NotThirdLine;            // + RequireSubmitRisk
    private const string KriDefinitionRule = RiskRule + " and role Admin or Administrator" + NotThirdLine; // + RequireAdminOnly
    private const string CommitteeRule = KriDefinitionRule; // ConstitutePolicy = RequireAdminOnly
    private const string ThirdPartyWriteRule = "permission third_party_manage" + NotThirdLine; // [PermissionAuthorize]
    private const string DataCatalogueWriteRule = "permission data_catalogue_manage" + NotThirdLine; // [PermissionAuthorize]
    private const string AiModelWriteRule = "permission ai_governance_manage" + NotThirdLine; // [PermissionAuthorize]
    private const string AiModelRiskLinkRule = RiskRule + " and " + AiModelWriteRule; // RequireRiskmanagement, stricter (T656)

    public static IReadOnlyDictionary<string, ReviewedAgentTool> Reviewed { get; } = new[]
    {
        new ReviewedAgentTool("whoami", "signed-in user", false),
        new ReviewedAgentTool("search_risks", RiskRule, false),
        new ReviewedAgentTool("get_risk", RiskRule, false),
        new ReviewedAgentTool("get_risk_mitigation", RiskRule, false),
        // T354: GET /Risks/Categories and /Sources need a valid user; kept at the risk module's rule (stricter).
        new ReviewedAgentTool("list_risk_categories_and_sources", RiskRule, false),
        // RequireMgmtReviewAccess: one of the review permissions, no role.
        new ReviewedAgentTool("list_risk_reviews",
            "any of review_insignificant, review_low, review_medium, review_high, review_veryhigh", false),
        // [PermissionAuthorize("vulnerabilities")] on VulnerabilitiesController.
        new ReviewedAgentTool("search_findings", "permission vulnerabilities", false),
        new ReviewedAgentTool("get_finding", "permission vulnerabilities", false),
        new ReviewedAgentTool("get_finding_lifecycle", "permission vulnerabilities", false),
        // [PermissionAuthorize("incident_management")] on IncidentsController (GET /Incidents also needs FaceID when on).
        new ReviewedAgentTool("search_incidents", "permission incident_management", false),
        new ReviewedAgentTool("get_incident", "permission incident_management", false),
        // [PermissionAuthorize("incident-response-plans")] on IncidentResponsePlansController.
        new ReviewedAgentTool("search_response_plans", "permission incident-response-plans", false),
        new ReviewedAgentTool("get_response_plan", "permission incident-response-plans", false),
        new ReviewedAgentTool("list_assessments", AssessmentRule, false),
        new ReviewedAgentTool("list_assessment_runs", AssessmentRule, false),
        new ReviewedAgentTool("get_assessment_run_answers", AssessmentRule, false),
        new ReviewedAgentTool("list_assessment_evidence", AssessmentRule, false),
        // EntitiesController reads need only a valid user; the tools keep the GUI's stricter module rule.
        new ReviewedAgentTool("search_entities", "module Entities (asset)", false),
        new ReviewedAgentTool("get_entity", "module Entities (asset)", false),
        new ReviewedAgentTool("get_entity_relationships", "module Entities (asset)", false),
        // T660 (S80): GET /Entities/{id}/Documents (valid user, the server's scope check): ids and file names, no content.
        new ReviewedAgentTool("list_entity_documents", "module Entities (asset)", false),
        // T632 (S80): the same GET /Entities, the person's records only, the name only; get_person reads what
        // delete_person counts only for a user who holds its rule.
        new ReviewedAgentTool("search_people", "module Entities (asset)", false),
        new ReviewedAgentTool("get_person", "module Entities (asset)", false),
        // [PermissionAuthorize("hosts")] on HostsController.
        new ReviewedAgentTool("search_hosts", "permission hosts", false),
        new ReviewedAgentTool("get_host", "permission hosts", false),
        // [PermissionAuthorize(risk_index_view)] on RiskIndexController.
        new ReviewedAgentTool("get_risk_overview", "permission risk_index_view", false),
        new ReviewedAgentTool("list_risk_overview_children", "permission risk_index_view", false),

        // ---- M63 edit tools (T354). Each rule covers the read the tool makes first and the write, and the third line's
        // read-only rule that every API policy carries. Excluded fields and states: spec "Implementation notes (M63)".
        // GET /Risks (RequireRiskmanagement), GET /Risks/Exists and PUT /Risks/{id} (RequireSubmitRisk).
        new ReviewedAgentTool("update_risk", RiskRule + " and claim submit_risks" + NotThirdLine, true),
        // PUT /Vulnerabilities/{id}/status: class vulnerabilities + vulnerabilities_update.
        new ReviewedAgentTool("update_finding_status",
            "permission vulnerabilities and permission vulnerabilities_update" + NotThirdLine, true),
        // PUT /Vulnerabilities/{id} + POST {id}/RisksAssociate: vulnerabilities + vulnerabilities_create; GET /Teams any user.
        new ReviewedAgentTool("update_finding_assignment",
            "permission vulnerabilities and permission vulnerabilities_create" + NotThirdLine, true),
        // POST /Vulnerabilities/{id}/Actions: the class rule only.
        new ReviewedAgentTool("add_finding_note", "permission vulnerabilities" + NotThirdLine, true),
        // PUT /Incidents/{id}: class incident_management (GET /Incidents also needs FaceID when on).
        new ReviewedAgentTool("update_incident", "permission incident_management" + NotThirdLine, true),
        // PUT runs/{id}: RequireAssessmentAccess.
        new ReviewedAgentTool("comment_assessment_run", AssessmentRule + NotThirdLine, true),
        // M88 (T562, T563, S74 D1, D2): PATCH runs/{runId}/answers, POST /Assessments/{id}/runs and the run, structure and
        // answer reads (RequireAssessmentAccess; GET /Entities a valid user, GET /Hosts only when a host is named). Every
        // write always waits for the user; only the run creation spends the write budget (O3).
        new ReviewedAgentTool("answer_assessment_question", AssessmentRule + NotThirdLine, true, AlwaysConfirms: true),
        new ReviewedAgentTool("create_assessment_run", AssessmentRule + NotThirdLine, true, AlwaysConfirms: true),
        // M88 (T564, S74 D2, D6, O2): the same reads, GET runs/{runId}/questions/{qid}/entity-options per entity item, PATCH
        // runs/{runId}/answers and PUT runs/{runId}/questions/{qid}/comment (both RequireAssessmentAccess). One dialog per
        // batch of up to 50, always; no write budget spent.
        new ReviewedAgentTool("answer_assessment_questions", AssessmentRule + NotThirdLine, true, AlwaysConfirms: true),
        // M88 (T565, S74 D9): the run reads, GET runs/{runId}/evidence, GET /Files/Types, GET /Files/{name}, POST
        // /Files/local/chunk (valid user) and POST runs/{runId}/questions/{qid}/evidence (RequireAssessmentAccess). The second
        // tool that reads the disk — one local PDF through the T522 reader — and a creation: always confirmed, one write per attempt.
        new ReviewedAgentTool("attach_assessment_evidence", AssessmentRule + NotThirdLine, true, AlwaysConfirms: true),
        // M88 (T568, S74 O1): the run, structure, answer and evidence reads and POST runs/{runId}/submit
        // (RequireAssessmentAccess, and POST /Vulnerabilities' rule for a run that raises findings — asked for always here).
        // It creates findings: always confirmed with two boxes, one write each.
        new ReviewedAgentTool("submit_assessment_run",
            AssessmentRule + " and permission vulnerabilities and permission vulnerabilities_create" + NotThirdLine, true,
            AlwaysConfirms: true),
        // PUT /Entities/{id}: [PermissionAuthorize(entities_manage)].
        new ReviewedAgentTool("update_entity_fields", "permission entities_manage" + NotThirdLine, true),
        // PUT /Hosts/{id}: class hosts + hosts_create.
        new ReviewedAgentTool("update_host_fields", "permission hosts and permission hosts_create" + NotThirdLine, true),

        // ---- T354 remainder. Creations always wait for the user (IAgentEditTool.CreatesItems); no person field is set
        // by the agent. POST /Risks + /Risks/{id}/Scoring + GET /Risks/Exists (RequireSubmitRisk), GET /Risks/ScoreValue
        // and GET /Risks (RequireRiskmanagement), the category and source lists (valid user).
        new ReviewedAgentTool("create_risk", RiskRule + " and claim submit_risks" + NotThirdLine, true, AlwaysConfirms: true),
        // GET /Incidents/NextSequence and POST /Incidents: class incident_management, as PUT.
        new ReviewedAgentTool("create_incident", "permission incident_management" + NotThirdLine, true, AlwaysConfirms: true),
        // POST /Incidents/{id}/Timeline (new, T354): class incident_management, as PUT; GET /Incidents first.
        new ReviewedAgentTool("add_incident_timeline_entry", "permission incident_management" + NotThirdLine, true),

        // ---- M72 (T464) risk review. The lists: GET /Risks/CloseReasons, /Probabilities, /Impacts and /Users/Listings need
        // a valid user; kept at the risk module's rule (stricter), and the people list (personal data) never the third line.
        new ReviewedAgentTool("list_risk_review_options", RiskRule, false),
        new ReviewedAgentTool("list_risk_assignees", RiskRule + NotThirdLine, false),
        // The review tools: every write waits for the user (AlwaysConfirms, outside the write budget). Rules: the AND of
        // every route each calls (AgentWritePermissions), plus not the third line.
        new ReviewedAgentTool("update_risk_classification", RiskRule + " and claim submit_risks" + NotThirdLine, true,
            AlwaysConfirms: true),
        new ReviewedAgentTool("close_risk", RiskRule + " and permission close_risks" + NotThirdLine, true, AlwaysConfirms: true),
        new ReviewedAgentTool("set_risk_response_plan",
            RiskRule + " and claim submit_risks and permission incident-response-plans" + NotThirdLine, true, AlwaysConfirms: true),

        // ---- M72 (T464) ATT&CK techniques. GET /ExploitationSignals/Risks/{id}/Techniques and GET /Risks:
        // RequireRiskmanagement, mirrored exactly (reads: the third line may read). The catalogue routes (Attack/Status,
        // Attack/Techniques): RequireValidUser — public MITRE data — mirrored exactly (S62 human gate 2: ESI to confirm).
        new ReviewedAgentTool("get_risk_techniques", RiskRule, false),
        new ReviewedAgentTool("search_attack_techniques", "signed-in user", false),
        // POST and DELETE /ExploitationSignals/Risks/{id}/Techniques: RequireRiskmanagement on the server; the tools take
        // the update_risk rule, stricter on purpose (spec M72 table), and every write waits for the user.
        new ReviewedAgentTool("add_risk_techniques", RiskRule + " and claim submit_risks" + NotThirdLine, true,
            AlwaysConfirms: true),
        new ReviewedAgentTool("unlink_risk_techniques", RiskRule + " and claim submit_risks" + NotThirdLine, true,
            AlwaysConfirms: true),

        // ---- M77 (T498, S67) a risk's mitigation plan. GET /Mitigations/Strategies, /Efforts and /Costs: the class's
        // RequireMitigation with RequireValidUser on the action — mirrored exactly; a read.
        new ReviewedAgentTool("list_risk_mitigation_options", MitigationRule, false),
        // GET /Risks, /Risks/{id}/Scoring, /Entity and /Mitigation (RequireRiskmanagement), the lists (RequireMitigation) and
        // POST /Mitigations (RequireMitigation + RequirePlanMitigations: the Administrator role or plan_mitigations).
        new ReviewedAgentTool("plan_risk_mitigation",
            RiskRule + " and role Administrator or permission plan_mitigations" + NotThirdLine, true, AlwaysConfirms: true),
        // GET /Risks and /Risks/{id}/Mitigation (RequireRiskmanagement), the lists and PUT /Mitigations/{id} (the class's
        // RequireMitigation only).
        new ReviewedAgentTool("update_risk_mitigation", RiskRule + " and " + MitigationRule + NotThirdLine, true,
            AlwaysConfirms: true),

        // ---- M77 (T499, S67) the gate state of a risk. GET /Risks and GET /RiskFlags/Risks/{id}
        // (RiskFlagsController.ReadPolicy = RequireRiskmanagement), mirrored exactly; a read.
        new ReviewedAgentTool("get_risk_flags", RiskRule, false),
        // PUT /RiskFlags/Risks/{id}/Flags/{code}: RequireRiskmanagement (ReadPolicy). Only ever raises a condition; the
        // re-derivation, the decisions and the withdrawal of a Gate A condition are not offered to an agent.
        new ReviewedAgentTool("declare_risk_flag", RiskRule + NotThirdLine, true, AlwaysConfirms: true),
        // M108 (T663, S80): the same reads and POST …/Flags/{code}/Withdraw (DecisionPolicy = RequireMgmtReviewAccess: any
        // review_* claim). Never a Gate A condition (1, 2, 3, 12) nor the sensitive-data flag (5): refused by code.
        new ReviewedAgentTool("retract_risk_flag", RiskRule +
            " and any of review_insignificant, review_low, review_medium, review_high, review_veryhigh" + NotThirdLine, true,
            AlwaysConfirms: true),
        // POST /Risks/{id}/RequestReview (RiskGovernanceController, RequireRiskmanagement) and the risk version's reads.
        new ReviewedAgentTool("request_risk_review", RiskRule + NotThirdLine, true, AlwaysConfirms: true),

        // ---- M78 (T501) incident response plans. GET /IncidentResponsePlans/{id}, /{id}/Tasks and /{id}/Dependencies: the
        // class's [PermissionAuthorize(irp)], mirrored exactly; a read.
        new ReviewedAgentTool("list_response_plan_tasks", "permission " + PlanPermission, false),
        // GET /Risks, /Scoring, /Entity (RequireRiskmanagement), POST /IncidentResponsePlans (irp) and PATCH
        // /Risks/{id}/IncidentResponsePlan/{planId} (RequireRiskmanagement + irp): set_risk_response_plan's rule, submit_risks
        // included (stricter). A creation: always confirmed, and it counts against the write budget (T354).
        new ReviewedAgentTool("create_response_plan",
            RiskRule + " and claim submit_risks and permission " + PlanPermission + NotThirdLine, true, AlwaysConfirms: true),
        // PUT /IncidentResponsePlans/{id}, POST and PUT /{id}/Tasks, POST and DELETE …/Dependencies: the class rule only.
        // Every write confirmed: a plan is approved by people, and a new task raises the task-assigned notification.
        new ReviewedAgentTool("update_response_plan", "permission " + PlanPermission + NotThirdLine, true, AlwaysConfirms: true),
        new ReviewedAgentTool("add_response_plan_task", "permission " + PlanPermission + NotThirdLine, true, AlwaysConfirms: true),
        new ReviewedAgentTool("update_response_plan_task", "permission " + PlanPermission + NotThirdLine, true,
            AlwaysConfirms: true),
        // GET /Incidents and GET and POST /Incidents/{id}/IncidentResponsePlans (incident_management), GET
        // /IncidentResponsePlans/Approved and /{id}/Tasks (irp): starting a plan e-mails every task's assignee a report link.
        new ReviewedAgentTool("start_response_plan_execution",
            "permission incident_management and permission " + PlanPermission + NotThirdLine, true, AlwaysConfirms: true),

        // ---- M79 (T506–T508) the entity structure. GET /Entities and /Entities/Configuration need a valid user; POST, PUT
        // and DELETE /Entities[/{id}] are [PermissionAuthorize(entities_manage)], and the server checks the subtree scope
        // (T241/T292), the parent cycle and the risk-context rule. Creations and the move always confirm; the deletion
        // always confirms with acknowledgement boxes and is the one reviewed exception to S55's "never exposed: delete".
        new ReviewedAgentTool("create_entity", "permission entities_manage" + NotThirdLine, true, AlwaysConfirms: true),
        new ReviewedAgentTool("create_entities", "permission entities_manage" + NotThirdLine, true, AlwaysConfirms: true),
        new ReviewedAgentTool("move_entity", "permission entities_manage" + NotThirdLine, true, AlwaysConfirms: true),
        new ReviewedAgentTool("delete_entity", "permission entities_manage" + NotThirdLine, true, AlwaysConfirms: true),
        // M79 (T521): GET /Entities, /Entities/{id}/Documents, /Files/{name}, /Files/Types, /Files/local/id and POST
        // /Files/local/chunk (valid user), POST /Entities/{id}/Documents (entities_manage, the server's scope and type
        // check). The first tool that reads the disk — one PDF of the user's intake folder — and a creation: always confirmed.
        new ReviewedAgentTool("attach_entity_document", "permission entities_manage" + NotThirdLine, true, AlwaysConfirms: true),
        // T559: GET /Entities and /Entities/Configuration (valid user) and PUT /Entities/{id} (entities_manage, the server's
        // subtree scope check). An application link changes what the risk overview counts under the entity, so every write
        // waits for the user, whatever the lease — as move_entity — and spends no write budget (M72 D1).
        new ReviewedAgentTool("link_entity_applications", "permission entities_manage" + NotThirdLine, true, AlwaysConfirms: true),
        new ReviewedAgentTool("unlink_entity_applications", "permission entities_manage" + NotThirdLine, true, AlwaysConfirms: true),
        // T573 (S75 D6, D7): the same routes as T559. The field records accountability and its value is a person, so every
        // write waits for the user whatever the lease, and spends no write budget (M72 D1).
        new ReviewedAgentTool("assign_entity_responsible", "permission entities_manage" + NotThirdLine, true, AlwaysConfirms: true),
        new ReviewedAgentTool("unassign_entity_responsible", "permission entities_manage" + NotThirdLine, true, AlwaysConfirms: true),
        // T575 (S75 amendment): create_entity's routes (GET /Entities, /Entities/Configuration, POST /Entities: entities_manage,
        // the server's subtree scope). A person's record by name only: a creation, so always confirmed and it spends the budget.
        new ReviewedAgentTool("create_person", "permission entities_manage" + NotThirdLine, true, AlwaysConfirms: true),

        // ---- M87 (T551–T553, S73) the structure of an assessment. Every route is on AssessmentsController, whose class
        // policy is RequireAssessmentAccess (the claim, no role): the read takes the claim alone, as the four assessment reads
        // do; every write also refuses the third line (D1) and always waits for the user (D3). The two creating tools spend
        // the write budget once; the others none. delete_assessment_question and delete_assessment_option are the two
        // reviewed deletions beyond delete_entity, each always confirmed with acknowledgement boxes (D9).
        new ReviewedAgentTool("get_assessment_structure", AssessmentRule, false),
        new ReviewedAgentTool("update_assessment", AssessmentRule + NotThirdLine, true, AlwaysConfirms: true),
        new ReviewedAgentTool("create_assessment_questions", AssessmentRule + NotThirdLine, true, AlwaysConfirms: true),
        new ReviewedAgentTool("update_assessment_question", AssessmentRule + NotThirdLine, true, AlwaysConfirms: true),
        new ReviewedAgentTool("arrange_assessment_questions", AssessmentRule + NotThirdLine, true, AlwaysConfirms: true),
        new ReviewedAgentTool("delete_assessment_question", AssessmentRule + NotThirdLine, true, AlwaysConfirms: true),
        new ReviewedAgentTool("add_assessment_options", AssessmentRule + NotThirdLine, true, AlwaysConfirms: true),
        new ReviewedAgentTool("update_assessment_option", AssessmentRule + NotThirdLine, true, AlwaysConfirms: true),
        new ReviewedAgentTool("delete_assessment_option", AssessmentRule + NotThirdLine, true, AlwaysConfirms: true),

        // ---- M89 (T576–T578, S76) a risk's entity and its links. Every write always waits for the user and spends no write
        // budget (D9). T576: PUT /Risks/{id} (RequireSubmitRisk), PUT and DELETE /Risks/{id}/Entity and the risk reads
        // (RequireRiskmanagement): the update_risk rule, stricter than DELETE for unlink_risk_from_entity (D3).
        new ReviewedAgentTool("set_risk_entity", RiskRule + " and claim submit_risks" + NotThirdLine, true, AlwaysConfirms: true),
        new ReviewedAgentTool("unlink_risk_from_entity", RiskRule + " and claim submit_risks" + NotThirdLine, true, AlwaysConfirms: true),
        // T577 (S72 D9): POST and DELETE /Assessments/runs/{runId}[/answers/{answerId}]/risks/{riskId} and the run reads
        // (RequireAssessmentAccess + RequireRiskmanagement), GET /Risks (RequireRiskmanagement).
        new ReviewedAgentTool("link_risk_to_assessment_run", AssessmentRiskRule + NotThirdLine, true, AlwaysConfirms: true),
        new ReviewedAgentTool("unlink_risk_from_assessment_run", AssessmentRiskRule + NotThirdLine, true, AlwaysConfirms: true),
        new ReviewedAgentTool("link_risk_to_assessment_answer", AssessmentRiskRule + NotThirdLine, true, AlwaysConfirms: true),
        new ReviewedAgentTool("unlink_risk_from_assessment_answer", AssessmentRiskRule + NotThirdLine, true, AlwaysConfirms: true),
        // T578 (S76 D4): POST and DELETE /Vulnerabilities/{id}/Risks/{riskId} (class vulnerabilities + vulnerabilities_create
        // + RequireRiskmanagement), GET /Vulnerabilities/{id} (vulnerabilities), GET /Risks (RequireRiskmanagement).
        new ReviewedAgentTool("link_risk_to_finding", FindingRiskRule + NotThirdLine, true, AlwaysConfirms: true),
        new ReviewedAgentTool("unlink_risk_from_finding", FindingRiskRule + NotThirdLine, true, AlwaysConfirms: true),
        // T667 (S80): the three finding edits for up to 50 findings — each the same routes, so the same rule, as its
        // single-item tool above; one approval for the whole batch, always shown, outside the budget.
        new ReviewedAgentTool("update_findings_status",
            "permission vulnerabilities and permission vulnerabilities_update" + NotThirdLine, true, AlwaysConfirms: true),
        new ReviewedAgentTool("update_findings_assignment",
            "permission vulnerabilities and permission vulnerabilities_create" + NotThirdLine, true, AlwaysConfirms: true),
        new ReviewedAgentTool("add_findings_note", "permission vulnerabilities" + NotThirdLine, true, AlwaysConfirms: true),
        // T668 (S80): link_risk_to_finding and unlink_risk_from_finding for up to 50 pairs — the same routes and rule.
        new ReviewedAgentTool("link_risks_to_findings", FindingRiskRule + NotThirdLine, true, AlwaysConfirms: true),
        new ReviewedAgentTool("unlink_risks_from_findings", FindingRiskRule + NotThirdLine, true, AlwaysConfirms: true),

        // ---- M91 (T597–T599, S78) a host's whole life. Every write always waits for the user (S78 D2). T597: GET /Hosts
        // (class hosts), GET /Teams and GET /Entities/{id} (valid user), POST /Hosts ([PermissionAuthorize(hosts_create)]) —
        // a creation, so it also spends the write budget.
        new ReviewedAgentTool("create_host", "permission hosts and permission hosts_create" + NotThirdLine, true, AlwaysConfirms: true),
        // T598: the same reads and PUT /Hosts/{id} (hosts_create): outside the budget, as every reviewed change.
        new ReviewedAgentTool("update_host", "permission hosts and permission hosts_create" + NotThirdLine, true, AlwaysConfirms: true),
        // T599: GET /Hosts, /Hosts/{id}/Services and /Hosts/{id}/VulnerabilitySummary (class hosts) and DELETE /Hosts/{id}
        // ([PermissionAuthorize(hosts_delete)]): a reviewed deletion, with acknowledgement boxes (S78 D7).
        new ReviewedAgentTool("delete_host", "permission hosts and permission hosts_delete" + NotThirdLine, true, AlwaysConfirms: true),

        // ---- M97 (S80) a risk deleted, a mitigation task cancelled. T627: GET /Risks, /Scoring, /Entity, /Mitigation,
        // /MitigationTasks, /Acceptances, /Vulnerabilities and the risk's flags, decisions and techniques
        // (RequireRiskmanagement), GET /Risks/{id}/MgmtReviews (RequireMgmtReviewAccess, never skipped: every review is
        // counted) and DELETE /Risks/{id} and /Scoring (RequireDeleteRisk: the Admin role claim or delete_risk).
        new ReviewedAgentTool("delete_risk",
            RiskRule + " and permission delete_risk and any of review_insignificant, review_low, review_medium, review_high, " +
            "review_veryhigh" + NotThirdLine, true, AlwaysConfirms: true),
        // T628: GET /Risks and /Risks/{id}/MitigationTasks (RequireRiskmanagement) and PUT /MitigationTasks/{id}
        // (RequirePlanMitigations) — plan_risk_mitigation's rule; a change of status, never a deletion (D8).
        new ReviewedAgentTool("cancel_mitigation_task",
            RiskRule + " and role Administrator or permission plan_mitigations" + NotThirdLine, true, AlwaysConfirms: true),

        // ---- M98 (S80) an incident, a response plan and a plan's task deleted, each a reviewed deletion with boxes.
        // T629: GET /Incidents, /Incidents/{id}/IncidentResponsePlans and /Attachments and DELETE /Incidents/{id}: the
        // class's incident_management only, the Incidents screen's delete.
        new ReviewedAgentTool("delete_incident", "permission incident_management" + NotThirdLine, true, AlwaysConfirms: true),
        // T630: GET /IncidentResponsePlans/{id}, /Tasks, /Executions and the attachments (irp), GET /Risks
        // (RequireRiskmanagement: the risks pointing to the plan; the Risks screen is the one that deletes a plan) and DELETE
        // /IncidentResponsePlans/{id} (irp + [PermissionAuthorize(irp-delete)]).
        new ReviewedAgentTool("delete_response_plan",
            RiskRule + " and permission " + PlanPermission + " and permission irp-delete" + NotThirdLine, true,
            AlwaysConfirms: true),
        // T631: GET /IncidentResponsePlans/{id}, /Tasks, /Dependencies, /Executions and the task's attachments and DELETE
        // /{id}/Tasks/{taskId} (irp + [PermissionAuthorize(irp-delete)], T658): the plan window's task delete.
        new ReviewedAgentTool("delete_response_plan_task",
            "permission " + PlanPermission + " and permission irp-delete" + NotThirdLine, true, AlwaysConfirms: true),
        // T633: GET /Entities and /Entities/Configuration (valid user) and PUT /Entities/{id} (entities_manage): the
        // Entities screen's person form, always confirmed and outside the write budget.
        new ReviewedAgentTool("update_person", "permission entities_manage" + NotThirdLine, true, AlwaysConfirms: true),
        // T634: DELETE /Entities/{id} (entities_manage) after GET /Incidents (incident_management) and the plans, their
        // tasks and executions (irp), which establish the refusals: stricter than the route, on purpose.
        new ReviewedAgentTool("delete_person",
            "permission entities_manage and permission incident_management and permission " + PlanPermission + NotThirdLine,
            true, AlwaysConfirms: true),
        // T635: GET /Vulnerabilities/{id}, /history and /Filtered and the finding's techniques (vulnerabilities) and DELETE
        // /Vulnerabilities/{id} ([PermissionAuthorize(vulnerabilities_delete)]), the Findings screen's delete: a reviewed
        // deletion with boxes. get_finding reads what it counts only for a user who holds this rule.
        new ReviewedAgentTool("delete_finding", "permission vulnerabilities and permission vulnerabilities_delete" + NotThirdLine,
            true, AlwaysConfirms: true),
        // T636 (O2): GET /Vulnerabilities/Filtered and /{id} (vulnerabilities), /Technologies, /Teams and /Entities/{id} (valid
        // user), /Hosts for a host named (hosts: the server's refusal) and POST /Vulnerabilities (vulnerabilities_create), the
        // Findings screen's Add: a creation, so it also spends the write budget. No import marker is ever sent.
        new ReviewedAgentTool("create_finding", "permission vulnerabilities and permission vulnerabilities_create" + NotThirdLine,
            true, AlwaysConfirms: true),
        // T636: the same reads and PUT /Vulnerabilities/{id} (vulnerabilities_create), the screen's Edit without its status,
        // team, analyst and risks; always confirmed and outside the write budget.
        new ReviewedAgentTool("update_finding_fields",
            "permission vulnerabilities and permission vulnerabilities_create" + NotThirdLine, true, AlwaysConfirms: true),

        // ---- M100 (S80) an assessment created, and an assessment or a run deleted. Every route is on AssessmentsController
        // or the run's risk-link and evidence controllers, whose class policy is RequireAssessmentAccess (the claim, no role).
        // T637: GET and POST /Assessments, the Assessments screen's create — a creation, so it also spends the write budget.
        new ReviewedAgentTool("create_assessment", AssessmentRule + NotThirdLine, true, AlwaysConfirms: true),
        // T638: GET /Assessments, /{id}/questions, /{id}/structure/usage and /{id}/runs and DELETE /Assessments/{id}, the
        // screen's delete (one transaction server side): a reviewed deletion with boxes. get_assessment_structure reads what
        // it counts only for a user who holds this rule.
        new ReviewedAgentTool("delete_assessment", AssessmentRule + NotThirdLine, true, AlwaysConfirms: true),
        // T639: the run's reads and DELETE /Assessments/{id}/runs/{runId}, the runs list's delete; get_assessment_run_answers
        // reads what it counts only for a user who holds this rule.
        new ReviewedAgentTool("delete_assessment_run", AssessmentRule + NotThirdLine, true, AlwaysConfirms: true),

        // ---- M102 (S80 D1, D4, D8, D9) the risk-level registers of the Risk Governance workspace, written. Every one always
        // confirms; the reads each makes first are RequireRiskmanagement, the rule of its read tool.
        // T642: GET /TailRisk/Correlations and /Risks, PUT /TailRisk/Correlations and DELETE /TailRisk/Correlations/{id}
        // (TailRiskController.WritePolicy = RequireSubmitRisk: the claim alone).
        new ReviewedAgentTool("save_risk_correlation", SubmitRiskRule, true, AlwaysConfirms: true),
        new ReviewedAgentTool("delete_risk_correlation", SubmitRiskRule, true, AlwaysConfirms: true),
        // T643: GET /Monitoring/Kris, POST /Monitoring/Kris, PUT /Monitoring/Kris/{id} and POST /Monitoring/Kris/{id}/Retire
        // (RequireAdminOnly): an indicator's definition is an administrator's.
        new ReviewedAgentTool("create_kri", KriDefinitionRule, true, AlwaysConfirms: true),
        new ReviewedAgentTool("update_kri", KriDefinitionRule, true, AlwaysConfirms: true),
        new ReviewedAgentTool("retire_kri", KriDefinitionRule, true, AlwaysConfirms: true),
        // T644: GET /Monitoring/Kris/{id}, POST …/Readings and …/Readings/{readingId}/Void, PUT and DELETE …/Risks/{riskId}
        // (RequireSubmitRisk).
        new ReviewedAgentTool("record_kri_reading", SubmitRiskRule, true, AlwaysConfirms: true),
        new ReviewedAgentTool("void_kri_reading", SubmitRiskRule, true, AlwaysConfirms: true),
        new ReviewedAgentTool("link_kri_risk", SubmitRiskRule, true, AlwaysConfirms: true),
        new ReviewedAgentTool("unlink_kri_risk", SubmitRiskRule, true, AlwaysConfirms: true),
        // T645: GET /Monitoring/Reassessment/Events, /RiskArchive/Risks/{riskId} and /Backtesting/Incidents/{id}
        // (RequireRiskmanagement), POST /Monitoring/Reassessment/Events and …/{eventId}/Risks (RequireSubmitRisk).
        new ReviewedAgentTool("declare_reassessment_event", SubmitRiskRule, true, AlwaysConfirms: true),
        new ReviewedAgentTool("add_reassessment_event_risks", SubmitRiskRule, true, AlwaysConfirms: true),
        // T646: GET and PUT /Backtesting/Incidents/{incidentId} (RequireRiskmanagement; RequireSubmitRisk).
        new ReviewedAgentTool("assess_incident_backtest", SubmitRiskRule, true, AlwaysConfirms: true),
        // T659: GET /RiskArchive/Risks/{riskId} (RequireRiskmanagement), POST /RiskArchive/Risks/{riskId} and …/Reopen
        // (RequireCloseRisk): close_risk's rule. The archive's own review (RequireMgmtReviewAccess) is a sign-off, no tool.
        new ReviewedAgentTool("archive_risk", RiskRule + " and permission close_risks" + NotThirdLine, true, AlwaysConfirms: true),
        new ReviewedAgentTool("reopen_risk_archive", RiskRule + " and permission close_risks" + NotThirdLine, true, AlwaysConfirms: true),
        // T647, T648 (M103): GET /RiskCommittees, /RiskCommittees/{id} and /RiskCommittees/Decisions (RequireRiskmanagement),
        // POST /RiskCommittees, PUT /RiskCommittees/{id}, POST …/Retire, PUT and DELETE …/Members/{userId} (RequireAdminOnly).
        // Opening or withdrawing a decision (RequireMgmtReviewAccess) and voting (a valid user) are no tool (S80 D5, O5).
        new ReviewedAgentTool("create_committee", CommitteeRule, true, AlwaysConfirms: true),
        new ReviewedAgentTool("update_committee", CommitteeRule, true, AlwaysConfirms: true),
        new ReviewedAgentTool("retire_committee", CommitteeRule, true, AlwaysConfirms: true),
        new ReviewedAgentTool("add_committee_member", CommitteeRule, true, AlwaysConfirms: true),
        new ReviewedAgentTool("remove_committee_member", CommitteeRule, true, AlwaysConfirms: true),
        // T649, T650 (M104): GET /ThirdParties and /ThirdParties/{id} (RequireThirdPartyRead, which the permission below opens),
        // POST /ThirdParties, PUT and DELETE /ThirdParties/{id}, PUT and DELETE /ThirdParties/{id}/Links/{entityId}
        // ([PermissionAuthorize("third_party_manage")]). Its assessments and bills of materials have no tool (T651, S80 O5).
        new ReviewedAgentTool("create_third_party", ThirdPartyWriteRule, true, AlwaysConfirms: true),
        new ReviewedAgentTool("update_third_party", ThirdPartyWriteRule, true, AlwaysConfirms: true),
        new ReviewedAgentTool("delete_third_party", ThirdPartyWriteRule, true, AlwaysConfirms: true),
        new ReviewedAgentTool("link_third_party", ThirdPartyWriteRule, true, AlwaysConfirms: true),
        new ReviewedAgentTool("unlink_third_party", ThirdPartyWriteRule, true, AlwaysConfirms: true),
        // T652–T654 (M105): GET /DataCatalogue/Records/{entityId}, /Requirements, /Dpias and /Dpias/{id}
        // (RequireDataCatalogueRead, which the permission below opens); PUT /DataCatalogue/Records/{entityId}, POST, PUT and
        // DELETE /DataCatalogue/Requirements[/{id}], POST and PUT /DataCatalogue/Dpias[/{id}], PUT and DELETE
        // /DataCatalogue/Dpias/{id}/Links/{entityId} and POST /DataCatalogue/Dpias/{id}/Retire
        // ([PermissionAuthorize("data_catalogue_manage")]). POST /DataCatalogue/Dpias/{id}/Approve, under the same permission, is
        // a sign-off and no tool (S80 D5, D8).
        new ReviewedAgentTool("save_data_catalogue_record", DataCatalogueWriteRule, true, AlwaysConfirms: true),
        new ReviewedAgentTool("create_legal_requirement", DataCatalogueWriteRule, true, AlwaysConfirms: true),
        new ReviewedAgentTool("update_legal_requirement", DataCatalogueWriteRule, true, AlwaysConfirms: true),
        new ReviewedAgentTool("delete_legal_requirement", DataCatalogueWriteRule, true, AlwaysConfirms: true),
        new ReviewedAgentTool("create_dpia", DataCatalogueWriteRule, true, AlwaysConfirms: true),
        new ReviewedAgentTool("update_dpia", DataCatalogueWriteRule, true, AlwaysConfirms: true),
        new ReviewedAgentTool("link_dpia", DataCatalogueWriteRule, true, AlwaysConfirms: true),
        new ReviewedAgentTool("unlink_dpia", DataCatalogueWriteRule, true, AlwaysConfirms: true),
        new ReviewedAgentTool("retire_dpia", DataCatalogueWriteRule, true, AlwaysConfirms: true),
        // T655, T656 (M106): GET /AiModels, /AiModels/{id} and /AiModels/{id}/Readings (RequireAiGovernanceRead, which the
        // permission below opens); POST /AiModels, PUT /AiModels/{id}, POST /AiModels/{id}/Retire, PUT /AiModels/{id}/Data, POST
        // /AiModels/{id}/Readings and …/Readings/{readingId}/Void ([PermissionAuthorize("ai_governance_manage")]). POST
        // /AiModels/{id}/Overrides and …/Overrides/{overrideId}/Void, under the same permission, record a person's own decision
        // against a model's output: no tool (S80 O5, TestNoToolOverridesAnAiModelReading).
        new ReviewedAgentTool("create_ai_model", AiModelWriteRule, true, AlwaysConfirms: true),
        new ReviewedAgentTool("update_ai_model", AiModelWriteRule, true, AlwaysConfirms: true),
        new ReviewedAgentTool("set_ai_model_data", AiModelWriteRule, true, AlwaysConfirms: true),
        new ReviewedAgentTool("retire_ai_model", AiModelWriteRule, true, AlwaysConfirms: true),
        new ReviewedAgentTool("record_ai_model_reading", AiModelWriteRule, true, AlwaysConfirms: true),
        new ReviewedAgentTool("void_ai_model_reading", AiModelWriteRule, true, AlwaysConfirms: true),
        // GET /Risks, PUT and DELETE /AiModels/{id}/Risks/{riskId} (RiskPolicy = RequireRiskmanagement): linking edits the risk.
        // The inventory's permission is asked too, stricter than the route.
        new ReviewedAgentTool("link_ai_model_risk", AiModelRiskLinkRule, true, AlwaysConfirms: true),
        new ReviewedAgentTool("unlink_ai_model_risk", AiModelRiskLinkRule, true, AlwaysConfirms: true),

        // ---- M108 (S80) the records inside a record. T660: GET /Entities and /Entities/{id}/Documents (valid user) and DELETE
        // /Entities/{id}/Documents/{name} ([PermissionAuthorize(entities_manage)]): a reviewed deletion with a box. The list is
        // above, with the entity reads; retract_risk_flag (T663) with the gate tools.
        new ReviewedAgentTool("delete_entity_document", "permission entities_manage" + NotThirdLine, true, AlwaysConfirms: true),
        // T661: the run, question, answer and evidence reads and DELETE runs/{runId}/questions/{qid}/evidence/{name}
        // (RequireAssessmentAccess; the server adds the uploader or an administrator): a reviewed deletion with boxes.
        new ReviewedAgentTool("delete_assessment_evidence", AssessmentRule + NotThirdLine, true, AlwaysConfirms: true),
        // T662: GET /Incidents, GET, PUT and DELETE /Incidents/{id}/Timeline[/{entryId}] (class incident_management; the server
        // adds the entry's author, with no exception): a correction and a reviewed deletion, both always confirmed.
        new ReviewedAgentTool("update_incident_timeline_entry", "permission incident_management" + NotThirdLine, true,
            AlwaysConfirms: true),
        new ReviewedAgentTool("delete_incident_timeline_entry", "permission incident_management" + NotThirdLine, true,
            AlwaysConfirms: true),

        // ---- M101 (S80 D4) the Risk Governance workspace, read. Each rule is the read policy of the section's routes, the
        // same audience the workspace shows the section to (Track9WorkspaceAccess); a read, so the third line may run it.
        // A risk-level read that names risks by id also reads GET /Risks (the same rule) to classify them, and only while a
        // data-classification policy is active (T362).
        // T640, the six computed sections. GET /RiskFlags/TopRisks, /RiskFlags/Catalogue and /RiskFlags/Flagged
        // (RiskFlagsController.ReadPolicy = RequireRiskmanagement).
        new ReviewedAgentTool("get_top_risks", RiskRule, false),
        new ReviewedAgentTool("list_flagged_risks", RiskRule, false),
        // GET /Risks (the candidates the screen offers) and POST /TreatmentEconomics/Portfolio, a computation that writes
        // nothing (RequireRiskmanagement on both).
        new ReviewedAgentTool("get_treatment_portfolio", RiskRule, false),
        // GET /Risks and POST /TailRisk/Portfolio, likewise a computation (RequireRiskmanagement).
        new ReviewedAgentTool("get_portfolio_exposure", RiskRule, false),
        // GET /Monitoring/Metrics (MonitoringController read policy, RequireRiskmanagement).
        new ReviewedAgentTool("get_methodology_metrics", RiskRule, false),
        // GET /ThirdParties/Concentration and GET /ThirdParties (RequireThirdPartyRead).
        new ReviewedAgentTool("get_supplier_concentration", ThirdPartyReadRule, false),
        // T641, the records of the eleven editable sections. GET /TailRisk/Correlations (RequireRiskmanagement).
        new ReviewedAgentTool("list_risk_correlations", RiskRule, false),
        // GET /Monitoring/Kris and /Kris/{id} (RequireRiskmanagement).
        new ReviewedAgentTool("list_kris", RiskRule, false),
        new ReviewedAgentTool("get_kri", RiskRule, false),
        // GET /Monitoring/Reassessment/Events and /Triggers (RequireRiskmanagement).
        new ReviewedAgentTool("list_reassessment_events", RiskRule, false),
        new ReviewedAgentTool("list_reassessment_triggers", RiskRule, false),
        // GET /RiskArchive/Risks and /RiskArchive/Risks/{riskId} (RequireRiskmanagement).
        new ReviewedAgentTool("list_risk_archives", RiskRule, false),
        // GET /Backtesting and /Backtesting/Incidents/{incidentId} (RequireRiskmanagement).
        new ReviewedAgentTool("list_incident_backtests", RiskRule, false),
        new ReviewedAgentTool("get_incident_backtest", RiskRule, false),
        // GET /RiskCommittees, /RiskCommittees/{id} and /RiskCommittees/Decisions (RequireRiskmanagement).
        new ReviewedAgentTool("list_committees", RiskRule, false),
        new ReviewedAgentTool("get_committee", RiskRule, false),
        // GET /ThirdParties and /ThirdParties/{id} (RequireThirdPartyRead).
        new ReviewedAgentTool("list_third_parties", ThirdPartyReadRule, false),
        new ReviewedAgentTool("get_third_party", ThirdPartyReadRule, false),
        // GET /DataCatalogue/Records, /Records/{entityId}, /Requirements, /Dpias and /Dpias/{id} (RequireDataCatalogueRead).
        new ReviewedAgentTool("list_data_records", DataCatalogueReadRule, false),
        new ReviewedAgentTool("get_data_record", DataCatalogueReadRule, false),
        new ReviewedAgentTool("list_legal_requirements", DataCatalogueReadRule, false),
        new ReviewedAgentTool("list_dpias", DataCatalogueReadRule, false),
        new ReviewedAgentTool("get_dpia", DataCatalogueReadRule, false),
        // GET /AiModels, /AiModels/{id} and /AiModels/{id}/Readings (RequireAiGovernanceRead). While a policy is active
        // get_ai_model also reads GET /Risks to classify the risks it names; refused there, it withholds them all.
        new ReviewedAgentTool("list_ai_models", AiModelReadRule, false),
        new ReviewedAgentTool("get_ai_model", AiModelReadRule, false)
    }.ToDictionary(t => t.Name, StringComparer.Ordinal);

    /// <summary>M101: <c>RequireThirdPartyRead</c> (<see cref="AgentToolPermission.RegisterRead"/>).</summary>
    private const string ThirdPartyReadRule = "role Admin or Administrator or any of riskmanagement, third_party_manage";

    /// <summary>M101: <c>RequireDataCatalogueRead</c>.</summary>
    private const string DataCatalogueReadRule = "role Admin or Administrator or any of riskmanagement, data_catalogue_manage";

    /// <summary>M101: <c>RequireAiGovernanceRead</c>.</summary>
    private const string AiModelReadRule = "role Admin or Administrator or any of riskmanagement, ai_governance_manage";

    /// <summary>T577 (S72 D9): RequireAssessmentAccess and RequireRiskmanagement, both.</summary>
    private const string AssessmentRiskRule = AssessmentRule + " and " + RiskRule;

    /// <summary>T578 (S76 D4): the class's vulnerabilities, the association's vulnerabilities_create and RequireRiskmanagement.</summary>
    private const string FindingRiskRule = "permission vulnerabilities and permission vulnerabilities_create and " + RiskRule;

    /// <summary>M78: <c>[PermissionAuthorize("incident-response-plans")]</c> on IncidentResponsePlansController.</summary>
    private const string PlanPermission = "incident-response-plans";

    /// <summary>M77: <c>RequireMitigation</c> — the Administrator role, accept_mitigation or plan_mitigations.</summary>
    private const string MitigationRule = "role Administrator or any of accept_mitigation, plan_mitigations";
}

/// <summary>
/// The business tools the dispatcher serves (T350), each with its name, read/edit kind, required permission and result
/// shape. Built once: a tool that is not reviewed (<see cref="AgentToolInventory"/>), differs from its review, or declares
/// a result shape that is not a clean allowlist (<see cref="AgentResultShape"/>) is refused. <see cref="VisibleTo"/> is
/// what <c>tools/list</c> shows the signed-in user.
/// </summary>
public sealed class AgentToolRegistry
{
    /// <summary>Lower-case snake case, 3–48 characters: what an MCP client shows and what the inventory test reads.</summary>
    public static readonly Regex NamePattern = new("^[a-z][a-z0-9_]{2,47}$", RegexOptions.CultureInvariant);

    private readonly Dictionary<string, IAgentTool> _tools = new(StringComparer.Ordinal);

    public AgentToolRegistry(IEnumerable<IAgentTool>? tools, IEnumerable<string> reservedNames,
        IReadOnlyDictionary<string, ReviewedAgentTool>? reviewed = null)
    {
        var reserved = new HashSet<string>(reservedNames, StringComparer.Ordinal);
        reviewed ??= AgentToolInventory.Reviewed;
        foreach (var tool in tools ?? Array.Empty<IAgentTool>())
        {
            if (tool.Name is null || !NamePattern.IsMatch(tool.Name))
                throw new ArgumentException($"Tool name '{tool.Name}' is not lower-case snake case.", nameof(tools));
            if (reserved.Contains(tool.Name) || !_tools.TryAdd(tool.Name, tool))
                throw new ArgumentException($"Tool name '{tool.Name}' is reserved or registered twice.", nameof(tools));
            if (tool.Permission is null || tool.ResultType is null)
                throw new ArgumentException($"Tool '{tool.Name}' declares no permission or result shape.", nameof(tools));
            if (!reviewed.TryGetValue(tool.Name, out var review))
                throw new ArgumentException($"Tool '{tool.Name}' is not on the reviewed tool list.", nameof(tools));
            if (review.Permission != tool.Permission.Description || review.RequiresEdit != tool.RequiresEdit)
                throw new ArgumentException($"Tool '{tool.Name}' differs from its review ('{tool.Permission.Description}', " +
                                            $"edit={tool.RequiresEdit}).", nameof(tools));
            // T357: an edit is applied only by the dispatcher, after the confirmation gate, so it must arrive as a plan.
            if (tool.RequiresEdit != tool is IAgentEditTool)
                throw new ArgumentException($"Tool '{tool.Name}' must be an IAgentEditTool exactly when it edits.", nameof(tools));
            // M72 D1: whether every write waits for the user is pinned by name; a creation always confirms and still counts
            // against the write budget, and no tool may redefine that budget rule.
            var edit = tool as IAgentEditTool;
            if (review.AlwaysConfirms != (edit?.AlwaysConfirms ?? false))
                throw new ArgumentException($"Tool '{tool.Name}' differs from its review on always confirming each write.",
                    nameof(tools));
            if (edit is not null && ((edit.CreatesItems && !edit.AlwaysConfirms)
                                     || edit.CountsTowardsWriteBudget != (!edit.AlwaysConfirms || edit.CreatesItems)))
                throw new ArgumentException($"Tool '{tool.Name}' declares a confirmation or write-budget rule of its own.",
                    nameof(tools));
            if (AgentResultShape.Problems(tool.ResultType) is { Count: > 0 } problems)
                throw new ArgumentException($"Tool '{tool.Name}' declares a leaky result shape: {problems[0]}.", nameof(tools));
        }
        Tools = _tools.Values.OrderBy(t => t.Name, StringComparer.Ordinal).ToArray();
    }

    /// <summary>Every registered tool, by name.</summary>
    public IReadOnlyList<IAgentTool> Tools { get; }

    public bool TryGet(string name, [NotNullWhen(true)] out IAgentTool? tool) => _tools.TryGetValue(name, out tool);

    /// <summary>The tools <paramref name="user"/> holds the permission for; none without a user.</summary>
    public IEnumerable<IAgentTool> VisibleTo(AuthenticatedUserInfo? user) => Tools.Where(t => t.Permission.IsHeldBy(user));
}
