using GUIClient.ViewModels.Dialogs;
using GUIClient.ViewModels.Dialogs.Results;

namespace GUIClient.Views.Dialogs;

/// <summary>Admin → Plugins: the read-only approval history and data-access log of one plugin key (S79 D2.11 and D3.7, T608, T612).</summary>
public partial class PluginHistoryDialog : DialogWindowBase<DialogResultBase>
{
    public PluginHistoryDialog()
    {
        InitializeComponent();
    }
}
