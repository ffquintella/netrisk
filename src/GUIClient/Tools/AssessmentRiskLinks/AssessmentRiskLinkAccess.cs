using System;
using Model.Authentication;

namespace GUIClient.Tools.AssessmentRiskLinks;

/// <summary>
/// Who may do what with the risk links of an assessment run (M86, T546, S72 D9): the client-side mirror of the
/// policies on <c>AssessmentRunRisksController</c> and <c>RisksController.GetAssessmentRunsCitingRisk</c>, used only to
/// show or hide buttons. The API decides every call; the mirror fails closed and never admits the third line to a write
/// (<see cref="PermissionGate"/> carries that rule, as <c>ThirdLineReadOnlyRequirement</c> does on the server).
/// </summary>
public static class AssessmentRiskLinkAccess
{
    public const string AssessmentsPermission = "assessments";

    /// <summary>
    /// Link and unlink an existing risk: the class-level <c>RequireAssessmentAccess</c> (the <c>assessments</c> claim
    /// alone) AND <c>RequireRiskmanagement</c> (<c>riskmanagement</c> or the <c>Administrator</c> role, not the Admin
    /// claim), never the third line.
    /// </summary>
    public static bool CanLink(AuthenticatedUserInfo? user) =>
        user is not null
        && PermissionGate.Allows(user.UserPermissions, AssessmentsPermission)
        && IsRiskManagementAudience(user);

    /// <summary>
    /// Create a risk from an answer: <c>RequireAssessmentAccess</c> AND <c>RequireSubmitRisk</c> (the
    /// <c>submit_risks</c> claim alone), never the third line.
    /// </summary>
    public static bool CanCreateFromAnswer(AuthenticatedUserInfo? user) =>
        user is not null
        && PermissionGate.Allows(user.UserPermissions, AssessmentsPermission)
        && RiskRecordAccess.CanSubmit(user);

    /// <summary>
    /// Create a risk for the run: the risk editor's own <c>POST /Risks</c> (<c>RequireSubmitRisk</c>) and then a run
    /// link (<see cref="CanLink"/>), so both are needed — a user with only one would end with an unlinked risk or a
    /// dialog every save of which is refused.
    /// </summary>
    public static bool CanCreateForRun(AuthenticatedUserInfo? user) => CanLink(user) && RiskRecordAccess.CanSubmit(user);

    /// <summary>
    /// The risk screen's "Assessments citing this risk": <c>GET /Risks/{id}/assessment-runs</c> carries
    /// <c>RequireRiskmanagement</c> AND <c>RequireAssessmentAccess</c> (S72 D14 — the answer is assessment data), so the
    /// panel needs both. A read, so the third line is admitted.
    /// </summary>
    public static bool CanReadCitations(AuthenticatedUserInfo? user) =>
        user is not null && IsRiskManagementAudience(user) && CanOpenRun(user);

    /// <summary>
    /// Opening a citing run in the run viewer reads the assessment and its runs, which carry
    /// <c>RequireAssessmentAccess</c>. A read, so the third line is admitted.
    /// </summary>
    public static bool CanOpenRun(AuthenticatedUserInfo? user) =>
        user?.UserPermissions?.Contains(AssessmentsPermission) ?? false;

    private static bool IsRiskManagementAudience(AuthenticatedUserInfo user) =>
        (user.UserPermissions?.Contains(RiskRecordAccess.RiskManagementPermission) ?? false)
        || string.Equals(user.UserRole, "Administrator", StringComparison.Ordinal);
}
