using System;
using GUIClient.Navigation;
using GUIClient.Tools.ServerConnection;
using GUIClient.ViewModels;
using GUIClient.Views;

namespace GUIClient.Helpers;

/// <summary>
/// The diagnostics on demand, from the Tools menu and the sign-in window: one modeless window for both (IX-1).
/// </summary>
public sealed class ConnectionDiagnosticsOpener(INavigationService navigation) : IConnectionDiagnosticsOpener
{
    // The last caller's: a window that was already open answers to whoever asked for it last.
    private Action? _recovered;

    public void Open(Action? recovered = null)
    {
        _recovered = recovered;

        navigation.ShowAuxiliaryWindow<ConnectionDiagnosticsWindow>(() =>
        {
            var viewModel = new ConnectionDiagnosticsViewModel(ConnectionDiagnosticsMode.Running);
            viewModel.Closed += (_, isRecovered) =>
            {
                if (isRecovered) _recovered?.Invoke();
            };
            return viewModel;
        });
    }
}
