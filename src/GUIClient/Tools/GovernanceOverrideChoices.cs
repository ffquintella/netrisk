using System.Collections.Generic;
using DAL.Entities;
using Model.Authentication;
using Model.Entities;

namespace GUIClient.Tools;

/// <summary>
/// The close dialog's governance override (T496, S66), as pure rules so they are tested headless. For showing only: the
/// API decides (direct grant read from the database, justification, not through an agent or an API token).
/// </summary>
public static class GovernanceOverrideChoices
{
    /// <summary>
    /// Whether the dialog offers the override: the server says the user holds the key as a direct grant, the only grant
    /// it honours. Not <see cref="AuthenticatedUserInfo.UserPermissions"/>, which merges in the role's grants, and not
    /// <c>PermissionTool.VerifyPermission</c>, whose administrator shortcut would offer it to every administrator.
    /// </summary>
    public static bool IsOffered(AuthenticatedUserInfo? user) => user?.HoldsRiskAdministratorDirectly ?? false;

    /// <summary>The localization keys naming the four rules the override may lift, in the server's order.</summary>
    public static readonly IReadOnlyList<string> RuleLabelKeys =
    [
        "GovernanceOverrideRuleGateA",
        "GovernanceOverrideRuleNoReview",
        "GovernanceOverrideRuleCountersignature",
        "GovernanceOverrideRuleReviewRequested"
    ];

    /// <summary>Whether <paramref name="justification"/> would be accepted: the server's own rule.</summary>
    public static bool IsJustificationValid(string? justification) =>
        RiskAdministratorPermission.JustificationRefusal(justification) is null;

    /// <summary>Puts the opt-in and the trimmed justification on a closure built by <c>RiskReviewChoices.NewClosure</c>.</summary>
    public static Closure Apply(Closure closure, string justification)
    {
        closure.BypassGovernance = true;
        closure.BypassJustification = justification.Trim();
        return closure;
    }
}
