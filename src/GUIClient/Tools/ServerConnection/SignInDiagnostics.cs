using System;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.Tools.ServerConnection;

/// <summary>Opens the connection diagnostics window from a screen that is already open (T700).</summary>
public interface IConnectionDiagnosticsOpener
{
    /// <summary>Opens the window without blocking the screen that asked, or brings the open one to the front.</summary>
    /// <param name="recovered">Runs when the window closes after the server answered over the settings in use.</param>
    void Open(Action? recovered = null);
}

/// <summary>
/// The sign-in window's own way into the connection diagnostics (T700). It asks for no session, and a form that is ready
/// is left as it is: only one that could load nothing from the server is loaded again.
/// </summary>
public sealed class SignInDiagnostics
{
    /// <param name="isFormReady">Whether the sign-in already has what it needs from the server.</param>
    /// <param name="reloadForm">Asks the server again for what the sign-in needs.</param>
    public SignInDiagnostics(IConnectionDiagnosticsOpener opener, Func<bool> isFormReady, Action reloadForm)
    {
        Open = ReactiveCommand.Create(() => opener.Open(() =>
        {
            if (!isFormReady()) reloadForm();
        }));
    }

    public ReactiveCommand<RxVoid, RxVoid> Open { get; }
}
