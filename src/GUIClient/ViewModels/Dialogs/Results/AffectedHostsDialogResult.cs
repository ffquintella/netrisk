using GUIClient.Navigation;

namespace GUIClient.ViewModels.Dialogs.Results;

/// <summary>What the affected-servers dialog closes with (M82, IX-2): the host the user chose to open, or none. The caller navigates.</summary>
public class AffectedHostsDialogResult : DialogResultBase
{
    public NavigationTarget? Target { get; init; }
}
