using GUIClient.Tools.Hosts;

namespace GUIClient.ViewModels.Dialogs.Parameters;

/// <summary>The finding the Hosts view's details dialog opens on (T669), with the names the grid already resolved.</summary>
public class FindingDetailsDialogParameter : NavigationParameterBase
{
    public required HostVulnerabilityRow Row { get; init; }

    /// <summary>The selected host's name: the finding's own <c>Host</c> navigation is not loaded by the host listing.</summary>
    public string? HostName { get; init; }
}
