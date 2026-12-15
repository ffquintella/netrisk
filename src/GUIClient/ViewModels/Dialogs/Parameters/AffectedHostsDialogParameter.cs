using GUIClient.Tools.Hosts;

namespace GUIClient.ViewModels.Dialogs.Parameters;

/// <summary>What the Findings screen opens the affected-servers dialog on (M82, T530, S70): the selected finding's key, or none.</summary>
public class AffectedHostsDialogParameter : NavigationParameterBase
{
    public AffectedHostsSeed Seed { get; set; } = AffectedHostsSeed.None;
}
