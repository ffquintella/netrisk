using GUIClient.Navigation;

namespace GUIClient.ViewModels.Dialogs.Results;

/// <summary>What the topology map closes with (S83): the host the user chose to open, or none. The caller navigates.</summary>
public class TopologyMapDialogResult : DialogResultBase
{
    public NavigationTarget? Target { get; init; }
}
