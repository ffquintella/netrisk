using GUIClient.ViewModels.Dialogs;
using GUIClient.ViewModels.Dialogs.Results;

namespace GUIClient.Views.Dialogs;

/// <summary>The Entities screen's read-only change history of one entity (S68, T514).</summary>
public partial class EntityHistoryDialog : DialogWindowBase<DialogResultBase>
{
    public EntityHistoryDialog()
    {
        InitializeComponent();
    }
}
