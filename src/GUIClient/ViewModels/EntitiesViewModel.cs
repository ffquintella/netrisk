using Avalonia.Threading;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia.Controls;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.Models;
using GUIClient.Navigation;
using GUIClient.Tools.Entities;
using GUIClient.Tools.Navigation;
using GUIClient.Views;
using Material.Icons;
using Model.Entities;
using ReactiveUI;
using ReactiveUI.Binding;
using RxVoid = ReactiveUI.Primitives.RxVoid;
using System.Threading.Tasks;
using GUIClient.ViewModels.Dialogs;
using GUIClient.ViewModels.Dialogs.Results;
using MsBox.Avalonia;
using MsBox.Avalonia.Dto;
using MsBox.Avalonia.Enums;
using GUIClient.Models.Events;
using GUIClient.Tools;
using GUIClient.ViewModels.Dialogs.Parameters;


namespace GUIClient.ViewModels;

public class EntitiesViewModel: ViewModelBase, ISelectableModule
{
    #region LANGUAGE STRINGS

    public string StrEntities { get; }
    public string StrEntity { get; }
    public string StrAdd => Localizer["Add"];
    public string StrEdit => Localizer["Edit"];
    public string StrDelete => Localizer["Delete"];
    public string StrReload => Localizer["Reload"];
    public string StrSearch => Localizer["Search"];
    public string StrFilterTip => Localizer["EntitiesFilterTip"];
    public string StrFilterByName => Localizer["EntitiesFilterByName"];
    public string StrFilterByType => Localizer["EntitiesFilterByType"];
    public string StrShowInactive => Localizer["EntitiesShowInactive"];
    public string StrClearFilter => Localizer["EntitiesClearFilter"];
    public string StrHistoryTip => Localizer["EntityHistoryTip"];

    /// <summary>The type filter button's caption: every type, or how many are chosen.</summary>
    public string StrTypeFilter
    {
        get
        {
            var chosen = TypeFilterOptions.Count(o => o.IsSelected);
            return chosen == 0
                ? Localizer["EntitiesAllTypes"]
                : string.Format(Localizer["EntitiesTypesSelectedMSG"], chosen);
        }
    }

    /// <summary>"N of M entities" while a filter is set (S64 §4).</summary>
    public string StrFilterCount => string.Format(Localizer["EntitiesFilterCountMSG"], _tree.MatchCount, _tree.Total);

    public string StrSortTip => _tree.State.SortMode == EntityTreeSortMode.TypeThenName
        ? Localizer["EntitiesSortByTypeTip"]
        : Localizer["EntitiesSortByNameTip"];

    #endregion

    #region PROPERTIES

    private ObservableCollection<Entity>? _entities;
    public ObservableCollection<Entity> Entities
    {
        get => _entities ??= new ObservableCollection<Entity>();
        set => this.RaiseAndSetIfChanged(ref _entities, value);
    }

    private ObservableCollection<TreeNode>? _nodes;
    public ObservableCollection<TreeNode>? Nodes
    {
        get => _nodes;
        set => this.RaiseAndSetIfChanged(ref _nodes, value);
    }

    private TreeNode? _selectedNode;
    public TreeNode? SelectedNode
    {
        get => _selectedNode;
        set
        {
            // While the tree's items are replaced the tree view drops its selection and reports it; the rebuild
            // decides the selection itself (S64 §1).
            if (_rebuildingTree) return;
            ApplySelection(value);
            _tree.Select(value?.EntityId);
        }
    }

    /// <summary>Contextual supplier and data governance under the selected entity form.</summary>
    public GUIClient.ViewModels.Track9.EntityThirdPartiesBlockViewModel Track9ThirdParties { get; } = new();
    public GUIClient.ViewModels.Track9.DataCatalogueRecordBlockViewModel Track9DataCatalogue { get; } = new();
    public bool CanReadTrack9ThirdParties => GUIClient.Tools.Track9.Track9WorkspaceAccess.CanReadRegister(AuthenticationService.AuthenticatedUserInfo, "third_party_manage");
    private bool _isTrack9DataEntity;
    public bool IsTrack9DataEntity { get => _isTrack9DataEntity; private set => this.RaiseAndSetIfChanged(ref _isTrack9DataEntity, value); }
    public bool CanReadTrack9Catalogue => GUIClient.Tools.Track9.Track9WorkspaceAccess.CanReadRegister(AuthenticationService.AuthenticatedUserInfo, "data_catalogue_manage");
    public bool ShowTrack9DataCatalogue => IsTrack9DataEntity && CanReadTrack9Catalogue;
    public bool CanReadTrack9 => CanReadTrack9ThirdParties || CanReadTrack9Catalogue;

    /// <summary>
    /// Add, Edit and Delete (T241): <c>entities_manage</c> or the Admin role. A courtesy mirror of
    /// <c>EntitiesController</c>, which refuses the write either way.
    /// </summary>
    public bool CanManageEntities => EntityAccess.CanManage(AuthenticationService.AuthenticatedUserInfo);

    /// <summary>S68 (T514): History needs a selected entity and either entity permission; the server applies the scope.</summary>
    public bool CanOpenHistory => SelectedNode is not null && EntityAccess.CanReadHistory(AuthenticationService.AuthenticatedUserInfo);
    public string StrTrack9Workspace => Localizer["Track9Workspace"];
    public string StrDetailsBlock => Localizer["EntityDetailsBlock"];

    /// <summary>Stage 9.3 (S43 §7): continuity for processes and IT services.</summary>
    public ContinuityPanelViewModel ContinuityPanelViewModel { get; } = new();

    /// <summary>T504: the documentation of a business process.</summary>
    public EntityDocumentsPanelViewModel EntityDocumentsPanelViewModel { get; } = new();

    private bool _isSearchVisible;

    public bool IsSearchVisible
    {
        get => _isSearchVisible;
        set => this.RaiseAndSetIfChanged(ref _isSearchVisible, value);
    }

    private string _searchText = "";

    public string SearchText
    {
        get => _searchText;
        set => this.RaiseAndSetIfChanged(ref _searchText, value);
    }

    private bool _isFilterVisible;

    /// <summary>The filter bar above the tree (S64 §4); remembered with the screen's state.</summary>
    public bool IsFilterVisible
    {
        get => _isFilterVisible;
        set
        {
            this.RaiseAndSetIfChanged(ref _isFilterVisible, value);
            _tree.SetFilterVisible(value);
        }
    }

    private string _filterText = "";

    /// <summary>The name filter: contains, without case or accents. Not saved (S64 §1).</summary>
    public string FilterText
    {
        get => _filterText;
        set => this.RaiseAndSetIfChanged(ref _filterText, value);
    }

    private bool _showInactive = true;
    public bool ShowInactive
    {
        get => _showInactive;
        set
        {
            if (_showInactive == value) return;
            this.RaiseAndSetIfChanged(ref _showInactive, value);
            if (_syncingFilter) return;
            _tree.SetShowInactive(value);
            RebuildTree();
        }
    }

    /// <summary>One check box per definition, labelled in the session language.</summary>
    public ObservableCollection<EntityTypeFilterOption> TypeFilterOptions { get; } = new();

    public bool IsFilterActive => _tree.Filter.IsActive;

    public MaterialIconKind SortIcon => _tree.State.SortMode == EntityTreeSortMode.TypeThenName
        ? MaterialIconKind.FormatListGroup
        : MaterialIconKind.SortAlphabeticalAscending;

    #endregion

    #region COMMANDS
    public ReactiveCommand<RxVoid, RxVoid> BtAddEntClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtEditEntClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtDeleteEntClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtShowSearchClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtExecuteSearchClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtReloadClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtShowFilterClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtClearFilterClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtToggleSortClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtHistoryClicked { get; }

    #endregion

    #region PRIVATE FIELDS

    private readonly IAuthenticationService _autenticationService;
    private readonly IEntitiesService _entitiesService;
    private readonly IDialogService _dialogService;

    private EntitiesConfiguration? _entitiesConfiguration;
    private UserControl? _parentWindow;

    private Panel? _entityPanel = null;

    /// <summary>The first load, started as the module is built or the user signs in; a link's selection waits for it.</summary>
    private Task? _firstLoad;

    /// <summary>Selection, expansion, filter and sort: what survives a rebuild of the tree (S64).</summary>
    private readonly EntityTreePresenter _tree;

    /// <summary>The signed-in user's state file; null before sign-in or for a user with no id (memory only).</summary>
    private EntityTreeStateStore? _stateStore;
    private readonly Subject<(EntityTreeStateStore Store, EntityTreeViewState State)> _stateSaves = new();

    private bool _rebuildingTree;
    private bool _syncingFilter;
    private readonly Dictionary<string, string> _typeLabels = new(StringComparer.Ordinal);

    /// <summary>The copy of the entity the form on screen was built from: a rebuild around the same copy keeps the form.</summary>
    private Entity? _formEntity;

    #endregion

    #region CONSTRUCTOR

    /// <summary>
    /// An entity opened from another module (S40 §10.3, IX-7): its node in the loaded tree, else in the tree read again from
    /// the service; one outside the user's scope or missing is refused with a toast and nothing selected.
    /// </summary>
    public async Task<bool> SelectRecordAsync(int id, string? subView)
    {
        // The tree still loading would land after the selection and replace it.
        await RecordNavigation.AwaitLoadAsync(_firstLoad, ex => Logger.Warning("The entity tree did not load: {Message}", ex.Message));
        var node = Entities.Any(e => e.Id == id) ? SelectAndReveal(id) : null;
        if (node is null)
        {
            try
            {
                await LoadDataAsync();
                node = Entities.Any(e => e.Id == id) ? SelectAndReveal(id) : null;
            }
            catch (Exception ex)
            {
                Logger.Warning("Entity {Id} could not be opened: {Message}", id, ex.Message);
            }
        }

        if (node is null)
        {
            Toasts.Warning(Localizer[RecordNavigation.OutOfScopeKey]);
            return false;
        }

        SelectedNode = node;
        return true;
    }

    public EntitiesViewModel(UserControl parentWindow): this()
    {
        RegisterSelectableModule(AvaliableViews.Entities, this);
        //if (view == null) throw new Exception("View is null");
        _parentWindow = parentWindow;
    }

    // T356, review M63 #7: when this screen's copy of each entity was read, and the refresh after an agent's change.
    private DateTimeOffset _listLoadedAt = DateTimeOffset.UtcNow;
    private readonly Dictionary<int, DateTimeOffset> _refreshedAt = new();
    private GUIClient.ViewModels.Agents.AgentItemWatcher? _agentWatch;

    private DateTimeOffset LoadedAt(int id) => _refreshedAt.TryGetValue(id, out var at) ? at : _listLoadedAt;

    /// <summary>Replaces the entity an agent changed with the server's copy, so the next form opens on it (T356).</summary>
    private async Task RefreshEntityAfterAgentChangeAsync(int id)
    {
        var index = Entities.ToList().FindIndex(e => e.Id == id);
        if (index < 0) return;
        // T572: the one entity, never the whole map once per agent change.
        var fresh = await _entitiesService.GetByIdFromServerAsync(id);
        if (fresh is null) return;
        Entities[index] = fresh;
        _refreshedAt[id] = DateTimeOffset.UtcNow;
    }

    public EntitiesViewModel()
    {
        _tree = new EntityTreePresenter(TypeLabel, TypeIcon, leftLabel: Localizer["EntityPersonLeftBadge"]);
        _tree.StateChanged += ScheduleStateSave;
        // One write per burst of changes (expanding a branch node by node, typing in the filter), off the UI thread.
        _stateSaves.Throttle(TimeSpan.FromMilliseconds(500)).Subscribe(save => save.Store.Save(save.State));

        _agentWatch = new GUIClient.ViewModels.Agents.AgentItemWatcher(GUIClient.Agents.AgentItemKinds.Entity,
            () => SelectedNode?.EntityId, RefreshEntityAfterAgentChangeAsync);
        StrEntities = Localizer["Entities"];
        StrEntity = Localizer["Entity"];

        BtAddEntClicked = ReactiveCommand.CreateFromTask(ExecuteAddEntity);
        BtEditEntClicked = ReactiveCommand.CreateFromTask(ExecuteEditEntity);
        BtDeleteEntClicked = ReactiveCommand.CreateFromTask(ExecuteDeleteEntity);
        BtShowSearchClicked = ReactiveCommand.CreateFromTask(ExecuteShowSearch);
        BtShowFilterClicked = ReactiveCommand.Create(() => { IsFilterVisible = !IsFilterVisible; });
        BtClearFilterClicked = ReactiveCommand.Create(ClearFilter);
        BtToggleSortClicked = ReactiveCommand.Create(ToggleSort);
        BtHistoryClicked = ReactiveCommand.CreateFromTask(ExecuteShowHistory);

        // Debounced so a fast typist does not trigger a tree walk per keystroke, and marshalled back onto the UI thread.
        this.WhenAnyValue(x => x.SearchText)
            .Throttle(TimeSpan.FromMilliseconds(250))
            .Subscribe(text => Dispatcher.UIThread.Post(() => { _ = ExecuteLiveSearch(); }));
        this.WhenAnyValue(x => x.FilterText)
            .Skip(1)
            .Throttle(TimeSpan.FromMilliseconds(250))
            .Subscribe(_ => Dispatcher.UIThread.Post(ApplyFilterText));
        BtExecuteSearchClicked = ReactiveCommand.CreateFromTask(ExecuteSearch);
        BtReloadClicked = ReactiveCommand.CreateFromTask(Reload);

        _autenticationService = GetService<IAuthenticationService>();
        _entitiesService = GetService<IEntitiesService>();
        _dialogService = GetService<IDialogService>();

        _autenticationService.AuthenticationSucceeded += (_, _) =>
        {
            this.RaisePropertyChanged(nameof(CanManageEntities));
            this.RaisePropertyChanged(nameof(CanOpenHistory));
            _firstLoad = InitializeAsync();
        };

    }

    #endregion

    #region METHODS


    private async Task Reload()
    {
        _entitiesService.ClearCache();
        await LoadDataAsync();
    }

    /// <summary>
    /// T569: the server refused a save because its entity configuration is no longer the one this screen holds (the
    /// service has already dropped its cached copy). The screen drops its own, reloads the map and rebuilds the form of the
    /// selected entity from the server's configuration, so a field the new configuration adds is shown, and kept, on the
    /// next save. The type filter is rebuilt from the same state, so a new type appears in it.
    /// </summary>
    private async Task ReloadConfigurationAsync()
    {
        _entitiesConfiguration = null;
        _formEntity = null;
        TypeFilterOptions.Clear();
        _entitiesService.ClearCache();
        try
        {
            await LoadDataAsync();
        }
        catch (Exception ex)
        {
            // Raised from an event handler: said, never thrown into the dispatcher.
            Logger.Warning(ex, "Reloading the entity configuration failed");
            Toasts.Error(ExplainError(ex));
        }
    }

    private async Task InitializeAsync()
    {
        if (_parentWindow == null) throw new Exception("View is null");
        _entityPanel = _parentWindow.FindControl<Panel>("EntityPanel");

        OpenStateStore();
        await LoadDataAsync();

    }

    /// <summary>
    /// Reads the signed-in user's saved state (S64 §1). Signing in again as the same user keeps the state in memory,
    /// which is newer than the file; a user with no id keeps it in memory only.
    /// </summary>
    private void OpenStateStore()
    {
        var userId = _autenticationService.AuthenticatedUserInfo?.UserId;
        if (userId is null)
        {
            _stateStore = null;
            return;
        }

        var path = EntityTreeStateStore.DefaultPath(userId.Value);
        if (_stateStore?.FilePath == path) return;

        _stateStore = new EntityTreeStateStore(path,
            (message, ex) => Logger.Debug(ex, "Entities screen state: {Message}", message));
        _tree.ReplaceState(_stateStore.Load());
        _tree.FilterText = "";

        _syncingFilter = true;
        try
        {
            FilterText = "";
            ShowInactive = _tree.State.ShowInactive;
            foreach (var option in TypeFilterOptions) option.Sync(_tree.State.TypeFilter.Contains(option.Key));
        }
        finally
        {
            _syncingFilter = false;
        }

        _isFilterVisible = _tree.State.IsFilterVisible;
        this.RaisePropertyChanged(nameof(IsFilterVisible));
        RaiseTreeSummary();
    }

    private void ScheduleStateSave()
    {
        if (_stateStore is { } store) _stateSaves.OnNext((store, _tree.State.Copy()));
    }

    private async Task ExecuteEditEntity()
    {
        if (SelectedNode == null)
        {
            var msgBox1 = MessageBoxManager
                .GetMessageBoxStandard(   new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Warning"],
                    ContentMessage = Localizer["PleaseSelectAnItemMSG"],
                    Icon = Icon.Warning,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                });

            _ = msgBox1.ShowAsync();
            return;
        }

        var entity = Entities.FirstOrDefault(ent => ent.Id == SelectedNode.EntityId);

        if (entity == null)
        {
            Logger.Error("Unexpected error on entity selection");
            throw new Exception("Unexpected error on entity selection");
        }

        var parameter = new EntityDialogParameter()
        {
            Title = Localizer["EditEntity"],
            Name = entity.EntitiesProperties.FirstOrDefault(ep => ep.Type == "name")!.Value,
            Type = entity.DefinitionName,
            IsNew = false,
            Parent = entity.Parent != null ? Entities.FirstOrDefault(e => e.Id == entity.Parent) : null,
            Entities = Entities.ToList()
        };

        var dialogEdit = await _dialogService.ShowDialogAsync<EntityDialogResult, EntityDialogParameter>(nameof(EditEntityDialogViewModel), parameter);

        if(dialogEdit == null) return;

        Logger.Debug("Edit entity dialog result: {@Result}", dialogEdit.Result);

        if(dialogEdit.Result == 0) return;

        if (dialogEdit.Name == null)
        {
            Logger.Error("Name is null and it should not be");
            throw new Exception("Name is null");
        }

        // By id: names are not unique, and resolving the chosen parent by name could pick another entity (S64 §2).
        var parentEntity = dialogEdit.Parent is { DefinitionName: not "---" } chosen
            ? Entities.FirstOrDefault(e => e.Id == chosen.Id)
            : null;

        var properties = new List<EntitiesPropertyDto>();

        foreach (var property in entity.EntitiesProperties)
        {
            properties.Add(new EntitiesPropertyDto()
            {
                Id = property.Id,
                Name = property.Name,
                Type = property.Type,
                Value = property.Type == "name" ? dialogEdit.Name : property.Value
            });
        }

        var updated = new EntityDto()
        {
            Id = entity.Id,
            DefinitionName = entity.DefinitionName,
            Parent = parentEntity?.Id,
            Status = entity.Status,
            EntitiesProperties = properties
        };

        // T356: this DTO is built from the screen's copy; never send it over an agent's later approved write.
        if (GUIClient.ViewModels.Agents.AgentEditGuard.ForSince(GUIClient.Agents.AgentItemKinds.Entity, entity.Id,
                LoadedAt(entity.Id)).ConflictMessage() is { } conflict)
        {
            Toasts.Warning(conflict);
            return;
        }

        // Awaited: the reload below used to race this write and could show the entity as it was before the edit.
        try
        {
            await _entitiesService.SaveEntityAsync(updated);
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Saving entity {Id} failed", entity.Id);
            Toasts.Error(ExplainError(ex));
            return;
        }

        // The selection and every expansion survive the reload; a move under another parent is revealed there.
        _entitiesService.ClearCache();
        await LoadDataAsync();
    }

    /// <summary>S68 (T514): the selected entity's change history, in a read-only dialog.</summary>
    private async Task ExecuteShowHistory()
    {
        if (SelectedNode is not { } node) return;
        var entity = Entities.FirstOrDefault(e => e.Id == node.EntityId);
        if (entity is null) return;

        var parameter = new EntityHistoryDialogParameter
        {
            EntityId = entity.Id,
            EntityName = entity.DisplayName,
            DefinitionName = entity.DefinitionName,
            Definition = _entitiesConfiguration?.Definitions.GetValueOrDefault(entity.DefinitionName),
            Entities = Entities.ToList()
        };

        await _dialogService.ShowDialogAsync<DialogResultBase, EntityHistoryDialogParameter>(
            nameof(EntityHistoryDialogViewModel), parameter);
    }

    private async Task ExecuteDeleteEntity()
    {
        if (SelectedNode == null)
        {
            var msgBox1 = MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Warning"],
                    ContentMessage = Localizer["PleaseSelectAnItemMSG"],
                    Icon = Icon.Warning,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                });

            _ = msgBox1.ShowAsync();
            return;
        }

        if (!await ConfirmationDialog.ConfirmDeleteAsync(SelectedNode.Title,
                Localizer["DeleteEntityCascadeMSG"])) return;

        var entity = Entities.FirstOrDefault(e => e.Id == SelectedNode.EntityId);
        if (entity == null) return;

        // Descendants deepest first, then the entity itself: one audited DELETE each, off the UI thread.
        var order = EntitySubtreeOrder.DeepestFirst(Entities.Select(e => (e.Id, e.Parent)), entity.Id);
        var deleted = new HashSet<int>();
        var failed = false;

        await WithBusyAsync(async () =>
        {
            try
            {
                foreach (var id in order)
                {
                    await _entitiesService.DeleteAsync(id);
                    deleted.Add(id);
                }

                // The deleted entity's parent takes the selection (S64 §1).
                _tree.Select(entity.Parent);
            }
            catch (Exception ex)
            {
                failed = true;
                Logger.Warning(ex, "Deleting entity {Id} failed", entity.Id);
                Toasts.Error(ExplainError(ex));
            }
        });

        _entitiesService.ClearCache();

        if (failed)
        {
            // Some of the subtree may already be gone: the server's list is the truth.
            await LoadDataAsync();
            return;
        }

        // Everything asked for was deleted: drop those rows from the list on screen instead of downloading the map again.
        Entities = new ObservableCollection<Entity>(Entities.Where(e => !deleted.Contains(e.Id)));
        RebuildTree();
    }

    private async Task ExecuteAddEntity()
    {
        // A new entity starts from the selected structure: under the selection, or beside it (S64 §2).
        var selected = SelectedNode is { } node ? Entities.FirstOrDefault(e => e.Id == node.EntityId) : null;
        var defaults = _entitiesConfiguration is { } configuration
            ? EntityCreationDefaults.For(selected, Entities, configuration)
            : EntityCreationDefault.None;

        var parameter = new EntityDialogParameter
        {
            Title = Localizer["CreateEntity"],
            IsNew = true,
            Type = defaults.Type,
            Parent = defaults.ParentId is { } parentDefault ? Entities.FirstOrDefault(e => e.Id == parentDefault) : null,
            Entities = Entities.ToList()
        };

        var result = await _dialogService.ShowDialogAsync<EntityDialogResult, EntityDialogParameter>(
            nameof(EditEntityDialogViewModel), parameter);

        if(result == null) return;

        Logger.Debug("Add entity dialog result: {@Result}", result.Result);
        if(result.Result == 0) return;

        Logger.Debug("Creating new entity named: {@Entity}", result.Name);

        int? parentId = null;
        if(result.Parent != null && result.Parent.DefinitionName != "---") parentId = result.Parent.Id;

        if (result.Type == null)
        {
            Logger.Error("Error creating entity: type is null");
            throw new Exception("Error creating entity: type is null");
        }
        var properties = await _entitiesService.GetMandatoryPropertiesAsync(result.Type);

        var nameIndex = properties.FindIndex(p => p.Type == "name");

        if (result.Name == null)
        {
            Logger.Error("Error creating entity: Name is null");
            throw new Exception("Error creating entity: Name is null");
        }

        properties[nameIndex].Value = result.Name;

        foreach (var property in properties)
        {
            property.Name += result.Name;
            if (property.Type != "Name" && property.Value == "")
            {
                if (result.Parent == null)
                {
                    Logger.Error("Error creating entity: mandatory parent not present");
                    throw new Exception("Error creating entity: mandatory parent not present");
                }
                property.Value = result.Parent!.Id.ToString();
            }
        }

        // Definitions whose mandatory properties reference a parent (the "Parent" sentinel
        // default value) require a parent entity to be selected. Validate here so the user
        // gets clear feedback instead of a server-side 500 ("Parent is required").
        var requiresParent = properties.Any(p => p.Value == "Parent");
        if (requiresParent && parentId == null)
        {
            Logger.Warning("Entity of definition {Type} requires a parent but none was selected", result.Type);

            var msgParent = MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Error"],
                    ContentMessage = Localizer["ParentRequiredMSG"],
                    Icon = Icon.Warning,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                });

            await msgParent.ShowAsync();
            return;
        }

        var entityDto = new EntityDto()
        {
            Id = 0,
            Parent = parentId,
            DefinitionName = result.Type,
            Status = "active",
            EntitiesProperties = properties
        };

        try
        {

            var entity = _entitiesService.CreateEntity(entityDto);
            if (entity == null) throw new Exception("Error creating entity");

            Entities.Add(entity);

            // Selected and revealed under its parent; every other expansion stays as it was.
            SelectAndReveal(entity.Id);

        }catch(Exception ex)
        {
            Logger.Error("Error creating entity: {Message}", ex.Message);

            var msgOk = MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Error"],
                    ContentMessage = Localizer["ErrorCreatingEntityMSG"],
                    Icon = Icon.Error,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                });

            await msgOk.ShowAsync();

        }


    }

    /// <summary>
    /// Selects an entity of <see cref="Entities"/> and makes it visible: its ancestors expanded and, when the filter
    /// hides it, the filter cleared (S64 §4).
    /// </summary>
    private TreeNode? SelectAndReveal(int entityId)
    {
        _tree.Select(entityId);
        RebuildTree();
        if (_tree.Find(entityId) is null && _tree.IsHiddenByFilter(entityId))
        {
            ClearFilterCriteria();
            RebuildTree();
        }

        return _tree.Find(entityId);
    }

    /// <summary>The entity form saved: the node takes the new name in place, keeping the selection and the form.</summary>
    private void c_EntitySaved(object? sender, EntitySavedEventHandlerArgs e)
    {
        if(e.Entity == null) return;

        var index = Entities.ToList().FindIndex(en => en.Id == e.Entity.Id);
        if (index < 0) return;

        Entities[index] = e.Entity;
        _formEntity = e.Entity;

        _rebuildingTree = true;
        try
        {
            _tree.Rename(e.Entity.Id, e.Entity.DisplayName);
            // T497: a person marked as left (or back to active) changes its node's badge without a rebuild.
            _tree.SetHasLeft(e.Entity.Id, EntityTreeItem.From(e.Entity).HasLeft);
        }
        finally
        {
            _rebuildingTree = false;
        }

        // A move among the siblings may have cost the tree view its selection; tell it again.
        this.RaisePropertyChanged(nameof(SelectedNode));
    }

    /// <summary>Shows <paramref name="node"/>'s form, or clears it, and records the node as selected.</summary>
    private void ApplySelection(TreeNode? node)
    {
        if (node != null) ShowEntityForm(node.EntityId);
        else ClearEntityForm();
        this.RaiseAndSetIfChanged(ref _selectedNode, node, nameof(SelectedNode));
        this.RaisePropertyChanged(nameof(CanOpenHistory));
    }

    private void ClearEntityForm()
    {
        _entityPanel?.Children.Clear();
        _formEntity = null;
        IsTrack9DataEntity = false;
        this.RaisePropertyChanged(nameof(ShowTrack9DataCatalogue));
        _ = Track9ThirdParties.LoadEntityAsync(null);
        _ = Track9DataCatalogue.LoadEntityAsync(null);
        _ = EntityDocumentsPanelViewModel.LoadAsync(null, null);
    }

    private void ShowEntityForm(int entityId)
    {
        if (_entityPanel == null) throw new Exception("Entity panel is null");
        if (_entitiesConfiguration == null) throw new Exception("Entities configuration is null");

        var entity = Entities.FirstOrDefault(e => e.Id == entityId);
        if (entity == null) return;

        // The form already shows this copy: a rebuild of the tree or a save must not throw away the user's place in it.
        if (ReferenceEquals(entity, _formEntity) && _entityPanel.Children.Count > 0) return;

        var entityForm = new EntityForm(entity, _entitiesConfiguration, LoadedAt(entityId));
        entityForm.EntitySaved += c_EntitySaved;
        entityForm.ConfigurationChanged += async (_, _) => await ReloadConfigurationAsync();

        _entityPanel.Children.Clear();
        _entityPanel.Children.Add(entityForm);
        _formEntity = entity;

        IsTrack9DataEntity = entity.DefinitionName == "organizationData";
        this.RaisePropertyChanged(nameof(CanReadTrack9ThirdParties));
        this.RaisePropertyChanged(nameof(CanReadTrack9Catalogue));
        this.RaisePropertyChanged(nameof(CanReadTrack9));
        this.RaisePropertyChanged(nameof(ShowTrack9DataCatalogue));
        _ = Track9ThirdParties.LoadEntityAsync(CanReadTrack9ThirdParties ? entity.Id : null);
        _ = Track9DataCatalogue.LoadEntityAsync(CanReadTrack9Catalogue && entity.DefinitionName == "organizationData" ? entity.Id : null);
        _ = ContinuityPanelViewModel.LoadAsync(entity.Id, entity.DefinitionName,
            entity.EntitiesProperties.FirstOrDefault(ep => ep.Type == "name")?.Value ?? "#" + entity.Id);
        _ = EntityDocumentsPanelViewModel.LoadAsync(entity.Id, entity.DefinitionName);
    }

    /// <summary>
    /// Builds the tree from <see cref="Entities"/> with the remembered expansion, filter and sort, then selects the
    /// remembered entity and expands its ancestors (S64 §1). A filtered-out selection is cleared on screen but kept in
    /// the state, so it comes back when the filter lets it through.
    /// </summary>
    private void RebuildTree()
    {
        if (_entitiesConfiguration == null) return;

        var items = Entities.Select(EntityTreeItem.From).ToList();
        _tree.Prune(items, _entitiesConfiguration);

        _rebuildingTree = true;
        try
        {
            Nodes = _tree.Build(items, _entitiesConfiguration);

            var node = _tree.State.SelectedEntityId is { } id ? _tree.Find(id) : null;
            if (node != null) EntityTreePresenter.Reveal(node);
            ApplySelection(node);
        }
        finally
        {
            _rebuildingTree = false;
        }

        RaiseTreeSummary();
    }

    private void RaiseTreeSummary()
    {
        this.RaisePropertyChanged(nameof(IsFilterActive));
        this.RaisePropertyChanged(nameof(StrFilterCount));
        this.RaisePropertyChanged(nameof(StrTypeFilter));
        this.RaisePropertyChanged(nameof(SortIcon));
        this.RaisePropertyChanged(nameof(StrSortTip));
    }

    /// <summary>
    /// Full reload of the entity tree. IX-4 requires visible busy indication for anything this
    /// long; the view binds a ProgressRing to <see cref="ViewModelBase.IsBusy"/>.
    /// </summary>
    private Task LoadDataAsync() => WithBusyAsync(async () =>
    {
        _entitiesConfiguration ??= await _entitiesService.GetEntitiesConfigurationAsync();

        var allEntities = await _entitiesService.GetAllAsync();
        // The list may come from the service's cache. That is safe for the guard: SaveEntityAsync (the agent's write too)
        // replaces the saved entity with the server's copy, so a list read after an agent's write never holds its older copy.
        _listLoadedAt = DateTimeOffset.UtcNow;
        _refreshedAt.Clear();
        Entities = new ObservableCollection<Entity>(allEntities);

        EnsureTypeFilterOptions();
        RebuildTree();
    });

    /// <summary>The type filter's check boxes, in the YAML order, built once the configuration is known.</summary>
    private void EnsureTypeFilterOptions()
    {
        if (_entitiesConfiguration == null || TypeFilterOptions.Count > 0) return;

        foreach (var type in new EntityTypeOrder(_entitiesConfiguration).Types)
            TypeFilterOptions.Add(new EntityTypeFilterOption(type, TypeLabel(type), TypeIcon(type),
                _tree.State.TypeFilter.Contains(type), OnTypeFilterChanged));
    }

    private void OnTypeFilterChanged()
    {
        if (_syncingFilter) return;
        _tree.SetTypeFilter(TypeFilterOptions.Where(o => o.IsSelected).Select(o => o.Key));
        RebuildTree();
    }

    private void ApplyFilterText()
    {
        if (_tree.FilterText == FilterText) return;
        _tree.FilterText = FilterText;
        RebuildTree();
    }

    private void ClearFilter()
    {
        ClearFilterCriteria();
        RebuildTree();
    }

    /// <summary>Resets the three criteria and their controls without a rebuild per control.</summary>
    private void ClearFilterCriteria()
    {
        _tree.ClearFilter();
        _syncingFilter = true;
        try
        {
            FilterText = "";
            ShowInactive = true;
            foreach (var option in TypeFilterOptions) option.Sync(false);
        }
        finally
        {
            _syncingFilter = false;
        }
    }

    private void ToggleSort()
    {
        _tree.SetSortMode(_tree.State.SortMode == EntityTreeSortMode.TypeThenName
            ? EntityTreeSortMode.Name
            : EntityTreeSortMode.TypeThenName);
        RebuildTree();
    }

    /// <summary>The definition's name in the session language, as the create dialog shows it; the key when untranslated.</summary>
    private string TypeLabel(string type)
    {
        if (_typeLabels.TryGetValue(type, out var label)) return label;

        var localized = Localizer[type];
        label = localized.ResourceNotFound || string.IsNullOrEmpty(localized.Value) ? type : localized.Value;
        _typeLabels[type] = label;
        return label;
    }

    private MaterialIconKind TypeIcon(string type) =>
        _entitiesConfiguration?.Definitions.TryGetValue(type, out var definition) == true
            ? definition.GetIcon()
            : MaterialIconKind.Forbid;

    private Task ExecuteShowSearch()
    {
        IsSearchVisible = !IsSearchVisible;

        // The search box focuses itself when it becomes visible (Behaviors/FocusOnVisible).
        if (IsSearchVisible) SearchText = string.Empty;

        return Task.CompletedTask;
    }

    /// <summary>
    /// Live search: highlights the first match as the user types. Reports nothing when there is
    /// no match — a modal "not found" box per keystroke is exactly what live filtering must not do.
    /// The explicit search button still reports it, via <see cref="ExecuteSearch"/>.
    /// </summary>
    private Task ExecuteLiveSearch() => SearchAsync(reportNotFound: false);

    private Task ExecuteSearch() => SearchAsync(reportNotFound: true);

    /// <summary>Jumps to the first visible entity, in tree order, whose name starts with the search text.</summary>
    private async Task SearchAsync(bool reportNotFound)
    {
        if (string.IsNullOrWhiteSpace(SearchText)) return;

        var node = _tree.FindFirstStartingWith(SearchText);

        if(node == null)
        {
            if (!reportNotFound) return;

            var msgBox = MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Warning"],
                    ContentMessage = Localizer["EntityNotFoundMSG"],
                    Icon = Icon.Warning,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                });

            await msgBox.ShowAsync();
            return;
        }

        EntityTreePresenter.Reveal(node);
        SelectedNode = node;
    }

    #endregion

}
