using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ClientServices.Exceptions;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.Tools;
using GUIClient.Tools.Connectors;
using GUIClient.Tools.RiskIndex;
using GUIClient.ViewModels.Dialogs;
using GUIClient.ViewModels.Dialogs.Parameters;
using GUIClient.ViewModels.Dialogs.Results;
using Model.Exceptions;
using Model.Integrations;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.ViewModels.Admin;

/// <summary>
/// Administration → Integrations → Connectors (T30; S2 §2.4, S4 §6). Owned by <see cref="IntegrationsViewModel"/>, so
/// administrators only, who pass the <c>configuration</c> gate of <c>/Connectors</c> and <c>/Tenable</c> alike. The
/// decisions live in <see cref="ConnectorEditor"/> (tested); this wires them up. Secrets are never read, shown or logged.
/// </summary>
public class ConnectorsViewModel : ViewModelBase
{
    #region LANGUAGE

    public string StrConnectors { get; } = Localizer["Connectors"];
    public string StrConnector { get; } = Localizer["Connector"];
    public string StrConnectorsHint { get; } = Localizer["ConnectorsHintMSG"];
    public string StrNoConnectorPlugins { get; } = Localizer["ConnectorNoPluginsMSG"];

    public string StrBuiltinEngineNotice { get; } = Localizer["ConnectorBuiltinEngineMSG"];
    public string StrName { get; } = Localizer["Name"];
    public string StrEnabled { get; } = Localizer["Enabled"];
    public string StrStatus { get; } = Localizer["Status"];
    public string StrLastSync { get; } = Localizer["LastSync"];
    public string StrDescription { get; } = Localizer["Description"];
    public string StrSyncInterval { get; } = Localizer["SyncIntervalHours"];
    public string StrSettings { get; } = Localizer["Settings"];
    public string StrCredentials { get; } = Localizer["ConnectorCredentials"];
    public string StrSecretsWriteOnly { get; } = Localizer["ConnectorSecretsWriteOnlyMSG"];
    public string StrSecretsReentry { get; } = Localizer["ConnectorSecretsReentryMSG"];
    public string StrTestNeedsSave { get; } = Localizer["ConnectorTestNeedsSaveMSG"];
    public string StrConnectionEntity { get; } = Localizer["ConnectionDefaultEntity"];
    public string StrConnectionEntityHint { get; } = Localizer["ConnectionDefaultEntityHintMSG"];
    public string StrNoConnectionEntity { get; } = Localizer["ConnectionNoDefaultEntity"];
    public string StrClearConnectionEntity { get; } = Localizer["ConnectionClearDefaultEntity"];
    public string StrAdd { get; } = Localizer["Add"];
    public string StrReload { get; } = Localizer["Reload"];
    public string StrDelete { get; } = Localizer["Delete"];
    public string StrTestConnection { get; } = Localizer["TestConnection"];
    public string StrSyncNow { get; } = Localizer["SyncNow"];
    public string StrUseVaultSecret { get; } = Localizer["UseVaultSecret"];
    public string StrClearSecret { get; } = Localizer["ConnectorClearSecret"];
    public string StrRevertSecret { get; } = Localizer["ConnectorRevertSecret"];
    public string StrProbeSteps { get; } = Localizer["ConnectorProbeSteps"];
    public string StrPassed { get; } = Localizer["ConnectorStepPassed"];
    public string StrFailed { get; } = Localizer["ConnectorStepFailed"];
    public string StrSyncLog { get; } = Localizer["SyncLog"];
    public string StrSyncProgress { get; } = Localizer["SyncProgress"];

    #endregion

    #region SERVICES

    private IConnectorsService Connectors { get; } = GetService<IConnectorsService>();

    private IIntegrationsService Integrations { get; } = GetService<IIntegrationsService>();

    private IEntitiesService EntitiesService { get; } = GetService<IEntitiesService>();

    private IDialogService Dialogs { get; } = GetService<IDialogService>();

    private static string Text(string key) => Localizer[key];

    #endregion

    #region STATE

    private ObservableCollection<ConnectorKindView> AllKinds { get; } = new();

    /// <summary>The kinds a new connection can be created for: installed, enabled, valid and run by the plugin.</summary>
    public ObservableCollection<ConnectorKindChoice> CreatableKinds { get; } = new();

    public ObservableCollection<ConnectorConnectionRow> ConnectionRows { get; } = new();

    public ObservableCollection<Entity> ConnectionEntities { get; } = new();

    public ObservableCollection<ConnectorProbeStep> ProbeSteps { get; } = new();

    public ObservableCollection<IntegrationSyncLog> SyncLog { get; } = new();

    private bool _hasBuiltinEngineKinds;

    /// <summary>A plugin kind is installed but the built-in engine still serves it, so none can be created here.</summary>
    public bool HasBuiltinEngineKinds
    {
        get => _hasBuiltinEngineKinds;
        private set => this.RaiseAndSetIfChanged(ref _hasBuiltinEngineKinds, value);
    }

    private bool _hasNoKinds;
    public bool HasNoKinds
    {
        get => _hasNoKinds;
        private set => this.RaiseAndSetIfChanged(ref _hasNoKinds, value);
    }

    private bool _vaultAvailable;

    private ConnectorKindChoice? _selectedNewKind;

    /// <summary>The kind the Add button creates, guarded against the null a ComboBox writes back when its items change.</summary>
    public ConnectorKindChoice? SelectedNewKind
    {
        get => _selectedNewKind;
        set
        {
            if (value is null) return;
            this.RaiseAndSetIfChanged(ref _selectedNewKind, value);
        }
    }

    private ConnectorConnectionRow? _selectedConnection;
    public ConnectorConnectionRow? SelectedConnection
    {
        get => _selectedConnection;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedConnection, value);
            if (value is not null)
                OpenEditor(ConnectorEditor.ForExisting(KindOf(value.Connection), value.Connection,
                    CultureInfo.CurrentUICulture, Text));
        }
    }

    private ConnectorEditor? _editor;

    /// <summary>The connection being edited, or null. Replaced whole, never reused across connections.</summary>
    public ConnectorEditor? Editor
    {
        get => _editor;
        private set
        {
            if (_editor is not null) _editor.PropertyChanged -= OnEditorChanged;
            this.RaiseAndSetIfChanged(ref _editor, value);
            if (_editor is not null) _editor.PropertyChanged += OnEditorChanged;
            RaiseEditorState();
            this.RaisePropertyChanged(nameof(SelectedEntityId));
        }
    }

    public bool HasEditor => Editor is not null;

    public bool IsSaveEnabled => Editor?.CanSave ?? false;

    public bool IsTestEnabled => Editor?.CanTest ?? false;

    public bool IsSyncEnabled => Editor?.CanSync ?? false;

    public bool IsDeleteEnabled => Editor?.CanDelete ?? false;

    /// <summary>Shown while Test is unavailable because the edit is not saved yet.</summary>
    public bool ShowTestNeedsSave => Editor is { IsNew: false, IsDirty: true };

    public bool ShowSecretsReentry => Editor?.RequiresSecretReentry ?? false;

    /// <summary>The entity ComboBox's selection; a null write (control reset) is ignored, clearing is a button.</summary>
    public int? SelectedEntityId
    {
        get => Editor?.EntityId;
        set
        {
            if (value is null || Editor is null) return;
            Editor.EntityId = value;
            this.RaisePropertyChanged();
        }
    }

    private IntegrationSyncLog? _selectedSyncLog;
    public IntegrationSyncLog? SelectedSyncLog
    {
        get => _selectedSyncLog;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedSyncLog, value);
            this.RaisePropertyChanged(nameof(SelectedSyncLogProgress));
        }
    }

    public string SelectedSyncLogProgress =>
        SelectedSyncLog == null
            ? Localizer["SyncProgressEmptyMSG"]
            : string.IsNullOrWhiteSpace(SelectedSyncLog.ProgressLog)
                ? Localizer["SyncProgressNoneMSG"]
                : SelectedSyncLog.ProgressLog!;

    #endregion

    #region COMMANDS

    public ReactiveCommand<RxVoid, RxVoid> BtReloadClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtNewConnectionClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtSaveConnectionClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtDeleteConnectionClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtTestConnectionClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtSyncConnectionClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtClearEntityClicked { get; }

    /// <summary>Opens the vault picker for the secret field whose key is the parameter.</summary>
    public ReactiveCommand<string, RxVoid> BtPickVaultSecretClicked { get; }

    public ReactiveCommand<string, RxVoid> BtClearSecretClicked { get; }

    public ReactiveCommand<string, RxVoid> BtRevertSecretClicked { get; }

    #endregion

    public ConnectorsViewModel()
    {
        BtReloadClicked = ReactiveCommand.CreateFromTask(InitializeAsync);
        BtNewConnectionClicked = ReactiveCommand.Create(NewConnection);
        BtSaveConnectionClicked = ReactiveCommand.CreateFromTask(SaveAsync);
        BtDeleteConnectionClicked = ReactiveCommand.CreateFromTask(DeleteAsync);
        BtTestConnectionClicked = ReactiveCommand.CreateFromTask(TestAsync);
        BtSyncConnectionClicked = ReactiveCommand.CreateFromTask(SyncAsync);
        BtClearEntityClicked = ReactiveCommand.Create(ClearEntity);
        BtPickVaultSecretClicked = ReactiveCommand.CreateFromTask<string>(PickVaultSecretAsync);
        BtClearSecretClicked = ReactiveCommand.Create<string>(key => Editor?.Secret(key)?.MarkClear());
        BtRevertSecretClicked = ReactiveCommand.Create<string>(key => Editor?.Secret(key)?.Revert());
    }

    /// <summary>Loads the kinds, the connections, the entities, the log and whether a vault is usable.</summary>
    public async Task InitializeAsync()
    {
        await WithBusyAsync(async () =>
        {
            await LoadVaultAvailabilityAsync();
            await LoadAsync();
            await LoadEntitiesAsync();
            await LoadSyncLogAsync();
        });
    }

    private async Task LoadAsync(int? select = null)
    {
        try
        {
            var kinds = await Connectors.GetKindsAsync();
            var previous = _selectedNewKind?.Kind.PluginName;
            AllKinds.Clear();
            foreach (var kind in kinds) AllKinds.Add(kind);
            CreatableKinds.Clear();
            foreach (var choice in ConnectorKindChoice.Creatable(kinds)) CreatableKinds.Add(choice);

            HasNoKinds = AllKinds.Count == 0;
            HasBuiltinEngineKinds = CreatableKinds.Count == 0 && ConnectorKindChoice.HasKindsServedByBuiltinEngine(kinds);
            _selectedNewKind = CreatableKinds.FirstOrDefault(c => c.Kind.PluginName == previous) ?? CreatableKinds.FirstOrDefault();
            this.RaisePropertyChanged(nameof(SelectedNewKind));

            var connections = await Connectors.GetConnectionsAsync();
            ConnectionRows.Clear();
            foreach (var row in ConnectorConnectionRow.Build(connections, kinds)) ConnectionRows.Add(row);

            var keep = select ?? (Editor is { IsNew: false } current ? current.Connection!.Id : null);
            var match = keep is null ? null : ConnectionRows.FirstOrDefault(r => r.Id == keep);
            if (match is not null) SelectedConnection = match;
            else if (Editor is { IsNew: false }) Editor = null;
        }
        catch (Exception ex)
        {
            Logger.Error("Could not load the connector connections: {Message}", ex.Message);
            Toasts.Error(ex.Message);
        }
    }

    private async Task LoadEntitiesAsync()
    {
        try
        {
            var entities = await EntitiesService.GetAllAsync();
            ConnectionEntities.Clear();
            foreach (var entity in ConnectionEntityChoices.Filter(entities)) ConnectionEntities.Add(entity);
            this.RaisePropertyChanged(nameof(SelectedEntityId));
        }
        catch (Exception ex)
        {
            Logger.Error("Could not load the entities for the connector connections: {Message}", ex.Message);
        }
    }

    private async Task LoadVaultAvailabilityAsync()
    {
        try
        {
            _vaultAvailable = await Integrations.IsSecretVaultAvailableAsync();
        }
        catch (Exception ex)
        {
            Logger.Error("Could not ask whether a secret vault is available: {Message}", ex.Message);
            _vaultAvailable = false;
        }

        Editor?.SetVaultAvailable(_vaultAvailable);
    }

    private async Task LoadSyncLogAsync()
    {
        try
        {
            var log = await Connectors.GetSyncLogAsync();
            SyncLog.Clear();
            foreach (var row in log.OrderByDescending(l => l.StartedAt).ThenByDescending(l => l.Id)) SyncLog.Add(row);
        }
        catch (Exception ex)
        {
            Logger.Error("Could not load the connector sync log: {Message}", ex.Message);
        }
    }

    private ConnectorKindView? KindOf(ConnectorConnectionView connection) =>
        AllKinds.FirstOrDefault(k => string.Equals(k.Kind, connection.Kind, StringComparison.Ordinal) &&
                                     string.Equals(k.PluginName, connection.PluginName, StringComparison.Ordinal));

    private void OpenEditor(ConnectorEditor editor)
    {
        editor.SetVaultAvailable(_vaultAvailable);
        Editor = editor;
        ProbeSteps.Clear();
    }

    private void NewConnection()
    {
        var kind = (SelectedNewKind ?? CreatableKinds.FirstOrDefault())?.Kind;
        if (kind is null) return;

        _selectedConnection = null;
        this.RaisePropertyChanged(nameof(SelectedConnection));
        OpenEditor(ConnectorEditor.ForNew(kind, CultureInfo.CurrentUICulture, Text));
    }

    private void ClearEntity()
    {
        if (Editor is null) return;
        Editor.EntityId = null;
        this.RaisePropertyChanged(nameof(SelectedEntityId));
    }

    private async Task SaveAsync()
    {
        var editor = Editor;
        if (editor is null) return;
        if (!editor.Validate())
        {
            Toasts.Error(editor.Errors ?? Localizer["ConnectorSaveBlockedMSG"]);
            return;
        }

        await WithBusyAsync(async () =>
        {
            try
            {
                var request = editor.BuildUpsert();
                var saved = editor.IsNew
                    ? await Connectors.CreateConnectionAsync(request)
                    : await Connectors.UpdateConnectionAsync(editor.Connection!.Id, request);

                Toasts.Success(Localizer["IntegrationSavedMSG"]);
                Editor = null;
                await LoadAsync(saved.Id);
            }
            catch (Exception ex)
            {
                Refused("save the connector connection", ex);
            }
        });
    }

    private async Task DeleteAsync()
    {
        if (Editor is not { IsNew: false } editor) return;
        var connection = editor.Connection!;
        if (!await ConfirmationDialog.ConfirmDeleteAsync(connection.Name, Localizer["ConnectorDeleteConsequenceMSG"])) return;

        await WithBusyAsync(async () =>
        {
            try
            {
                await Connectors.DeleteConnectionAsync(connection.Id);
                Toasts.Success(Localizer["IntegrationDeletedMSG"]);
                Editor = null;
                await LoadAsync();
            }
            catch (Exception ex)
            {
                Refused("delete the connector connection", ex);
            }
        });
    }

    private async Task TestAsync()
    {
        if (Editor is not { CanTest: true } editor) return;

        await WithBusyAsync(async () =>
        {
            try
            {
                var result = await Connectors.TestConnectionAsync(editor.Connection!.Id);
                ProbeSteps.Clear();
                foreach (var step in ConnectorText.Steps(result, Text)) ProbeSteps.Add(step);

                if (result.Success) Toasts.Success(Localizer["ConnectorTestPassedMSG"]);
                else Toasts.Error(Localizer["ConnectorTestFailedMSG"]);
            }
            catch (Exception ex)
            {
                Refused("test the connector connection", ex);
            }
        });
    }

    private async Task SyncAsync()
    {
        if (Editor is not { CanSync: true } editor) return;

        await WithBusyAsync(async () =>
        {
            try
            {
                var queued = await Connectors.QueueSyncAsync(editor.Connection!.Id);
                Toasts.Info(string.Format(Localizer["ConnectorSyncQueuedMSG"], queued.LogId));
                await LoadSyncLogAsync();
                SelectedSyncLog = SyncLog.FirstOrDefault(l => l.Id == queued.LogId);
            }
            catch (Exception ex)
            {
                Refused("queue a connector sync", ex);
            }
        });
    }

    /// <summary>The screen's own sentence for a code it words itself, else the server's; logs the message, never a body.</summary>
    private void Refused(string operation, Exception ex)
    {
        var key = ex is InvalidHttpRequestException refusal ? ConnectorText.RefusalKey(refusal.ErrorCode) : null;
        Logger.Error("Could not {Operation}: {Message}", operation, ex.Message);

        var text = key is null ? ex.Message : Text(key);
        if (ex is ConnectorRefusedException { Field: { } field } && Editor?.Secret(field) is { } secret)
            text = secret.Label + ": " + text;
        Toasts.Error(text);
    }

    /// <summary>Opens the picker; nothing is saved until Save, so picking never commits other unsaved edits.</summary>
    private async Task PickVaultSecretAsync(string fieldKey)
    {
        if (Editor?.Secret(fieldKey) is not { } field) return;

        var parameter = new SecretVaultPickerParameter
        {
            FieldName = Editor.KindCaption + " — " + field.Label,
            CurrentReference = field.PendingReference ?? field.StoredReference
        };

        var result = await Dialogs.ShowDialogAsync<SecretVaultPickerResult, SecretVaultPickerParameter>(
            nameof(SecretVaultPickerViewModel), parameter);

        if (result is not { Action: ResultActions.Ok } || string.IsNullOrWhiteSpace(result.Reference)) return;

        try
        {
            field.Bind(result.Reference, result.DisplayName);
        }
        catch (ArgumentException)
        {
            Toasts.Error(Localizer["ConnectorSecretVaultUnreadable"]);
        }
    }

    private void OnEditorChanged(object? sender, PropertyChangedEventArgs e) => RaiseEditorState();

    private void RaiseEditorState()
    {
        foreach (var name in (string[])
                 [
                     nameof(HasEditor), nameof(IsSaveEnabled), nameof(IsTestEnabled), nameof(IsSyncEnabled),
                     nameof(IsDeleteEnabled), nameof(ShowTestNeedsSave), nameof(ShowSecretsReentry)
                 ])
            this.RaisePropertyChanged(name);
    }
}
