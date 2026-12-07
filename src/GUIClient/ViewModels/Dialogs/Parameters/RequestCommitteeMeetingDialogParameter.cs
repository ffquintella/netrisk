using DAL.Enums;

namespace GUIClient.ViewModels.Dialogs.Parameters;

/// <summary>Input to the request-meeting dialog of the committee secretary area (S65, T491).</summary>
public class RequestCommitteeMeetingDialogParameter : NavigationParameterBase
{
    public int CommitteeId { get; set; }

    public string CommitteeName { get; set; } = string.Empty;

    /// <summary>The capacity chosen on the screen; the dialog starts from it and lets the person change it.</summary>
    public ActingCapacity ActingCapacity { get; set; } = ActingCapacity.Committee;
}
