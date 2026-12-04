using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using GUIClient.Agents;
using GUIClient.ViewModels.Agents;
using GUIClient.ViewModels.Dialogs;
using GUIClient.ViewModels.Dialogs.Results;

namespace GUIClient.Views.Agents;

public partial class AgentAccessDialog : DialogWindowBase<AgentAccessDialogResult>
{
    public AgentAccessDialog()
    {
        AvaloniaXamlLoader.Load(this);
    }

    /// <summary>Deny takes the focus and Grant arms late, so a stray keystroke cannot grant access.</summary>
    protected override void OnOpened()
    {
        // The window sizes to its content but never past the screen: beyond that the middle scrolls
        // and the pinned Grant/Deny buttons stay reachable.
        var screen = Screens.ScreenFromVisual(this) ?? Screens.Primary;
        if (screen is not null)
            MaxHeight = screen.WorkingArea.Height / screen.Scaling * 0.92;

        this.FindControl<Button>("BtDeny")?.Focus();
        (DataContext as AgentAccessDialogViewModel)?.StartArming(AgentApprovalTiming.ArmDelay);
    }
}
