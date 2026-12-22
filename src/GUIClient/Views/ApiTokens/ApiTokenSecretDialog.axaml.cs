using System;
using Avalonia.Controls;
using Avalonia.Input;
using GUIClient.ViewModels.ApiTokens;
using GUIClient.ViewModels.Dialogs;
using GUIClient.ViewModels.Dialogs.Results;

namespace GUIClient.Views.ApiTokens;

/// <summary>
/// The one-time secret window (T592, S77). Esc and the window's own close ask first while the token is unacknowledged,
/// and the secret is dropped from the view-model however the window ends.
/// </summary>
public partial class ApiTokenSecretDialog : DialogWindowBase<DialogResultBase>
{
    public ApiTokenSecretDialog()
    {
        InitializeComponent();
    }

    protected override void OnOpened() => this.FindControl<Button>("BtCopyToken")?.Focus();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && DataContext is ApiTokenSecretDialogViewModel vm)
        {
            e.Handled = true;
            _ = vm.RequestCloseAsync();
            return;
        }

        base.OnKeyDown(e);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (DataContext is ApiTokenSecretDialogViewModel { NeedsCloseConfirmation: true } vm)
        {
            e.Cancel = true;
            _ = vm.RequestCloseAsync();
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        (DataContext as ApiTokenSecretDialogViewModel)?.Release();
        base.OnClosed(e);
    }
}
