using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Tools;
using GUIClient.Tools.ServerConnection;
using Model.Configuration;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.ViewModels;

/// <summary>
/// The connection diagnostics window (T700). What it decides is in <see cref="ConnectionDiagnosticsModel"/>, which the
/// tests cover; here are its texts, its commands and the client's own facts.
/// </summary>
public class ConnectionDiagnosticsViewModel : ViewModelBase
{
    #region LANGUAGE

    public string StrTitle { get; } = Localizer["ConnDiagTitle"];
    public string StrIntro { get; } = Localizer["ConnDiagIntro"];
    public string StrServerUrl { get; } = Localizer["ConnDiagServerUrl"];
    public string StrUrlInvalid { get; } = Localizer["ServerUrlInvalidMSG"];
    public string StrUrlManaged { get; } = Localizer["ConnDiagUrlManagedMSG"];
    public string StrAllowInvalid { get; } = Localizer["ConnDiagAllowInvalid"];
    public string StrAllowInvalidWarning { get; } = Localizer["ConnDiagAllowInvalidWarningMSG"];
    public string StrChecks { get; } = Localizer["ConnDiagChecks"];
    public string StrTestAgain { get; } = Localizer["ConnDiagTestAgain"];
    public string StrCopyReport { get; } = Localizer["ConnDiagCopyReport"];
    public string StrContinueBlocked { get; } = Localizer["ConnDiagContinueBlockedMSG"];
    public string StrExitNow { get; } = Localizer["ConnDiagExitNow"];

    /// <summary>Before the main window there is nothing to go back to: closing ends the application.</summary>
    public string StrDismiss { get; }

    #endregion

    #region PROPERTIES

    public ConnectionDiagnosticsModel Model { get; }

    private string _copyResult = string.Empty;

    /// <summary>Whether the last copy worked; empty before one.</summary>
    public string CopyResult
    {
        get => _copyResult;
        private set => this.RaiseAndSetIfChanged(ref _copyResult, value);
    }

    #endregion

    #region COMMANDS

    public ReactiveCommand<RxVoid, RxVoid> BtTestClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtSaveClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtCopyClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtContinueClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtDismissClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtExitClicked { get; }

    #endregion

    #region EVENTS

    /// <summary>The window has to close; true when the main window should open next.</summary>
    public event EventHandler<bool> Completed = delegate { };

    /// <summary>The window closed, however it was closed; true when the server answers over the settings in use.</summary>
    public event EventHandler<bool> Closed = delegate { };

    #endregion

    /// <param name="candidateUrl">An address to start from instead of the saved one.</param>
    public ConnectionDiagnosticsViewModel(ConnectionDiagnosticsMode mode, string? candidateUrl = null)
    {
        Model = new ConnectionDiagnosticsModel(
            GetService<IConnectionDiagnostics>(),
            GetService<IMutableConfigurationService>(),
            GetService<ServerConfiguration>().AllowInvalidCertificate,
            new ConnectionReportContext(
                Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? string.Empty,
                RuntimeInformation.OSDescription,
                IsUrlManaged: Program.DeployedServerUrl != null),
            mode,
            key => Localizer[key],
            candidateUrl);

        StrDismiss = Model.IsStartup ? Localizer["Exit"] : StrClose;

        BtTestClicked = ReactiveCommand.CreateFromTask(StartAsync);
        BtSaveClicked = ReactiveCommand.Create(() => { Model.Save(); });
        BtCopyClicked = ReactiveCommand.CreateFromTask(ExecuteCopyAsync);
        BtContinueClicked = ReactiveCommand.Create(() =>
        {
            if (Model.CanContinue) Completed.Invoke(this, true);
        });
        BtDismissClicked = ReactiveCommand.Create(() => Completed.Invoke(this, false));
        BtExitClicked = ReactiveCommand.Create(ExecuteExit);
    }

    /// <summary>Runs the checks over the parameters on screen; also what the window does when it opens.</summary>
    public Task StartAsync()
    {
        CopyResult = string.Empty;
        return Model.RunAsync();
    }

    private async Task ExecuteCopyAsync()
    {
        var copied = false;
        try
        {
            copied = Model.HasReport && await ClipboardAccessor.SetTextAsync(Model.ReportText);
        }
        catch (Exception ex)
        {
            // Another application can hold the clipboard; it is not a reason to lose the window.
            Logger.Warning(ex, "Could not copy the connection report");
        }

        CopyResult = Localizer[copied ? "ConnDiagCopied" : "ConnDiagCopyFailed"];
    }

    /// <summary>The shell's own exit, so unsaved changes are asked about first (S61 §6.2).</summary>
    private static void ExecuteExit()
    {
        if (GetService<IMainWindowProvider>().GetMainWindow()?.DataContext is MainWindowViewModel shell)
            shell.OnMenuExitCommand();
        else
            Environment.Exit(0);
    }

    public override void Dispose()
    {
        var recovered = Model.IsRecovered;
        Model.Dispose();
        base.Dispose();
        Closed.Invoke(this, recovered);
    }
}
