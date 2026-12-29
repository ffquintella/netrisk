using GUIClient.ViewModels.Dialogs.Results;
using GUIClient.ViewModels.Dialogs.Parameters;
using GUIClient.ViewModels.Dialogs;
using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.Events;
using GUIClient.Models;
using GUIClient.Navigation;
using GUIClient.Tools.Navigation;
using GUIClient.Tools;
using GUIClient.Views;
using Model.DTO;
using MsBox.Avalonia;
using MsBox.Avalonia.Dto;
using MsBox.Avalonia.Enums;
using MsBox.Avalonia.Models;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;
using Serilog;

namespace GUIClient.ViewModels;

public class IncidentsViewModel: ViewModelBase, ISelectableModule
{
    #region LANGUAGE
    public string StrIncidents { get; } = Localizer["Incidents"] ;
    public string StrIncidentsEyebrow { get; } = Localizer["IncidentsEyebrow"];
    public string StrKpiTotal { get; } = Localizer["IncidentsKpiTotal"];
    public string StrKpiHighAbove { get; } = Localizer["IncidentsKpiHighAbove"];
    public string StrSeverityFilterActive { get; } = Localizer["SeverityFilterActive"];
    public string StrSeverityFilterReset { get; } = Localizer["SeverityFilterReset"];
    public string StrIncidentList { get; } = Localizer["IncidentList"];
    public string StrNames { get; } = Localizer["Names"];
    public string StrEventDetails { get; } = Localizer["EventDetails"];
    public string StrName { get; } = Localizer["Name"]+ ":";
    public string StrCreationDate { get; } = Localizer["CreationDate"]+ ":";
    public string StrCreatedBy { get; } = Localizer["CreatedBy"] + ":";
    public string StrLastUpdate { get; } = Localizer["LastUpdate"]+ ":";
    public string StrUpdatedBy { get; } = Localizer["UpdatedBy"]+ ":";
    public string StrMetada { get; } = Localizer["Metadata"];
    public string StrIncidentKind { get; } = Localizer["IncidentKind"] + ":";

    /// <summary>"Incident" or "Near miss" for the selected record (Stage 9.2, T153, S42 §7).</summary>
    public string SelectedIncidentKind => SelectedIncident is null
        ? string.Empty
        : Localizer[RiskScenarioSummary.KindKey(SelectedIncident.Kind)];
    public string StrReport { get; } = Localizer["Report"]+ ":";
    public string StrImpact { get; } = Localizer["Impact"]+ ":";
    public string StrCause { get; } = Localizer["Cause"]+ ":";
    public string StrSolution { get; } = Localizer["Solution"]+ ":";
    public string StrReportedBy { get; } = Localizer["ReportedBy"]+ ":";
    public string StrReportDate { get; } = Localizer["ReportDate"]+ ":";
    public string StrMoreInfo { get; } = Localizer["MoreInfo"];
    public string StrStatus { get; } = Localizer["Status"]+ ":";
    public string StrNotes { get; } = Localizer["Notes"]+ ":";
    public string StrRecommendation { get; } = Localizer["Recommendation"]+ ":";
    public string StrStartDate { get; } = Localizer["StartDate"]+ ":";
    public string StrDuration { get; } = Localizer["Duration"]+ ":";
    public string StrAssignedTo { get; } = Localizer["Assigned to"]+ ":";
    public string StrImpactedEntity => Localizer["Impacted Entity"] + ":";
    public string StrDescription => Localizer["Description"] + ":";
    public string StrAttachments => Localizer["Attachments"] ;
    public string StrIncidentResponsePlansActivated => Localizer["Incident response plans activated"] ;
    public string StrOpenPlan => Localizer["OpenPlanMSG"];
    #endregion
    
    #region FIELDS
    private bool _dataLoaded;

    /// <summary>The first load, started as the module is built or the user signs in; a link's selection waits for it.</summary>
    private Task? _firstLoad;
    #endregion

    #region PROPERTIES

    private ObservableCollection<Incident>? _listedIncidents;
    
    public ObservableCollection<Incident>? ListedIncidents
    {
        get => _listedIncidents;
        set => this.RaiseAndSetIfChanged(ref _listedIncidents, value);
    }
    
    private ObservableCollection<Incident> _incidents = new();
    public ObservableCollection<Incident> Incidents
    {
        get => _incidents;
        set
        {
            _incidents.CollectionChanged -= OnIncidentsChanged;
            this.RaiseAndSetIfChanged(ref _incidents, value);
            _incidents.CollectionChanged += OnIncidentsChanged;
            RaiseSeveritySummary();
        }
    }

    private void OnIncidentsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => RaiseSeveritySummary();

    #region S83 SUMMARY AND SEVERITY FILTER

    private readonly GUIClient.Tools.Severity.SeverityFilterState _severityFilter = GetService<GUIClient.Tools.Severity.SeverityFilterState>();

    private static int SeverityOf(Incident i) => GUIClient.Tools.Severity.SeverityScale.FromIncidentSeverity((int?)i.Severity);

    /// <summary>The whole register, whatever the search or the shell filter narrows the list to.</summary>
    public int AllIncidentsCount => Incidents.Count;

    public int HighAboveIncidentsCount => Incidents.Count(i => SeverityOf(i) >= 3);

    public string Headline => string.Format(Localizer["IncidentsHeadline"], HighAboveIncidentsCount, AllIncidentsCount);

    public bool HasHighAboveIncidents => HighAboveIncidentsCount > 0;

    public string HighAboveSeverityClass => GUIClient.Tools.Severity.SeverityScale.SeverityClass(HighAboveIncidentsCount > 0 ? 3 : 0);

    public bool SeverityFilterActive => _severityFilter.IsActive;

    public string SeverityShownOf => string.Format(Localizer["SeverityFilterShownOf"], ListedIncidents?.Count ?? 0, Incidents.Count);

    public ReactiveCommand<RxVoid, RxVoid> BtResetSeverityFilterClicked { get; private set; } = null!;

    private void RaiseSeveritySummary()
    {
        foreach (var n in new[] { nameof(AllIncidentsCount), nameof(HighAboveIncidentsCount), nameof(Headline), nameof(HasHighAboveIncidents),
                     nameof(HighAboveSeverityClass), nameof(SeverityFilterActive), nameof(SeverityShownOf) })
            this.RaisePropertyChanged(n);
    }

    /// <summary>Rebuilds the listed incidents from the full register: the search text and the shell's severity filter, both.</summary>
    private void ApplyListFilters()
    {
        var text = SearchText;
        if (text == string.Empty && !_severityFilter.IsActive)
        {
            ListedIncidents = Incidents;
        }
        else
        {
            ListedIncidents = new ObservableCollection<Incident>(Incidents.Where(i =>
                (text == string.Empty || i.Name.Contains(text, StringComparison.OrdinalIgnoreCase)) &&
                _severityFilter.Matches(SeverityOf(i))));
        }
        RaiseSeveritySummary();
    }

    #endregion
    
    
    private Incident? _selectedIncident;
    public Incident? SelectedIncident
    {
        get => _selectedIncident;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedIncident, value);
            this.RaisePropertyChanged(nameof(SelectedIncidentKind));
            _ = LoadAttachmentsAsync();
            _ = LoadIncidentResponsePlansAsync();
            AgentWatch?.Refresh();
        }
    }

    /// <summary>T356: agent presence on the selected incident, and the refresh after an agent's change.</summary>
    public GUIClient.ViewModels.Agents.AgentItemWatcher? AgentWatch { get; }

    /// <summary>Replaces the incident an agent changed with the server's copy, in place, keeping the search (T356).</summary>
    private async Task RefreshIncidentAfterAgentChangeAsync(int id)
    {
        if (Incidents is null) return;
        var fresh = (await IncidentsService.GetAllAsync()).FirstOrDefault(i => i.Id == id);
        if (fresh is null) return;
        if (Incidents.All(i => i.Id != id))
        {
            // T354: an incident the agent created (the user approved it) joins the list, highlighted (T356).
            Incidents.Add(fresh);
            return;
        }
        var wasSelected = SelectedIncident?.Id == id;
        foreach (var list in new[] { Incidents, ListedIncidents }.Distinct())
        {
            if (list is null) continue;
            for (var i = 0; i < list.Count; i++)
                if (list[i].Id == id) list[i] = fresh;
        }
        if (wasSelected) SelectedIncident = fresh;
    }

    private ObservableCollection<FileListing> _attachments = new();
    public ObservableCollection<FileListing> Attachments
    {
        get => _attachments;
        set => this.RaiseAndSetIfChanged(ref _attachments, value);
    }
    
    public MainWindow ParentWindow { get; set; }
    
    private ObservableCollection<IncidentResponsePlan> _incidentResponsePlansActivated = new();
    
    public ObservableCollection<IncidentResponsePlan> IncidentResponsePlansActivated
    {
        get => _incidentResponsePlansActivated;
        set => this.RaiseAndSetIfChanged(ref _incidentResponsePlansActivated, value);
    }

    private bool _isSearchVisible = false;
    
    public bool IsSearchVisible
    {
        get => _isSearchVisible;
        set => this.RaiseAndSetIfChanged(ref _isSearchVisible, value);
    }
    
    private string _searchText = string.Empty;
    
    public string SearchText
    {
        get => _searchText;
        set
        {
            this.RaiseAndSetIfChanged(ref _searchText, value);
            if (ListedIncidents != null) ApplyListFilters();
        }
    }
    
    
    #endregion
    
    #region SERVICES
    private IDialogService DialogService { get; } = GetService<IDialogService>();
    
    private IIncidentsService IncidentsService { get; } = GetService<IIncidentsService>();
    private IFilesService FilesService { get; } = GetService<IFilesService>();
    private IIncidentResponsePlansService IncidentResponsePlansService { get; } = GetService<IIncidentResponsePlansService>();
    private readonly IExportClientService _exportService;
    
    #endregion
    
    #region COMMANDS

    public ReactiveCommand<Window, RxVoid> BtAddIncidentClicked { get; }
    public ReactiveCommand<Window, RxVoid> BtEditIncidentClicked { get; }
    public ReactiveCommand<FileListing, RxVoid> BtFileDownloadClicked { get; } 
    public ReactiveCommand<Window, RxVoid> BtDeleteIncidentClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtShowSearchClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> ExportCommand { get; }
    public ReactiveCommand<IncidentResponsePlan, RxVoid> BtOpenIncidentResponsePlanClicked { get; }
    
    #endregion
    
    #region EVENTS
    
    #endregion
    
    #region CONSTRUCTOR
    /// <summary>
    /// An incident opened from another module (S40 §10.3, IX-7): from the loaded list, else the service's; one outside the
    /// user's scope or missing is refused with a toast and nothing selected.
    /// </summary>
    public async Task<bool> SelectRecordAsync(int id, string? subView)
    {
        var incident = await RecordNavigation.FindAfterLoadAsync(_firstLoad, () => Incidents, i => i.Id == id, async () =>
        {
            var all = (await IncidentsService.GetAllAsync()).OrderByDescending(i => i.Name).ToList();
            Incidents = new ObservableCollection<Incident>(all);
            ListedIncidents = Incidents;
            _dataLoaded = true;
            return all;
        }, ex => Logger.Warning("Incident {Id} could not be opened: {Message}", id, ex.Message));
        if (incident is null)
        {
            Toasts.Warning(Localizer[RecordNavigation.OutOfScopeKey]);
            return false;
        }

        if (ListedIncidents is null || !ListedIncidents.Contains(incident))
        {
            SearchText = string.Empty;
            ListedIncidents = Incidents;
        }

        SelectedIncident = incident;
        return true;
    }

    public IncidentsViewModel(MainWindow parentWindow)
    {
        RegisterSelectableModule(AvaliableViews.Incidents, this);
        ParentWindow = parentWindow;
        AgentWatch = new GUIClient.ViewModels.Agents.AgentItemWatcher(GUIClient.Agents.AgentItemKinds.Incident,
            () => SelectedIncident?.Id, RefreshIncidentAfterAgentChangeAsync);
        _exportService = GetService<IExportClientService>();
        _incidents.CollectionChanged += OnIncidentsChanged;
        BtResetSeverityFilterClicked = ReactiveCommand.Create(() => { _severityFilter.Minimum = 0; });
        _severityFilter.Changed += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (_dataLoaded) ApplyListFilters();
        });

        _firstLoad = LoadDataAsync();
        
        BtAddIncidentClicked = ReactiveCommand.CreateFromTask<Window>(AddIncidentAsync);
        BtEditIncidentClicked = ReactiveCommand.CreateFromTask<Window>(EditIncidentAsync);
        BtFileDownloadClicked = ReactiveCommand.CreateFromTask<FileListing>(ExecuteFileDownloadAsync);
        BtDeleteIncidentClicked = ReactiveCommand.CreateFromTask<Window>(DeleteIncidentAsync);
        BtShowSearchClicked = ReactiveCommand.CreateFromTask(ShowSearchBarAsync);
        
        ExportCommand = ReactiveCommand.CreateFromTask(ExportAsync);
        BtOpenIncidentResponsePlanClicked =
            ReactiveCommand.CreateFromTask<IncidentResponsePlan>(ExecuteOpenIncidentResponsePlanAsync);
    }
    #endregion

    #region METHODS

    /// <summary>
    /// IX-6 (no dead ends): the activated-plans list on the incident detail pane opens the
    /// plan read-only instead of merely naming it.
    /// </summary>
    private async Task ExecuteOpenIncidentResponsePlanAsync(IncidentResponsePlan plan)
    {
        await DialogService.ShowDialogAsync<IrpDialogResult, IrpDialogParameter>(
            nameof(IncidentResponsePlanViewModel),
            new IrpDialogParameter { Operation = OperationType.View, Plan = plan });
    }

    private async Task ExportAsync()
    {
        var format = await ExportFileSaver.PickFormatAsync(
            ParentWindow,
            Localizer["Export"],
            Localizer["Choose the export format"]);

        if (format is null) return;

        var data = await _exportService.ExportAsync("Incident", format.Value);

        await ExportFileSaver.SaveAsync(ParentWindow, format.Value, data);
    }

    private async Task ExecuteFileDownloadAsync(FileListing file)
    {
        var topLevel = TopLevel.GetTopLevel(ParentWindow);
        
        var openFile = await topLevel!.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Localizer["SaveDocumentMSG"],
            DefaultExtension = FilesService.ConvertTypeToExtension(file.Type!),
            SuggestedFileName = file.Name + FilesService.ConvertTypeToExtension(file.Type!),
            
        });

        if (openFile == null) return;
            
        _= FilesService.DownloadFileAsync(file.UniqueName, openFile.Path);
    }

    private async Task LoadAttachmentsAsync()
    {
        if(SelectedIncident == null)
        {
            return;
        }
        
        var files = await IncidentsService.GetAttachmentsAsync(SelectedIncident.Id);
        
        Attachments = new ObservableCollection<FileListing>(files);
        
    }

    private async Task LoadIncidentResponsePlansAsync()
    {
        if(SelectedIncident == null)
        {
            return;
        }
        
        var planIds = await IncidentsService.GetIncidentResponsPlanIdsByIdAsync(SelectedIncident.Id);
        
        var plans = await ViewModelCollection.MaterializeAsync(planIds,
            planId => IncidentResponsePlansService.GetByIdAsync(planId), maxDegreeOfParallelism: 3);

        IncidentResponsePlansActivated =
            new ObservableCollection<IncidentResponsePlan>(plans.OrderBy(irp => irp.Name)
                .ToList());
    }

    private Task LoadDataAsync() => WithBusyAsync(async () =>
    {
        if (!_dataLoaded)
        {
            Incidents = new ObservableCollection<Incident>((await IncidentsService.GetAllAsync()).OrderByDescending(irp => irp.Name).ToList());
            ApplyListFilters();
        }

        _dataLoaded = true;
    });

    private async Task ShowSearchBarAsync()
    {
        await Task.Run(()=>
        {
            IsSearchVisible = !IsSearchVisible;
            if (IsSearchVisible)
            {
                SearchText = string.Empty;
            }
        });
    }
    
    private async Task EditIncidentAsync(Window window)
    {
        if(SelectedIncident == null)
        {
            var msgBox1 = MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Warning"],
                    ContentMessage = Localizer["Please select an incident to edit"],
                    Icon = Icon.Warning,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                });

            await msgBox1.ShowAsync();
            return;
        }
        
        await ShowIncidentDialogAsync(OperationType.Edit, SelectedIncident);
    }

    private async Task AddIncidentAsync(Window window)
    {
        await ShowIncidentDialogAsync(OperationType.Create);
    }

    /// <summary>
    /// IX-2: the editor returns the saved incident as a typed result and this caller updates the
    /// list in place — inserting on create, replacing on update — rather than the dialog raising
    /// events back into here.
    /// </summary>
    private async Task ShowIncidentDialogAsync(OperationType operation, Incident? incident = null)
    {
        var result = await DialogService
            .ShowDialogAsync<IncidentDialogResult, IncidentDialogParameter>(
                nameof(EditIncidentViewModel),
                new IncidentDialogParameter { Operation = operation, Incident = incident });

        if (result?.Action != ResultActions.Ok || result.Incident == null) return;

        ListedIncidents ??= [];

        if (result.WasCreated)
        {
            Log.Debug("New incident created {Incident}", result.Incident.Name);
            Incidents.Insert(0, result.Incident);
            ApplyListFilters();
            SelectedIncident = result.Incident;
            return;
        }

        Log.Debug("Incident updated {Incident}", result.Incident.Name);

        // The register is the source of truth; the list may be a filtered copy of it.
        var registered = Incidents.FirstOrDefault(i => i.Id == result.Incident.Id);
        if (registered == null) return;

        Incidents[Incidents.IndexOf(registered)] = result.Incident;
        ApplyListFilters();
        SelectedIncident = result.Incident;
    }

    private async Task DeleteIncidentAsync(Window window)
    {
        if(SelectedIncident == null)
        {
            var msgBox1 = MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Warning"],
                    ContentMessage = Localizer["Please select an incident"],
                    Icon = Icon.Warning,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                });

            await msgBox1.ShowAsync();
            return;
        }
        
        if (!await ConfirmationDialog.ConfirmDeleteAsync(SelectedIncident.Name)) return;
        
        await IncidentsService.DeleteAsync(SelectedIncident.Id);
        
        Incidents.Remove(SelectedIncident);
        ListedIncidents?.Remove(SelectedIncident);
        RaiseSeveritySummary();
        
        SelectedIncident = null;
        Attachments.Clear();
        IncidentResponsePlansActivated.Clear();
        
        
    }
    
    

    #endregion

}
