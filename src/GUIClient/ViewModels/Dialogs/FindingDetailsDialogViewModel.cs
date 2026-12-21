using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Tools.Hosts;
using GUIClient.ViewModels.Dialogs.Parameters;
using GUIClient.ViewModels.Dialogs.Results;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.ViewModels.Dialogs;

/// <summary>
/// The Hosts view's finding details dialog (T669, S38), opened by double-clicking a row of the Vulnerabilities tab.
/// Read-only. Empty fields are left out (<see cref="FindingDetailsPresentation"/>). When the finding is a CVE — its
/// title names one or its CVE field lists some — each CVE is explained from the CISA KEV entry the server holds, with
/// its NVD page as a link opened through <see cref="ViewModelBase.OpenExternalUrl"/>; the desktop never calls NVD.
/// The KEV lookup starts after the window opens and runs off the UI thread (<see cref="CveExplanations"/>).
/// </summary>
public class FindingDetailsDialogViewModel
    : ParameterizedDialogViewModelBase<DialogResultBase, FindingDetailsDialogParameter>
{
    #region LANGUAGE

    public string StrTitle { get; } = Localizer["FindingDetailsTitle"];
    public string StrStatus { get; } = Localizer["Status"];
    public string StrSeverity { get; } = Localizer["Severity"];
    public string StrCveSection { get; } = Localizer["FindingDetailsCveSection"];
    public string StrCveIntro { get; } = Localizer["FindingDetailsCveIntro"];
    public string StrKevLoading { get; } = Localizer["FindingDetailsKevLoading"];
    public string StrKevFailed { get; } = Localizer["FindingDetailsKevFailed"];
    public string StrOpenNvd { get; } = Localizer["FindingDetailsOpenNvd"];

    #endregion

    private IExploitationSignalsService SignalsService { get; } = GetService<IExploitationSignalsService>();

    private IReadOnlyList<string> _cves = [];
    private int _findingId;

    public FindingDetailsDialogViewModel()
    {
        BtCloseClicked = ReactiveCommand.Create(() => Close());
        // The address is CVEDetail's NVD link for a canonical CVE id, and ExternalUrlPolicy still checks it inside
        // OpenExternalUrl before it reaches the OS (Track 7, NR-2026-023).
        BtOpenNvdClicked = ReactiveCommand.Create<string?>(OpenExternalUrl);
    }

    public ReactiveCommand<RxVoid, RxVoid> BtCloseClicked { get; }
    public ReactiveCommand<string?, RxVoid> BtOpenNvdClicked { get; }

    #region PROPERTIES

    private string _findingTitle = string.Empty;
    public string FindingTitle { get => _findingTitle; private set => this.RaiseAndSetIfChanged(ref _findingTitle, value); }

    private ushort _status;
    public ushort Status { get => _status; private set => this.RaiseAndSetIfChanged(ref _status, value); }

    private string? _severity;
    public string? Severity { get => _severity; private set => this.RaiseAndSetIfChanged(ref _severity, value); }

    private string _severityLabel = string.Empty;
    public string SeverityLabel { get => _severityLabel; private set => this.RaiseAndSetIfChanged(ref _severityLabel, value); }

    private IReadOnlyList<FindingDetailField> _fields = [];
    public IReadOnlyList<FindingDetailField> Fields { get => _fields; private set => this.RaiseAndSetIfChanged(ref _fields, value); }

    private IReadOnlyList<FindingDetailSection> _sections = [];
    public IReadOnlyList<FindingDetailSection> Sections { get => _sections; private set => this.RaiseAndSetIfChanged(ref _sections, value); }

    private IReadOnlyList<CveExplanation> _explanations = [];
    public IReadOnlyList<CveExplanation> Explanations
    {
        get => _explanations;
        private set => this.RaiseAndSetIfChanged(ref _explanations, value);
    }

    private bool _hasCves;
    /// <summary>The finding is a CVE: the CVE section shows. False for any other finding.</summary>
    public bool HasCves { get => _hasCves; private set => this.RaiseAndSetIfChanged(ref _hasCves, value); }

    private bool _isKevLoading;
    public bool IsKevLoading { get => _isKevLoading; private set => this.RaiseAndSetIfChanged(ref _isKevLoading, value); }

    private bool _hasKevError;
    public bool HasKevError { get => _hasKevError; private set => this.RaiseAndSetIfChanged(ref _hasKevError, value); }

    #endregion

    public override void Activate(FindingDetailsDialogParameter parameter)
    {
        var row = parameter.Row;
        var culture = CultureInfo.CurrentCulture;

        _findingId = row.Id;
        FindingTitle = row.Title;
        Status = row.Status;
        Severity = row.Severity;
        SeverityLabel = row.SeverityLabel;
        Fields = FindingDetailsPresentation.Fields(row, parameter.HostName, key => Localizer[key], culture);
        Sections = FindingDetailsPresentation.Sections(row.Source, key => Localizer[key]);

        _cves = FindingCveIds.Extract(row.Source.Title, row.Source.Cves);
        HasCves = _cves.Count > 0;
        if (!HasCves) return;

        // Shown at once with their NVD links; the KEV text arrives when the lookup answers. Not awaited, so the
        // dialog opens without waiting for the server (DialogService awaits Activate before showing the window).
        Explanations = CveExplanations.Pending(_cves);
        _ = LoadKevAsync();
    }

    private async Task LoadKevAsync()
    {
        IsKevLoading = true;
        HasKevError = false;
        try
        {
            var result = await CveExplanations.LoadAsync(SignalsService, _cves, key => Localizer[key],
                CultureInfo.CurrentCulture,
                ex => Logger.Warning("Looking up the CISA KEV entries of finding {Finding} failed: {Message}",
                    _findingId, ex.Message));
            Explanations = result.Items;
            HasKevError = result.Failed;
        }
        catch (Exception ex)
        {
            // Building the text failed (a broken translation format, say): keep the NVD links, report it once.
            Logger.Warning("Explaining the CVEs of finding {Finding} failed: {Message}", _findingId, ex.Message);
            Explanations = CveExplanations.Pending(_cves);
            HasKevError = true;
        }
        finally
        {
            IsKevLoading = false;
        }
    }
}
