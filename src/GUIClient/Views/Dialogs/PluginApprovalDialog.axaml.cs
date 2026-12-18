using GUIClient.ViewModels.Dialogs;
using GUIClient.ViewModels.Dialogs.Results;

namespace GUIClient.Views.Dialogs;

/// <summary>Admin → Plugins: the install-time approval of a manifest plugin (S79 D2.3, T608).</summary>
public partial class PluginApprovalDialog : DialogWindowBase<DialogResultBase>
{
    public PluginApprovalDialog()
    {
        InitializeComponent();
    }
}
