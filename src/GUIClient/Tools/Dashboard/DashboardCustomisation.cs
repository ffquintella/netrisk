using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Models.Dashboard;
using GUIClient.Tools.RiskIndex;
using Model.Authentication;
using Model.DecisionCycle;
using Model.Layouts;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.Tools.Dashboard;

/// <summary>Whether the layout can be customised, and if not, why (S61 §8.3).</summary>
public enum DashboardCustomiseAvailability
{
    /// <summary>The user's layout is being read.</summary>
    Pending = 0,

    Available = 1,

    /// <summary>The server has no <c>/DashboardLayouts</c> (404): the default is shown and [Customise] is disabled.</summary>
    ServerUnsupported = 2,

    /// <summary>The user's layout could not be read (no answer, a 5xx): the default is shown until "try again".</summary>
    LoadFailed = 3
}

/// <summary>Where keyboard focus should go after a change (S61 §9.2): a panel, the edit toolbar or the [Customise] button.</summary>
public enum DashboardFocusTarget
{
    Panel = 1,
    Toolbar = 2,
    Customise = 3
}

public sealed record DashboardFocusRequest(DashboardFocusTarget Target, string? PanelId = null);

/// <summary>
/// What the dashboard shows after reading the user's layout (S61 §6.5, §6.6, §8.3): the saved layout when the client can
/// read it; otherwise the default, with a notice when a saved one exists but cannot be read or could not be loaded. An
/// entry of a type this version does not know does not drop the layout: it shows as unavailable and is saved back.
/// </summary>
public sealed record DashboardLayoutResolution(
    DashboardLayout Layout,
    DashboardCustomiseAvailability Availability,
    int? Revision,
    bool HasOwnLayout,
    string? NoticeKey)
{
    /// <param name="lookup">What <c>GET /DashboardLayouts/main</c> answered; null when it failed.</param>
    /// <param name="defaultLayout">The default the user sees (§6.5), already filtered to what this version renders.</param>
    public static DashboardLayoutResolution Resolve(DashboardLayoutLookup? lookup, DashboardLayout defaultLayout)
    {
        ArgumentNullException.ThrowIfNull(defaultLayout);
        if (lookup is null)
            return new(defaultLayout, DashboardCustomiseAvailability.LoadFailed, null, false, DashboardCustomiseTexts.LoadFailed);

        switch (lookup.Availability)
        {
            case DashboardLayoutAvailability.ServerUnsupported:
                return new(defaultLayout, DashboardCustomiseAvailability.ServerUnsupported, null, false, null);
            case DashboardLayoutAvailability.Saved when lookup.Layout is { } dto:
                DashboardLayout? saved;
                try
                {
                    saved = DashboardLayoutConversion.FromDto(dto);
                }
                catch (ArgumentException)
                {
                    saved = null;
                }

                // A layout the server's own rules would refuse (another schema, a broken entry) is not guessed at: the
                // default is shown, and a save or [Restore default] replaces the stored one by its revision.
                return saved is not null && DashboardLayoutRules.ShapeViolations(saved).Count == 0
                    ? new(saved, DashboardCustomiseAvailability.Available, dto.Revision, true, null)
                    : new(defaultLayout, DashboardCustomiseAvailability.Available, dto.Revision, true,
                        DashboardCustomiseTexts.SavedLayoutUnreadable);
            default:
                return new(defaultLayout, DashboardCustomiseAvailability.Available, null, false, null);
        }
    }
}

/// <summary>What the customise mode needs from its surroundings.</summary>
public sealed class DashboardCustomisationOptions
{
    public required IDashboardLayoutsService Layouts { get; init; }

    public required TextLookup Text { get; init; }

    public CultureInfo Culture { get; init; } = CultureInfo.CurrentCulture;

    /// <summary>Whether this version has a view for a panel type (the registry, §9.1).</summary>
    public required Func<string, bool> CanRender { get; init; }

    /// <summary>
    /// The default a user without a layout of their own sees, given the organisation default (null when none is set, T460);
    /// <see cref="DashboardHostLayout.DefaultFor"/> when null.
    /// </summary>
    public Func<AuthenticatedUserInfo?, DashboardLayout?, DashboardLayout>? DefaultLayout { get; init; }

    /// <summary>
    /// The user's Vision One connection with a reading (S61 §6.5; T459): the factory default's <c>vendor.v1cri</c> and a
    /// new entry of that type start on it. Asked only for a user who reads the index, at sign-in beside the layout; null,
    /// a failure or an id the setting does not accept leaves the panel out of the default and a new one on "choose".
    /// </summary>
    public Func<AuthenticatedUserInfo?, CancellationToken, Task<string?>>? VisionOneConnection { get; init; }

    /// <summary>A Yes/No confirmation (IX-4): title and message in, whether the user chose Yes out.</summary>
    public required Func<string, string, Task<bool>> Confirm { get; init; }

    /// <summary>Records an unexpected failure (what failed, the exception); the screen says what it means either way.</summary>
    public Action<string, Exception>? ReportFailure { get; init; }
}

/// <summary>
/// The main dashboard's customise mode (S61 §6.2, §8.3), persisted per user through <c>/DashboardLayouts</c> (T452): it
/// reads the layout at sign-in, edits it in a <see cref="DashboardLayoutEditSession"/> the host shows as it changes, and
/// saves, cancels or restores the default, by button and by key (criterion 12). Refusals degrade, never throw: 404
/// disables [Customise], 409 offers reload or overwrite, 403 (the third line, T452) says the role cannot save.
/// </summary>
public sealed class DashboardCustomisation : ReactiveObject, IDashboardPanelEditActions, IDashboardPanelDragTarget, IDisposable
{
    private readonly DashboardHost _host;
    private readonly DashboardCustomisationOptions _options;
    private DashboardLayoutEditSession? _session;
    private AuthenticatedUserInfo? _user;
    private int _generation;
    private IReadOnlyList<DashboardPickerGroup> _pickerGroups = [];
    private DashboardCustomiseAvailability _availability;
    private int? _revision;
    private bool _hasOwnLayout;
    private bool _isEditing;
    private bool _isSaving;
    private bool _isStale;
    private bool _roleCannotSave;
    private bool _isPickerOpen;
    private string? _noticeKey;
    private string? _editMessage;
    private string? _visionOneConnection;
    private bool _disposed;

    // T460: the organisation default — the layout itself when this version can show it, the revision a write names,
    // whether the server has the route, and the last outcome of setting or removing it.
    private DashboardLayout? _organisationDefault;
    private int? _organisationDefaultRevision;
    private bool _organisationDefaultSupported = true;
    private bool _organisationDefaultForbidden;
    private bool _organisationDefaultChangedInEdit;
    private string? _organisationDefaultMessage;

    public DashboardCustomisation(DashboardHost host, DashboardCustomisationOptions options)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _host.AttachEditor(this);
        _host.PropertyChanged += OnHostPropertyChanged;

        StrCustomise = Lookup(DashboardCustomiseTexts.Customise);
        StrAddPanel = Lookup(DashboardCustomiseTexts.AddPanel);
        StrUndo = Lookup(DashboardCustomiseTexts.Undo);
        StrSave = Lookup(DashboardCustomiseTexts.Save);
        StrCancel = Lookup(DashboardCustomiseTexts.Cancel);
        StrRestoreDefault = Lookup(DashboardCustomiseTexts.RestoreDefault);
        StrOverwrite = Lookup(DashboardCustomiseTexts.Overwrite);
        StrReload = Lookup(DashboardCustomiseTexts.Reload);
        StrRetry = Lookup(DashboardCustomiseTexts.Retry);
        StrKeyboardHint = Lookup(DashboardCustomiseTexts.KeyboardHint);
        StrStale = Lookup(DashboardCustomiseTexts.Stale);
        StrRoleCannotSave = Lookup(DashboardCustomiseTexts.RoleCannotSave);
        StrPickerTitle = Lookup(DashboardCustomiseTexts.PickerTitle);
        StrClose = Lookup(DashboardCustomiseTexts.Close);
        StrSetOrganisationDefault = Lookup(DashboardCustomiseTexts.SetOrganisationDefault);
        StrRemoveOrganisationDefault = Lookup(DashboardCustomiseTexts.RemoveOrganisationDefault);

        BtCustomiseClicked = ReactiveCommand.CreateFromTask(BeginEditAsync);
        BtAddPanelClicked = ReactiveCommand.Create(TogglePicker);
        BtClosePickerClicked = ReactiveCommand.Create(ClosePicker);
        BtUndoClicked = ReactiveCommand.Create(Undo);
        BtSaveClicked = ReactiveCommand.CreateFromTask(SaveAsync);
        BtCancelClicked = ReactiveCommand.CreateFromTask(CancelAsync);
        BtRestoreDefaultClicked = ReactiveCommand.CreateFromTask(RestoreDefaultAsync);
        BtOverwriteClicked = ReactiveCommand.CreateFromTask(OverwriteAsync);
        BtReloadClicked = ReactiveCommand.CreateFromTask(ReloadAsync);
        BtRetryLoadClicked = ReactiveCommand.CreateFromTask(RetryLoadAsync);
        BtSetOrganisationDefaultClicked = ReactiveCommand.CreateFromTask(SetOrganisationDefaultAsync);
        BtRemoveOrganisationDefaultClicked = ReactiveCommand.CreateFromTask(RemoveOrganisationDefaultAsync);
        Drag = new DashboardPanelDrag(this);
    }

    /// <summary>Where focus should go: the view moves it once the panels are laid out.</summary>
    public event EventHandler<DashboardFocusRequest>? FocusRequested;

    // --- Words ------------------------------------------------------------------------------------------------------

    public string StrCustomise { get; }
    public string StrAddPanel { get; }
    public string StrUndo { get; }
    public string StrSave { get; }
    public string StrCancel { get; }
    public string StrRestoreDefault { get; }
    public string StrOverwrite { get; }
    public string StrReload { get; }
    public string StrRetry { get; }
    public string StrKeyboardHint { get; }
    public string StrStale { get; }
    public string StrRoleCannotSave { get; }
    public string StrPickerTitle { get; }
    public string StrClose { get; }
    public string StrSetOrganisationDefault { get; }
    public string StrRemoveOrganisationDefault { get; }

    // --- State ------------------------------------------------------------------------------------------------------

    public DashboardCustomiseAvailability Availability
    {
        get => _availability;
        private set
        {
            if (_availability == value) return;
            _availability = value;
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(ShowsRetryLoad));
            this.RaisePropertyChanged(nameof(ShowsNoPanels));
            RaiseEditState();
        }
    }

    /// <summary>The revision a save names (§8.1); null when the user has no layout of their own.</summary>
    public int? Revision => _revision;

    /// <summary>The user saved a layout (T460: the organisation default applies only to users without one).</summary>
    public bool HasOwnLayout => _hasOwnLayout;

    /// <summary>T460: an organisation default is set (§6.5), so a user without a layout of their own sees it.</summary>
    public bool HasOrganisationDefault => _organisationDefaultRevision is not null;

    /// <summary>The organisation default as stored, before it is filtered for a user; null when none or unreadable.</summary>
    public DashboardLayout? OrganisationDefault => _organisationDefault;

    /// <summary>The revision of the organisation default a write names (§8.1); null when none is set.</summary>
    public int? OrganisationDefaultRevision => _organisationDefaultRevision;

    /// <summary>The outcome of the last set or remove of the organisation default; null when there is nothing to say.</summary>
    public string? OrganisationDefaultMessage
    {
        get => _organisationDefaultMessage;
        private set
        {
            if (_organisationDefaultMessage == value) return;
            _organisationDefaultMessage = value;
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(HasOrganisationDefaultMessage));
        }
    }

    public bool HasOrganisationDefaultMessage => _organisationDefaultMessage is not null;

    public bool IsEditing => _isEditing;

    /// <summary>A save, a reset or a reload is under way: the edit commands wait for it.</summary>
    public bool IsSaving
    {
        get => _isSaving;
        private set
        {
            if (_isSaving == value) return;
            _isSaving = value;
            if (value) Drag.Cancel();
            this.RaisePropertyChanged();
            RaiseEditState();
        }
    }

    /// <summary>The edited layout differs from the one the mode opened with.</summary>
    public bool IsDirty => _session?.IsDirty ?? false;

    /// <summary>The last save was refused as stale (409): the edit toolbar offers reload or overwrite (§8.1).</summary>
    public bool IsStale
    {
        get => _isStale;
        private set
        {
            if (_isStale == value) return;
            _isStale = value;
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(IsStaleActionEnabled));
        }
    }

    /// <summary>
    /// The server will not let this user write a layout (T452: the third line gets 403 on PUT and DELETE until the
    /// product owner decides). Known from the third line's marker, or learned from a 403.
    /// </summary>
    public bool RoleCannotSave
    {
        get => _roleCannotSave;
        private set
        {
            if (_roleCannotSave == value) return;
            _roleCannotSave = value;
            this.RaisePropertyChanged();
            RaiseEditState();
        }
    }

    /// <summary>The header's notice about the layout shown (could not be read, could not be loaded); null when none.</summary>
    public string? NoticeText => _noticeKey is null ? null : Lookup(_noticeKey);

    public bool HasNotice => _noticeKey is not null;

    /// <summary>The layout could not be loaded: the notice offers "try again".</summary>
    public bool ShowsRetryLoad => _availability == DashboardCustomiseAvailability.LoadFailed;

    /// <summary>The last refusal or failure of the mode; null when the last operation went through.</summary>
    public string? EditMessage
    {
        get => _editMessage;
        private set
        {
            if (_editMessage == value) return;
            _editMessage = value;
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(HasEditMessage));
        }
    }

    public bool HasEditMessage => _editMessage is not null;

    /// <summary>§6.5: the layout read has no panel left (not while the user's layout is still being read).</summary>
    public bool ShowsNoPanels => _host.IsEmpty && _availability != DashboardCustomiseAvailability.Pending;

    public bool IsPickerOpen
    {
        get => _isPickerOpen;
        private set => this.RaiseAndSetIfChanged(ref _isPickerOpen, value);
    }

    /// <summary>The [Add panel] catalogue, rebuilt each time it opens and after every change while it is open.</summary>
    public IReadOnlyList<DashboardPickerGroup> PickerGroups
    {
        get => _pickerGroups;
        private set => this.RaiseAndSetIfChanged(ref _pickerGroups, value);
    }

    // --- What the buttons may do (ui-standard §4: IsEnabled bound, the reason in the tooltip) --------------------

    public bool IsCustomiseVisible => !_isEditing;

    public bool IsCustomiseEnabled => _availability == DashboardCustomiseAvailability.Available && !_isEditing;

    public string? CustomiseToolTip => _availability switch
    {
        DashboardCustomiseAvailability.ServerUnsupported => Lookup(DashboardCustomiseTexts.ServerUnsupported),
        DashboardCustomiseAvailability.LoadFailed => Lookup(DashboardCustomiseTexts.LoadFailed),
        DashboardCustomiseAvailability.Available => Lookup(DashboardCustomiseTexts.CustomiseHint),
        _ => null
    };

    public bool IsAddPanelEnabled => _isEditing && !_isSaving;

    public bool IsUndoEnabled => _isEditing && !_isSaving && (_session?.CanUndo ?? false);

    public bool IsCancelEnabled => _isEditing && !_isSaving;

    public bool IsSaveEnabled => _isEditing && !_isSaving && !_roleCannotSave && IsDirty;

    public string? SaveToolTip =>
        _roleCannotSave ? StrRoleCannotSave : !IsDirty ? Lookup(DashboardCustomiseTexts.NothingToSave) : null;

    public bool IsRestoreDefaultEnabled => _isEditing && !_isSaving && !_roleCannotSave && (_hasOwnLayout || IsDirty);

    public string? RestoreDefaultToolTip =>
        _roleCannotSave ? StrRoleCannotSave
        : !(_hasOwnLayout || IsDirty) ? Lookup(DashboardCustomiseTexts.AlreadyDefault)
        : null;

    public bool IsStaleActionEnabled => _isStale && !_isSaving;

    /// <summary>
    /// T460 (§6.2): [Set as organisation default] and [Remove organisation default] are shown in the mode to holders of
    /// <c>configuration</c>, against a server that has the route, until a 403 says otherwise.
    /// </summary>
    public bool IsOrganisationDefaultVisible =>
        _isEditing && _organisationDefaultSupported && !_organisationDefaultForbidden && !_roleCannotSave &&
        DashboardOrganisationDefault.CanManage(_user);

    public bool IsSetOrganisationDefaultEnabled => IsOrganisationDefaultVisible && !_isSaving;

    public string SetOrganisationDefaultToolTip => Lookup(DashboardCustomiseTexts.SetOrganisationDefaultHint);

    public bool IsRemoveOrganisationDefaultEnabled => IsOrganisationDefaultVisible && !_isSaving && HasOrganisationDefault;

    public string? RemoveOrganisationDefaultToolTip =>
        HasOrganisationDefault ? null : Lookup(DashboardCustomiseTexts.NoOrganisationDefault);

    /// <summary>T456: reordering by dragging a panel's title band — the same move the edit bar and Alt+←/→ make.</summary>
    public DashboardPanelDrag Drag { get; }

    bool IDashboardPanelDragTarget.CanDrag => CanEdit;

    // --- Commands ---------------------------------------------------------------------------------------------------

    public ReactiveCommand<RxVoid, RxVoid> BtCustomiseClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtAddPanelClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtClosePickerClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtUndoClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtSaveClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtCancelClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtRestoreDefaultClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtOverwriteClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtReloadClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtRetryLoadClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtSetOrganisationDefaultClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtRemoveOrganisationDefaultClicked { get; }

    // --- Session ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// A sign-in: the previous session's panels, cached reads and edit go, and the user's layout is read. The host shows
    /// nothing meanwhile (another user's panels never linger), then that layout, or the default (§6.5).
    /// </summary>
    public async Task StartAsync(AuthenticatedUserInfo? user)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var generation = ++_generation;
        _session = null;
        _user = user;
        _revision = null;
        _hasOwnLayout = false;
        _organisationDefault = null;
        _organisationDefaultRevision = null;
        _organisationDefaultSupported = true;
        _organisationDefaultForbidden = false;
        _organisationDefaultChangedInEdit = false;
        OrganisationDefaultMessage = null;
        SetNotice(null);
        IsSaving = false;
        IsStale = false;
        IsPickerOpen = false;
        EditMessage = null;
        RoleCannotSave = IsThirdLine(user);
        SetEditing(false);
        Availability = DashboardCustomiseAvailability.Pending;
        _visionOneConnection = null;
        _host.Start(user, DashboardLayout.Empty);

        // The user's own layout and the organisation default (T460) are read together: the default is what a user
        // without a layout sees, what [Restore default] returns to, and what an administrator replaces by its revision.
        // The Vision One connection (T459) is read beside them, not after: the default needs it only when the user has no
        // layout of their own.
        var visionOne = VisionOneConnectionAsync(user, generation);
        var own = ReadOwnLayoutAsync();
        var organisation = ReadOrganisationDefaultAsync();
        var lookup = await own;
        var organisationLookup = await organisation;

        var connection = await visionOne;
        if (generation != _generation || _disposed) return;
        _visionOneConnection = connection;
        AdoptOrganisationDefault(organisationLookup);
        var resolution = DashboardLayoutResolution.Resolve(lookup, DefaultLayout());
        _host.Show(resolution.Layout);
        Adopt(resolution);
    }

    /// <summary>[Customise]: an edit session over the layout shown. Panels stop reloading until it ends (§6.2).</summary>
    public async Task BeginEditAsync()
    {
        if (!IsCustomiseEnabled || _disposed) return;
        _session = new DashboardLayoutEditSession(_host.Layout, _user);
        _organisationDefaultChangedInEdit = false;
        OrganisationDefaultMessage = null;
        IsStale = false;
        IsPickerOpen = false;
        EditMessage = null;
        SetEditing(true);
        RequestFocus(_session.Current.Count > 0
            ? new DashboardFocusRequest(DashboardFocusTarget.Panel, _session.Current.Panels[0].Id)
            : new DashboardFocusRequest(DashboardFocusTarget.Toolbar));
        await _host.SetEditingAsync(true);
    }

    // --- Edits ------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Adds a panel of <paramref name="type"/> at its default size at the end, with the user's default node and, for a
    /// per-connection type, the user's Vision One connection when no entry of the type shows it yet (T459).
    /// </summary>
    public void AddPanel(string type)
    {
        if (!CanEdit) return;
        var descriptor = DashboardPanelCatalog.Find(type);
        var settings = descriptor is null
            ? null
            : DashboardPanelSettings.Initial(descriptor, DashboardHostLayout.Context(_user).DefaultNode,
                InitialConnection(descriptor, _session!.Current));
        IsPickerOpen = false; // before the change, so the item whose command runs this is not rebuilt under it
        Apply(_session!.Add(type, settings), descriptor);
    }

    public void MoveBy(string panelId, int delta)
    {
        if (CanEdit) Apply(_session!.MoveBy(panelId, delta), DescriptorOf(panelId));
    }

    /// <summary>Moves the panel so that it ends at <paramref name="index"/>.</summary>
    public void MoveTo(string panelId, int index)
    {
        if (CanEdit) Apply(_session!.MoveTo(panelId, index), DescriptorOf(panelId));
    }

    /// <summary>Moves the panel to an insertion mark (0 to count): what drag and drop (T456) does.</summary>
    public void MoveToInsertionPoint(string panelId, int insertionIndex)
    {
        if (CanEdit) Apply(_session!.MoveToInsertionPoint(panelId, insertionIndex), DescriptorOf(panelId));
    }

    public void Resize(string panelId, DashboardPanelSize size)
    {
        if (CanEdit) Apply(_session!.Resize(panelId, size), DescriptorOf(panelId));
    }

    /// <summary>Steps through the sizes the type admits; positive is larger.</summary>
    public void StepSize(string panelId, int steps)
    {
        if (CanEdit) Apply(_session!.StepSize(panelId, steps), DescriptorOf(panelId));
    }

    public void Remove(string panelId)
    {
        if (CanEdit) Apply(_session!.Remove(panelId), DescriptorOf(panelId));
    }

    public void Configure(string panelId, string key, string? value)
    {
        if (CanEdit) Apply(_session!.Configure(panelId, key, value), DescriptorOf(panelId));
    }

    public void Undo()
    {
        if (CanEdit) Apply(_session!.Undo(), null);
    }

    /// <summary>
    /// A key pressed in the mode (criterion 12): Alt+←/→ moves the focused panel, Alt+↑/↓ resizes it, Delete removes it
    /// and the command key + Z undoes. Returns whether the key was the mode's; Tab and plain arrows still move focus.
    /// </summary>
    public bool HandleKey(DashboardEditKey key, bool alt, bool command, bool shift, string? focusedPanelId)
    {
        if (_session is null || !_isEditing) return false;
        var operation = DashboardEditKeys.Command(key, alt, command, shift);
        if (operation == DashboardEditCommand.None) return false;
        if (operation != DashboardEditCommand.Undo && focusedPanelId is null) return false;
        if (_isSaving) return true;
        Apply(_session.Execute(operation, focusedPanelId), DescriptorOf(focusedPanelId));
        return true;
    }

    public void TogglePicker()
    {
        if (!IsAddPanelEnabled) return;
        if (IsPickerOpen)
        {
            ClosePicker();
            return;
        }

        RebuildPicker();
        IsPickerOpen = true;
    }

    public void ClosePicker()
    {
        if (!IsPickerOpen) return;
        IsPickerOpen = false;
        RequestFocus(new DashboardFocusRequest(DashboardFocusTarget.Toolbar));
    }

    // --- Persistence ------------------------------------------------------------------------------------------------

    /// <summary>[Save]: writes the edited layout with the revision last read and ends the mode with what the server stored.</summary>
    public Task SaveAsync() => SaveWithRevisionAsync(_revision);

    /// <summary>After a stale save: writes over the other session's layout, naming its current revision.</summary>
    public async Task OverwriteAsync()
    {
        if (_session is null || !IsStaleActionEnabled) return;
        var generation = _generation;
        IsSaving = true;
        int? revision;
        try
        {
            var lookup = await _options.Layouts.GetAsync();
            if (generation != _generation) return;
            revision = lookup.Layout?.Revision;
        }
        catch (Exception ex)
        {
            if (generation != _generation) return;
            _options.ReportFailure?.Invoke("GET /DashboardLayouts", ex);
            EditMessage = Lookup(DashboardCustomiseTexts.SaveFailed);
            IsSaving = false;
            return;
        }

        IsSaving = false;
        await SaveWithRevisionAsync(revision);
    }

    /// <summary>After a stale save: drops the changes and shows the layout the other session saved.</summary>
    public async Task ReloadAsync()
    {
        if (_session is null || _isSaving) return;
        var generation = _generation;
        IsSaving = true;
        try
        {
            var lookup = await _options.Layouts.GetAsync();
            if (generation != _generation) return;
            var resolution = DashboardLayoutResolution.Resolve(lookup, DefaultLayout());
            _host.Show(resolution.Layout);
            Adopt(resolution);
            IsSaving = false;
            await EndEditAsync();
        }
        catch (Exception ex)
        {
            if (generation != _generation) return;
            _options.ReportFailure?.Invoke("GET /DashboardLayouts", ex);
            EditMessage = Lookup(DashboardCustomiseTexts.LoadFailed);
        }
        finally
        {
            if (generation == _generation) IsSaving = false;
        }
    }

    /// <summary>[Cancel]: back to the layout the mode opened with.</summary>
    public async Task CancelAsync()
    {
        if (_session is null || _isSaving) return;
        // A user without a layout of their own goes back to the default — the new one, if they changed it meanwhile.
        var original = _organisationDefaultChangedInEdit && !_hasOwnLayout ? DefaultLayout() : _session.Original;
        _session.Discard();
        _host.Show(original);
        await EndEditAsync();
    }

    /// <summary>[Restore default] (§6.2): after a confirmation, deletes the user's layout and shows the default (§6.5).</summary>
    public async Task RestoreDefaultAsync()
    {
        if (!IsRestoreDefaultEnabled) return;
        // T460: the confirmation says which default comes back — the organisation's, when one is set (§6.5).
        var question = _organisationDefault is not null
            ? DashboardCustomiseTexts.RestoreOrganisationDefaultConfirm
            : DashboardCustomiseTexts.RestoreDefaultConfirm;
        if (!await _options.Confirm(Lookup(DashboardCustomiseTexts.ConfirmTitle), Lookup(question)))
            return;
        if (!IsRestoreDefaultEnabled) return; // something changed while the question was open

        var generation = _generation;
        IsSaving = true;
        EditMessage = null;
        IsStale = false;
        try
        {
            if (_hasOwnLayout) await _options.Layouts.ResetAsync();
            if (generation != _generation) return;
            _revision = null;
            _hasOwnLayout = false;
            SetNotice(null);
            _host.Show(DefaultLayout());
            IsSaving = false;
            await EndEditAsync();
        }
        catch (Exception ex)
        {
            if (generation != _generation) return;
            WriteFailed(ex, DashboardCustomiseTexts.RestoreFailed);
        }
        finally
        {
            if (generation == _generation) IsSaving = false;
        }
    }

    /// <summary>
    /// "Remove from dashboard" on a no-access card (§6.6): removes the entry and saves at once. A save that does not go
    /// through leaves the mode open with the removal pending, so the user decides. In the mode it is the plain remove.
    /// </summary>
    public async Task RemoveFromDashboardAsync(string panelId)
    {
        if (_availability != DashboardCustomiseAvailability.Available || _isSaving || _disposed) return;
        if (_session is not null)
        {
            Remove(panelId);
            return;
        }

        await BeginEditAsync();
        if (_session is null) return;
        if (Apply(_session.Remove(panelId), DescriptorOf(panelId)) != DashboardEditOutcome.Changed) return;
        if (!_roleCannotSave) await SaveAsync();
    }

    // --- The organisation default (T460, §6.2, §6.5, decision P-4) ---------------------------------------------------

    /// <summary>
    /// [Set as organisation default]: after a confirmation that says how many users it reaches, stores the arrangement
    /// being edited — every node the organisation — as the default of users without a layout of their own. The edit
    /// stays open: the user's own layout is a separate save.
    /// </summary>
    public async Task SetOrganisationDefaultAsync()
    {
        if (!IsSetOrganisationDefaultEnabled || _session is null) return;
        var generation = _generation;
        var question = await ReachQuestionAsync(DashboardCustomiseTexts.SetOrganisationDefaultConfirmReach,
            DashboardCustomiseTexts.SetOrganisationDefaultConfirm);
        if (generation != _generation) return;
        if (!await _options.Confirm(Lookup(DashboardCustomiseTexts.ConfirmTitle), question)) return;
        if (!IsSetOrganisationDefaultEnabled || _session is null || generation != _generation) return;

        IsSaving = true;
        OrganisationDefaultMessage = null;
        try
        {
            var layout = DashboardOrganisationDefault.ForOrganisation(_session.Current);
            var saved = await _options.Layouts.SaveDefaultAsync(
                DashboardLayoutConversion.ToSaveRequest(layout, _organisationDefaultRevision));
            if (generation != _generation) return;
            AdoptOrganisationDefault(DashboardLayoutLookup.Found(saved));
            _organisationDefaultChangedInEdit = true;
            OrganisationDefaultMessage = Lookup(DashboardCustomiseTexts.OrganisationDefaultSaved);
        }
        catch (Exception ex)
        {
            if (generation != _generation) return;
            await OrganisationDefaultFailedAsync(ex, DashboardCustomiseTexts.OrganisationDefaultSaveFailed, generation);
        }
        finally
        {
            if (generation == _generation) IsSaving = false;
        }
    }

    /// <summary>
    /// [Remove organisation default]: after a confirmation that says how many users it reaches, deletes the default, so
    /// users without a layout of their own see the factory default again (§6.5).
    /// </summary>
    public async Task RemoveOrganisationDefaultAsync()
    {
        if (!IsRemoveOrganisationDefaultEnabled) return;
        var generation = _generation;
        var question = await ReachQuestionAsync(DashboardCustomiseTexts.RemoveOrganisationDefaultConfirmReach,
            DashboardCustomiseTexts.RemoveOrganisationDefaultConfirm);
        if (generation != _generation) return;
        if (!await _options.Confirm(Lookup(DashboardCustomiseTexts.ConfirmTitle), question)) return;
        if (!IsRemoveOrganisationDefaultEnabled || generation != _generation) return;

        IsSaving = true;
        OrganisationDefaultMessage = null;
        try
        {
            await _options.Layouts.ResetDefaultAsync();
            if (generation != _generation) return;
            AdoptOrganisationDefault(DashboardLayoutLookup.None);
            _organisationDefaultChangedInEdit = true;
            OrganisationDefaultMessage = Lookup(DashboardCustomiseTexts.OrganisationDefaultRemoved);
        }
        catch (Exception ex)
        {
            if (generation != _generation) return;
            await OrganisationDefaultFailedAsync(ex, DashboardCustomiseTexts.OrganisationDefaultRemoveFailed, generation);
        }
        finally
        {
            if (generation == _generation) IsSaving = false;
        }
    }

    /// <summary>The confirmation's text: with the number of users it reaches when the server can say, without it otherwise.</summary>
    private async Task<string> ReachQuestionAsync(string formatKey, string plainKey)
    {
        try
        {
            if (await _options.Layouts.GetDefaultReachAsync() is { UsersWithoutOwnLayout: >= 0 } reach)
                return string.Format(_options.Culture, Lookup(formatKey), reach.UsersWithoutOwnLayout);
        }
        catch (Exception ex)
        {
            _options.ReportFailure?.Invoke("GET /DashboardLayouts/main/Default/Reach", ex);
        }

        return Lookup(plainKey);
    }

    /// <summary>
    /// A set or remove that did not go through. Stale (409): the current default is read again, so setting it once more
    /// names its revision. A rule (400) says which; 403 hides the actions; anything else is reported and said generically.
    /// </summary>
    private async Task OrganisationDefaultFailedAsync(Exception failure, string fallbackKey, int generation)
    {
        if (failure is DashboardLayoutRefusedException { IsStale: true })
        {
            AdoptOrganisationDefault(await ReadOrganisationDefaultAsync());
            if (generation != _generation) return;
            OrganisationDefaultMessage = Lookup(DashboardCustomiseTexts.OrganisationDefaultStale);
        }
        else if (failure is DashboardLayoutRefusedException refusal)
            OrganisationDefaultMessage = Lookup(DashboardCustomiseTexts.RefusalKey(refusal.Code, fallbackKey));
        else if (DashboardPanelFailures.Classify(failure) == DashboardFailureKind.NoAccess)
        {
            _organisationDefaultForbidden = true;
            OrganisationDefaultMessage = Lookup(DashboardCustomiseTexts.OrganisationDefaultForbidden);
            RaiseEditState();
        }
        else
        {
            _options.ReportFailure?.Invoke("PUT/DELETE /DashboardLayouts/main/Default", failure);
            OrganisationDefaultMessage = Lookup(fallbackKey);
        }
    }

    private async Task<DashboardLayoutLookup?> ReadOwnLayoutAsync()
    {
        try
        {
            return await _options.Layouts.GetAsync();
        }
        catch (Exception ex)
        {
            _options.ReportFailure?.Invoke("GET /DashboardLayouts", ex);
            return null;
        }
    }

    /// <summary>The organisation default; a failure reads as none, so the factory default shows (and is reported).</summary>
    private async Task<DashboardLayoutLookup?> ReadOrganisationDefaultAsync()
    {
        try
        {
            return await _options.Layouts.GetDefaultAsync();
        }
        catch (Exception ex)
        {
            _options.ReportFailure?.Invoke("GET /DashboardLayouts/main/Default", ex);
            return null;
        }
    }

    /// <summary>
    /// Takes in what the server said of the organisation default. One this version cannot read is not shown — the factory
    /// default is — but its revision is kept, so an administrator can still replace or remove it.
    /// </summary>
    private void AdoptOrganisationDefault(DashboardLayoutLookup? lookup)
    {
        _organisationDefaultSupported = lookup?.Availability != DashboardLayoutAvailability.ServerUnsupported;
        _organisationDefaultRevision = lookup?.Layout?.Revision;
        _organisationDefault = null;
        if (lookup?.Layout is { } dto)
        {
            try
            {
                var layout = DashboardLayoutConversion.FromDto(dto);
                if (DashboardLayoutRules.ShapeViolations(layout).Count == 0) _organisationDefault = layout;
            }
            catch (ArgumentException)
            {
                // Unreadable: the factory default shows; the revision above still lets it be replaced.
            }
        }

        RaiseEditState();
    }

    // --- Leaving (§6.2: closing the window or switching module with unsaved changes asks first) --------------------

    public bool HasUnsavedChanges => _session is { IsDirty: true };

    /// <summary>Whether the user may leave: nothing unsaved, or they agreed to discard it — which is then done.</summary>
    public async Task<bool> ConfirmLeaveAsync()
    {
        if (!HasUnsavedChanges) return true;
        if (!await _options.Confirm(Lookup(DashboardCustomiseTexts.ConfirmTitle), Lookup(DashboardCustomiseTexts.DiscardChangesConfirm)))
            return false;
        await CancelAsync();
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _generation++;
        Drag.Cancel();
        _host.PropertyChanged -= OnHostPropertyChanged;
        DisposePicker(_pickerGroups);
        BtCustomiseClicked.Dispose();
        BtAddPanelClicked.Dispose();
        BtClosePickerClicked.Dispose();
        BtUndoClicked.Dispose();
        BtSaveClicked.Dispose();
        BtCancelClicked.Dispose();
        BtRestoreDefaultClicked.Dispose();
        BtOverwriteClicked.Dispose();
        BtReloadClicked.Dispose();
        BtRetryLoadClicked.Dispose();
        BtSetOrganisationDefaultClicked.Dispose();
        BtRemoveOrganisationDefaultClicked.Dispose();
    }

    // --- Internals --------------------------------------------------------------------------------------------------

    private bool CanEdit => _session is not null && _isEditing && !_isSaving && !_disposed;

    private async Task SaveWithRevisionAsync(int? revision)
    {
        if (_session is null || _isSaving || _roleCannotSave || _disposed) return;
        var generation = _generation;
        IsSaving = true;
        EditMessage = null;
        IsStale = false;
        try
        {
            var saved = await _options.Layouts.SaveAsync(DashboardLayoutConversion.ToSaveRequest(_session.Current, revision));
            if (generation != _generation) return;
            var stored = DashboardLayoutConversion.FromDto(saved);
            _revision = saved.Revision;
            _hasOwnLayout = true;
            SetNotice(null);
            _host.Show(DashboardLayoutRules.ShapeViolations(stored).Count == 0 ? stored : _session.Current);
            IsSaving = false;
            await EndEditAsync();
        }
        catch (Exception ex)
        {
            if (generation != _generation) return;
            WriteFailed(ex, DashboardCustomiseTexts.SaveFailed);
        }
        finally
        {
            if (generation == _generation) IsSaving = false;
        }
    }

    /// <summary>
    /// A write that did not go through. Stale (409) offers reload or overwrite; a rule (400) says which; a 403 is the
    /// role that cannot write a layout; anything else is reported and said generically. The edit stays as it was.
    /// </summary>
    private void WriteFailed(Exception failure, string fallbackKey)
    {
        if (failure is DashboardLayoutRefusedException { IsStale: true })
            IsStale = true;
        else if (failure is DashboardLayoutRefusedException refusal)
            EditMessage = Lookup(DashboardCustomiseTexts.RefusalKey(refusal.Code));
        else if (DashboardPanelFailures.Classify(failure) == DashboardFailureKind.NoAccess)
            RoleCannotSave = true;
        else
        {
            _options.ReportFailure?.Invoke("PUT/DELETE /DashboardLayouts", failure);
            EditMessage = Lookup(fallbackKey);
        }
    }

    private async Task RetryLoadAsync()
    {
        await StartAsync(_user);
        await _host.RefreshAsync();
    }

    private async Task EndEditAsync()
    {
        _session = null;
        _organisationDefaultChangedInEdit = false;
        OrganisationDefaultMessage = null;
        IsStale = false;
        IsPickerOpen = false;
        EditMessage = null;
        SetEditing(false);
        RequestFocus(new DashboardFocusRequest(DashboardFocusTarget.Customise));
        await _host.SetEditingAsync(false);
    }

    /// <summary>Shows an edit's outcome — the new layout, or the refusal's reason — and where focus goes next.</summary>
    private DashboardEditOutcome Apply(DashboardEditResult result, DashboardPanelDescriptor? descriptor)
    {
        if (result.IsRefused)
        {
            EditMessage = DashboardEditMessages.Text(result.Outcome, descriptor, _user, _options.Text, _options.Culture);
            return result.Outcome;
        }

        EditMessage = null;
        if (result.IsChanged)
        {
            _host.Show(result.Layout);
            if (IsPickerOpen) RebuildPicker();
            RaiseEditState();
        }

        if (result.FocusPanelId is { } focus)
            RequestFocus(new DashboardFocusRequest(DashboardFocusTarget.Panel, focus));
        else if (result.IsChanged && result.Layout.Count == 0)
            RequestFocus(new DashboardFocusRequest(DashboardFocusTarget.Toolbar));
        return result.Outcome;
    }

    private void Adopt(DashboardLayoutResolution resolution)
    {
        _revision = resolution.Revision;
        _hasOwnLayout = resolution.HasOwnLayout;
        SetNotice(resolution.NoticeKey);
        Availability = resolution.Availability;
        RaiseEditState();
    }

    private void SetNotice(string? key)
    {
        if (_noticeKey == key) return;
        _noticeKey = key;
        this.RaisePropertyChanged(nameof(NoticeText));
        this.RaisePropertyChanged(nameof(HasNotice));
    }

    private void SetEditing(bool editing)
    {
        if (_isEditing != editing)
        {
            _isEditing = editing;
            this.RaisePropertyChanged(nameof(IsEditing));
        }

        if (!editing) Drag.Cancel();

        RaiseEditState();
    }

    private void RebuildPicker()
    {
        var previous = _pickerGroups;
        PickerGroups = _session is null
            ? []
            : DashboardPickerItems.Build(_session.Current, _user, _options.CanRender, AddPanel, _options.Text, _options.Culture);
        DisposePicker(previous);
    }

    private static void DisposePicker(IReadOnlyList<DashboardPickerGroup> groups)
    {
        foreach (var group in groups)
        foreach (var item in group.Items)
            item.Dispose();
    }

    /// <summary>Every derived flag, and each panel's edit bar: where it stands, whether the mode is on, whether it can save.</summary>
    private void RaiseEditState()
    {
        foreach (var name in Derived) this.RaisePropertyChanged(name);
        SyncEditBars();
    }

    private void SyncEditBars()
    {
        var canSave = _availability == DashboardCustomiseAvailability.Available && !_roleCannotSave;
        var slots = _host.Slots;
        for (var i = 0; i < slots.Count; i++) slots[i].Edit?.Update(i, slots.Count, _isEditing, canSave);
    }

    private static readonly string[] Derived =
    [
        nameof(IsDirty), nameof(IsCustomiseVisible), nameof(IsCustomiseEnabled), nameof(CustomiseToolTip),
        nameof(IsAddPanelEnabled), nameof(IsUndoEnabled), nameof(IsCancelEnabled), nameof(IsSaveEnabled), nameof(SaveToolTip),
        nameof(IsRestoreDefaultEnabled), nameof(RestoreDefaultToolTip), nameof(IsStaleActionEnabled), nameof(HasOwnLayout),
        nameof(Revision), nameof(HasOrganisationDefault), nameof(OrganisationDefault), nameof(OrganisationDefaultRevision),
        nameof(IsOrganisationDefaultVisible), nameof(IsSetOrganisationDefaultEnabled), nameof(IsRemoveOrganisationDefaultEnabled),
        nameof(RemoveOrganisationDefaultToolTip)
    ];

    private void OnHostPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DashboardHost.IsEmpty)) this.RaisePropertyChanged(nameof(ShowsNoPanels));
    }

    private void RequestFocus(DashboardFocusRequest request) => FocusRequested?.Invoke(this, request);

    private DashboardLayout DefaultLayout() =>
        _options.DefaultLayout?.Invoke(_user, _organisationDefault) ??
        DashboardHostLayout.DefaultFor(_user, _options.CanRender, _organisationDefault, _visionOneConnection);

    /// <summary>The Vision One connection a new <c>vendor.v1cri</c> starts on: the user's, unless an entry already shows it.</summary>
    private string? InitialConnection(DashboardPanelDescriptor descriptor, DashboardLayout layout) =>
        descriptor.Key == DashboardPanelCatalog.VendorV1Cri && _visionOneConnection is { } connection &&
        layout.Panels.All(p => p.Type != descriptor.Key ||
                               !string.Equals(p.Setting(DashboardPanelSetting.ConnectionKey), connection, StringComparison.Ordinal))
            ? connection
            : null;

    /// <summary>
    /// The user's Vision One connection, for a user who reads the index; null otherwise, and on a failure, which is
    /// reported and only costs the default its <c>vendor.v1cri</c> (§6.5).
    /// </summary>
    private async Task<string?> VisionOneConnectionAsync(AuthenticatedUserInfo? user, int generation)
    {
        if (_options.VisionOneConnection is not { } read || !RiskIndexAccess.CanView(user)) return null;
        try
        {
            var connection = await read(user, CancellationToken.None);
            return DashboardPanelSetting.Connection.Accepts(connection) ? connection : null;
        }
        catch (Exception ex)
        {
            if (generation == _generation) _options.ReportFailure?.Invoke("GET /RiskIndex/Indicators", ex);
            return null;
        }
    }

    private DashboardPanelDescriptor? DescriptorOf(string? panelId) =>
        DashboardPanelCatalog.Find((_session?.Current ?? _host.Layout).Find(panelId)?.Type);

    /// <summary>The third line reads and never writes (S50, <c>ThirdLineReadOnlyRequirement</c>), administrators included.</summary>
    private static bool IsThirdLine(AuthenticatedUserInfo? user) =>
        user?.UserPermissions?.Contains(ThirdLineAssurance.PermissionKey) ?? false;

    private string Lookup(string key) => DashboardHostTexts.Lookup(_options.Text, key);
}
