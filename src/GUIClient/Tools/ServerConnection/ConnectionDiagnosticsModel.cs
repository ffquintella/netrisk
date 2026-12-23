using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using Material.Icons;
using ReactiveUI;
using Serilog;

namespace GUIClient.Tools.ServerConnection;

public enum ConnectionDiagnosticsMode
{
    /// <summary>Before the main window: nothing has contacted the server yet, so saved settings apply at once.</summary>
    Startup,

    /// <summary>The client is running: <c>RestService</c> read its settings on first use, so saved ones need a restart.</summary>
    Running
}

/// <summary>One step as the window lists it: an icon and a word, never colour alone (ui-standard §2.6).</summary>
public sealed record ConnectionStageRow(
    string Name,
    string Status,
    MaterialIconKind Icon,
    ConnectionStageStatus? Result,
    string Elapsed,
    string Message,
    string Detail)
{
    public bool IsPassed => Result == ConnectionStageStatus.Passed;
    public bool IsWarning => Result == ConnectionStageStatus.Warning;
    public bool IsFailed => Result == ConnectionStageStatus.Failed;
    public bool HasMessage => Message.Length > 0;
    public bool HasDetail => Detail.Length > 0;
}

/// <summary>
/// The connection diagnostics window without its window (T700): the edited parameters, the run over them, what may be
/// saved, and what the user is told. Avalonia-free for <c>GUIClient.Tests</c>.
/// </summary>
public sealed class ConnectionDiagnosticsModel : ReactiveObject, IDisposable
{
    private const string PendingKey = "ConnDiagStatusPending";
    private const string RunningKey = "ConnDiagRunning";
    private const string SummaryOkKey = "ConnDiagSummaryOk";
    private const string SummaryFailedKey = "ConnDiagSummaryFailed";
    private const string SummaryInterruptedKey = "ConnDiagSummaryInterrupted";
    private const string SavedContinueKey = "ConnDiagSavedContinueMSG";
    private const string SavedRestartKey = "ConnDiagSavedRestartMSG";
    private const string SaveFailedKey = "ConnDiagSaveFailedMSG";
    private const string ContinueKey = "ConnDiagContinue";
    private const string ContinueAnywayKey = "ConnDiagContinueAnyway";

    internal static readonly string[] MessageKeys =
    [
        PendingKey, RunningKey, SummaryOkKey, SummaryFailedKey, SummaryInterruptedKey, SavedContinueKey,
        SavedRestartKey, SaveFailedKey, ContinueKey, ContinueAnywayKey
    ];

    private readonly IConnectionDiagnostics _diagnostics;
    private readonly IMutableConfigurationService _store;
    private readonly Func<string, string> _localize;
    private readonly ConnectionReportContext _context;
    private readonly ConnectionDiagnosticsMode _mode;

    private ConnectionSettings _saved;
    private string _url;
    private bool _allowInvalidCertificate;
    private bool _isRunning;
    private bool _wasInterrupted;
    private bool _restartRequired;
    private string _notice = string.Empty;
    private ConnectionReport? _report;
    private CancellationTokenSource? _run;

    /// <param name="applicationAllowsInvalidCertificate">The deployed setting, which a saved one overrides.</param>
    /// <param name="candidateUrl">An address to start from instead of the saved one: what the first-run window was given.</param>
    public ConnectionDiagnosticsModel(IConnectionDiagnostics diagnostics, IMutableConfigurationService store,
        bool applicationAllowsInvalidCertificate, ConnectionReportContext context, ConnectionDiagnosticsMode mode,
        Func<string, string> localize, string? candidateUrl = null)
    {
        _diagnostics = diagnostics;
        _store = store;
        _localize = localize;
        _context = context;
        _mode = mode;

        _saved = ConnectionSettings.FromStore(store, applicationAllowsInvalidCertificate);
        _url = !context.IsUrlManaged && !string.IsNullOrWhiteSpace(candidateUrl) ? candidateUrl.Trim() : _saved.Url;
        _allowInvalidCertificate = _saved.AllowInvalidCertificate;

        Stages = new ObservableCollection<ConnectionStageRow>(Enum.GetValues<ConnectionStage>().Select(Pending));
    }

    // ---- parameters ------------------------------------------------------------------------------------------------

    /// <summary>The address as edited. An administrator's address is applied at every start-up, so it does not change here.</summary>
    public string Url
    {
        get => _url;
        set
        {
            if (IsUrlManaged) return;
            this.RaiseAndSetIfChanged(ref _url, value ?? string.Empty);
            ParametersChanged();
        }
    }

    public bool AllowInvalidCertificate
    {
        get => _allowInvalidCertificate;
        set
        {
            this.RaiseAndSetIfChanged(ref _allowInvalidCertificate, value);
            ParametersChanged();
        }
    }

    public bool IsUrlManaged => _context.IsUrlManaged;

    public bool IsUrlInvalid => !ManagedServerUrl.IsWellFormed(Edited.Url);

    private ConnectionSettings Edited => new(_url.Trim(), _allowInvalidCertificate);

    public bool HasUnsavedChanges => Edited != _saved;

    public bool CanSave => !IsUrlInvalid && HasUnsavedChanges;

    /// <summary>
    /// Whether the main window may open. Not while an edit is unsaved: it would open with the saved address, not with the
    /// one on screen that was just tested.
    /// </summary>
    public bool CanContinue => IsStartup && !HasUnsavedChanges && !IsUrlInvalid;

    public bool IsStartup => _mode == ConnectionDiagnosticsMode.Startup;

    public string ContinueText => _localize(Report is { Succeeded: true } ? ContinueKey : ContinueAnywayKey);

    /// <summary>Settings were saved that this process does not use yet.</summary>
    public bool RestartRequired
    {
        get => _restartRequired;
        private set => this.RaiseAndSetIfChanged(ref _restartRequired, value);
    }

    /// <summary>What the last save did.</summary>
    public string Notice
    {
        get => _notice;
        private set
        {
            this.RaiseAndSetIfChanged(ref _notice, value);
            this.RaisePropertyChanged(nameof(HasNotice));
        }
    }

    public bool HasNotice => Notice.Length > 0;

    /// <summary>Writes what changed. An opt-in the user did not touch is not written, so a deployed one keeps applying.</summary>
    /// <returns>False when there was nothing to save, or it could not be saved.</returns>
    public bool Save()
    {
        if (!CanSave) return false;

        var edited = Edited;
        try
        {
            if (edited.AllowInvalidCertificate != _saved.AllowInvalidCertificate)
                _store.SetConfigurationValue(ConnectionSettings.AllowInvalidCertificateKey,
                    edited.AllowInvalidCertificate ? "true" : "false");

            if (edited.Url != _saved.Url)
                _store.SetConfigurationValue(ConnectionSettings.UrlKey, edited.Url);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not save the connection settings");
            Notice = _localize(SaveFailedKey);
            return false;
        }

        _saved = edited;
        RestartRequired = !IsStartup;
        ParametersChanged();
        Notice = _localize(IsStartup ? SavedContinueKey : SavedRestartKey);
        return true;
    }

    private void ParametersChanged()
    {
        Notice = string.Empty;
        this.RaisePropertyChanged(nameof(IsUrlInvalid));
        this.RaisePropertyChanged(nameof(HasUnsavedChanges));
        this.RaisePropertyChanged(nameof(CanSave));
        this.RaisePropertyChanged(nameof(CanContinue));
    }

    // ---- the run ---------------------------------------------------------------------------------------------------

    public ObservableCollection<ConnectionStageRow> Stages { get; }

    public bool IsRunning
    {
        get => _isRunning;
        private set => this.RaiseAndSetIfChanged(ref _isRunning, value);
    }

    /// <summary>The last complete run; null while one is running.</summary>
    public ConnectionReport? Report
    {
        get => _report;
        private set => this.RaiseAndSetIfChanged(ref _report, value);
    }

    public bool HasReport => Report != null;

    public string Summary =>
        IsRunning ? _localize(RunningKey)
        : _wasInterrupted ? _localize(SummaryInterruptedKey)
        : Report switch
        {
            null => string.Empty,
            { FirstFailure: { } failure } => string.Format(CultureInfo.CurrentCulture, _localize(SummaryFailedKey),
                _localize(ConnectionDiagnosticsText.StageKey(failure.Stage))),
            _ => _localize(SummaryOkKey)
        };

    /// <summary>The server answered over the settings this process is using, so what failed can be tried again.</summary>
    public bool IsRecovered => !RestartRequired && Report is { Succeeded: true } report && report.Settings == _saved;

    /// <summary>The report to copy; empty before a run ends.</summary>
    public string ReportText =>
        Report == null ? string.Empty : ConnectionDiagnosticsText.Report(Report, _context, _localize);

    /// <summary>Checks the parameters as edited, saved or not. A run already going is dropped.</summary>
    public async Task RunAsync()
    {
        _run?.Cancel();
        using var run = new CancellationTokenSource();
        _run = run;

        _wasInterrupted = false;
        Report = null;
        IsRunning = true;
        foreach (var stage in Enum.GetValues<ConnectionStage>()) Stages[(int)stage] = Pending(stage);
        RunChanged();

        try
        {
            var report = await _diagnostics.RunAsync(Edited, result =>
            {
                if (_run == run) Stages[(int)result.Stage] = Row(result);
            }, run.Token);
            if (_run == run) Report = report;
        }
        catch (OperationCanceledException)
        {
            // Replaced by a newer run, or the window closed.
        }
        catch (Exception ex)
        {
            Log.Error(ex, "The connection diagnostics could not be completed");
            if (_run == run) _wasInterrupted = true;
        }
        finally
        {
            if (_run == run)
            {
                _run = null;
                IsRunning = false;
                RunChanged();
            }
        }
    }

    private void RunChanged()
    {
        this.RaisePropertyChanged(nameof(HasReport));
        this.RaisePropertyChanged(nameof(Summary));
        this.RaisePropertyChanged(nameof(ContinueText));
    }

    private ConnectionStageRow Pending(ConnectionStage stage) =>
        new(_localize(ConnectionDiagnosticsText.StageKey(stage)), _localize(PendingKey),
            MaterialIconKind.CircleOutline, null, string.Empty, string.Empty, string.Empty);

    private ConnectionStageRow Row(ConnectionStageResult result) =>
        new(_localize(ConnectionDiagnosticsText.StageKey(result.Stage)),
            _localize(ConnectionDiagnosticsText.StatusKey(result.Status)),
            result.Status switch
            {
                ConnectionStageStatus.Passed => MaterialIconKind.CheckCircle,
                ConnectionStageStatus.Warning => MaterialIconKind.Alert,
                ConnectionStageStatus.Failed => MaterialIconKind.CloseCircle,
                _ => MaterialIconKind.MinusCircleOutline
            },
            result.Status,
            result.Status == ConnectionStageStatus.Skipped ? string.Empty : ConnectionDiagnosticsText.Elapsed(result.Elapsed),
            string.Join(Environment.NewLine, result.Findings.SelectMany(Sentences)),
            result.Detail ?? string.Empty);

    private IEnumerable<string> Sentences(ConnectionFinding finding)
    {
        yield return _localize(ConnectionDiagnosticsText.CauseKey(finding));
        if (ConnectionDiagnosticsText.FixKey(finding) is { } fix) yield return _localize(fix);
    }

    public void Dispose()
    {
        _run?.Cancel();
        _run = null;
    }
}
