using Model.DecisionCycle;

namespace GUIClient.ViewModels.Dialogs.Results;

/// <summary>The meeting the request dialog registered, when the server accepted it (S65, T491).</summary>
public class RequestCommitteeMeetingDialogResult : DialogResultBase
{
    public RiskCommitteeMeetingDto? Meeting { get; set; }
}
