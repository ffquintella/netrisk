using Avalonia.Controls;
using GUIClient.ViewModels.Dialogs;
using GUIClient.ViewModels.Dialogs.Results;

namespace GUIClient.Views.ApiTokens;

public partial class IssueApiTokenDialog : DialogWindowBase<IssueApiTokenDialogResult>
{
    public IssueApiTokenDialog()
    {
        InitializeComponent();
    }

    protected override void OnOpened() => this.FindControl<TextBox>("TxtTokenName")?.Focus();
}
