using GUIClient.ViewModels.Dialogs;
using GUIClient.ViewModels.Dialogs.Results;

namespace GUIClient.Views.Dialogs;

/// <summary>Admin → Plugins: the read-only approval history of one plugin key (S79 D2.11, T608).</summary>
public partial class PluginHistoryDialog : DialogWindowBase<DialogResultBase>
{
    public PluginHistoryDialog()
    {
        InitializeComponent();
    }
}
