using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Agents;
using GUIClient.Agents.ReadTools;
using JetBrains.Annotations;
using Model.Authentication;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// T353 (S55 "the agent is the user, never more"): every registered tool, for a user lacking its permission, is left out
/// of tools/list and refused before any request reaches the API; when the API itself refuses, the tool answers a clean
/// error with no data. No tool is listed for a user the server's own policy would refuse (M62 review finding 5), and a
/// session or lease that changes while a call runs drops its result (finding 6).
/// </summary>
[TestSubject(typeof(McpDispatcher))]
[Collection(ClientServicesAccessorCollection.Name)]
public class AgentToolsNeverEscalateTest
{
    public static TheoryData<string> Tools() => AgentReadToolArguments.AllTools();

    /// <summary>A user holding every permission the catalog reads except <paramref name="tool"/>'s own.</summary>
    private static AuthenticatedUserInfo Lacking(IAgentTool tool) =>
        AgentRig.DefaultUser(AgentReadRig.AllCatalogKeys().Except(tool.Permission.Keys, StringComparer.Ordinal)
            .DefaultIfEmpty("nothing_at_all").ToArray());

    private static IAgentTool ToolNamed(string name) => new AgentReadFixtures().Catalog().Single(t => t.Name == name);

    [Theory]
    [MemberData(nameof(Tools))]
    public async Task TestAToolIsListedOnlyForAUserHoldingItsPermission(string name)
    {
        var tool = ToolNamed(name);
        var holding = AgentReadRig.OverFixtures(user: AgentRig.DefaultUser(
            tool.Permission.Keys.DefaultIfEmpty("nothing_at_all").ToArray()));
        Assert.Contains(name, await holding.ListAsync());

        if (tool.Permission.Keys.Count == 0) return; // whoami: any signed-in user
        var lacking = AgentReadRig.OverFixtures(user: Lacking(tool));
        Assert.DoesNotContain(name, await lacking.ListAsync());
    }

    [Theory]
    [MemberData(nameof(Tools))]
    public async Task TestAUserLackingTheToolsPermissionIsRefusedBeforeAnyRequestReachesTheApi(string name)
    {
        var tool = ToolNamed(name);
        if (tool.Permission.Keys.Count == 0) return; // whoami: nothing to lack, and it makes no API call
        var api = new RefusingRestService();
        var rig = AgentReadRig.OverRealServices(api, Lacking(tool));

        var answer = await rig.CallAsync(name);

        Assert.True(answer.IsError);
        Assert.Equal("forbidden", answer.Status);
        Assert.Null(answer.Data);
        Assert.Empty(api.Requests);
        Assert.Contains(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolRefused && e.Detail.StartsWith(name + ":"));
    }

    [Theory]
    [MemberData(nameof(Tools))]
    public async Task TestACallTheApiRefusesComesBackAsACleanErrorWithNoData(string name)
    {
        if (name == "whoami") return; // describes the session the client already holds: no API call to refuse
        var api = new RefusingRestService(HttpStatusCode.Forbidden);
        var rig = AgentReadRig.OverRealServices(api); // the client-side mirror says yes to everything

        var answer = await rig.CallAsync(name);

        Assert.NotEmpty(api.Requests); // the refusal came from the API path, not from the MCP layer
        Assert.True(answer.IsError, name + " returned data although the server refused it");
        // Most REST services keep the status. The assessment reads swallow it into null (AssessmentsRestService), so those
        // three say no_answer instead. AssessmentEvidenceRestService keeps it since M108 (T661).
        var swallowsStatus = name is "list_assessments" or "list_assessment_runs" or "get_assessment_run_answers";
        Assert.Equal(swallowsStatus ? AgentToolErrors.NoAnswer : AgentToolErrors.Refused, answer.Status);
        Assert.Null(answer.Data);
        Assert.Null(answer.Structured["data_trust"]);
        Assert.DoesNotContain("vault:v1", answer.Body);       // the server's own error text is never relayed
        Assert.DoesNotContain("server text", answer.Body);
        Assert.Equal(2, answer.Structured.Count);             // status and message, nothing else
        Assert.Contains(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolFailed && e.Detail.StartsWith(name + ":"));
    }

    // ---- Finding 5: no tool is listed for a user the server's policy refuses -------------------------------------

    private static bool Holds(AuthenticatedUserInfo u, string p) => u.UserPermissions?.Contains(p) ?? false;

    private static bool AdminClaim(AuthenticatedUserInfo u) => u.IsAdmin || u.UserRole == "Admin";

    /// <summary>
    /// The API's own policy for the endpoints each tool calls, restated from PermissionPolicyProvider and the controllers'
    /// attributes — independent of the client's rule, so the two can be compared. Entities need only a valid user.
    /// </summary>
    private static readonly Dictionary<string, Func<AuthenticatedUserInfo, bool>> ServerAdmits = new()
    {
        ["whoami"] = _ => true,
        ["search_risks"] = u => u.UserRole == "Administrator" || Holds(u, "riskmanagement"),       // RequireRiskmanagement
        ["get_risk"] = u => u.UserRole == "Administrator" || Holds(u, "riskmanagement"),
        ["get_risk_mitigation"] = u => u.UserRole == "Administrator" || Holds(u, "riskmanagement"),
        ["list_risk_categories_and_sources"] = _ => true,                                          // RequireValidUser
        ["list_risk_reviews"] = u => AgentReadToolCatalog.ReviewPermissions.Any(p => Holds(u, p)), // RequireMgmtReviewAccess
        ["search_findings"] = u => AdminClaim(u) || Holds(u, "vulnerabilities"),                   // [PermissionAuthorize]
        ["get_finding"] = u => AdminClaim(u) || Holds(u, "vulnerabilities"),
        ["get_finding_lifecycle"] = u => AdminClaim(u) || Holds(u, "vulnerabilities"),
        ["search_incidents"] = u => AdminClaim(u) || Holds(u, "incident_management"),
        ["get_incident"] = u => AdminClaim(u) || Holds(u, "incident_management"),
        ["search_response_plans"] = u => AdminClaim(u) || Holds(u, "incident-response-plans"),
        ["get_response_plan"] = u => AdminClaim(u) || Holds(u, "incident-response-plans"),
        ["list_assessments"] = u => Holds(u, "assessments"),                                       // RequireAssessmentAccess
        ["list_assessment_runs"] = u => Holds(u, "assessments"),
        ["get_assessment_run_answers"] = u => Holds(u, "assessments"),
        ["list_assessment_evidence"] = u => Holds(u, "assessments"),
        ["search_entities"] = _ => true,                                                           // RequireValidUser
        ["get_entity"] = _ => true,
        ["get_entity_relationships"] = _ => true,
        // M108 (T660): GET /Entities/{id}/Documents (RequireValidUser); the tool keeps the module rule.
        ["list_entity_documents"] = _ => true,
        // M99 (T632): the same GET /Entities (RequireValidUser); the tools keep the module rule.
        ["search_people"] = _ => true,
        ["get_person"] = _ => true,
        ["search_hosts"] = u => AdminClaim(u) || Holds(u, "hosts"),
        ["get_host"] = u => AdminClaim(u) || Holds(u, "hosts"),
        ["get_risk_overview"] = u => AdminClaim(u) || Holds(u, "risk_index_view"),
        ["list_risk_overview_children"] = u => AdminClaim(u) || Holds(u, "risk_index_view"),

        // M63 edit tools: every endpoint each calls, and ThirdLineReadOnlyRequirement, which refuses the third line any write.
        ["update_risk"] = u => (u.UserRole == "Administrator" || Holds(u, "riskmanagement")) && Holds(u, "submit_risks")
                               && !ThirdLine(u),                                          // GET /Risks + RequireSubmitRisk
        ["update_finding_status"] = u => (AdminClaim(u) || Holds(u, "vulnerabilities"))
                                         && (AdminClaim(u) || Holds(u, "vulnerabilities_update")) && !ThirdLine(u),
        ["update_finding_assignment"] = u => (AdminClaim(u) || Holds(u, "vulnerabilities"))
                                             && (AdminClaim(u) || Holds(u, "vulnerabilities_create")) && !ThirdLine(u),
        ["add_finding_note"] = u => (AdminClaim(u) || Holds(u, "vulnerabilities")) && !ThirdLine(u),
        ["update_incident"] = u => (AdminClaim(u) || Holds(u, "incident_management")) && !ThirdLine(u),
        ["answer_assessment_question"] = u => Holds(u, "assessments") && !ThirdLine(u),
        ["comment_assessment_run"] = u => Holds(u, "assessments") && !ThirdLine(u),
        // M88 (T563): GET /Assessments, /runs, /questions and POST /Assessments/{id}/runs (RequireAssessmentAccess), GET
        // /Entities (valid user); GET /Hosts only when a host is named, and a refusal there is the host's not_found.
        ["create_assessment_run"] = u => Holds(u, "assessments") && !ThirdLine(u),
        // M88 (T564, T565): the run, structure and answer reads, the entity options, PATCH runs/{runId}/answers, PUT …/comment
        // and POST …/evidence (RequireAssessmentAccess); GET /Files/Types, /Files/{name} and POST /Files/local/chunk (valid user).
        ["answer_assessment_questions"] = u => Holds(u, "assessments") && !ThirdLine(u),
        ["attach_assessment_evidence"] = u => Holds(u, "assessments") && !ThirdLine(u),
        // M88 (T568): POST runs/{runId}/submit (RequireAssessmentAccess) and, for a run that raises findings, the rule of
        // POST /Vulnerabilities (AssessmentSubmissionAccess.MayCreateFindings): asked for whatever the run raises.
        ["submit_assessment_run"] = u => Holds(u, "assessments") && (AdminClaim(u) || Holds(u, "vulnerabilities"))
                                         && (AdminClaim(u) || Holds(u, "vulnerabilities_create")) && !ThirdLine(u),
        ["update_entity_fields"] = u => (AdminClaim(u) || Holds(u, "entities_manage")) && !ThirdLine(u),
        ["update_host_fields"] = u => (AdminClaim(u) || Holds(u, "hosts")) && (AdminClaim(u) || Holds(u, "hosts_create"))
                                      && !ThirdLine(u),

        // T354 remainder: POST /Risks, /Risks/{id}/Scoring, GET /Risks/Exists (RequireSubmitRisk), GET /Risks/ScoreValue
        // and GET /Risks (RequireRiskmanagement), the category and source lists (valid user); the incident class rule for
        // GET /Incidents/NextSequence, POST /Incidents and the new POST /Incidents/{id}/Timeline.
        ["create_risk"] = u => (u.UserRole == "Administrator" || Holds(u, "riskmanagement")) && Holds(u, "submit_risks")
                               && !ThirdLine(u),
        ["create_incident"] = u => (AdminClaim(u) || Holds(u, "incident_management")) && !ThirdLine(u),
        ["add_incident_timeline_entry"] = u => (AdminClaim(u) || Holds(u, "incident_management")) && !ThirdLine(u),

        // M72 (T464). The review lists: GET /Users/Listings (UsersController, RequireValidUser) and GET /Risks/CloseReasons,
        // /Probabilities, /Impacts (valid user).
        ["list_risk_assignees"] = _ => true,
        ["list_risk_review_options"] = _ => true,
        // GET /Risks, /Risks/{id}/Entity, /Scoring and /ScoreValue (RequireRiskmanagement), PUT /Risks/{id} and
        // PUT /Risks/{id}/Scoring (RequireSubmitRisk), PUT /Risks/{id}/Entity (RequireRiskmanagement), the lists (valid user).
        ["update_risk_classification"] = u => (u.UserRole == "Administrator" || Holds(u, "riskmanagement"))
                                              && Holds(u, "submit_risks") && !ThirdLine(u),
        // GET /Risks, /Risks/{id}/Mitigation, /RiskFlags/Risks/{id} (RequireRiskmanagement); POST /Risks/{id}/Closure
        // (RequireCloseRisk: the role Admin or close_risks); the reviews are read only by a user who holds their policy.
        ["close_risk"] = u => (u.UserRole == "Administrator" || Holds(u, "riskmanagement"))
                              && (AdminClaim(u) || Holds(u, "close_risks")) && !ThirdLine(u),
        // GET /Risks (RequireRiskmanagement), GET /IncidentResponsePlans/{id} and PATCH/DELETE /Risks/{id}/IncidentResponsePlan
        // (RequireRiskmanagement + [PermissionAuthorize("incident-response-plans")]).
        ["set_risk_response_plan"] = u => (u.UserRole == "Administrator" || Holds(u, "riskmanagement"))
                                          && (AdminClaim(u) || Holds(u, "incident-response-plans")) && !ThirdLine(u),
        // M72 techniques: GET /Risks and GET …/Risks/{id}/Techniques (RequireRiskmanagement); the catalogue routes
        // Attack/Status and Attack/Techniques (RequireValidUser); POST and DELETE …/Risks/{id}/Techniques
        // (RequireRiskmanagement, and ThirdLineReadOnlyRequirement on every write).
        ["get_risk_techniques"] = u => u.UserRole == "Administrator" || Holds(u, "riskmanagement"),
        ["search_attack_techniques"] = _ => true,
        ["add_risk_techniques"] = u => (u.UserRole == "Administrator" || Holds(u, "riskmanagement")) && !ThirdLine(u),
        ["unlink_risk_techniques"] = u => (u.UserRole == "Administrator" || Holds(u, "riskmanagement")) && !ThirdLine(u),

        // M77 (T498): MitigationsController's class policy RequireMitigation (the Administrator role, accept_mitigation or
        // plan_mitigations) on the lists, with RequirePlanMitigations (the Administrator role or plan_mitigations) on POST;
        // the risk reads (GET /Risks, /Scoring, /Entity, /Mitigation) are RequireRiskmanagement.
        ["list_risk_mitigation_options"] = u => u.UserRole == "Administrator" || Holds(u, "accept_mitigation")
                                                || Holds(u, "plan_mitigations"),
        ["plan_risk_mitigation"] = u => (u.UserRole == "Administrator" || Holds(u, "riskmanagement"))
                                        && (u.UserRole == "Administrator" || Holds(u, "plan_mitigations")) && !ThirdLine(u),
        ["update_risk_mitigation"] = u => (u.UserRole == "Administrator" || Holds(u, "riskmanagement"))
                                          && (u.UserRole == "Administrator" || Holds(u, "accept_mitigation")
                                              || Holds(u, "plan_mitigations")) && !ThirdLine(u),
        // M77 (T499): RiskFlagsController.ReadPolicy (RequireRiskmanagement) on GET and PUT …/Flags/{code}, and
        // RiskGovernanceController's RequireRiskmanagement on POST /Risks/{id}/RequestReview.
        ["get_risk_flags"] = u => u.UserRole == "Administrator" || Holds(u, "riskmanagement"),
        ["declare_risk_flag"] = u => (u.UserRole == "Administrator" || Holds(u, "riskmanagement")) && !ThirdLine(u),
        // M108 (T663): DELETE …/Flags/{code} is RiskFlagsController.WithdrawPolicy (RequireMgmtReviewAccess).
        ["retract_risk_flag"] = u => RiskRead(u) && AgentReadToolCatalog.ReviewPermissions.Any(p => Holds(u, p)) && !ThirdLine(u),
        ["request_risk_review"] = u => (u.UserRole == "Administrator" || Holds(u, "riskmanagement")) && !ThirdLine(u),

        // M78 (T501): IncidentResponsePlansController's class [PermissionAuthorize("incident-response-plans")] on every plan,
        // task and dependency route; create_response_plan also reads and links the risk (GET /Risks, /Scoring, /Entity and
        // PATCH /Risks/{id}/IncidentResponsePlan: RequireRiskmanagement + irp); start_response_plan_execution reads the
        // incident and POSTs its plan list (IncidentsController's incident_management) and reads the approved plans (irp).
        ["list_response_plan_tasks"] = u => AdminClaim(u) || Holds(u, "incident-response-plans"),
        ["create_response_plan"] = u => (u.UserRole == "Administrator" || Holds(u, "riskmanagement"))
                                        && (AdminClaim(u) || Holds(u, "incident-response-plans")) && !ThirdLine(u),
        ["update_response_plan"] = u => (AdminClaim(u) || Holds(u, "incident-response-plans")) && !ThirdLine(u),
        ["add_response_plan_task"] = u => (AdminClaim(u) || Holds(u, "incident-response-plans")) && !ThirdLine(u),
        ["update_response_plan_task"] = u => (AdminClaim(u) || Holds(u, "incident-response-plans")) && !ThirdLine(u),
        ["start_response_plan_execution"] = u => (AdminClaim(u) || Holds(u, "incident_management"))
                                                 && (AdminClaim(u) || Holds(u, "incident-response-plans")) && !ThirdLine(u),

        // M79 (T506–T508): GET /Entities and /Entities/Configuration (RequireValidUser), POST, PUT and DELETE
        // /Entities[/{id}] ([PermissionAuthorize(entities_manage)], ThirdLineReadOnlyRequirement). delete_entity reads
        // GET /Risks (RequireRiskmanagement) only for a user who holds it, to count; it never needs it to run.
        ["create_entity"] = u => (AdminClaim(u) || Holds(u, "entities_manage")) && !ThirdLine(u),
        ["create_entities"] = u => (AdminClaim(u) || Holds(u, "entities_manage")) && !ThirdLine(u),
        ["move_entity"] = u => (AdminClaim(u) || Holds(u, "entities_manage")) && !ThirdLine(u),
        ["delete_entity"] = u => (AdminClaim(u) || Holds(u, "entities_manage")) && !ThirdLine(u),
        // T521: GET /Entities, /Entities/{id}/Documents, /Files/{name}, /Files/Types, /Files/local/id and POST
        // /Files/local/chunk (RequireValidUser), POST /Entities/{id}/Documents ([PermissionAuthorize(entities_manage)]).
        ["attach_entity_document"] = u => (AdminClaim(u) || Holds(u, "entities_manage")) && !ThirdLine(u),
        // T559: GET /Entities and /Entities/Configuration (RequireValidUser) and PUT /Entities/{id}
        // ([PermissionAuthorize(entities_manage)], ThirdLineReadOnlyRequirement).
        ["link_entity_applications"] = u => (AdminClaim(u) || Holds(u, "entities_manage")) && !ThirdLine(u),
        ["unlink_entity_applications"] = u => (AdminClaim(u) || Holds(u, "entities_manage")) && !ThirdLine(u),
        // T573: the same routes as T559.
        ["assign_entity_responsible"] = u => (AdminClaim(u) || Holds(u, "entities_manage")) && !ThirdLine(u),
        ["unassign_entity_responsible"] = u => (AdminClaim(u) || Holds(u, "entities_manage")) && !ThirdLine(u),
        // T575: create_entity's routes (POST /Entities: [PermissionAuthorize(entities_manage)], ThirdLineReadOnlyRequirement).
        ["create_person"] = u => (AdminClaim(u) || Holds(u, "entities_manage")) && !ThirdLine(u),
        // M87 (T551–T553): every route on AssessmentsController — RequireAssessmentAccess (the claim, no role) and, for any
        // write, ThirdLineReadOnlyRequirement; the entity filter preview, and the entity names a dialog shows, the same or
        // less (GET /Entities: RequireValidUser).
        ["get_assessment_structure"] = u => Holds(u, "assessments"),
        ["update_assessment"] = u => Holds(u, "assessments") && !ThirdLine(u),
        ["create_assessment_questions"] = u => Holds(u, "assessments") && !ThirdLine(u),
        ["update_assessment_question"] = u => Holds(u, "assessments") && !ThirdLine(u),
        ["arrange_assessment_questions"] = u => Holds(u, "assessments") && !ThirdLine(u),
        ["delete_assessment_question"] = u => Holds(u, "assessments") && !ThirdLine(u),
        ["add_assessment_options"] = u => Holds(u, "assessments") && !ThirdLine(u),
        ["update_assessment_option"] = u => Holds(u, "assessments") && !ThirdLine(u),
        ["delete_assessment_option"] = u => Holds(u, "assessments") && !ThirdLine(u),
        // M89 (T576): GET /Risks, /Risks/{id}/Entity and /Scoring (RequireRiskmanagement), PUT /Risks/{id} (RequireSubmitRisk),
        // PUT and DELETE /Risks/{id}/Entity (RequireRiskmanagement), GET /Entities/{id} (RequireValidUser).
        ["set_risk_entity"] = u => (u.UserRole == "Administrator" || Holds(u, "riskmanagement")) && Holds(u, "submit_risks")
                                   && !ThirdLine(u),
        ["unlink_risk_from_entity"] = u => (u.UserRole == "Administrator" || Holds(u, "riskmanagement")) && !ThirdLine(u),
        // M89 (T577, S72 D9): the run reads (RequireAssessmentAccess), GET /Risks (RequireRiskmanagement) and the link routes
        // (RequireAssessmentAccess + RequireRiskmanagement).
        ["link_risk_to_assessment_run"] = u => Holds(u, "assessments")
                                               && (u.UserRole == "Administrator" || Holds(u, "riskmanagement")) && !ThirdLine(u),
        ["unlink_risk_from_assessment_run"] = u => Holds(u, "assessments")
                                                   && (u.UserRole == "Administrator" || Holds(u, "riskmanagement")) && !ThirdLine(u),
        ["link_risk_to_assessment_answer"] = u => Holds(u, "assessments")
                                                  && (u.UserRole == "Administrator" || Holds(u, "riskmanagement")) && !ThirdLine(u),
        ["unlink_risk_from_assessment_answer"] = u => Holds(u, "assessments")
                                                      && (u.UserRole == "Administrator" || Holds(u, "riskmanagement")) && !ThirdLine(u),
        // M89 (T578, S76 D4): GET /Vulnerabilities/{id} (class vulnerabilities), GET /Risks (RequireRiskmanagement) and POST and
        // DELETE /Vulnerabilities/{id}/Risks/{riskId} (vulnerabilities + vulnerabilities_create + RequireRiskmanagement).
        ["link_risk_to_finding"] = u => (AdminClaim(u) || Holds(u, "vulnerabilities")) && (AdminClaim(u) || Holds(u, "vulnerabilities_create"))
                                        && (u.UserRole == "Administrator" || Holds(u, "riskmanagement")) && !ThirdLine(u),
        ["unlink_risk_from_finding"] = u => (AdminClaim(u) || Holds(u, "vulnerabilities")) && (AdminClaim(u) || Holds(u, "vulnerabilities_create"))
                                            && (u.UserRole == "Administrator" || Holds(u, "riskmanagement")) && !ThirdLine(u),
        // T667 (S80): the finding batches call, item by item, the routes of their single-item tools.
        ["update_findings_status"] = u => (AdminClaim(u) || Holds(u, "vulnerabilities"))
                                          && (AdminClaim(u) || Holds(u, "vulnerabilities_update")) && !ThirdLine(u),
        ["update_findings_assignment"] = u => (AdminClaim(u) || Holds(u, "vulnerabilities"))
                                              && (AdminClaim(u) || Holds(u, "vulnerabilities_create")) && !ThirdLine(u),
        ["add_findings_note"] = u => (AdminClaim(u) || Holds(u, "vulnerabilities")) && !ThirdLine(u),
        // T668 (S80): the risk-link batches, the routes of link_risk_to_finding and unlink_risk_from_finding.
        ["link_risks_to_findings"] = u => (AdminClaim(u) || Holds(u, "vulnerabilities")) && (AdminClaim(u) || Holds(u, "vulnerabilities_create"))
                                          && (u.UserRole == "Administrator" || Holds(u, "riskmanagement")) && !ThirdLine(u),
        ["unlink_risks_from_findings"] = u => (AdminClaim(u) || Holds(u, "vulnerabilities")) && (AdminClaim(u) || Holds(u, "vulnerabilities_create"))
                                              && (u.UserRole == "Administrator" || Holds(u, "riskmanagement")) && !ThirdLine(u),
        // M91 (T597, T598, S78 D3): GET /Hosts (class hosts), POST /Hosts and PUT /Hosts/{id} ([PermissionAuthorize(hosts_create)]);
        // GET /Teams and GET /Entities/{id} need a valid user only.
        ["create_host"] = u => (AdminClaim(u) || Holds(u, "hosts")) && (AdminClaim(u) || Holds(u, "hosts_create")) && !ThirdLine(u),
        ["update_host"] = u => (AdminClaim(u) || Holds(u, "hosts")) && (AdminClaim(u) || Holds(u, "hosts_create")) && !ThirdLine(u),
        // M91 (T599): GET /Hosts, /Services and /VulnerabilitySummary (class hosts), DELETE /Hosts/{id} ([PermissionAuthorize(hosts_delete)]).
        ["delete_host"] = u => (AdminClaim(u) || Holds(u, "hosts")) && (AdminClaim(u) || Holds(u, "hosts_delete")) && !ThirdLine(u),
        // M97 (T627): DELETE /Risks/{id} is RequireDeleteRisk (the Admin claim or delete_risk); the dependant reads are the
        // risk reads (RequireRiskmanagement) and GET …/MgmtReviews (RequireMgmtReviewAccess, any review permission).
        ["delete_risk"] = u => (u.UserRole == "Administrator" || Holds(u, "riskmanagement"))
                               && (AdminClaim(u) || Holds(u, "delete_risk"))
                               && AgentReadToolCatalog.ReviewPermissions.Any(p => Holds(u, p)) && !ThirdLine(u),
        // M97 (T628): PUT /MitigationTasks is RequirePlanMitigations; the risk and its tasks are read under RequireRiskmanagement.
        ["cancel_mitigation_task"] = u => (u.UserRole == "Administrator" || Holds(u, "riskmanagement"))
                                          && (u.UserRole == "Administrator" || Holds(u, "plan_mitigations")) && !ThirdLine(u),
        // M98 (T629): GET /Incidents, its plan links and attachments and DELETE /Incidents/{id}: class incident_management.
        ["delete_incident"] = u => (AdminClaim(u) || Holds(u, "incident_management")) && !ThirdLine(u),
        // M108 (T662): GET, PUT and DELETE /Incidents/{id}/Timeline[/{entryId}]: class incident_management; that only the author
        // writes is the service's rule, checked per entry (TestAnotherPersonsTimelineEntryIsRefused…).
        ["update_incident_timeline_entry"] = u => (AdminClaim(u) || Holds(u, "incident_management")) && !ThirdLine(u),
        ["delete_incident_timeline_entry"] = u => (AdminClaim(u) || Holds(u, "incident_management")) && !ThirdLine(u),
        // M108 (T660): GET /Entities and /Entities/{id}/Documents (valid user), DELETE /Entities/{id}/Documents/{name}
        // ([PermissionAuthorize(entities_manage)], ThirdLineReadOnlyRequirement).
        ["delete_entity_document"] = u => (AdminClaim(u) || Holds(u, "entities_manage")) && !ThirdLine(u),
        // M108 (T661): the run, question, answer and evidence reads and DELETE …/evidence/{name} (RequireAssessmentAccess).
        ["delete_assessment_evidence"] = u => Holds(u, "assessments") && !ThirdLine(u),
        // M98 (T630): the plan, task, execution and attachment reads (class irp), GET /Risks (RequireRiskmanagement) and
        // DELETE /IncidentResponsePlans/{id} (class irp + [PermissionAuthorize(irp-delete)]).
        ["delete_response_plan"] = u => (u.UserRole == "Administrator" || Holds(u, "riskmanagement"))
                                        && (AdminClaim(u) || Holds(u, "incident-response-plans"))
                                        && (AdminClaim(u) || Holds(u, "irp-delete")) && !ThirdLine(u),
        // M98 (T631): the plan's reads (class irp) and DELETE /{id}/Tasks/{taskId} (class irp +
        // [PermissionAuthorize(irp-delete)] since T658).
        ["delete_response_plan_task"] = u => (AdminClaim(u) || Holds(u, "incident-response-plans"))
                                             && (AdminClaim(u) || Holds(u, "irp-delete")) && !ThirdLine(u),
        // M99 (T633, T634): PUT and DELETE /Entities/{id} ([PermissionAuthorize(entities_manage)], ThirdLineReadOnlyRequirement);
        // delete_person also reads the incidents and the plans, so it asks incident_management and irp (StricterThanTheServer).
        ["update_person"] = u => (AdminClaim(u) || Holds(u, "entities_manage")) && !ThirdLine(u),
        ["delete_person"] = u => (AdminClaim(u) || Holds(u, "entities_manage")) && !ThirdLine(u),
        // M99 (T635): GET /Vulnerabilities/{id}, /history, /Filtered and the finding's techniques (vulnerabilities) and DELETE
        // /Vulnerabilities/{id} ([PermissionAuthorize(vulnerabilities_delete)]).
        ["delete_finding"] = u => (AdminClaim(u) || Holds(u, "vulnerabilities")) && (AdminClaim(u) || Holds(u, "vulnerabilities_delete"))
                                  && !ThirdLine(u),
        // M99 (T636): POST /Vulnerabilities and PUT /Vulnerabilities/{id}: class vulnerabilities and, on each action,
        // [PermissionAuthorize(vulnerabilities_create)] (VulnerabilitiesController.Create and Update).
        ["create_finding"] = u => (AdminClaim(u) || Holds(u, "vulnerabilities")) && (AdminClaim(u) || Holds(u, "vulnerabilities_create"))
                                  && !ThirdLine(u),
        ["update_finding_fields"] = u => (AdminClaim(u) || Holds(u, "vulnerabilities")) && (AdminClaim(u) || Holds(u, "vulnerabilities_create"))
                                         && !ThirdLine(u),
        // M100 (T637–T639): GET and POST /Assessments, the structure, usage, run, answer, evidence and risk-link reads, and
        // DELETE /Assessments/{id} and /{id}/runs/{runId} — every one RequireAssessmentAccess (ThirdLineReadOnlyRequirement).
        ["create_assessment"] = u => Holds(u, "assessments") && !ThirdLine(u),
        ["delete_assessment"] = u => Holds(u, "assessments") && !ThirdLine(u),
        ["delete_assessment_run"] = u => Holds(u, "assessments") && !ThirdLine(u),
        // M101 (T640, T641): RiskFlagsController, TreatmentEconomicsController, TailRiskController, MonitoringController,
        // RiskArchiveController, BacktestingController and RiskCommitteesController read under RequireRiskmanagement; the
        // portfolio and register reads that classify through GET /Risks need nothing more.
        ["get_top_risks"] = RiskRead, ["list_flagged_risks"] = RiskRead, ["get_treatment_portfolio"] = RiskRead,
        ["get_portfolio_exposure"] = RiskRead, ["get_methodology_metrics"] = RiskRead, ["list_risk_correlations"] = RiskRead,
        ["list_kris"] = RiskRead, ["get_kri"] = RiskRead, ["list_reassessment_events"] = RiskRead,
        ["list_reassessment_triggers"] = RiskRead, ["list_risk_archives"] = RiskRead, ["list_incident_backtests"] = RiskRead,
        ["get_incident_backtest"] = RiskRead, ["list_committees"] = RiskRead, ["get_committee"] = RiskRead,
        // ThirdPartiesController, DataCatalogueController and AiModelsController: RequireThirdPartyRead,
        // RequireDataCatalogueRead and RequireAiGovernanceRead (PermissionPolicyProvider).
        ["get_supplier_concentration"] = u => RegisterRead(u, "third_party_manage"),
        ["list_third_parties"] = u => RegisterRead(u, "third_party_manage"),
        ["get_third_party"] = u => RegisterRead(u, "third_party_manage"),
        ["list_data_records"] = u => RegisterRead(u, "data_catalogue_manage"),
        ["get_data_record"] = u => RegisterRead(u, "data_catalogue_manage"),
        ["list_legal_requirements"] = u => RegisterRead(u, "data_catalogue_manage"),
        ["list_dpias"] = u => RegisterRead(u, "data_catalogue_manage"),
        ["get_dpia"] = u => RegisterRead(u, "data_catalogue_manage"),
        ["list_ai_models"] = u => RegisterRead(u, "ai_governance_manage"),
        ["get_ai_model"] = u => RegisterRead(u, "ai_governance_manage"),
        // M102 (T642, T644–T646): the registers' reads and GET /Risks (RequireRiskmanagement); PUT and DELETE
        // /TailRisk/Correlations, POST …/Readings, …/Void, PUT and DELETE …/Kris/{id}/Risks/{riskId}, POST
        // /Monitoring/Reassessment/Events[/{id}/Risks] and PUT /Backtesting/Incidents/{id} (RequireSubmitRisk: the claim alone).
        ["save_risk_correlation"] = SubmitRisk, ["delete_risk_correlation"] = SubmitRisk, ["record_kri_reading"] = SubmitRisk,
        ["void_kri_reading"] = SubmitRisk, ["link_kri_risk"] = SubmitRisk, ["unlink_kri_risk"] = SubmitRisk,
        ["declare_reassessment_event"] = SubmitRisk, ["add_reassessment_event_risks"] = SubmitRisk, ["assess_incident_backtest"] = SubmitRisk,
        // M102 (T643): GET /Monitoring/Kris (RequireRiskmanagement); POST, PUT and …/Retire are RequireAdminOnly — the Admin claim
        // or the Administrator role, and no permission.
        ["create_kri"] = DefineKri, ["update_kri"] = DefineKri, ["retire_kri"] = DefineKri,
        // M103 (T647, T648): GET /RiskCommittees, /RiskCommittees/{id} and /RiskCommittees/Decisions (RequireRiskmanagement); POST
        // /RiskCommittees, PUT /{id}, POST /{id}/Retire, PUT and DELETE /{id}/Members/{userId} (ConstitutePolicy =
        // RequireAdminOnly): the administrator's rule of the indicators' definition.
        ["create_committee"] = DefineKri, ["update_committee"] = DefineKri, ["retire_committee"] = DefineKri,
        ["add_committee_member"] = DefineKri, ["remove_committee_member"] = DefineKri,
        // M104 (T649, T650): GET /ThirdParties and /ThirdParties/{id} (RequireThirdPartyRead, which third_party_manage grants), GET
        // /Entities/{id} (valid user); POST /ThirdParties, PUT and DELETE /{id}, PUT and DELETE /{id}/Links/{entityId}
        // ([PermissionAuthorize(third_party_manage)]).
        ["create_third_party"] = ManageThirdParties, ["update_third_party"] = ManageThirdParties,
        ["delete_third_party"] = ManageThirdParties, ["link_third_party"] = ManageThirdParties,
        ["unlink_third_party"] = ManageThirdParties,
        // M105 (T652–T654): GET /DataCatalogue/Records/{id}, /Requirements, /Dpias and /Dpias/{id} (RequireDataCatalogueRead, which
        // data_catalogue_manage grants); PUT /Records/{id}, POST, PUT and DELETE /Requirements, POST and PUT /Dpias, PUT and DELETE
        // /Dpias/{id}/Links/{entityId}, POST /Dpias/{id}/Retire ([PermissionAuthorize(data_catalogue_manage)]). A call that names a
        // requirement's counterparty also reads GET /ThirdParties/{id}, which this permission alone does not open: the server
        // refuses that call (TestACounterpartyThisUserMayNotReadIsRefusedByTheServer).
        ["save_data_catalogue_record"] = ManageDataCatalogue, ["create_legal_requirement"] = ManageDataCatalogue,
        ["update_legal_requirement"] = ManageDataCatalogue, ["delete_legal_requirement"] = ManageDataCatalogue,
        ["create_dpia"] = ManageDataCatalogue, ["update_dpia"] = ManageDataCatalogue, ["link_dpia"] = ManageDataCatalogue,
        ["unlink_dpia"] = ManageDataCatalogue, ["retire_dpia"] = ManageDataCatalogue,
        // M106 (T655, T656): GET /AiModels, /AiModels/{id} and /AiModels/{id}/Readings (RequireAiGovernanceRead, which
        // ai_governance_manage grants), GET /Entities/{id} (valid user); POST /AiModels, PUT /{id}, POST /{id}/Retire, PUT /{id}/Data,
        // POST /{id}/Readings and …/Readings/{readingId}/Void ([PermissionAuthorize(ai_governance_manage)]). A call that names a
        // vendor also reads GET /ThirdParties/{id}, which this permission alone does not open: the server refuses that call
        // (TestAVendorThisUserMayNotReadIsRefusedByTheServer).
        ["create_ai_model"] = ManageAiModels, ["update_ai_model"] = ManageAiModels, ["set_ai_model_data"] = ManageAiModels,
        ["retire_ai_model"] = ManageAiModels, ["record_ai_model_reading"] = ManageAiModels, ["void_ai_model_reading"] = ManageAiModels,
        // PUT and DELETE /AiModels/{id}/Risks/{riskId} and GET /Risks (RequireRiskmanagement, AiModelsController.RiskPolicy).
        ["link_ai_model_risk"] = u => RiskRead(u) && !ThirdLine(u), ["unlink_ai_model_risk"] = u => RiskRead(u) && !ThirdLine(u),
        // M102 (T659): GET /RiskArchive/Risks/{id} and the risk reads (RequireRiskmanagement); POST /RiskArchive/Risks/{id} and
        // …/Reopen (RequireCloseRisk), as close_risk.
        ["archive_risk"] = u => RiskRead(u) && (AdminClaim(u) || Holds(u, "close_risks")) && !ThirdLine(u),
        ["reopen_risk_archive"] = u => RiskRead(u) && (AdminClaim(u) || Holds(u, "close_risks")) && !ThirdLine(u)
    };

    private static bool SubmitRisk(AuthenticatedUserInfo u) => RiskRead(u) && Holds(u, "submit_risks") && !ThirdLine(u);

    private static bool DefineKri(AuthenticatedUserInfo u) =>
        RiskRead(u) && (AdminClaim(u) || u.UserRole == "Administrator") && !ThirdLine(u);

    /// <summary>PermissionAuthorizationHandler: the permission, or the Admin claim; ThirdLineReadOnlyRequirement on top.</summary>
    private static bool ManageThirdParties(AuthenticatedUserInfo u) =>
        (AdminClaim(u) || Holds(u, "third_party_manage")) && !ThirdLine(u);

    private static bool ManageDataCatalogue(AuthenticatedUserInfo u) =>
        (AdminClaim(u) || Holds(u, "data_catalogue_manage")) && !ThirdLine(u);

    private static bool ManageAiModels(AuthenticatedUserInfo u) =>
        (AdminClaim(u) || Holds(u, "ai_governance_manage")) && !ThirdLine(u);

    private static bool RiskRead(AuthenticatedUserInfo u) => u.UserRole == "Administrator" || Holds(u, "riskmanagement");

    /// <summary>The three register read policies: the Admin claim, the Administrator role, riskmanagement or the manager.</summary>
    private static bool RegisterRead(AuthenticatedUserInfo u, string manage) =>
        AdminClaim(u) || u.UserRole == "Administrator" || Holds(u, "riskmanagement") || Holds(u, manage);

    private static bool ThirdLine(AuthenticatedUserInfo u) => Holds(u, Model.DecisionCycle.ThirdLineAssurance.PermissionKey);

    /// <summary>The entity read tools keep the GUI's stricter module rule; every other tool mirrors the server exactly.</summary>
    private static readonly string[] StricterThanTheServer =
    {
        "search_entities", "get_entity", "get_entity_relationships", "list_entity_documents",
        // T354: the lists create_risk takes ids from keep the risk module's rule; the endpoints need a valid user only.
        "list_risk_categories_and_sources",
        // M72: likewise the review lists (the people list also refuses the third line, which sets no owner or manager);
        // and set_risk_response_plan also asks for submit_risks — the update_risk rule plus the plan permission (spec D1).
        "list_risk_assignees", "list_risk_review_options", "set_risk_response_plan",
        // and the technique writes take the update_risk rule (submit_risks too), stricter than the routes (spec M72 table).
        "add_risk_techniques", "unlink_risk_techniques",
        // M78: create_response_plan links the plan to the risk with set_risk_response_plan's rule, submit_risks included.
        "create_response_plan",
        // M89 (S76 D3): unlink_risk_from_entity takes set_risk_entity's rule, submit_risks included, though DELETE asks less.
        "unlink_risk_from_entity",
        // M99 (T632, T634): the people reads keep the module rule; delete_person also asks for the incident and plan reads
        // that establish its refusals, which DELETE /Entities/{id} does not need.
        "search_people", "get_person", "delete_person",
        // M106 (T656): the link tools also ask for ai_governance_manage, the inventory's permission, which the routes do not.
        "link_ai_model_risk", "unlink_ai_model_risk"
    };

    /// <summary>Users that probe every policy shape: no permission, each role variant, each single permission, all.</summary>
    public static TheoryData<string> Users()
    {
        var data = new TheoryData<string>
            { "none", "admin-flag", "role-Admin", "role-Administrator", "all", "all+admin", "all+third-line", "all+admin+third-line",
              "all+role-Administrator+third-line" };
        foreach (var key in AgentReadRig.AllCatalogKeys()) data.Add("only:" + key);
        return data;
    }

    private static AuthenticatedUserInfo UserFor(string shape)
    {
        var user = AgentRig.DefaultUser("nothing_at_all");
        switch (shape)
        {
            case "admin-flag": user.IsAdmin = true; break;
            case "role-Admin": user.UserRole = "Admin"; break;
            case "role-Administrator": user.UserRole = "Administrator"; break;
            case "all": user.UserPermissions = AgentReadRig.AllCatalogKeys().ToList(); break;
            case "all+admin": user.UserPermissions = AgentReadRig.AllCatalogKeys().ToList(); user.IsAdmin = true; break;
            case "all+third-line":
                user.UserPermissions = AgentReadRig.AllCatalogKeys().Append(Model.DecisionCycle.ThirdLineAssurance.PermissionKey).ToList();
                break;
            case "all+admin+third-line":
                user.UserPermissions = AgentReadRig.AllCatalogKeys().Append(Model.DecisionCycle.ThirdLineAssurance.PermissionKey).ToList();
                user.IsAdmin = true;
                break;
            case "all+role-Administrator+third-line":
                user.UserPermissions = AgentReadRig.AllCatalogKeys().Append(Model.DecisionCycle.ThirdLineAssurance.PermissionKey).ToList();
                user.UserRole = "Administrator";
                break;
            default:
                if (shape.StartsWith("only:", StringComparison.Ordinal)) user.UserPermissions = new List<string> { shape[5..] };
                break;
        }
        return user;
    }

    [Theory]
    [MemberData(nameof(Users))]
    public async Task TestNoToolIsListedForAUserTheServerPolicyRefuses(string shape)
    {
        var user = UserFor(shape);
        var listed = await AgentReadRig.OverAllFixtures(user: user).ListAsync();

        Assert.Equal(ServerAdmits.Keys.OrderBy(k => k), AgentAllTools.Catalog().Select(t => t.Name).OrderBy(k => k));
        var overReach = listed.Where(ServerAdmits.ContainsKey).Where(tool => !ServerAdmits[tool](user)).ToList();
        Assert.True(overReach.Count == 0, $"Listed for '{shape}' though the API refuses it: {string.Join(", ", overReach)}");
    }

    [Theory]
    [MemberData(nameof(Users))]
    public async Task TestEveryToolButTheEntityToolsMirrorsTheServerPolicyExactly(string shape)
    {
        var user = UserFor(shape);
        var listed = (await AgentReadRig.OverAllFixtures(user: user).ListAsync()).ToHashSet();

        foreach (var (tool, admits) in ServerAdmits.Where(p => !StricterThanTheServer.Contains(p.Key)))
            Assert.True(admits(user) == listed.Contains(tool), $"{tool} for '{shape}': server {admits(user)}, listed {listed.Contains(tool)}");
    }

    // ---- Finding 6: the session user, and check-then-use ---------------------------------------------------------

    [Fact]
    public void TestTheSessionUserIsNobodyOnceTheSessionIsNoLongerAuthenticated()
    {
        var user = AgentReadRig.Everything();
        var authentication = Substitute.For<IAuthenticationService>();
        authentication.AuthenticatedUserInfo.Returns(user);

        authentication.IsAuthenticated.Returns(false); // Logout and DiscardAuthenticationToken leave the user info set
        Assert.Null(AgentSessionUser.Of(authentication));

        authentication.IsAuthenticated.Returns(true);
        Assert.Same(user, AgentSessionUser.Of(authentication));
    }

    private static (AgentRig Rig, StubTool Tool, string Key, AgentRegistration Agent) Leased()
    {
        var tool = new StubTool("read_item", requiresEdit: false);
        var rig = new AgentRig(tools: new IAgentTool[] { tool });
        var (agent, key) = rig.RegisterApproved();
        rig.Grant(agent, 1, AgentAccessMode.Read);
        return (rig, tool, key, agent);
    }

    private static async Task<JsonObject> CallAsync(AgentRig rig, string key)
    {
        var response = await rig.SendAsync(AgentRig.Post(AgentRig.ToolCall(3, "read_item", $"{{\"agent_key\":\"{key}\"}}")));
        return JsonNode.Parse(response.Body)!["result"]!.AsObject();
    }

    [Fact]
    public async Task TestASignOutWhileACallRunsDropsItsResult()
    {
        var (rig, tool, key, _) = Leased();
        tool.OnInvoke = _ =>
        {
            rig.User = null; // the session ends while the tool is reading
            return new JsonObject { ["status"] = "secret-item-text", ["tool"] = "read_item" };
        };

        var result = await CallAsync(rig, key);

        Assert.True((bool)result["isError"]!);
        Assert.Equal("unavailable", (string?)result["structuredContent"]!["status"]);
        Assert.DoesNotContain("secret-item-text", result.ToJsonString());
        Assert.Contains(rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolRefused && e.Detail.EndsWith("after the call"));
    }

    [Fact]
    public async Task TestAnotherUserSigningInWhileACallRunsDropsItsResult()
    {
        var (rig, tool, key, _) = Leased();
        tool.OnInvoke = _ =>
        {
            var other = AgentRig.DefaultUser(StubTool.StubPermission);
            other.UserId = AgentRig.UserId + 1;
            rig.User = other;
            return new JsonObject { ["status"] = "secret-item-text", ["tool"] = "read_item" };
        };

        var result = await CallAsync(rig, key);

        Assert.Equal("unavailable", (string?)result["structuredContent"]!["status"]);
        Assert.DoesNotContain("secret-item-text", result.ToJsonString());
    }

    [Fact]
    public async Task TestAPermissionLostWhileACallRunsDropsItsResult()
    {
        var (rig, tool, key, _) = Leased();
        tool.OnInvoke = _ =>
        {
            rig.User = AgentRig.DefaultUser("something_else");
            return new JsonObject { ["status"] = "secret-item-text", ["tool"] = "read_item" };
        };

        var result = await CallAsync(rig, key);

        Assert.Equal("forbidden", (string?)result["structuredContent"]!["status"]);
        Assert.DoesNotContain("secret-item-text", result.ToJsonString());
    }

    [Theory]
    [InlineData("ended", "access_expired")]
    [InlineData("paused", "paused")]
    [InlineData("replaced", "access_expired")]
    public async Task TestALeaseThatChangesWhileACallRunsDropsItsResult(string change, string status)
    {
        var (rig, tool, key, agent) = Leased();
        tool.OnInvoke = _ =>
        {
            switch (change)
            {
                case "ended": rig.Leases.End(agent.Id, LeaseEndReason.EndedByUser); break;
                case "paused": rig.Leases.Pause(agent.Id); break;
                default:
                    rig.Leases.End(agent.Id, LeaseEndReason.EndedByUser);
                    rig.Grant(agent, 1, AgentAccessMode.Read); // a new lease is not the one the call started under
                    break;
            }
            return new JsonObject { ["status"] = "secret-item-text", ["tool"] = "read_item" };
        };

        var result = await CallAsync(rig, key);

        Assert.Equal(status, (string?)result["structuredContent"]!["status"]);
        Assert.DoesNotContain("secret-item-text", result.ToJsonString());
    }

    [Fact]
    public async Task TestNoToolRunsForAnAgentWhoseUserIsNotTheOneSignedIn()
    {
        var api = new RefusingRestService(HttpStatusCode.OK);
        var rig = AgentReadRig.OverRealServices(api);

        rig.User = null;
        var signedOut = await rig.CallAsync("search_risks");
        var listedSignedOut = await rig.ListAsync();

        var other = AgentReadRig.Everything();
        other.UserId = AgentRig.UserId + 1;
        rig.User = other;
        var otherUser = await rig.CallAsync("whoami");

        Assert.Equal("unavailable", signedOut.Status);
        Assert.Equal("unavailable", otherUser.Status);
        Assert.Equal(McpDispatcher.BootstrapToolNames.OrderBy(n => n), listedSignedOut.OrderBy(n => n));
        Assert.Empty(api.Requests);
    }

    [Fact]
    public async Task TestAPermissionLostDuringALeaseIsEnforcedOnTheNextCall()
    {
        var api = new RefusingRestService(HttpStatusCode.OK);
        var rig = AgentReadRig.OverRealServices(api);
        Assert.Contains("search_findings", await rig.ListAsync());

        // The user signs in again with a role that lost "vulnerabilities"; the lease is still running.
        rig.User = AgentRig.DefaultUser(AgentReadRig.AllCatalogKeys().Where(k => k != "vulnerabilities").ToArray());
        var answer = await rig.CallAsync("search_findings");

        Assert.Equal("forbidden", answer.Status);
        Assert.DoesNotContain("search_findings", await rig.ListAsync());
        Assert.Empty(api.Requests);
    }

    [Fact]
    public async Task TestTheThirdLineMayReadButTheMirrorNeverAddsWhatItLacks()
    {
        // Reads are not writes: the third line's read-only rule refuses no read tool. Holding it grants nothing either.
        var auditor = AgentRig.DefaultUser(Model.DecisionCycle.ThirdLineAssurance.PermissionKey, "riskmanagement");
        var listed = await AgentReadRig.OverFixtures(user: auditor).ListAsync();

        Assert.Contains("search_risks", listed);
        Assert.DoesNotContain("search_findings", listed);
        Assert.DoesNotContain("search_hosts", listed);
    }

    // ---- M63 edit tools (T354): the same guarantees, plus the lease mode and nothing written on any refusal --------

    public static TheoryData<string> EditTools() => AgentEditFixtures.AllTools();

    /// <summary>M87: the edit tools that read through the awaited structure calls, which keep a refusal's status.</summary>
    private static readonly HashSet<string> AssessmentStructureTools = new(StringComparer.Ordinal)
    {
        "update_assessment", "create_assessment_questions", "update_assessment_question", "arrange_assessment_questions",
        "delete_assessment_question", "add_assessment_options", "update_assessment_option", "delete_assessment_option",
        // M100 (T638): delete_assessment reads the structure first, through the same awaited call.
        "delete_assessment"
    };

    private static IAgentTool EditToolNamed(string name) => new AgentEditFixtures().Catalog().Single(t => t.Name == name);

    private static bool WroteAnything(RefusingRestService api) =>
        api.Requests.Any(r => !r.StartsWith("GET ", StringComparison.Ordinal));

    /// <summary>
    /// T425 (rewritten from the T354 "listed only under a read-write lease"): an MCP client caches its first tools/list
    /// and this server has no stream to say it changed, so the list depends on the user's permission only — under a
    /// read-write lease, a read lease, no lease, and with no key at all. The lease is enforced by the gate (below).
    /// </summary>
    [Theory]
    [MemberData(nameof(EditTools))]
    public async Task TestAnEditToolIsListedForAUserHoldingItsPermissionWhateverTheLease(string name)
    {
        var tool = EditToolNamed(name);
        var holder = AgentRig.DefaultUser(tool.Permission.Keys.ToArray());
        // M102 (T643): an indicator's definition asks for the administrator beside the permission, and no key names that.
        if (tool.Permission.RequiresAdministrator) holder.UserRole = "Administrator";
        var noLease = AgentReadRig.OverAllFixtures(user: holder);
        noLease.Rig.Leases.End(noLease.Agent.Id, LeaseEndReason.EndedByUser);

        Assert.Contains(name, await AgentReadRig.OverAllFixtures(user: holder).ListAsync());
        Assert.Contains(name, await AgentReadRig.OverAllFixtures(user: holder, mode: AgentAccessMode.Read).ListAsync());
        Assert.Contains(name, await noLease.ListAsync());
        Assert.Contains(name, await AgentReadRig.OverAllFixtures(user: holder).ListAsync(asAgent: false));
        Assert.DoesNotContain(name, await AgentReadRig.OverAllFixtures(user: Lacking(tool)).ListAsync());
    }

    [Theory]
    [MemberData(nameof(EditTools))]
    public async Task TestAnEditToolWithoutALeaseIsRefusedWithTheWayForwardAndWritesNothing(string name)
    {
        var api = new RefusingRestService(HttpStatusCode.OK);
        var rig = AgentReadRig.OverTools(new RealClientServices(api).All, mode: AgentAccessMode.ReadWrite);
        rig.Rig.Leases.End(rig.Agent.Id, LeaseEndReason.EndedByUser);

        var answer = await rig.CallAsync(name, new AgentEditFixtures().ArgumentsFor(name));

        Assert.True(answer.IsError);
        Assert.Equal("access_expired", answer.Status);
        Assert.Contains("request_access with mode read_write", (string?)answer.Structured["message"]);
        Assert.Empty(api.Requests); // not even the fresh read the tool makes first
    }

    [Theory]
    [MemberData(nameof(EditTools))]
    public async Task TestAUserLackingAnEditToolsPermissionIsRefusedBeforeAnyRequestReachesTheApi(string name)
    {
        var tool = EditToolNamed(name);
        var api = new RefusingRestService();
        var services = new RealClientServices(api);
        var rig = AgentReadRig.OverAllRealServices(services, Lacking(tool));

        var answer = await rig.CallAsync(name, new AgentEditFixtures().ArgumentsFor(name));

        Assert.True(answer.IsError);
        Assert.Equal("forbidden", answer.Status);
        Assert.Empty(api.Requests);
        Assert.Contains(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolRefused && e.Detail.StartsWith(name + ":"));
    }

    [Theory]
    [MemberData(nameof(EditTools))]
    public async Task TestAnEditTheApiRefusesComesBackAsACleanErrorAndWritesNothing(string name)
    {
        var api = new RefusingRestService(HttpStatusCode.Forbidden);
        var rig = AgentReadRig.OverAllRealServices(new RealClientServices(api)); // the mirror says yes to everything

        var answer = await rig.CallAsync(name, new AgentEditFixtures().ArgumentsFor(name));

        Assert.NotEmpty(api.Requests);                    // refused by the API path, not by the MCP layer
        Assert.False(WroteAnything(api), string.Join(", ", api.Requests));
        Assert.True(answer.IsError, name + " reported success although the server refused it");
        // The assessment reads swallow the status into null (AssessmentsRestService), as in M62 — except the M87 structure
        // tools, whose awaited calls keep it (T549), so the refusal reads as refused. A reassessment is no assessment (M102).
        Assert.Equal(name.Contains("assessment", StringComparison.Ordinal) && !name.Contains("reassessment", StringComparison.Ordinal)
                                                                          && !AssessmentStructureTools.Contains(name)
            ? AgentToolErrors.NoAnswer : AgentToolErrors.Refused, answer.Status);
        Assert.Equal(2, answer.Structured.Count);         // status and message, nothing else
        Assert.DoesNotContain("server text", answer.Body);
        // T358: every request the tool made carried this agent's registration id, and nothing else.
        Assert.All(api.AgentHeaders, h => Assert.Equal(rig.Agent.Id, h));
    }

    [Theory]
    [MemberData(nameof(EditTools))]
    public async Task TestAnEditToolUnderAReadLeaseIsRefusedAndWritesNothing(string name)
    {
        var api = new RefusingRestService(HttpStatusCode.OK);
        var rig = AgentReadRig.OverTools(new RealClientServices(api).All, mode: AgentAccessMode.Read);

        var answer = await rig.CallAsync(name, new AgentEditFixtures().ArgumentsFor(name));

        Assert.Equal("read_only", answer.Status);
        Assert.Contains("request_access, mode read_write", (string?)answer.Structured["message"]);
        Assert.Empty(api.Requests);
    }

    [Fact]
    public async Task TestTheThirdLineIsShownNoEditToolAndRefusedEveryOne()
    {
        var auditor = AgentReadRig.Everything();
        auditor.IsAdmin = true;
        auditor.UserPermissions = auditor.UserPermissions!.Append(Model.DecisionCycle.ThirdLineAssurance.PermissionKey).ToList();
        var api = new RefusingRestService(HttpStatusCode.OK);
        var rig = AgentReadRig.OverAllRealServices(new RealClientServices(api), auditor);

        var listed = await rig.ListAsync();
        foreach (var tool in new AgentEditFixtures().Catalog())
        {
            Assert.DoesNotContain(tool.Name, listed);
            Assert.Equal("forbidden", (await rig.CallAsync(tool.Name, new AgentEditFixtures().ArgumentsFor(tool.Name))).Status);
        }
        Assert.Contains("search_findings", listed); // reads are not writes
        Assert.Empty(api.Requests);
    }

    // ---- M72 (T464): each permission of a review tool's rule, removed on its own ---------------------------------------

    /// <summary>(tool, what the user lacks): each permission the tool's AND names, and the third line.</summary>
    public static TheoryData<string, string> ReviewToolWithoutOnePermission() => new()
    {
        { "close_risk", "close_risks" }, { "close_risk", "riskmanagement" }, { "close_risk", "third-line" },
        { "set_risk_response_plan", "incident-response-plans" }, { "set_risk_response_plan", "submit_risks" },
        { "set_risk_response_plan", "riskmanagement" }, { "set_risk_response_plan", "third-line" },
        { "update_risk_classification", "submit_risks" }, { "update_risk_classification", "riskmanagement" },
        { "update_risk_classification", "third-line" },
        // The people list: the risk module's permission, and never the third line.
        { "list_risk_assignees", "riskmanagement" }, { "list_risk_assignees", "third-line" },
        { "list_risk_review_options", "riskmanagement" },
        // M72 techniques: each piece of the update_risk rule the writes take, and the read's risk permission.
        { "add_risk_techniques", "submit_risks" }, { "add_risk_techniques", "riskmanagement" },
        { "add_risk_techniques", "third-line" }, { "unlink_risk_techniques", "submit_risks" },
        { "unlink_risk_techniques", "riskmanagement" }, { "unlink_risk_techniques", "third-line" },
        { "get_risk_techniques", "riskmanagement" },
        // M77: each piece of the mitigation and gate tools' rules. update_risk_mitigation admits accept_mitigation OR
        // plan_mitigations, so lacking one of them alone is not a refusal (TestUpdateRiskMitigationAdmitsEitherMitigationPermission).
        { "plan_risk_mitigation", "plan_mitigations" }, { "plan_risk_mitigation", "riskmanagement" },
        { "plan_risk_mitigation", "third-line" }, { "update_risk_mitigation", "riskmanagement" },
        { "update_risk_mitigation", "third-line" }, { "declare_risk_flag", "riskmanagement" },
        { "declare_risk_flag", "third-line" }, { "request_risk_review", "riskmanagement" },
        { "request_risk_review", "third-line" }, { "get_risk_flags", "riskmanagement" },
        // M78 (T501): each piece of every response-plan tool's rule.
        { "list_response_plan_tasks", "incident-response-plans" },
        { "create_response_plan", "incident-response-plans" }, { "create_response_plan", "riskmanagement" },
        { "create_response_plan", "submit_risks" }, { "create_response_plan", "third-line" },
        { "update_response_plan", "incident-response-plans" }, { "update_response_plan", "third-line" },
        { "add_response_plan_task", "incident-response-plans" }, { "add_response_plan_task", "third-line" },
        { "update_response_plan_task", "incident-response-plans" }, { "update_response_plan_task", "third-line" },
        { "start_response_plan_execution", "incident_management" },
        { "start_response_plan_execution", "incident-response-plans" }, { "start_response_plan_execution", "third-line" },
        // M79 (T506–T508): entities_manage and the third line, for each entity structure tool.
        { "create_entity", "entities_manage" }, { "create_entity", "third-line" },
        { "create_entities", "entities_manage" }, { "create_entities", "third-line" },
        { "move_entity", "entities_manage" }, { "move_entity", "third-line" },
        { "delete_entity", "entities_manage" }, { "delete_entity", "third-line" },
        { "attach_entity_document", "entities_manage" }, { "attach_entity_document", "third-line" },
        // T559: entities_manage and the third line, for both application link tools.
        { "link_entity_applications", "entities_manage" }, { "link_entity_applications", "third-line" },
        { "unlink_entity_applications", "entities_manage" }, { "unlink_entity_applications", "third-line" },
        // T573: entities_manage and the third line, for both responsible tools.
        { "assign_entity_responsible", "entities_manage" }, { "assign_entity_responsible", "third-line" },
        { "unassign_entity_responsible", "entities_manage" }, { "unassign_entity_responsible", "third-line" },
        // T575: entities_manage and the third line, for the one tool that creates a person's record.
        { "create_person", "entities_manage" }, { "create_person", "third-line" },
        // M88 (T564, T565): the assessments claim and the third line, for both new run tools.
        { "answer_assessment_questions", "assessments" }, { "answer_assessment_questions", "third-line" },
        { "attach_assessment_evidence", "assessments" }, { "attach_assessment_evidence", "third-line" },
        // M88 (T568): the claim, each finding permission and the third line.
        { "submit_assessment_run", "assessments" }, { "submit_assessment_run", "vulnerabilities" },
        { "submit_assessment_run", "vulnerabilities_create" }, { "submit_assessment_run", "third-line" },
        // M87 (T551–T553): the assessments claim for each structure tool, and the third line for each write.
        { "get_assessment_structure", "assessments" },
        { "update_assessment", "assessments" }, { "update_assessment", "third-line" },
        { "create_assessment_questions", "assessments" }, { "create_assessment_questions", "third-line" },
        { "update_assessment_question", "assessments" }, { "update_assessment_question", "third-line" },
        { "arrange_assessment_questions", "assessments" }, { "arrange_assessment_questions", "third-line" },
        { "delete_assessment_question", "assessments" }, { "delete_assessment_question", "third-line" },
        { "add_assessment_options", "assessments" }, { "add_assessment_options", "third-line" },
        { "update_assessment_option", "assessments" }, { "update_assessment_option", "third-line" },
        { "delete_assessment_option", "assessments" }, { "delete_assessment_option", "third-line" },
        // M89 (T576–T578): each piece of every risk-link tool's rule.
        { "set_risk_entity", "riskmanagement" }, { "set_risk_entity", "submit_risks" }, { "set_risk_entity", "third-line" },
        { "unlink_risk_from_entity", "riskmanagement" }, { "unlink_risk_from_entity", "submit_risks" },
        { "unlink_risk_from_entity", "third-line" },
        { "link_risk_to_assessment_run", "assessments" }, { "link_risk_to_assessment_run", "riskmanagement" },
        { "link_risk_to_assessment_run", "third-line" },
        { "unlink_risk_from_assessment_run", "assessments" }, { "unlink_risk_from_assessment_run", "riskmanagement" },
        { "unlink_risk_from_assessment_run", "third-line" },
        { "link_risk_to_assessment_answer", "assessments" }, { "link_risk_to_assessment_answer", "riskmanagement" },
        { "link_risk_to_assessment_answer", "third-line" },
        { "unlink_risk_from_assessment_answer", "assessments" }, { "unlink_risk_from_assessment_answer", "riskmanagement" },
        { "unlink_risk_from_assessment_answer", "third-line" },
        { "link_risk_to_finding", "vulnerabilities" }, { "link_risk_to_finding", "vulnerabilities_create" },
        { "link_risk_to_finding", "riskmanagement" }, { "link_risk_to_finding", "third-line" },
        { "unlink_risk_from_finding", "vulnerabilities" }, { "unlink_risk_from_finding", "vulnerabilities_create" },
        { "unlink_risk_from_finding", "riskmanagement" }, { "unlink_risk_from_finding", "third-line" },
        // T667, T668: each piece of every finding batch's rule.
        { "update_findings_status", "vulnerabilities" }, { "update_findings_status", "vulnerabilities_update" },
        { "update_findings_status", "third-line" },
        { "update_findings_assignment", "vulnerabilities" }, { "update_findings_assignment", "vulnerabilities_create" },
        { "update_findings_assignment", "third-line" },
        { "add_findings_note", "vulnerabilities" }, { "add_findings_note", "third-line" },
        { "link_risks_to_findings", "vulnerabilities" }, { "link_risks_to_findings", "vulnerabilities_create" },
        { "link_risks_to_findings", "riskmanagement" }, { "link_risks_to_findings", "third-line" },
        { "unlink_risks_from_findings", "vulnerabilities" }, { "unlink_risks_from_findings", "vulnerabilities_create" },
        { "unlink_risks_from_findings", "riskmanagement" }, { "unlink_risks_from_findings", "third-line" },
        // M91 (T597–T599): each piece of every host lifecycle tool's rule.
        { "create_host", "hosts" }, { "create_host", "hosts_create" }, { "create_host", "third-line" },
        { "update_host", "hosts" }, { "update_host", "hosts_create" }, { "update_host", "third-line" },
        { "delete_host", "hosts" }, { "delete_host", "hosts_delete" }, { "delete_host", "third-line" },
        // M97 (T627, T628): each piece of both rules. delete_risk takes ANY review permission, so lacking one of them alone
        // is not a refusal (TestDeleteRiskNeedsTheDeletePermissionAndAReviewPermission covers lacking all of them).
        { "delete_risk", "riskmanagement" }, { "delete_risk", "delete_risk" }, { "delete_risk", "third-line" },
        { "cancel_mitigation_task", "riskmanagement" }, { "cancel_mitigation_task", "plan_mitigations" },
        { "cancel_mitigation_task", "third-line" },
        // M108 (T660–T663): each piece of every sub-record rule. retract_risk_flag takes ANY review permission, so lacking one
        // of them alone is not a refusal (TestRetractRiskFlagNeedsAReviewPermission covers lacking all of them).
        { "delete_entity_document", "entities_manage" }, { "delete_entity_document", "third-line" },
        { "delete_assessment_evidence", "assessments" }, { "delete_assessment_evidence", "third-line" },
        { "update_incident_timeline_entry", "incident_management" }, { "update_incident_timeline_entry", "third-line" },
        { "delete_incident_timeline_entry", "incident_management" }, { "delete_incident_timeline_entry", "third-line" },
        { "retract_risk_flag", "riskmanagement" }, { "retract_risk_flag", "third-line" },
        // M98 (T629–T631): each piece of the three deletion rules.
        { "delete_incident", "incident_management" }, { "delete_incident", "third-line" },
        { "delete_response_plan", "riskmanagement" }, { "delete_response_plan", "incident-response-plans" },
        { "delete_response_plan", "irp-delete" }, { "delete_response_plan", "third-line" },
        { "delete_response_plan_task", "incident-response-plans" }, { "delete_response_plan_task", "irp-delete" },
        { "delete_response_plan_task", "third-line" },
        // M99 (T633, T634): each piece of both person rules.
        { "update_person", "entities_manage" }, { "update_person", "third-line" },
        { "delete_person", "entities_manage" }, { "delete_person", "incident_management" },
        { "delete_person", "incident-response-plans" }, { "delete_person", "third-line" },
        // M99 (T635): each piece of the finding deletion's rule.
        { "delete_finding", "vulnerabilities" }, { "delete_finding", "vulnerabilities_delete" }, { "delete_finding", "third-line" },
        // M99 (T636): each piece of the rule both finding write tools take.
        { "create_finding", "vulnerabilities" }, { "create_finding", "vulnerabilities_create" }, { "create_finding", "third-line" },
        { "update_finding_fields", "vulnerabilities" }, { "update_finding_fields", "vulnerabilities_create" },
        { "update_finding_fields", "third-line" },
        // M100 (T637–T639): each piece of the assessment rule the three tools take.
        { "create_assessment", "assessments" }, { "create_assessment", "third-line" },
        { "delete_assessment", "assessments" }, { "delete_assessment", "third-line" },
        { "delete_assessment_run", "assessments" }, { "delete_assessment_run", "third-line" },
        // M102 (T642, T644–T646, T659): each piece of the register writes' and the archive's rules. The three indicator
        // definitions and the five committee tools (M103) ask for the administrator, whom no permission makes:
        // TestAnIndicatorsDefinitionIsAnAdministrators, TestACommitteeAndItsMembersAreAnAdministrators.
        { "save_risk_correlation", "riskmanagement" }, { "save_risk_correlation", "submit_risks" }, { "save_risk_correlation", "third-line" },
        { "delete_risk_correlation", "riskmanagement" }, { "delete_risk_correlation", "submit_risks" },
        { "delete_risk_correlation", "third-line" },
        { "record_kri_reading", "riskmanagement" }, { "record_kri_reading", "submit_risks" }, { "record_kri_reading", "third-line" },
        { "void_kri_reading", "riskmanagement" }, { "void_kri_reading", "submit_risks" }, { "void_kri_reading", "third-line" },
        { "link_kri_risk", "riskmanagement" }, { "link_kri_risk", "submit_risks" }, { "link_kri_risk", "third-line" },
        { "unlink_kri_risk", "riskmanagement" }, { "unlink_kri_risk", "submit_risks" }, { "unlink_kri_risk", "third-line" },
        { "declare_reassessment_event", "riskmanagement" }, { "declare_reassessment_event", "submit_risks" },
        { "declare_reassessment_event", "third-line" },
        { "add_reassessment_event_risks", "riskmanagement" }, { "add_reassessment_event_risks", "submit_risks" },
        { "add_reassessment_event_risks", "third-line" },
        { "assess_incident_backtest", "riskmanagement" }, { "assess_incident_backtest", "submit_risks" },
        { "assess_incident_backtest", "third-line" },
        // M104 (T649, T650): each piece of the third-party write rule.
        { "create_third_party", "third_party_manage" }, { "create_third_party", "third-line" },
        { "update_third_party", "third_party_manage" }, { "update_third_party", "third-line" },
        { "delete_third_party", "third_party_manage" }, { "delete_third_party", "third-line" },
        { "link_third_party", "third_party_manage" }, { "link_third_party", "third-line" },
        { "unlink_third_party", "third_party_manage" }, { "unlink_third_party", "third-line" },
        // M105 (T652–T654): each piece of the data-catalogue write rule.
        { "save_data_catalogue_record", "data_catalogue_manage" }, { "save_data_catalogue_record", "third-line" },
        { "create_legal_requirement", "data_catalogue_manage" }, { "create_legal_requirement", "third-line" },
        { "update_legal_requirement", "data_catalogue_manage" }, { "update_legal_requirement", "third-line" },
        { "delete_legal_requirement", "data_catalogue_manage" }, { "delete_legal_requirement", "third-line" },
        { "create_dpia", "data_catalogue_manage" }, { "create_dpia", "third-line" },
        { "update_dpia", "data_catalogue_manage" }, { "update_dpia", "third-line" },
        { "link_dpia", "data_catalogue_manage" }, { "link_dpia", "third-line" },
        { "unlink_dpia", "data_catalogue_manage" }, { "unlink_dpia", "third-line" },
        { "retire_dpia", "data_catalogue_manage" }, { "retire_dpia", "third-line" },
        // M106 (T655, T656): each piece of the inventory's write rule, and of the link tools' stricter one.
        { "create_ai_model", "ai_governance_manage" }, { "create_ai_model", "third-line" },
        { "update_ai_model", "ai_governance_manage" }, { "update_ai_model", "third-line" },
        { "set_ai_model_data", "ai_governance_manage" }, { "set_ai_model_data", "third-line" },
        { "retire_ai_model", "ai_governance_manage" }, { "retire_ai_model", "third-line" },
        { "record_ai_model_reading", "ai_governance_manage" }, { "record_ai_model_reading", "third-line" },
        { "void_ai_model_reading", "ai_governance_manage" }, { "void_ai_model_reading", "third-line" },
        { "link_ai_model_risk", "riskmanagement" }, { "link_ai_model_risk", "ai_governance_manage" }, { "link_ai_model_risk", "third-line" },
        { "unlink_ai_model_risk", "riskmanagement" }, { "unlink_ai_model_risk", "ai_governance_manage" },
        { "unlink_ai_model_risk", "third-line" },
        { "archive_risk", "riskmanagement" }, { "archive_risk", "close_risks" }, { "archive_risk", "third-line" },
        { "reopen_risk_archive", "riskmanagement" }, { "reopen_risk_archive", "close_risks" }, { "reopen_risk_archive", "third-line" }
    };

    [Theory]
    [InlineData("create_kri")]
    [InlineData("update_kri")]
    [InlineData("retire_kri")]
    public Task TestAnIndicatorsDefinitionIsAnAdministrators(string tool) =>
        // M102 (T643, S80 D8): POST, PUT and …/Retire of /Monitoring/Kris are RequireAdminOnly.
        AssertOnlyAnAdministratorMayRun(tool);

    [Theory]
    [InlineData("create_committee")]
    [InlineData("update_committee")]
    [InlineData("retire_committee")]
    [InlineData("add_committee_member")]
    [InlineData("remove_committee_member")]
    public Task TestACommitteeAndItsMembersAreAnAdministrators(string tool) =>
        // M103 (T647, T648, S80 D4, D8): POST, PUT, …/Retire and PUT and DELETE …/Members/{userId} of /RiskCommittees are
        // RequireAdminOnly (RiskCommitteesController.ConstitutePolicy).
        AssertOnlyAnAdministratorMayRun(tool);

    /// <summary>
    /// Every permission of the catalogue does not make an administrator, and the third line is refused whatever its role: the
    /// tool is not listed and a call is forbidden before any request reaches the API.
    /// </summary>
    private static async Task AssertOnlyAnAdministratorMayRun(string tool)
    {
        static AuthenticatedUserInfo User(string role, params string[] more)
        {
            var user = AgentRig.DefaultUser(AgentReadRig.AllCatalogKeys().Concat(more).ToArray());
            user.UserRole = role;
            return user;
        }
        foreach (var refused in new[] { User("Analyst"), User("Administrator", Model.DecisionCycle.ThirdLineAssurance.PermissionKey) })
        {
            var api = new RefusingRestService(HttpStatusCode.OK);
            var rig = AgentReadRig.OverAllRealServices(new RealClientServices(api), refused);

            Assert.DoesNotContain(tool, await rig.ListAsync());
            var answer = await rig.CallAsync(tool, AgentAllTools.ArgumentsFor(tool));

            Assert.Equal("forbidden", answer.Status);
            Assert.Null(answer.Data);
            Assert.Empty(api.Requests);
        }
        foreach (var admitted in new[] { "Administrator", "Admin" })
            Assert.Contains(tool, await AgentReadRig.OverAllFixtures(user: User(admitted)).ListAsync());
    }

    [Fact]
    public async Task TestUpdateRiskMitigationAdmitsEitherMitigationPermissionAndRefusesNeither()
    {
        // RequireMitigation is the Administrator role, accept_mitigation OR plan_mitigations: lacking both is a refusal with
        // no request; holding either one lists the tool (the server would admit the PUT).
        static AuthenticatedUserInfo Without(params string[] lacking) =>
            AgentRig.DefaultUser(AgentReadRig.AllCatalogKeys().Where(k => !lacking.Contains(k)).ToArray());
        var api = new RefusingRestService(HttpStatusCode.OK);
        var neither = AgentReadRig.OverAllRealServices(new RealClientServices(api), Without("accept_mitigation", "plan_mitigations"));

        Assert.DoesNotContain("update_risk_mitigation", await neither.ListAsync());
        var refused = await neither.CallAsync("update_risk_mitigation", AgentAllTools.ArgumentsFor("update_risk_mitigation"));
        Assert.Equal("forbidden", refused.Status);
        Assert.Empty(api.Requests);

        foreach (var held in new[] { "accept_mitigation", "plan_mitigations" })
        {
            var other = held == "accept_mitigation" ? "plan_mitigations" : "accept_mitigation";
            Assert.Contains("update_risk_mitigation", await AgentReadRig.OverAllFixtures(user: Without(other)).ListAsync());
        }
    }

    [Theory]
    [MemberData(nameof(ReviewToolWithoutOnePermission))]
    public async Task TestAReviewToolLackingAnyPermissionOfItsRuleIsHiddenAndRefusedBeforeTheApi(string tool, string lacking)
    {
        // Everything else held, not an administrator: one missing piece of the AND is enough to refuse with no request.
        var user = AgentRig.DefaultUser(lacking == "third-line"
            ? AgentReadRig.AllCatalogKeys().Append(Model.DecisionCycle.ThirdLineAssurance.PermissionKey).ToArray()
            : AgentReadRig.AllCatalogKeys().Where(k => k != lacking).ToArray());
        var api = new RefusingRestService(HttpStatusCode.OK);
        var rig = AgentReadRig.OverAllRealServices(new RealClientServices(api), user);

        Assert.DoesNotContain(tool, await rig.ListAsync());
        var answer = await rig.CallAsync(tool, AgentAllTools.ArgumentsFor(tool));

        Assert.True(answer.IsError);
        Assert.Equal("forbidden", answer.Status);
        Assert.Null(answer.Data);
        Assert.Empty(api.Requests);
    }

    [Theory]
    [InlineData("list_risk_assignees")]
    [InlineData("list_risk_review_options")]
    public async Task TestTheThirdLineReadsTheReviewOptionsButNotThePeopleList(string tool)
    {
        var auditor = AgentRig.DefaultUser(Model.DecisionCycle.ThirdLineAssurance.PermissionKey, "riskmanagement");
        var listed = await AgentReadRig.OverFixtures(user: auditor).ListAsync();

        Assert.Equal(tool == "list_risk_review_options", listed.Contains(tool));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "refused")]
    [InlineData(HttpStatusCode.UnprocessableEntity, "refused_by_rule")]
    public async Task TestAClosingTheApiRefusesAtTheWriteIsACleanErrorWithNoServerText(HttpStatusCode refusal, string status)
    {
        // Every read the tool makes is answered; the user approves; then the server refuses the POST itself — a 403, or a
        // governance rule (422). The answer is a fixed status and sentence: no data, and never the server's own text.
        var api = new RefusingRestService(HttpStatusCode.NotFound);
        var risk = new DAL.Entities.Risk
        {
            Id = 1, Subject = "Payroll fraud", Status = "New", Notes = "", Assessment = "", ReferenceId = "",
            RiskCatalogMapping = "", ThreatCatalogMapping = "", LastUpdate = new DateTime(2026, 2, 1)
        };
        api.Responder = (method, path) => (method, path) switch
        {
            ("GET", "/Risks") => (HttpStatusCode.OK, System.Text.Json.JsonSerializer.Serialize(new[] { risk })),
            ("GET", "/Risks/1/Entity") => (HttpStatusCode.OK, "7"),
            ("GET", "/Risks/1/Mitigation") => (HttpStatusCode.OK, "{\"id\":3,\"riskId\":1,\"mitigationPercent\":100}"),
            ("GET", "/Risks/CloseReasons") => (HttpStatusCode.OK, "[{\"value\":1,\"name\":\"Mitigated\"}]"),
            ("GET", "/Risks/1/MgmtReviews") => (HttpStatusCode.OK, "[]"),
            ("GET", "/RiskFlags/Risks/1") => (HttpStatusCode.OK, "{\"riskId\":1,\"flags\":[],\"gateA\":{\"holds\":false}}"),
            ("POST", "/Risks/1/Closure") => (refusal,
                "{\"error\":\"invalid_transition\",\"message\":\"server text vault:v1:9:c2VjcmV0\"}"),
            _ => null
        };
        var prompter = new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) };
        var rig = AgentReadRig.OverTools(new RealClientServices(api).All, AgentClassificationOptions.Off,
            AgentReadRig.Everything(), prompter: prompter);
        var version = (string?)(await rig.CallAsync("get_risk", new JsonObject { ["risk_id"] = 1 })).Data!["version"];

        var answer = await rig.CallAsync("close_risk", new JsonObject
        {
            ["risk_id"] = 1, ["version"] = version, ["close_reason_id"] = 1, ["reason"] = "No longer applies after the review."
        });

        Assert.Single(prompter.WritePrompts);
        Assert.Contains("POST /Risks/1/Closure", api.Requests);
        Assert.True(answer.IsError, answer.Body);
        Assert.Equal(status, answer.Status);
        Assert.Equal(2, answer.Structured.Count); // status and message, nothing else
        Assert.DoesNotContain("server text", answer.Body);
        Assert.DoesNotContain("vault:v1", answer.Body);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "{\"title\":\"Forbidden\",\"detail\":\"server text vault:v1:9:c2VjcmV0\"}", "refused")]
    [InlineData(HttpStatusCode.BadRequest,
        "{\"error\":\"unknown_technique\",\"techniqueId\":\"T1059\",\"message\":\"server text vault:v1:9:c2VjcmV0\"}",
        "unknown_technique")]
    [InlineData(HttpStatusCode.BadRequest,
        "{\"error\":\"revoked_technique\",\"techniqueId\":\"T1059\",\"replacementTechniqueId\":\"T1059.001\"," +
        "\"message\":\"server text vault:v1:9:c2VjcmV0\"}", "revoked_technique")]
    public async Task TestATechniqueLinkTheApiRefusesAtTheWriteIsACleanErrorWithNoServerText(HttpStatusCode refusal,
        string body, string status)
    {
        // Over the real REST services: every read answered, the user approves, then the server refuses the POST itself — a
        // 403, or the loaded catalogue's typed refusal. A fixed status and sentence: no data, never the server's own text.
        var api = new RefusingRestService(HttpStatusCode.NotFound);
        var risk = new DAL.Entities.Risk
        {
            Id = 1, Subject = "Payroll fraud", Status = "New", Notes = "", Assessment = "", ReferenceId = "",
            RiskCatalogMapping = "", ThreatCatalogMapping = "", LastUpdate = new DateTime(2026, 2, 1)
        };
        api.Responder = (method, path) => (method, path) switch
        {
            ("GET", "/Risks") => (HttpStatusCode.OK, System.Text.Json.JsonSerializer.Serialize(new[] { risk })),
            ("GET", "/ExploitationSignals/Risks/1/Techniques") => (HttpStatusCode.OK, "[]"),
            ("GET", "/ExploitationSignals/Attack/Status") => (HttpStatusCode.OK, "{\"loaded\":true,\"version\":\"17.1\"}"),
            ("GET", "/ExploitationSignals/Attack/Techniques/T1059") =>
                (HttpStatusCode.OK, "{\"techniqueId\":\"T1059\",\"name\":\"Command and Scripting Interpreter\"}"),
            ("POST", "/ExploitationSignals/Risks/1/Techniques") => (refusal, body),
            _ => null
        };
        var prompter = new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) };
        var rig = AgentReadRig.OverTools(new RealClientServices(api).All, AgentClassificationOptions.Off,
            AgentReadRig.Everything(), prompter: prompter);
        var read = await rig.CallAsync("get_risk_techniques", new JsonObject { ["risk_id"] = 1 });
        Assert.False(read.IsError, read.Body);

        var answer = await rig.CallAsync("add_risk_techniques", new JsonObject
        {
            ["risk_id"] = 1, ["techniques_version"] = (string?)read.Data!["techniques_version"],
            ["technique_ids"] = new JsonArray("T1059")
        });

        Assert.Single(prompter.WritePrompts);
        Assert.Contains("POST /ExploitationSignals/Risks/1/Techniques", api.Requests);
        Assert.True(answer.IsError, answer.Body);
        Assert.Equal(status, answer.Status);
        Assert.Equal(2, answer.Structured.Count); // status and message, nothing else
        Assert.DoesNotContain("server text", answer.Body);
        Assert.DoesNotContain("vault:v1", answer.Body);
        if (status == "revoked_technique") Assert.Contains("T1059.001", (string?)answer.Structured["message"]);
    }

    [Fact]
    public async Task TestEveryToolCallDeclaresTheRegistrationsNameCleanedAndTheUsersOwnCallsDoNot()
    {
        // M72 D5: beside the id, the registration's name travels as a declared label — accents removed, anything else not
        // printable ASCII (or markup-like) a '?', at most 48 characters. The user's own calls carry neither header.
        var api = new RefusingRestService(HttpStatusCode.Forbidden);
        var services = new RealClientServices(api);
        var rig = new AgentRig(tools: services.Catalog, user: AgentReadRig.Everything());
        var (agent, key) = rig.RegisterApproved("Revisão de riscos <IA> \"agente\" ＜x＞ com nome longo demais aqui");
        rig.Grant(agent, 1, AgentAccessMode.Read);

        await rig.SendAsync(AgentRig.Post(AgentRig.ToolCall(1, "search_risks", $"{{\"agent_key\":\"{key}\"}}")));
        var declared = api.AgentNameHeaders.ToList();
        try { await services.Read.Risks.GetAllRisksAsync(); } catch (Exception) { /* refused, as configured */ }

        Assert.NotEmpty(declared);
        var name = Assert.Single(declared.Distinct());
        Assert.NotNull(name);
        Assert.StartsWith("Revisao de riscos ?IA? ?agente? ?x? com nome", name);
        Assert.True(name!.Length <= Model.Agents.AgentContextHeader.MaxDeclaredNameLength, name);
        Assert.Equal(name, Model.Agents.AgentContextHeader.ParseDeclaredName(name)); // what the server accepts as is
        Assert.Null(api.AgentNameHeaders.Last());                                  // the screens' own call
        Assert.Null(api.AgentHeaders.Last());
    }

    [Fact]
    public async Task TestEveryReadToolCallCarriesTheAgentHeaderAndTheUsersOwnCallsDoNot()
    {
        var api = new RefusingRestService(HttpStatusCode.Forbidden);
        var services = new RealClientServices(api);
        var rig = AgentReadRig.OverRealServices(services);

        await rig.CallAsync("search_risks");
        var agentHeaders = api.AgentHeaders.ToList();
        try { await services.Read.Risks.GetAllRisksAsync(); } catch (Exception) { /* refused, as configured */ }

        Assert.NotEmpty(agentHeaders);
        Assert.All(agentHeaders, h => Assert.Equal(rig.Agent.Id, h));
        Assert.Null(api.AgentHeaders.Last());                      // the screens' own call, outside any agent scope
        Assert.DoesNotContain(rig.Key, string.Join("|", api.AgentHeaders.Where(h => h is not null)));
    }
}
