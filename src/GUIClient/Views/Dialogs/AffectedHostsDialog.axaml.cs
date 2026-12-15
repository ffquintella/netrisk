using GUIClient.ViewModels.Dialogs;
using GUIClient.ViewModels.Dialogs.Results;

namespace GUIClient.Views.Dialogs;

/// <summary>The Findings screen's read-only list of the hosts showing one vulnerability (M82, T530, S70).</summary>
public partial class AffectedHostsDialog : DialogWindowBase<AffectedHostsDialogResult>
{
    public AffectedHostsDialog()
    {
        InitializeComponent();
    }
}
