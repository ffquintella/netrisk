using GUIClient.ViewModels;
using Model;

namespace GUIClient.Extensions;

static class IntStatusExtension
{
    /// <summary>The status label in the active UI language (the English label is also the resource key).</summary>
    public static string StatusString(this IntStatus status) => ViewModelBase.Localizer[StatusKey(status)];

    internal static string StatusKey(IntStatus status)
    {
        switch (status)
        {
                case IntStatus.Open:
                    return "Open";
                case IntStatus.Closed:
                    return "Closed";
                case IntStatus.Critical:
                    return "Critical";
                case IntStatus.New:
                    return "New";
                case IntStatus.Duplicated:
                    return "Duplicate";
                case IntStatus.Fixed:
                    return "Fixed";
                case IntStatus.Mitigated:
                    return "Mitigated";
                case IntStatus.Prioritized:
                    return "Prioritized";
                case IntStatus.Rejected:
                    return "Rejected";
                case IntStatus.Reopened:
                    return "Reopened";
                case IntStatus.AwaitingFix:
                    return "Awaiting Fix";
                case IntStatus.FixAvailable:
                    return "Fix Available";
                case IntStatus.ManagementReview:
                    return "Management Review";
                case IntStatus.MitigationPlanned:
                    return "Mitigation Planned";
                case IntStatus.NotRelevant:
                    return "Not Relevant";
                case IntStatus.UnderReview:
                    return "Under Review";
                case IntStatus.AwaitingInternalResponse:
                    return "Awaiting Internal Response";
                case IntStatus.AwaitingUserResponse:
                    return "Awaiting User Response";
                case IntStatus.AwaitingVendorResponse:
                    return "Awaiting Vendor Response";
                case IntStatus.FixInProgress:
                    return "Fix In Progress";
                case IntStatus.FixNotApplicable:
                    return "Fix Not Applicable";
                case IntStatus.FixNotAvailable:
                    return "Fix Not Available";
                case IntStatus.FixNotPossible:
                    return "Fix Not Possible";
                case IntStatus.FixNotRequired:
                    return "Fix Not Required";
                case IntStatus.SentForPatch:
                    return "Sent For Patch";
                case IntStatus.AwaitingFixVerification:
                    return "Awaiting Fix Verification";
                case IntStatus.Ok:
                    return "Ok";
                case IntStatus.Solved:
                    return "Solved";
                case IntStatus.Retired:
                    return "Retired";
                case IntStatus.AwaitingApproval:
                    return "Awaiting Approval";
                case IntStatus.Outdated:
                    return "Outdated";
                case IntStatus.FixVerified:
                    return "Fix Verified";
                case IntStatus.FixWithProblems:
                    return "Fix With Problems";
                case IntStatus.FixNotVerified:
                    return "Fix Not Verified";
                case IntStatus.FixNotTested:
                    return "Fix Not Tested";
                case IntStatus.Regular:
                    return "Regular";
                case IntStatus.Deleted:
                    return "Deleted";
                case IntStatus.NeedsMoreInfo:
                    return "Needs More Info";
                case IntStatus.NeedsFurtherInvestigation:
                    return "Needs Further Investigation";
                case IntStatus.Verified:
                    return "Verified";
                case IntStatus.Active:
                    return "Active";
                case IntStatus.NeedsFix:
                    return "Needs Fix";
                case IntStatus.Disabled:
                    return "Disabled";
                case IntStatus.UnderMaintenance:
                    return "Under Maintenance";
                default:
                    return "Unrecognized status";
        }
    }
}
