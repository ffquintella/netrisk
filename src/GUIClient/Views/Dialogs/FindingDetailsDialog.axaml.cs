using GUIClient.ViewModels.Dialogs;
using GUIClient.ViewModels.Dialogs.Results;

namespace GUIClient.Views.Dialogs;

/// <summary>The Hosts view's read-only details of one finding, with the explanation of its CVEs (T669, S38).</summary>
public partial class FindingDetailsDialog : DialogWindowBase<DialogResultBase>
{
    public FindingDetailsDialog()
    {
        InitializeComponent();
    }
}
