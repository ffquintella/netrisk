using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Data;
using System.Diagnostics;
using System.IO;
using System.Linq;
using ClientServices.Interfaces;
using DAL.Entities;
using DAL.Enums;
using Microsoft.Extensions.Localization;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;
using System.Reactive;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using ClientServices.Services;
using GUIClient.Events;
using GUIClient.Models;
using GUIClient.Navigation;
using GUIClient.Tools.Navigation;
using GUIClient.Tools;
using GUIClient.Tools.Filtering;
using GUIClient.ViewModels.Dialogs;
using GUIClient.ViewModels.Dialogs.Parameters;
using GUIClient.ViewModels.Dialogs.Results;
using GUIClient.Views;
using Model;
using Model.Authentication;
using Model.DTO;
using Model.Exceptions;
using Model.Findings;
using Model.Globalization;
using Model.Vulnerability;
using MsBox.Avalonia;
using MsBox.Avalonia.Dto;
using MsBox.Avalonia.Enums;
using Serilog;
using Tools.Security;
using DynamicData;   // Kernel extension methods (IndexOf / AddRange)


namespace GUIClient.ViewModels;

public class VulnerabilitiesViewModel: ViewModelBase, ISelectableModule
{
    #region LANGUAGE
    public string StrIp => Localizer["IP"];
    public string StrExport => Localizer["Export"];
    /// <summary>M82 (T530, S70): the toolbar button that lists the servers showing a vulnerability.</summary>
    public string StrAffectedHostsTip { get; } = Localizer["AffectedHostsTip"];
    public string StrCves => Localizer["CVEs"];
    public string StrCvss3 => Localizer["CVSS3"];


    public string StrVulnerabilities { get;  } = Localizer["Vulnerabilities"];
    public string StrReload { get;  } = Localizer["Reload"];
    public string StrImport { get;  } = Localizer["Import"];
    public string StrFirstDetection { get;  } = Localizer["FirstDetection"];
    public string StrLastDetection { get;  } = Localizer["LastDetection"];
    public string StrStatus { get;  } = Localizer["Status"];
    public string StrDetectionCount { get;  } = Localizer["DetectionCount"];
    public string StrTitle { get;  }= Localizer["Title"];
    public string StrTechnology { get;  }= Localizer["Technology"];
    public string StrDetails { get; } = Localizer["Details"];
    public string StrAnalyst { get; } = Localizer["Analyst"];
    public string StrFixTeam { get; } = Localizer["FixTeam"];
    public string StrHost { get; } = Localizer["Host"];
    public string StrName { get; } = Localizer["Name"];
    public string StrEdit { get; } = Localizer["Edit"];
    public string StrScore { get; } = Localizer["Score"];
    public string StrImpact { get; } = Localizer["Impact"];
    public string StrTeamResponsible { get; } = Localizer["TeamResponsible"];
    public string StrRisks { get; } = Localizer["Risks"];
    public string StrSubject { get; } = Localizer["Subject"];
    public string StrCategory { get; } = Localizer["Category"];
    public string StrSource { get; } = Localizer["Source"];
    /// <summary>T574 (S72): the assessment run a finding came from, read-only in the grid and the detail panel.</summary>
    public string StrAssessmentRunOrigin { get; } = Localizer["AssessmentRunOrigin"];
    public string StrSlaDueDate { get; } = Localizer["SlaDueDate"];
    public string StrDaysOverdue { get; } = Localizer["DaysOverdue"];
    public string StrFindingLifecycle { get; } = Localizer["FindingLifecycle"];
    public string StrTimeline { get; } = Localizer["Timeline"];
    public string StrChangeStatus { get; } = Localizer["ChangeStatus"];
    public string StrAdd {get; } = Localizer["Add"];
    public string StrVerify {get; } = Localizer["Verify"];
    public string StrDelete {get; } = Localizer["Delete"];
    public string StrReject {get; } = Localizer["Reject"];
    public string StrDescription {get; } = Localizer["Description"];
    public string StrComments {get; } = Localizer["Comments"];
    public string StrRequestFix {get; } = Localizer["RequestFix"];
    public string StrActions {get; } = Localizer["Actions"];
    public new string StrClose {get; } = Localizer["Close"];
    public string StrPrioritize {get; } = Localizer["Prioritize"];
    public string StrFilter {get; } = Localizer["Filter"];
    public string StrApply {get; } = Localizer["Apply"];
    public string StrHideFilter {get; } = Localizer["HideFilter"];
    public string StrSolution {get; } = Localizer["Solution"];
    public string StrExploitAvailable {get; } = Localizer["ExploitAvailable"] ;
    public string StrThreatIntensity {get; } = Localizer["ThreatIntensity"] ;
    public string StrThreatRecency {get; } = Localizer["ThreatRecency"] ;
    public string StrThreatSources {get; } = Localizer["ThreatSources"] ;
    public string StrVulnerabilityPublicationDate {get; } = Localizer["VulnerabilityPublicationDate"] ;
    public string StrPatchPublicationDate {get; } = Localizer["PatchPublicationDate"] ;
    public string StrApplication {get; } = Localizer["Application_2"] ;
    public string StrReopen {get; } = Localizer["Reopen"] ;
    public string StrLastScanDate {get; } = Localizer["LastScanDate"] + " :" ;

    // Stage 9.4 (T302, S45 §7.1) — the EPSS columns. The EPSS minimum of the old filter row is now the filter
    // helper's EPSS field (M81, S69), in percent on screen and a fraction on the wire.
    public string StrEpss { get; } = Localizer["Epss"];
    public string StrEpssPercentile { get; } = Localizer["EpssPercentile"];
    private string StrNotAvailable { get; } = Localizer["NotAvailableShort"];

    #endregion
    
    #region PROPERTIES

    private string _statsRows = "Rows: 0";
    public string StatsRows {
        get => _statsRows;
        set => this.RaiseAndSetIfChanged(ref _statsRows, value);
    }

    private int _rowCount = 0;
    private int RowCount {
        get => _rowCount;
        set {
            _rowCount = value;
            StatsRows = $"Rows: {value}";
        }
    }

    private ObservableCollection<Vulnerability> _vulnerabilities = new ();
    public ObservableCollection<Vulnerability> Vulnerabilities {
        get => _vulnerabilities;
        set
        {
            this.RaiseAndSetIfChanged(ref _vulnerabilities, value);
            // The grid's Fix team and Host columns render out of the label maps below, so the page
            // that was just assigned has to be resolved before those columns mean anything. Fire and
            // forget: the refresh bumps RowLabelsVersion when it lands and the view rebuilds then.
            _ = RefreshRowLabelsAsync(value);
        }
    }

    /// <summary>
    /// Bumped whenever <see cref="FixTeamLabel"/> / <see cref="HostLabel"/> learned something new.
    ///
    /// The view rebuilds its TreeDataGrid source on this, which is what makes the two columns fill
    /// in once <see cref="RefreshRowLabelsAsync"/> has resolved the page's ids.
    /// </summary>
    private int _rowLabelsVersion;
    public int RowLabelsVersion {
        get => _rowLabelsVersion;
        private set => this.RaiseAndSetIfChanged(ref _rowLabelsVersion, value);
    }
    
    private ObservableCollection<LocalizableListItem> _impacts = new ();
    public ObservableCollection<LocalizableListItem> Impacts {
        get => _impacts;
        set => this.RaiseAndSetIfChanged(ref _impacts, value);
    }

    private bool _isDetailsPanelOpen;

    public bool IsDetailsPanelOpen
    {
        get => _isDetailsPanelOpen;
        set => this.RaiseAndSetIfChanged(ref _isDetailsPanelOpen, value);
    }

    /// <summary>Whether the filter helper row is shown; the helper keeps it (Ctrl+F and the toolbar toggle it).</summary>
    public bool FilterIsVisible
    {
        get => FilterHelper.IsVisible;
        set => FilterHelper.IsVisible = value;
    }

    /// <summary>
    /// The findings filter helper (M81, T525–T529, S69): chips, quick filters, query mode and saved views. Chips are the
    /// source of truth; the list is loaded with its <see cref="FilterHelperViewModel.EffectiveFilter"/>, Sieve only.
    /// </summary>
    public FilterHelperViewModel FilterHelper { get; }
    
    

    private RotateTransform _detailRotation = new(90);

    public RotateTransform DetailRotation
    {
        get => _detailRotation;
        set => this.RaiseAndSetIfChanged(ref _detailRotation, value);
    }
    
    private ObservableCollection<RiskScoring>? _selectedVulnerabilityRisksScores;

    private ObservableCollection<RiskScoring>? SelectedVulnerabilityRisksScores
    {
        get => _selectedVulnerabilityRisksScores;
        set => this.RaiseAndSetIfChanged(ref _selectedVulnerabilityRisksScores, value);
    }

    private Vulnerability? _selectedVulnerability;
    
    /// <summary>T356: agent presence on the selected finding (review M63 #7).</summary>
    public GUIClient.ViewModels.Agents.AgentItemWatcher? AgentWatch { get; }

    public Vulnerability? SelectedVulnerability
    {
        get => _selectedVulnerability;
        set
        {
            if (value != null)
            {
                LoadVulnerabilityDetails(value.Id);
            }
            this.RaiseAndSetIfChanged(ref _selectedVulnerability, value);

            // Stage 9.4 (T302): posted so the panel's collections always change on the UI thread, whichever
            // thread cleared the selection.
            var findingId = value?.Id;
            Dispatcher.UIThread.Post(() => _ = SignalsPanel.LoadAsync(findingId));
            AgentWatch?.Refresh();
            
            ProcessStatusButtons();
        }
    }
    
    private List<CVEDetail> _cveDetails = new();
    public List<CVEDetail> CveDetails
    {
        get => _cveDetails;
        set => this.RaiseAndSetIfChanged(ref _cveDetails, value);
    }
    
    /// <summary>What the list, its pages and the export are loaded with: the helper's chips and search, as Sieve.</summary>
    private string FilterText => _severityFilter.CombineEquals(FilterHelper.EffectiveFilter, FindingFilterFields.Impact) ?? string.Empty;

    #region S83 SUMMARY AND SEVERITY FILTER

    private readonly GUIClient.Tools.Severity.SeverityFilterState _severityFilter =
        GetService<GUIClient.Tools.Severity.SeverityFilterState>();

    public string StrVulnerabilitiesEyebrow { get; } = Localizer["VulnerabilitiesEyebrow"];
    public string StrKpiOpen { get; } = Localizer["VulnerabilitiesKpiOpen"];
    public string StrKpiHighAbove { get; } = Localizer["VulnerabilitiesKpiHighAbove"];
    public string StrSeverityFilterActive { get; } = Localizer["SeverityFilterActive"];
    public string StrSeverityFilterReset { get; } = Localizer["SeverityFilterReset"];

    private int _openCount;
    private int _highAboveCount;

    public int OpenCount { get => _openCount; private set => this.RaiseAndSetIfChanged(ref _openCount, value); }

    public int HighAboveCount { get => _highAboveCount; private set => this.RaiseAndSetIfChanged(ref _highAboveCount, value); }

    public string Headline => string.Format(Localizer["VulnerabilitiesHeadline"], HighAboveCount, OpenCount);

    public bool HasHighAbove => HighAboveCount > 0;

    /// <summary>The tile takes the High colour while any open finding is High or above, and stays plain at zero.</summary>
    public string HighAboveSeverityClass => GUIClient.Tools.Severity.SeverityScale.SeverityClass(HighAboveCount > 0 ? 3 : 0);

    public bool SeverityFilterActive => _severityFilter.IsActive;

    public string SeverityShownOf => string.Format(Localizer["SeverityFilterShownOf"], Vulnerabilities.Count, _totalRows);

    public ReactiveCommand<RxVoid, RxVoid> BtResetSeverityFilterClicked { get; private set; } = null!;

    private const string OpenLifecycle = "lifecycle==Active|Verified";

    /// <summary>
    /// The two headline counts, taken from the server whatever the page, the chips or the shell filter say: they describe the
    /// register, not the current view. Each is a one-row page read for its total; a failure leaves the last numbers.
    /// </summary>
    private async Task RefreshSummaryAsync()
    {
        try
        {
            var open = await VulnerabilitiesService.GetFilteredAsync(1, 1, OpenLifecycle);
            var high = await VulnerabilitiesService.GetFilteredAsync(1, 1, $"{OpenLifecycle},{FindingFilterFields.Impact}==4|3");
            OpenCount = open.Item2;
            HighAboveCount = high.Item2;
        }
        catch (Exception ex)
        {
            Logger.Warning("The findings summary could not be read: {Message}", ex.Message);
        }

        foreach (var n in new[] { nameof(Headline), nameof(HasHighAbove), nameof(HighAboveSeverityClass), nameof(SeverityFilterActive), nameof(SeverityShownOf) })
            this.RaisePropertyChanged(n);
    }

    private void OnSeverityFilterChanged()
    {
        Page = 1;
        _ = Dispatcher.UIThread.InvokeAsync(LoadDataAsync);
    }

    #endregion

    /// <summary>The exploitation-signals block of the detail pane (Stage 9.4, T302, S45 §7.2).</summary>
    public ExploitationSignalsPanelViewModel SignalsPanel { get; } = new();

    /// <summary>The EPSS cell: a percentage in the user's culture, or "n/a" — never 0 for a missing reading.</summary>
    public string EpssCell(double? score) => ExploitationSignalsSummary.Percent(score, StrNotAvailable);

    /// <summary>The EPSS percentile cell, one decimal, or "n/a".</summary>
    public string EpssPercentileCell(double? percentile) =>
        ExploitationSignalsSummary.Percent(percentile, StrNotAvailable, 1);
    
    private Host? _selectedVulnerabilityHost;

    public Host? SelectedVulnerabilityHost
    {
        get => _selectedVulnerabilityHost;
        private set => this.RaiseAndSetIfChanged(ref _selectedVulnerabilityHost, value);
    }
    
    private AuthenticatedUserInfo? _authenticatedUserInfo;

    public AuthenticatedUserInfo? AuthenticatedUserInfo
    {
        get => _authenticatedUserInfo;
        private set => this.RaiseAndSetIfChanged(ref _authenticatedUserInfo, value);
    }
    
    private Team? _selectedVulnerabilityFixTeam;

    public Team? SelectedVulnerabilityFixTeam
    {
        get => _selectedVulnerabilityFixTeam;
        private set => this.RaiseAndSetIfChanged(ref _selectedVulnerabilityFixTeam, value);
    }
    
    private UserDto? _selectedVulnerabilityAnalyst;

    public UserDto? SelectedVulnerabilityAnalyst
    {
        get => _selectedVulnerabilityAnalyst;
        private set => this.RaiseAndSetIfChanged(ref _selectedVulnerabilityAnalyst, value);
    }
    
    private ObservableCollection<Risk>? _selectedVulnerabilityRisks;

    private ObservableCollection<Risk>? SelectedVulnerabilityRisks
    {
        get => _selectedVulnerabilityRisks;
        set => this.RaiseAndSetIfChanged(ref _selectedVulnerabilityRisks, value);
    }
    
    private ObservableCollection<NrAction>? _selectedActions;
    public ObservableCollection<NrAction>? SelectedActions
    {
        get => _selectedActions;
        set => this.RaiseAndSetIfChanged(ref _selectedActions, value);
    }
    
    private ObservableCollection<FindingStatusHistory>? _selectedStatusHistory;

    /// <summary>
    /// The selected finding's triage audit trail (Track 3 milestone 3.2.2), newest first. Loaded
    /// with the rest of the detail pane so opening a finding shows its history without a second
    /// click.
    /// </summary>
    public ObservableCollection<FindingStatusHistory>? SelectedStatusHistory
    {
        get => _selectedStatusHistory;
        set => this.RaiseAndSetIfChanged(ref _selectedStatusHistory, value);
    }

    private ObservableCollection<RiskScoringPair>? _selectedRisksTuples;
    public ObservableCollection<RiskScoringPair>? SelectedRisksTuples
    {
        get => _selectedRisksTuples;
        set => this.RaiseAndSetIfChanged(ref _selectedRisksTuples, value);
    }
    
    private bool _btVerifyEnabled;
    public bool BtVerifyEnabled
    {
        get => _btVerifyEnabled;
        set => this.RaiseAndSetIfChanged(ref _btVerifyEnabled, value);
    }
    
    private bool _btRejectEnabled;
    public bool BtRejectEnabled
    {
        get => _btRejectEnabled;
        set => this.RaiseAndSetIfChanged(ref _btRejectEnabled, value);
    }
    
    private bool _btReopenEnabled;
    public bool BtReopenEnabled
    {
        get => _btReopenEnabled;
        set => this.RaiseAndSetIfChanged(ref _btReopenEnabled, value);
    }
    
    private bool _btFixRequestedEnabled;
    public bool BtFixRequestedEnabled
    {
        get => _btFixRequestedEnabled;
        set => this.RaiseAndSetIfChanged(ref _btFixRequestedEnabled, value);
    }
    
    private bool _btCloseEnabled;
    public bool BtCloseEnabled
    {
        get => _btCloseEnabled;
        set => this.RaiseAndSetIfChanged(ref _btCloseEnabled, value);
    }
    
    private bool _btChatEnabled;
    public bool BtChatEnabled
    {
        get => _btChatEnabled;
        set => this.RaiseAndSetIfChanged(ref _btChatEnabled, value);
    }
    
    private int _page = 1;
    public int Page
    {
        get => _page;
        set => this.RaiseAndSetIfChanged(ref _page, value);
    }
    
    private bool _btPrioritizeEnabled;
    public bool BtPrioritizeEnabled
    {
        get => _btPrioritizeEnabled;
        set => this.RaiseAndSetIfChanged(ref _btPrioritizeEnabled, value);
    }

    /// <summary>
    /// The window this view is hosted in, for export pickers and owner-parented message boxes.
    /// IX-7: resolved through the window provider rather than by grepping a global window list.
    /// </summary>
    private static Window? ParentWindow => GetService<IMainWindowProvider>().GetActiveWindow();
    
    private DateTime _lastScan;
    
    public DateTime LastScan
    {
        get => _lastScan;
        set => this.RaiseAndSetIfChanged(ref _lastScan, value);
    }
    
    #endregion
    
    #region SERVICES
    
    private IVulnerabilitiesService VulnerabilitiesService { get; } = GetService<IVulnerabilitiesService>();
    private IUsersService UsersService { get; } = GetService<IUsersService>();
    private IDialogService DialogService { get; } = GetService<IDialogService>();
    private IImpactsService ImpactsService { get; } = GetService<IImpactsService>();
    private IMutableConfigurationService MutableConfigurationService { get; } = GetService<IMutableConfigurationService>();
    private IFixRequestsService FixRequestsService { get; } = GetService<IFixRequestsService>();
    private IEmailsService EmailsService { get; } = GetService<IEmailsService>();
    private ITeamsService TeamsService { get; } = GetService<ITeamsService>();
    private IHostsService HostsService { get; } = GetService<IHostsService>();
    private IEntitiesService EntitiesService { get; } = GetService<IEntitiesService>();
    private IExportClientService _exportService;
    
    #endregion

    #region BUTTONS

    public ReactiveCommand<RxVoid, RxVoid> BtReloadClicked { get; } 
    public ReactiveCommand<RxVoid, RxVoid> BtDetailsClicked { get; } 
    public ReactiveCommand<RxVoid, RxVoid> BtAddClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtEditClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtDeleteClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtVerifyClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtRejectClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtFixRequestClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtImportClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtCloseClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtChatClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtPrioritizeClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtPageUpClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtPageDownClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtFilterShowClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtReopenClicked { get; }

    /// <summary>
    /// Opens the triage-lifecycle dialog for the selected finding (Track 3 milestone 3.2.1). Kept
    /// separate from the existing Verify/Reject buttons, which drive the legacy workflow column: the
    /// two answer different questions and collapsing them would make one of them lie.
    /// </summary>
    public ReactiveCommand<RxVoid, RxVoid> BtChangeLifecycleStatusClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> ExportCommand { get; }

    /// <summary>M82 (T530, S70): the servers showing the selected finding's vulnerability, or one typed in the dialog.</summary>
    public ReactiveCommand<RxVoid, RxVoid> BtAffectedHostsClicked { get; }

    #endregion

    #region FIELDS

    private bool _initialized;

    /// <summary>The first load, started as the module is built or the user signs in; a link's selection waits for it.</summary>
    private Task? _firstLoad;
    
    private int _totalRows;

    private const int PageSize = 100;

    /// <summary>Where the last filter is kept (since before M81; T529 reads its older free-text form).</summary>
    private const string FilterStateKey = "vulnerabilityFilter";

    #endregion
    
    #region EVENTS
    
    private void VulnerabilityCreated(object? sender, VulnerabilityEventArgs e)
    {
        Log.Debug("New vulnerability created {Vulnerability}", e.Vulnerability!.Id.ToString());
    }
    
    private void VulnerabilityUpdated(object? sender, VulnerabilityEventArgs e)
    {
        Log.Debug("Vulnerability updated {Vulnerability}", e.Vulnerability!.Id.ToString());
    }
    
    #endregion
    
    #region CONSTRUCTOR
    /// <summary>
    /// The findings of a host or an application, opened from another module (S40 §10.3, IX-7): the sub-view's filter
    /// (<c>host=‹id›</c>, <c>application=‹id›</c>) applied as "Aplicar filtro" does. The host or application is first asked of
    /// its service; one outside the user's scope or missing is refused with a toast and the filter left as it was.
    /// </summary>
    public async Task<bool> SelectRecordAsync(int id, string? subView)
    {
        if (RecordNavigation.FindingsFilter(subView, id) is not { } filter) return false;
        // The first page still loading reads the saved filter and would land after this one, replacing its findings.
        await RecordNavigation.AwaitLoadAsync(_firstLoad,
            ex => Logger.Warning("The findings list did not load: {Message}", ex.Message));

        var visible = false;
        try
        {
            // The scoped listings the grid already reads (memoised), never a blocking per-id call.
            visible = subView == NavigationTarget.HostSubView
                ? (await HostsService.GetFilteredAsync(1, 1, RecordNavigation.HostFilter(id))).Any(h => h.Id == id)
                : (await EntitiesService.GetAllAsync("application", true)).Any(e => e.Id == id);
        }
        catch (Exception ex)
        {
            Logger.Warning("The findings of {SubView} {Id} could not be opened: {Message}", subView, id, ex.Message);
        }

        if (!visible)
        {
            Toasts.Warning(Localizer[RecordNavigation.OutOfScopeKey]);
            return false;
        }

        // RecordNavigation writes Sieve (host==id); the helper shows it as a chip and keeps it as the last filter.
        FilterHelper.Load(filter);
        FilterHelper.IsVisible = true;
        Page = 1;
        FilterHelper.Persist();
        await ExecuteReloadAsync();
        return true;
    }

    public VulnerabilitiesViewModel()
    {
        RegisterSelectableModule(AvaliableViews.Vulnerabilities, this);
        FilterHelper = new FilterHelperViewModel(Localizer, FindingFilterFields.Catalog, FindingQuickFilters.All,
            new FindingsFilterBackend(VulnerabilitiesService), MutableConfigurationService, FilterStateKey,
            "vulnerabilities") { ConfirmAsync = ConfirmFilterViewDeletionAsync };
        FilterHelper.FilterApplied += (_, _) =>
        {
            Page = 1;
            _ = ExecuteReloadAsync();
        };
        FilterHelper.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FilterHelperViewModel.IsVisible)) this.RaisePropertyChanged(nameof(FilterIsVisible));
        };
        _exportService = GetService<IExportClientService>();
        // T356, review M63 #7: agent presence on the selected finding; its details reload after an agent's change.
        AgentWatch = new GUIClient.ViewModels.Agents.AgentItemWatcher(GUIClient.Agents.AgentItemKinds.Finding,
            () => SelectedVulnerability?.Id, id =>
            {
                if (SelectedVulnerability?.Id == id) LoadVulnerabilityDetails(id);
                return Task.CompletedTask;
            });
        DetailRotation = new RotateTransform(90);
        
        BtReloadClicked = ReactiveCommand.CreateFromTask(ExecuteReloadAsync);
        BtDetailsClicked = ReactiveCommand.Create(ExecuteOpenCloseDetails);
        BtAddClicked = ReactiveCommand.CreateFromTask(ExecuteAddAsync);
        BtDeleteClicked = ReactiveCommand.CreateFromTask(ExecuteDeleteAsync);
        BtVerifyClicked = ReactiveCommand.CreateFromTask(ExecuteVerifyAsync);
        BtEditClicked = ReactiveCommand.CreateFromTask(ExecuteEditAsync);
        BtRejectClicked = ReactiveCommand.CreateFromTask(ExecuteRejectAsync);
        BtFixRequestClicked = ReactiveCommand.CreateFromTask(ExecuteFixRequestAsync);
        BtImportClicked = ReactiveCommand.CreateFromTask(ExecuteImportAsync);
        BtCloseClicked = ReactiveCommand.Create(ExecuteClose);
        BtPrioritizeClicked = ReactiveCommand.Create(ExecutePrioritize);
        BtPageUpClicked = ReactiveCommand.CreateFromTask(ExecutePageUpAsync);
        BtReopenClicked = ReactiveCommand.CreateFromTask(ExecuteReopenAsync);
        BtChangeLifecycleStatusClicked = ReactiveCommand.CreateFromTask(ExecuteChangeLifecycleStatusAsync);
        
        ExportCommand = ReactiveCommand.CreateFromTask(ExportAsync);
        BtAffectedHostsClicked = ReactiveCommand.CreateFromTask(ExecuteShowAffectedHostsAsync);

        BtChatClicked = ReactiveCommand.Create(ExecuteOpenChat);
        BtResetSeverityFilterClicked = ReactiveCommand.Create(() => { _severityFilter.Minimum = 0; });
        _severityFilter.Changed += (_, _) => OnSeverityFilterChanged();
        
        BtPageDownClicked = ReactiveCommand.Create(ExecutePageDown);
        BtFilterShowClicked = ReactiveCommand.Create(() =>
        {
            FilterHelper.ToggleVisibility();
            this.RaisePropertyChanged(nameof(FilterIsVisible));
        });
        
        AuthenticationService.AuthenticationSucceeded += (_, _) =>
        {
            if(AuthenticationService.AuthenticatedUserInfo == null) return;
            if (AuthenticationService.AuthenticatedUserInfo.UserPermissions == null) return;
            if (AuthenticationService.AuthenticatedUserInfo.UserPermissions.Contains("vulnerabilities")) _= InitializeAsync();
        };
    }
    
    #endregion

    #region METHODS

    /// <summary>The display labels behind the grid's four foreign-key columns.</summary>
    /// <remarks>
    /// See <see cref="RowLabelCache"/> for why these exist: every one of those columns used to
    /// resolve each cell with its own blocking REST call on the UI thread, which is what produced
    /// the storm of "Error getting host" / "Error getting team" whenever the server was unwell.
    /// </remarks>
    private readonly RowLabelCache _teamLabels = new();
    private readonly RowLabelCache _hostLabels = new();
    private readonly RowLabelCache _analystLabels = new();
    private readonly RowLabelCache _applicationLabels = new();

    /// <summary>The Fix team cell text for a finding, or null when it has no fix team.</summary>
    public string? FixTeamLabel(int? teamId) => _teamLabels.Label(teamId);

    /// <summary>The Host cell text for a finding, or null when it is not tied to a host.</summary>
    public string? HostLabel(int? hostId) => _hostLabels.Label(hostId);

    /// <summary>The Analyst cell text for a finding, or null when nobody is assigned.</summary>
    public string? AnalystLabel(int? analystId) => _analystLabels.Label(analystId);

    /// <summary>The Application cell text for a finding, or null when it is not tied to one.</summary>
    public string? ApplicationLabel(int? entityId) => _applicationLabels.Label(entityId);

    /// <summary>
    /// Resolves the labels behind the foreign-key columns for a freshly loaded page of findings.
    ///
    /// Each column costs one bulk request rather than one per row, and all four are memoised by the
    /// service behind them: teams and users are whole listings, applications are the "application"
    /// entity definition, and hosts are a single Sieve-filtered call naming exactly the ids on the
    /// page. Ids already resolved are skipped, so paging back over ground already covered costs
    /// nothing at all.
    ///
    /// A bulk listing does not always cover every id — the user listing holds only enabled accounts,
    /// and an application listing only entities of that definition — so whatever it leaves over is
    /// resolved one id at a time afterwards, still off the UI thread and still only once. A failure
    /// is logged once for the page instead of once per cell, and leaves the column showing the bare
    /// id.
    /// </summary>
    private async Task RefreshRowLabelsAsync(IEnumerable<Vulnerability>? rows)
    {
        if (rows == null) return;

        var rowList = rows.ToList();

        var teamIds = _teamLabels.Missing(rowList.Select(v => v.FixTeamId));
        var hostIds = _hostLabels.Missing(rowList.Select(v => v.HostId));
        var analystIds = _analystLabels.Missing(rowList.Select(v => v.AnalystId));
        var applicationIds = _applicationLabels.Missing(rowList.Select(v => v.EntityId));

        if (teamIds.Count == 0 && hostIds.Count == 0
            && analystIds.Count == 0 && applicationIds.Count == 0) return;

        var learned = false;

        if (teamIds.Count > 0)
        {
            learned |= await TryResolveAsync("fix teams", async () =>
            {
                foreach (var team in await TeamsService.GetAllAsync())
                {
                    _teamLabels.Set(team.Value, $"{team.Name} ({team.Value})");
                }
            });
        }

        if (hostIds.Count > 0)
        {
            learned |= await TryResolveAsync("hosts", async () =>
            {
                var filter = "id==" + string.Join("|", hostIds);
                foreach (var host in await HostsService.GetFilteredAsync(hostIds.Count, 1, filter))
                {
                    _hostLabels.Set(host.Id, $"{host.HostName} ({host.Id})");
                }
            });
        }

        if (analystIds.Count > 0)
        {
            learned |= await TryResolveAsync("analysts", async () =>
            {
                foreach (var user in await UsersService.GetAllAsync())
                {
                    _analystLabels.Set(user.Id, $"{user.Name} ({user.Id})");
                }
            });

            // /Users/Listings lists only enabled accounts, so a finding still assigned to a
            // deactivated analyst is not in it. Naming that analyst is the whole point of the
            // column, so those ids get their own lookup — separately, so that failing to reach a
            // disabled account does not throw away the listing that just succeeded.
            var retiredAnalysts = _analystLabels.StillMissing(analystIds);
            if (retiredAnalysts.Count > 0)
            {
                learned |= await TryResolveAsync("analysts who are no longer active", async () =>
                {
                    foreach (var id in retiredAnalysts)
                    {
                        _analystLabels.Set(id, $"{await UsersService.GetUserNameAsync(id)} ({id})");
                    }
                });
            }
        }

        if (applicationIds.Count > 0)
        {
            learned |= await TryResolveAsync("applications", async () =>
            {
                foreach (var application in await EntitiesService.GetAllAsync("application", true))
                {
                    var name = EntityName(application);
                    if (name != null) _applicationLabels.Set(application.Id, $"{name} ({application.Id})");
                }
            });

            // Same shape as the analysts above: the column shows whatever entity a finding points
            // at, and that is not guaranteed to be one of the applications.
            var otherEntities = _applicationLabels.StillMissing(applicationIds);
            if (otherEntities.Count > 0)
            {
                learned |= await TryResolveAsync("entities outside the application list", () =>
                {
                    foreach (var id in otherEntities)
                    {
                        var name = EntityName(EntitiesService.GetEntity(id));
                        if (name != null) _applicationLabels.Set(id, $"{name} ({id})");
                    }

                    return Task.CompletedTask;
                });
            }
        }

        // The continuation of the awaits above is not guaranteed to be on the UI thread, and the
        // view rebuilds its grid synchronously when this changes.
        if (learned) await Dispatcher.UIThread.InvokeAsync(() => RowLabelsVersion++);
    }

    /// <summary>
    /// Runs one column's lookup, and reports whether it produced anything.
    ///
    /// Every lookup is wrapped: a server that cannot answer for hosts must not stop the fix teams
    /// being named, and none of the four is worth failing the page load over. The warning is per
    /// column per page — the thing being replaced logged an error per cell.
    /// </summary>
    private async Task<bool> TryResolveAsync(string what, Func<Task> resolve)
    {
        try
        {
            await resolve();
            return true;
        }
        catch (Exception ex)
        {
            Logger.Warning("Could not resolve the {What} of the finding list: {Message}", what, ex.Message);
            return false;
        }
    }

    /// <summary>The value of an entity's "name" property, or null when it has none.</summary>
    private static string? EntityName(Entity? entity) =>
        entity?.EntitiesProperties.FirstOrDefault(p => p.Type == "name")?.Value;
    
    /// <summary>
    /// M82 (T530, S70): the affected-servers dialog, seeded from the selected finding when there is one. It closes with the
    /// host to open, and the shell navigates to it (IX-2), refusing a module the user may not open.
    /// </summary>
    private async Task ExecuteShowAffectedHostsAsync()
    {
        var finding = SelectedVulnerability;
        var parameter = new AffectedHostsDialogParameter
        {
            Seed = finding is null
                ? GUIClient.Tools.Hosts.AffectedHostsSeed.None
                : GUIClient.Tools.Hosts.AffectedHostsSeed.FromFinding(finding.RuleId, finding.Title, finding.ImportSource,
                    finding.Cves)
        };

        var result = await DialogService.ShowDialogAsync<AffectedHostsDialogResult, AffectedHostsDialogParameter>(
            nameof(AffectedHostsDialogViewModel), parameter);
        if (result?.Target is { } target) GetService<INavigationService>().NavigateTo(target);
    }

    private async Task ExportAsync()
    {
        var format = await ExportFileSaver.PickFormatAsync(
            ParentWindow,
            Localizer["Export"],
            Localizer["Choose the export format"]);

        if (format is null) return;

        var data = await _exportService.ExportAsync("Vulnerability", format.Value, FilterText);

        await ExportFileSaver.SaveAsync(ParentWindow, format.Value, data);
    }
    
    private async Task InitializeAsync()
    {
        if (!_initialized)
        {
                        
            //UsersService.LoadCache();
            AuthenticatedUserInfo = AuthenticationService.AuthenticatedUserInfo;

            _firstLoad = RestoreFilterAndLoadAsync();
            
            Impacts = new ObservableCollection<LocalizableListItem>(await ImpactsService.GetAllAsync());
            
            _initialized = true;
        }
    }
    /// <summary>
    /// The first load: the filter helper restores the user's default view or last filter (T528, T529) — on the UI thread,
    /// since it fills bound collections — and the list is loaded with it. A helper that cannot restore leaves no filter.
    /// </summary>
    private async Task RestoreFilterAndLoadAsync()
    {
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() => FilterHelper.InitializeAsync(AuthenticatedUserInfo));
        }
        catch (Exception ex)
        {
            Logger.Warning("The findings filter could not be restored: {Message}", ex.Message);
        }

        await LoadDataAsync();
    }

    /// <summary>A saved view's deletion is confirmed first (ui-standard §4.6).</summary>
    private async Task<bool> ConfirmFilterViewDeletionAsync(string question)
    {
        var confirm = MessageBoxManager.GetMessageBoxStandard(new MessageBoxStandardParams
        {
            ContentTitle = Localizer["Alert"],
            ContentMessage = question,
            Icon = Icon.Question,
            ButtonDefinitions = ButtonEnum.YesNo,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        });

        var answer = ParentWindow is { } owner ? await confirm.ShowWindowDialogAsync(owner) : await confirm.ShowAsync();
        return answer == ButtonResult.Yes;
    }

    /// <summary>The server refused the filter: the helper clears it on screen (what is stored is left alone).</summary>
    private void ResetRejectedFilter()
    {
        if (Dispatcher.UIThread.CheckAccess()) FilterHelper.ResetAfterRejectedFilter();
        else Dispatcher.UIThread.Post(FilterHelper.ResetAfterRejectedFilter);
    }

    private async Task LoadDataAsync()
    {
        try
        {
            LastScan = await VulnerabilitiesService.GetLastScanDateAsync();
            
            var vulResult = await VulnerabilitiesService.GetFilteredAsync(PageSize, Page, FilterText, true);
            
            var vulnerabilities = new ObservableCollection<Vulnerability>(vulResult.Item1);
            _totalRows = vulResult.Item2;
            var validFilter = vulResult.Item3;
            

            if (validFilter)
            {
                Vulnerabilities = vulnerabilities;
                SelectedVulnerability = null;
            }
            else
            {
                ResetRejectedFilter();
                var vulResult2 = await VulnerabilitiesService.GetFilteredAsync(PageSize, Page, string.Empty);
                Vulnerabilities = new ObservableCollection<Vulnerability>(vulResult2.Item1);
                _totalRows = vulResult2.Item2;

            }

            RowCount = _totalRows;
            ReportMatchCount();
            _ = RefreshSummaryAsync();
        }
        catch (BadFilterException ex)
        {
            await Dispatcher.UIThread.Invoke(async () =>
            {
                var msgOk = MessageBoxManager
                    .GetMessageBoxStandard(new MessageBoxStandardParams
                    {
                        ContentTitle = Localizer["Alert"],
                        ContentMessage = Localizer["InvalidFilter"] + ": " + ex.Message,
                        Icon = Icon.Info,
                        WindowStartupLocation = WindowStartupLocation.CenterOwner
                    });

                await msgOk.ShowAsync();
            });

            
            ResetRejectedFilter();
            Vulnerabilities = new ObservableCollection<Vulnerability>(
                VulnerabilitiesService.GetFiltered(PageSize, Page, string.Empty, out _totalRows,  out _));
            ReportMatchCount();
        }

    }

    /// <summary>The helper's live match count is the list's total (S69 §Design 7).</summary>
    private void ReportMatchCount()
    {
        var total = _totalRows;
        if (Dispatcher.UIThread.CheckAccess()) FilterHelper.ReportMatchCount(total);
        else Dispatcher.UIThread.Post(() => FilterHelper.ReportMatchCount(total));
    }
    private async Task ExecutePageUpAsync()
    {
        if(_totalRows > PageSize * Page)
        {
            Page++;
            try
            {
                var vulnerabilities = new ObservableCollection<Vulnerability>(
                    VulnerabilitiesService.GetFiltered(PageSize, Page, FilterText, out _totalRows,
                        out var validFilter));

                if (validFilter)
                {
                    Vulnerabilities = vulnerabilities;
                    SelectedVulnerability = null;
                }
            }
            catch (BadFilterException ex)
            {
                var msgOk = MessageBoxManager
                    .GetMessageBoxStandard(new MessageBoxStandardParams
                    {
                        ContentTitle = Localizer["Alert"],
                        ContentMessage = Localizer["InvalidFilter"] + ": " + ex.Message,
                        Icon = Icon.Info,
                        WindowStartupLocation = WindowStartupLocation.CenterOwner
                    });

                await msgOk.ShowAsync();
            
                ResetRejectedFilter();
                Vulnerabilities = new ObservableCollection<Vulnerability>(
                    VulnerabilitiesService.GetFiltered(PageSize, Page, string.Empty, out _totalRows,  out _));
            }

            
        }

    }
    private async Task ExecuteReopenAsync()
    {
        
        var user = AuthenticationService.AuthenticatedUserInfo!.UserName;
        
        var nrAction = new NrAction()
        {
            DateTime = DateTime.Now,
            Id = 0,
            Message = "REOPENED BY: " + user,
            UserId = AuthenticationService.AuthenticatedUserInfo!.UserId,
            ObjectType = nameof(Vulnerability),
        };
        
        // Through the lifecycle (T239): a reopen that only rewrote the workflow column would leave
        // the finding closed for the API, the SLA and the risk index.
        if (!await ApplyThroughLifecycleAsync(() => VulnerabilitiesService.ReopenThroughLifecycleAsync(
                SelectedVulnerability!.Id, IntStatus.Verified, SelectedVulnerability.LifecycleStatus,
                "Reopened in the desktop register by " + user)))
            return;

        await VulnerabilitiesService.AddActionAsync(SelectedVulnerability!.Id, nrAction.UserId!.Value, nrAction);
        var idx = Vulnerabilities.AsParallel().IndexOf(SelectedVulnerability);
        Vulnerabilities[idx].Status = (ushort) IntStatus.Verified;

        var vulnerabilities = Vulnerabilities;
        var selected = SelectedVulnerability;
        Vulnerabilities = new ();
        Vulnerabilities = vulnerabilities;
        SelectedVulnerability = selected;
        ProcessStatusButtons();
    }
    private void ExecutePageDown()
    {
        try
        {
            if (Page > 1)
            {
                Page--;
                var vulnerabilities = new ObservableCollection<Vulnerability>(
                    VulnerabilitiesService.GetFiltered(PageSize, Page, FilterText, out _totalRows,
                        out var validFilter));

                if (validFilter)
                {
                    Vulnerabilities = vulnerabilities;
                    SelectedVulnerability = null;
                }
            }
        }
        catch (BadFilterException ex)
        {
            Log.Warning("Invalid filter message:{Message}", ex.Message);
            ResetRejectedFilter();
            Page--;
            var vulnerabilities = new ObservableCollection<Vulnerability>(
                VulnerabilitiesService.GetFiltered(PageSize, Page, string.Empty, out _totalRows,
                    out _));
            
            Vulnerabilities = vulnerabilities;
            SelectedVulnerability = null;
        }

    }
    private async Task ExecuteAddAsync()
    {
        var parameter = new VulnerabilityDialogParameter()
        {
            Operation = OperationType.Create
        };
        
        var viewModel = new EditVulnerabilitiesDialogViewModel();
        
        viewModel.VulnerabilityCreated += VulnerabilityCreated;
        viewModel.VulnerabilityUpdated += VulnerabilityUpdated;
        
        var dialogNewVul = await DialogService.ShowDialogAsync<VulnerabilityDialogResult, VulnerabilityDialogParameter, EditVulnerabilitiesDialogViewModel>(viewModel, parameter);
        
        if(dialogNewVul == null) return;

        if (dialogNewVul.Action == ResultActions.Ok )
        {
            Vulnerabilities.Add(dialogNewVul.ResultingVulnerability!);
        }
    }
    private void ExecutePrioritize()
    {
        var user = AuthenticationService.AuthenticatedUserInfo!.UserName;
        
        var nrAction = new NrAction()
        {
            DateTime = DateTime.Now,
            Id = 0,
            Message = "PRIORITIZED BY: " + user,
            UserId = AuthenticationService.AuthenticatedUserInfo!.UserId,
            ObjectType = nameof(Vulnerability),
        };
        
        
        VulnerabilitiesService.UpdateStatus(SelectedVulnerability!.Id, (ushort) IntStatus.Prioritized);
        VulnerabilitiesService.AddActionAsync(SelectedVulnerability!.Id, nrAction.UserId!.Value, nrAction);
        var idx = Vulnerabilities.IndexOf(SelectedVulnerability);
        Vulnerabilities[idx].Status = (ushort) IntStatus.Prioritized;

        var vulnerabilities = Vulnerabilities;
        var selected = SelectedVulnerability;
        Vulnerabilities = new ObservableCollection<Vulnerability>();
        Vulnerabilities = vulnerabilities;
        SelectedVulnerability = selected;
        ProcessStatusButtons();
    }
    private async Task ExecuteImportAsync()
    {
        var result = await DialogService
            .ShowDialogAsync<VulnerabilityImportDialogResult>(nameof(VulnerabilityImportViewModel));

        if (result?.Action != ResultActions.Ok) return;

        await ExecuteReloadAsync();
    }
    private async Task ExecuteEditAsync()
    {
        
        if(SelectedVulnerability == null)
        {
            var msgOk = MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Alert"],
                    ContentMessage = Localizer["PleaseSelectAVulnerabilityMSG"],
                    Icon = Icon.Info,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                });

            await msgOk.ShowAsync();
            
            return;
        }
        var parameter = new VulnerabilityDialogParameter()
        {
            Operation = OperationType.Edit,
            Vulnerability = SelectedVulnerability
        };
        
        var viewModel = new EditVulnerabilitiesDialogViewModel();
        
        viewModel.VulnerabilityCreated += VulnerabilityCreated;
        viewModel.VulnerabilityUpdated += VulnerabilityUpdated;
        
        var editedVul = await DialogService
            .ShowDialogAsync<VulnerabilityDialogResult, VulnerabilityDialogParameter, EditVulnerabilitiesDialogViewModel>
                (viewModel, parameter);
        
       // var editedVul = await 
       //     DialogService.ShowDialogAsync<VulnerabilityDialogResult, VulnerabilityDialogParameter>
       //         (nameof(EditVulnerabilitiesDialogViewModel), parameter);
        
        if(editedVul == null) return;
        
        if (editedVul.Action == ResultActions.Ok )
        {
            var idx = Vulnerabilities.IndexOf(SelectedVulnerability);
            Vulnerabilities[idx] = editedVul.ResultingVulnerability!;
            SelectedVulnerability = Vulnerabilities[idx];
        }
        
    }
    private async Task ExecuteDeleteAsync()
    {
        if(SelectedVulnerability == null)
        {
            var msgOk = MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Alert"],
                    ContentMessage = Localizer["PleaseSelectAVulnerabilityMSG"],
                    Icon = Icon.Info,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                });

            await msgOk.ShowAsync();
            
        }
        else
        {
            var msgConfirm = MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Alert"],
                    ContentMessage = Localizer["AreYouSureToDeleteVulnerabilityMSG"] + " " + SelectedVulnerability.Title,
                    Icon = Icon.Question,
                    ButtonDefinitions = ButtonEnum.YesNo,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                });
            if (ParentWindow == null)
            {
                Log.Error("Invalid parent window in ExecuteDelete");
                throw new InvalidParameterException("ParentWindow", "ParentWindow is null");
            }
            var confirmMsg = await msgConfirm.ShowWindowDialogAsync(ParentWindow);
            
            if (confirmMsg == ButtonResult.Yes)
            {
                try
                {
                    VulnerabilitiesService.Delete(SelectedVulnerability);
                    Vulnerabilities.Remove(SelectedVulnerability);
                }
                catch (Exception ex)
                {
                    var msgOk = MessageBoxManager
                        .GetMessageBoxStandard(new MessageBoxStandardParams
                        {
                            ContentTitle = Localizer["Error"],
                            ContentMessage = Localizer["ErrorDeletingVulnerabilityMSG"] + " " + ex.Message,
                            Icon = Icon.Error,
                            WindowStartupLocation = WindowStartupLocation.CenterOwner
                        });

                    await msgOk.ShowAsync();
                }
                
            }
        }
    }
    private async Task ExecuteVerifyAsync()
    {
        //check if the vulnerability has a risk associated to it
        if (SelectedVulnerability!.Risks.Count == 0)
        {
            var msgOk = MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Alert"],
                    ContentMessage = Localizer["PleaseAddARiskToTheVulnerabilityMSG"],
                    Icon = Icon.Info,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                });

            await msgOk.ShowAsync();
            
            return;
        }
        
        var user = AuthenticationService.AuthenticatedUserInfo!.UserName;
        
        var nrAction = new NrAction()
        {
            DateTime = DateTime.Now,
            Id = 0,
            Message = "VERIFIED BY: " + user,
            UserId = AuthenticationService.AuthenticatedUserInfo!.UserId,
            ObjectType = nameof(Vulnerability),
        };
        
        
        await VulnerabilitiesService.UpdateStatusAsync(SelectedVulnerability!.Id, (ushort) IntStatus.Verified);
        await VulnerabilitiesService.AddActionAsync(SelectedVulnerability!.Id, nrAction.UserId!.Value, nrAction);
        var idx = Vulnerabilities.IndexOf(SelectedVulnerability);
        Vulnerabilities[idx].Status = (ushort) IntStatus.Verified;

        var vulnerabilities = Vulnerabilities;
        var selected = SelectedVulnerability;
        Vulnerabilities = new ();
        Vulnerabilities = vulnerabilities;
        SelectedVulnerability = selected;
        ProcessStatusButtons();
    }
    private async void ExecuteOpenChat()
    {

        if (SelectedVulnerability == null)
        {
            Log.Warning("A vulnerability must first be selected");
            return;
        }

        if (SelectedVulnerability.FixRequests.Count == 0)
        {
            // You should only be here in the case of an error
            Log.Warning("A vulnerability must have a fix request to open a chat");
            var fixRequest = new FixRequestDto()
            {
                Comments = "---",
                VulnerabilityId = SelectedVulnerability.Id,
                FixTeamId = 1,
                Destination = "no@mail.com",
                Identifier = Guid.NewGuid().ToString(),

            };
            
            var fixRequestCreated = await FixRequestsService.CreateFixRequestAsync(fixRequest, false);
        
            // Adding comments to the fixRequest
            SelectedVulnerability.Comments = "";
            SelectedVulnerability.FixTeamId = 1;
        
            _= VulnerabilitiesService.UpdateAsync(SelectedVulnerability);
            SelectedVulnerability.FixRequests.Add(fixRequestCreated);
            
        }
        
        var parameter = new VulnerabilityFixChatDialogParameter()
        {
            VulnerabilityId = SelectedVulnerability!.Id,
            FixRequestId = SelectedVulnerability.FixRequests.Last().Id
        };
        
        await DialogService.ShowDialogAsync<VulnerabilityFixChatDialogResult, VulnerabilityFixChatDialogParameter>(nameof(VulnerabilityFixChatDialogViewModel), parameter);
        
        //if(dialogChat == null) return;
        //if(dialogChat!.Action != ResultActions.Send) return;
        
    }
    private async Task ExecuteRejectAsync()
    {
        
        var parameter = new StringDialogParameter()
        {
            Title = Localizer["ReasonForRejection"],
            FieldName = Localizer["Reason"]
        };
        
        var dialogReject = await DialogService.ShowDialogAsync<StringDialogResult, StringDialogParameter>(nameof(EditSingleStringDialogViewModel), parameter);
        
        if(dialogReject == null) return;

        if (dialogReject.Action != ResultActions.Ok) return;

        var reason = dialogReject.Result;
        
        var user = AuthenticationService.AuthenticatedUserInfo!.UserName;
        
        var nrAction = new NrAction()
        {
            DateTime = DateTime.Now,
            Id = 0,
            Message = "REJECTED BY: " + user + "\n---\n" + reason,
            UserId = AuthenticationService.AuthenticatedUserInfo!.UserId,
            ObjectType = nameof(Vulnerability),
        };
        
        
        // Through the lifecycle (S39 D-04, T239): Rejected is FalsePositive there, with the reason as
        // its justification. Writing only the workflow column left the finding open everywhere else.
        if (!await ApplyThroughLifecycleAsync(() => VulnerabilitiesService.CloseThroughLifecycleAsync(
                SelectedVulnerability!.Id, IntStatus.Rejected, SelectedVulnerability.LifecycleStatus, reason)))
            return;

        await VulnerabilitiesService.AddActionAsync(SelectedVulnerability!.Id, nrAction.UserId!.Value, nrAction);
        var idx = Vulnerabilities.IndexOf(SelectedVulnerability);
        Vulnerabilities[idx].Status = (ushort) IntStatus.Rejected;

        var vulnerabilities = Vulnerabilities;
        var selected = SelectedVulnerability;
        Vulnerabilities = new();
        Vulnerabilities = vulnerabilities;
        SelectedVulnerability = selected;
        ProcessStatusButtons();
    }
    /// <summary>
    /// Opens the triage-lifecycle dialog and applies the chosen transition (Track 3 milestone
    /// 3.2.1).
    ///
    /// The allowed states are fetched from the server rather than derived here: the transition
    /// matrix lives there, and offering a state the server will refuse only wastes the operator's
    /// time.
    /// </summary>
    private async Task ExecuteChangeLifecycleStatusAsync()
    {
        if (SelectedVulnerability == null) return;

        List<FindingStatus> allowed;
        try
        {
            allowed = await VulnerabilitiesService.GetAllowedTransitionsAsync(SelectedVulnerability.Id);
        }
        catch (Exception ex)
        {
            Logger.Error("Could not read the allowed transitions for finding {Finding}: {Message}",
                SelectedVulnerability.Id, ex.Message);
            return;
        }

        if (allowed.Count == 0) return;

        var parameter = new FindingStatusDialogParameter
        {
            FindingId = SelectedVulnerability.Id,
            FindingTitle = SelectedVulnerability.Title,
            CurrentStatus = SelectedVulnerability.LifecycleStatus,
            AllowedStatuses = allowed
        };

        var dialog = await DialogService.ShowDialogAsync<FindingStatusDialogResult, FindingStatusDialogParameter>(
            nameof(FindingStatusDialogViewModel), parameter);

        if (dialog == null || dialog.Action != ResultActions.Ok) return;

        try
        {
            var updated = await VulnerabilitiesService.UpdateLifecycleStatusAsync(SelectedVulnerability.Id,
                dialog.Status, dialog.Justification, dialog.DuplicateOfId);

            SelectedVulnerability.LifecycleStatus = updated.LifecycleStatus;
            SelectedVulnerability.DuplicateOfId = updated.DuplicateOfId;

            // Reloaded rather than appended locally: the server writes the history row, and showing
            // a fabricated one would be showing something that might not have been saved.
            SelectedStatusHistory = new ObservableCollection<FindingStatusHistory>(
                await VulnerabilitiesService.GetStatusHistoryAsync(SelectedVulnerability.Id));
        }
        catch (Exception ex)
        {
            Logger.Error("Could not change the status of finding {Finding}: {Message}",
                SelectedVulnerability.Id, ex.Message);

            await MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Error"],
                    ContentMessage = Localizer["TransitionRefusedMSG"] + ex.Message,
                    Icon = Icon.Error
                })
                .ShowAsync();
        }
    }

    private async Task ExecuteFixRequestAsync()
    {
        if(SelectedVulnerability == null) return;
        SelectedVulnerability.Score ??= 0;
        
        var originalDouble = SelectedVulnerability.Score.Value;
        var truncatedDouble = Math.Truncate(originalDouble * 100) / 100;
        var truncatedFloat = (float)truncatedDouble;
        
        var parameter = new FixRequestDialogParameter()
        {
            Vulnerability = SelectedVulnerability!.Title,
            Score = truncatedFloat,
            Solution = SelectedVulnerability.Solution,
            Comments = SelectedVulnerability.Comments,
            FixTeamId = SelectedVulnerability.FixTeamId
        };
        
        var dialogFix = await DialogService.ShowDialogAsync<FixRequestDialogResult, FixRequestDialogParameter>(nameof(FixRequestDialogViewModel), parameter);
        
        if(dialogFix == null) return;
        if(dialogFix.Action != ResultActions.Send) return;
        
        var user = AuthenticationService.AuthenticatedUserInfo!.UserName;
        
        //Creating the fix request

        var plan = FixRequestPlan.Resolve(dialogFix.IsExternal, dialogFix.SendToAll, dialogFix.SendTo);

        if (!plan.IsValid)
        {
            
            var msgError = MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Alert"],
                    ContentMessage = Localizer["FixRequestDestinationNotSelected"],
                    Icon = Icon.Info,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                });

            await msgError.ShowAsync();
            return;
        }
        
        var destination = plan.Destination;
        var automatic = plan.SendToTeam;
        
        dialogFix.Comments ??= "";
        
        var fixRequest = new FixRequestDto()
        {
            Comments = dialogFix.Comments,
            VulnerabilityId = SelectedVulnerability.Id,
            FixTeamId = dialogFix.FixTeamId,
            Destination = destination,
            Identifier = Guid.NewGuid().ToString(),

        };
        
        
        var fixRequestCreated = await FixRequestsService.CreateFixRequestAsync(fixRequest, automatic);
        
        // Adding the action to the fixRequest
        
        
        var nrAction = new NrAction()
        {
            DateTime = DateTime.Now,
            Id = 0,
            Message = "FIX REQUESTED BY: " + user,
            UserId = AuthenticationService.AuthenticatedUserInfo!.UserId,
            ObjectType = nameof(Vulnerability),
        };
        
        // Adding comments to the fixRequest
        
        SelectedVulnerability.Comments = dialogFix.Comments;
        
        SelectedVulnerability.FixTeamId = dialogFix.FixTeamId;
        
        
        _= VulnerabilitiesService.UpdateAsync(SelectedVulnerability);
        
        SelectedVulnerability.FixRequests.Add(fixRequestCreated);
        
        var sendToGroup = plan.SendToTeam;
        
        // An external request was made outside the system: the record above is all that is wanted, no e-mail.
        if (plan.SendEmail)
            await EmailsService.SendVulnerabilityFixRequestMailAsync(fixRequest, sendToGroup);
        
        VulnerabilitiesService.UpdateStatus(SelectedVulnerability!.Id, (ushort) IntStatus.AwaitingFix);
#pragma warning disable CS4014 // Because this call is not awaited, execution of the current method continues before the call is completed
        VulnerabilitiesService.AddActionAsync(SelectedVulnerability!.Id, nrAction.UserId!.Value, nrAction);
#pragma warning restore CS4014 // Because this call is not awaited, execution of the current method continues before the call is completed
        
        var idx = Vulnerabilities.IndexOf(SelectedVulnerability);
        Vulnerabilities[idx].Status = (ushort) IntStatus.AwaitingFix;

        var vulnerabilities = Vulnerabilities;
        var selected = SelectedVulnerability;
        Vulnerabilities = new ObservableCollection<Vulnerability>();
        Vulnerabilities = vulnerabilities;
        SelectedVulnerability = selected;
        ProcessStatusButtons();
    }
    private async void ExecuteClose()
    {

        var parameters = new CloseDialogParameter();
        
        var closeDialog = await DialogService.ShowDialogAsync<CloseDialogResult, CloseDialogParameter>(nameof(CloseDialogViewModel), parameters);
        
        if(closeDialog == null) return;

        if (closeDialog.Action != ResultActions.Ok) return;
        var user = AuthenticationService.AuthenticatedUserInfo!.UserName;
        
        var nrAction = new NrAction()
        {
            DateTime = DateTime.Now,
            Id = 0,
            Message = "CLOSED BY: " + user + "\n" +
                      "Final Status: " + closeDialog.FinalStatus.ToString(),
            UserId = AuthenticationService.AuthenticatedUserInfo!.UserId,
            ObjectType = nameof(Vulnerability),
        };

        // Through the lifecycle first (S39 D-04, T239), so a refused transition changes nothing: the
        // comments, the solution and the workflow column are only written once the lifecycle agrees.
        if (!await ApplyThroughLifecycleAsync(() => VulnerabilitiesService.CloseThroughLifecycleAsync(
                SelectedVulnerability!.Id, closeDialog.FinalStatus, SelectedVulnerability.LifecycleStatus,
                closeDialog.Comments)))
            return;

        SelectedVulnerability!.Comments += "\n---\n" + closeDialog.Comments;


        switch (closeDialog.FinalStatus)
        {
            case IntStatus.Fixed:
                SelectedVulnerability.Solution = "Fixed";
                break;
            default:
                SelectedVulnerability.Solution = "Not Fixed";
                break;
        }
        
        VulnerabilitiesService.UpdateCommentsAsync(SelectedVulnerability!.Id, SelectedVulnerability.Comments);
        
        await VulnerabilitiesService.AddActionAsync(SelectedVulnerability!.Id, nrAction.UserId!.Value, nrAction);
        
        var idx = Vulnerabilities.IndexOf(SelectedVulnerability);
        Vulnerabilities[idx].Status = (ushort) closeDialog.FinalStatus;

        var vulnerabilities = Vulnerabilities;
        var selected = SelectedVulnerability;
        Vulnerabilities = new ();
        Vulnerabilities = vulnerabilities;
        SelectedVulnerability = selected;
        ProcessStatusButtons();
    }
    /// <summary>
    /// Runs a close, reject or reopen that goes through the finding lifecycle (T239) and mirrors the
    /// resulting lifecycle state and timeline into the selected finding. Returns false, after telling
    /// the operator why, when the server refused — the caller then changes nothing locally — and when
    /// the change was partial: the lifecycle moved (and is shown as the server now holds it) but the
    /// workflow status was not written, which is said as that rather than as a refused transition.
    /// </summary>
    private async Task<bool> ApplyThroughLifecycleAsync(Func<Task<LifecycleChangeOutcome>> change)
    {
        if (SelectedVulnerability == null) return false;

        var findingId = SelectedVulnerability.Id;

        LifecycleChangeOutcome outcome;
        try
        {
            outcome = await change();
        }
        catch (Exception ex)
        {
            Logger.Error("Could not change the status of finding {Finding}: {Message}", findingId, ex.Message);

            await MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Error"],
                    ContentMessage = Localizer["TransitionRefusedMSG"] + ex.Message,
                    Icon = Icon.Error
                })
                .ShowAsync();

            return false;
        }

        SelectedVulnerability.LifecycleStatus = outcome.LifecycleStatus;

        if (outcome.IsPartial)
        {
            Logger.Warning("Finding {Finding} moved to {Lifecycle}; its workflow status was not saved: {Message}",
                findingId, outcome.LifecycleStatus, outcome.WorkflowError);

            await ReloadStatusHistoryAsync(findingId);
            ProcessStatusButtons();

            await MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Warning"],
                    ContentMessage = string.Format(Localizer["LifecyclePartiallyAppliedMSG"],
                        outcome.LifecycleStatus, outcome.WorkflowError),
                    Icon = Icon.Warning
                })
                .ShowAsync();

            return false;
        }

        await ReloadStatusHistoryAsync(findingId);

        return true;
    }

    private async Task ReloadStatusHistoryAsync(int findingId)
    {
        try
        {
            SelectedStatusHistory = new ObservableCollection<FindingStatusHistory>(
                await VulnerabilitiesService.GetStatusHistoryAsync(findingId));
        }
        catch (Exception ex)
        {
            // The change itself was saved; only the refreshed timeline is missing.
            Logger.Warning("Could not reload the status history of finding {Finding}: {Message}",
                findingId, ex.Message);
        }
    }

    private void BlockAllStatusButtons()
    {
        BtVerifyEnabled = false;
        BtRejectEnabled = false;
        BtFixRequestedEnabled = false;
        BtCloseEnabled = false;
        BtPrioritizeEnabled = false;
        BtChatEnabled = false;
        BtReopenEnabled = false;
    }
    private void ProcessStatusButtons()
    {
        if(SelectedVulnerability == null)
        {
            BlockAllStatusButtons();
        }
        else
        {
            // Every closed workflow value offers Reopen (T239). The switch below used to list only four
            // of them, so a finding closed as NotRelevant, Retired or Mitigated could never be reopened.
            if (Model.Status.ClosedStatuses.IsClosed(SelectedVulnerability.Status))
            {
                BlockAllStatusButtons();
                BtReopenEnabled = true;
                return;
            }

            switch (SelectedVulnerability.Status)
            {
                // Reopened is what a re-import writes when a scanner reports a closed finding again.
                case (ushort) IntStatus.New:
                case (ushort) IntStatus.Reopened:
                    BlockAllStatusButtons();
                    BtVerifyEnabled = true;
                    BtRejectEnabled = true;
                    BtCloseEnabled = true;
                    break;
                case (ushort) IntStatus.Verified:
                    BlockAllStatusButtons();
                    BtRejectEnabled = true;
                    BtFixRequestedEnabled = true;
                    break;
                case (ushort) IntStatus.AwaitingFix:
                    BlockAllStatusButtons();
                    BtVerifyEnabled = true;
                    BtCloseEnabled = true;
                    BtPrioritizeEnabled = true;
                    BtChatEnabled = true;
                    break;
                case (ushort) IntStatus.Prioritized:
                    BlockAllStatusButtons();
                    BtVerifyEnabled = true;
                    BtCloseEnabled = true;
                    BtFixRequestedEnabled = true;
                    BtChatEnabled = true;
                    break;
                default:
                    BlockAllStatusButtons();
                    break;
            }
            
            
        }
    }
    private async Task ExecuteReloadAsync()
    {
        await LoadDataAsync();
    }
    private void ExecuteOpenCloseDetails()
    {
        //IsDetailsPanelOpen = !IsDetailsPanelOpen;

        if (IsDetailsPanelOpen)
        {
            IsDetailsPanelOpen = false;
            DetailRotation = new RotateTransform(90);
        }
        else
        {
            IsDetailsPanelOpen = true;
            DetailRotation = new RotateTransform(0);
        }
    }
    /// <summary>
    /// Opens a link that came out of a scan report in the user's browser.
    ///
    /// Delegates to <see cref="ViewModelBase.OpenExternalUrl"/>, which holds the Track 7
    /// NR-2026-023 hardening — the URL policy check and the <c>ArgumentList</c> quoting. Kept as a
    /// command here because the CVE links bind to it by name; a second copy of the launch logic is
    /// what that finding was about.
    /// </summary>
    public void OpenUrl(object urlObj) => OpenExternalUrl(urlObj as string);

    private async void LoadVulnerabilityDetails(int vulnerabilityId)
    {
        var vulnerability = await VulnerabilitiesService.GetOneAsync(vulnerabilityId);
        
        SelectedVulnerabilityHost = vulnerability.Host;
        SelectedVulnerabilityFixTeam = vulnerability.FixTeam;
        SelectedActions = new ObservableCollection<NrAction>(vulnerability.Actions);

        try
        {
            SelectedStatusHistory = new ObservableCollection<FindingStatusHistory>(
                await VulnerabilitiesService.GetStatusHistoryAsync(vulnerabilityId));
        }
        catch (Exception ex)
        {
            // A server that predates Track 3 has no history endpoint. Degrading to an empty timeline
            // keeps the rest of the detail pane usable rather than failing the whole load.
            Logger.Warning("Could not load the status history of finding {Finding}: {Message}",
                vulnerabilityId, ex.Message);
            SelectedStatusHistory = new ObservableCollection<FindingStatusHistory>();
        }
        if(vulnerability.AnalystId != null)
            SelectedVulnerabilityAnalyst = await UsersService.GetUserAsync(vulnerability.AnalystId.Value);
        SelectedVulnerabilityRisks = new ObservableCollection<Risk>(vulnerability.Risks);
        SelectedVulnerabilityRisksScores = new ObservableCollection<RiskScoring>(await VulnerabilitiesService.GetRisksScoresAsync(vulnerabilityId));

        SelectedRisksTuples = new ObservableCollection<RiskScoringPair>();

        if (!String.IsNullOrEmpty(vulnerability.Cves))
        {
            var cves = vulnerability.Cves.Split(",");
            CveDetails = new List<CVEDetail>();
            foreach (var cve in cves)
            {
                if(cve != string.Empty && cve != " ") CveDetails.Add(new CVEDetail() {Id = cve});
            }
        }
        
        foreach (var risk in SelectedVulnerabilityRisks)
        {
            RiskScoring rs;
            if (SelectedVulnerabilityRisksScores == null || SelectedVulnerabilityRisksScores.Count == 0 || SelectedVulnerabilityRisksScores.FirstOrDefault(r => r.Id == risk.Id) == null)
            {
                rs = new RiskScoring()
                {
                    Id = risk.Id
                };
            }
            else
            {
                rs = SelectedVulnerabilityRisksScores.First(r => r.Id == risk.Id);
            }
            SelectedRisksTuples.Add(new RiskScoringPair(risk, rs ));
        }
        
    }

    #endregion
}