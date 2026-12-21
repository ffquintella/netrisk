using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GUIClient.Models.Dashboard;
using GUIClient.Tools.RiskIndex;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.Tools.Dashboard;

/// <summary>
/// What a panel's edit bar asks of the customise mode (S61 §6.2): the editor's operations on one entry, by id. The
/// customise mode applies them to its session and shows the result; a refusal comes back as its message, never as an
/// exception.
/// </summary>
public interface IDashboardPanelEditActions
{
    void MoveBy(string panelId, int delta);

    void Resize(string panelId, DashboardPanelSize size);

    void Remove(string panelId);

    void Configure(string panelId, string key, string? value);

    /// <summary>"Remove from dashboard" on a no-access card (§6.6): removes the entry and saves.</summary>
    Task RemoveFromDashboardAsync(string panelId);
}

/// <summary>One size a panel type admits, with its label ("6 × 2").</summary>
public sealed record DashboardSizeOption(DashboardPanelSize Size, string Label)
{
    public override string ToString() => Label;
}

/// <summary>One value of a closed-list setting, with its label ("90 days").</summary>
public sealed record DashboardSettingOption(string Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// The values a setting without a closed list offers this user (the node and the connection, §6.4), read when the
/// customise mode opens. The dashboard's provider is <c>ViewModels/Dashboard/RiskIndex/DashboardSettingChoiceProviders</c>:
/// the index panels' nodes (T457) and the Vision One connections (T459).
/// </summary>
public delegate Task<IReadOnlyList<DashboardSettingOption>> DashboardSettingChoices(DashboardPanelSetting setting,
    CancellationToken cancellationToken);

/// <summary>
/// One setting of a panel as the edit bar offers it (§6.4): a closed list (window, series, class), or the node or the
/// connection, whose values are read when the customise mode opens. Picking a value configures the entry; a connection
/// another panel of the type already shows is refused by the editor (<c>ConnectionInUse</c>, T459).
/// </summary>
public sealed class DashboardSettingEditor : ReactiveObject
{
    private readonly string _panelId;
    private readonly DashboardPanelSetting _setting;
    private readonly IDashboardPanelEditActions _actions;
    private readonly DashboardSettingChoices? _choices;
    private readonly Action<string, Exception>? _reportFailure;
    private readonly ObservableCollection<DashboardSettingOption> _options;
    private DashboardSettingOption? _selected;
    private bool _choicesRead;

    internal DashboardSettingEditor(string panelId, string title, DashboardPanelSetting setting, string? current,
        IDashboardPanelEditActions actions, TextLookup text, CultureInfo culture, DashboardSettingChoices? choices = null,
        Action<string, Exception>? reportFailure = null)
    {
        _panelId = panelId;
        _setting = setting;
        _actions = actions;
        _choices = setting.Kind == DashboardSettingKind.Choice ? null : choices;
        _reportFailure = reportFailure;
        Key = setting.Key;
        StrName = DashboardHostTexts.Lookup(text, DashboardCustomiseTexts.SettingNameKey(setting.Key));
        AccessibleName = string.Format(culture, DashboardHostTexts.Lookup(text, DashboardCustomiseTexts.ActionFormat), StrName, title);
        _options = setting.Kind == DashboardSettingKind.Choice
            ? new(setting.Choices.Select(c =>
                new DashboardSettingOption(c, DashboardHostTexts.Lookup(text, DashboardCustomiseTexts.SettingChoiceKey(setting.Key, c)))))
            : new(current is null ? [] : [new DashboardSettingOption(current, OpenValueLabel(setting, current, text, culture))]);
        _selected = _options.FirstOrDefault(o => string.Equals(o.Value, current, StringComparison.Ordinal));
    }

    public string Key { get; }

    public string StrName { get; }

    /// <summary>"Period: Risks over time".</summary>
    public string AccessibleName { get; }

    /// <summary>The values to pick from; a node setting holds only its current value until its choices are read.</summary>
    public IReadOnlyList<DashboardSettingOption> Options => _options;

    /// <summary>The value the panel reads. Setting another one configures the entry (and reads it again after the edit).</summary>
    public DashboardSettingOption? Selected
    {
        get => _selected;
        set
        {
            if (value is null || Equals(value, _selected)) return;
            _selected = value;
            this.RaisePropertyChanged();
            _actions.Configure(_panelId, Key, value.Value);
        }
    }

    /// <summary>
    /// Reads the values of a setting without a closed list, once: the current value stays offered (and selected) even
    /// when the list no longer has it, so opening the mode never changes what the panel reads. A failure keeps the
    /// current value alone and is reported; the next customise session tries again.
    /// </summary>
    internal async Task LoadChoicesAsync(CancellationToken cancellationToken)
    {
        if (_choices is null || _choicesRead) return;
        try
        {
            var read = await _choices(_setting, cancellationToken);
            if (cancellationToken.IsCancellationRequested) return;
            _choicesRead = true;
            var current = _selected;
            _options.Clear();
            if (current is not null && read.All(o => !string.Equals(o.Value, current.Value, StringComparison.Ordinal)))
                _options.Add(current);
            foreach (var option in read) _options.Add(option);
            _selected = current is null
                ? null
                : _options.First(o => string.Equals(o.Value, current.Value, StringComparison.Ordinal));
            this.RaisePropertyChanged(nameof(Selected));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The mode closed before the read ended: the next session reads again.
        }
        catch (Exception failure)
        {
            _reportFailure?.Invoke("the choices of " + Key, failure);
        }
    }

    /// <summary>
    /// The label of an open-list value before its choices are read: the organization by name, a connection by its id
    /// ("Connection 3"), else the key.
    /// </summary>
    private static string OpenValueLabel(DashboardPanelSetting setting, string value, TextLookup text, CultureInfo culture) =>
        setting.Kind switch
        {
            DashboardSettingKind.Node when value == NodeKeyRules.Organization =>
                DashboardHostTexts.Lookup(text, DashboardCustomiseTexts.SettingChoiceKey(setting.Key, value)),
            DashboardSettingKind.Connection =>
                string.Format(culture, DashboardHostTexts.Lookup(text, DashboardCustomiseTexts.ConnectionIdFormat), value),
            _ => value
        };
}

/// <summary>
/// The customise-mode chrome of one panel (S61 §6.2, §9.1, §9.2): move before and after, the sizes its type admits, its
/// closed-list settings and remove — plus, outside the mode, "remove from dashboard" on a no-access card (§6.6). Pure
/// ReactiveUI: <c>Views/Dashboard/DashboardPanelHost</c> binds it. The customise mode tells it where the panel stands
/// (<see cref="Update"/>); the slot tells it when the panel's size or state changed.
/// </summary>
public sealed class DashboardPanelEditBar : ReactiveObject, IDisposable
{
    private readonly DashboardPanelSlot _slot;
    private readonly IDashboardPanelEditActions _actions;
    private readonly TextLookup _text;
    private readonly CultureInfo _culture;
    private int _index = -1;
    private int _count;
    private bool _isEditing;
    private bool _isCustomisable;
    private CancellationTokenSource? _choicesRead;

    internal DashboardPanelEditBar(DashboardPanelSlot slot, IDashboardPanelEditActions actions, TextLookup text, CultureInfo culture,
        DashboardSettingChoices? choices = null, Action<string, Exception>? reportFailure = null)
    {
        _slot = slot;
        _actions = actions;
        _text = text;
        _culture = culture;

        var title = slot.StrTitle;
        StrMoveBefore = Lookup(DashboardCustomiseTexts.MoveBefore);
        StrMoveAfter = Lookup(DashboardCustomiseTexts.MoveAfter);
        StrRemove = Lookup(DashboardCustomiseTexts.Remove);
        StrSize = Lookup(DashboardCustomiseTexts.Size);
        StrRemoveFromDashboard = Lookup(DashboardCustomiseTexts.RemoveFromDashboard);
        StrDragHandle = Lookup(DashboardCustomiseTexts.DragHandle);
        MoveBeforeName = Named(StrMoveBefore, title);
        MoveAfterName = Named(StrMoveAfter, title);
        RemoveName = Named(StrRemove, title);
        SizeName = Named(StrSize, title);
        RemoveFromDashboardName = Named(StrRemoveFromDashboard, title);

        var descriptor = slot.Descriptor;
        Sizes = descriptor?.Sizes.Select(s => new DashboardSizeOption(s, SizeLabel(s))).ToList() ?? [];
        Settings = descriptor is null
            ? []
            : descriptor.Settings
                .Where(s => s.Kind == DashboardSettingKind.Choice || choices is not null)
                .Select(s => new DashboardSettingEditor(slot.Id, title, s,
                    DashboardPanelSettings.Effective(descriptor, slot.Panel)[s.Key], actions, text, culture, choices,
                    reportFailure))
                .ToList();

        BtMoveBeforeClicked = ReactiveCommand.Create(() => _actions.MoveBy(_slot.Id, -1));
        BtMoveAfterClicked = ReactiveCommand.Create(() => _actions.MoveBy(_slot.Id, 1));
        BtRemoveClicked = ReactiveCommand.Create(() => _actions.Remove(_slot.Id));
        BtRemoveFromDashboardClicked = ReactiveCommand.CreateFromTask(() => _actions.RemoveFromDashboardAsync(_slot.Id));
    }

    public string StrMoveBefore { get; }

    public string StrMoveAfter { get; }

    public string StrRemove { get; }

    public string StrSize { get; }

    public string StrRemoveFromDashboard { get; }

    /// <summary>T456: what the title band says in the mode — it drags the panel, and Escape cancels.</summary>
    public string StrDragHandle { get; }

    /// <summary>Accessible names: the action and the panel it acts on ("Move before: Risks over time").</summary>
    public string MoveBeforeName { get; }

    public string MoveAfterName { get; }

    public string RemoveName { get; }

    public string SizeName { get; }

    public string RemoveFromDashboardName { get; }

    /// <summary>The panel is in the customise mode: a tab stop with its edit bar showing.</summary>
    public bool IsEditing => _isEditing;

    /// <summary>The layout can be customised at all (the server keeps layouts and the user's layout was read).</summary>
    public bool IsCustomisable => _isCustomisable;

    /// <summary>The 1-based position in the layout, which is also the tab order (§9.2); 0 before the first update.</summary>
    public int Position => _index + 1;

    public int Count => _count;

    public bool CanMoveBefore => _isEditing && _index > 0;

    public bool CanMoveAfter => _isEditing && _index >= 0 && _index < _count - 1;

    /// <summary>A known type with more than one size; an unknown type is never resized (§6.6).</summary>
    public bool CanResize => _isEditing && Sizes.Count > 1;

    public bool CanRemove => _isEditing;

    /// <summary>The title band's tooltip: the drag hint in the mode, none outside it (the title drags nothing there).</summary>
    public string? DragHandleToolTip => _isEditing ? StrDragHandle : null;

    public IReadOnlyList<DashboardSizeOption> Sizes { get; }

    /// <summary>The panel's size, when its type lists it. Picking another resizes the entry.</summary>
    public DashboardSizeOption? SelectedSize
    {
        get => Sizes.FirstOrDefault(o => o.Size == _slot.Panel.Size);
        set
        {
            if (value is null || value.Size == _slot.Panel.Size) return;
            _actions.Resize(_slot.Id, value.Size);
        }
    }

    /// <summary>"6 × 2": the stored size, also when the type does not list it (a layout from another version).</summary>
    public string SizeText => SizeLabel(_slot.Panel.Size);

    public IReadOnlyList<DashboardSettingEditor> Settings { get; }

    public bool HasSettings => _isEditing && Settings.Count > 0;

    /// <summary>The panel's accessible name: its title, and in the mode its place ("Risks over time, position 2 of 4").</summary>
    public string AccessibleName =>
        _isEditing
            ? string.Format(_culture, Lookup(DashboardCustomiseTexts.PanelFormat), _slot.StrTitle, Position, _count)
            : _slot.StrTitle;

    /// <summary>A no-access card outside the mode, when the layout can be saved: "remove from dashboard" (§6.6).</summary>
    public bool ShowsRemoveFromDashboard =>
        !_isEditing && _isCustomisable && _slot.Status.State == DashboardPanelState.NoAccess;

    public ReactiveCommand<RxVoid, RxVoid> BtMoveBeforeClicked { get; }

    public ReactiveCommand<RxVoid, RxVoid> BtMoveAfterClicked { get; }

    public ReactiveCommand<RxVoid, RxVoid> BtRemoveClicked { get; }

    public ReactiveCommand<RxVoid, RxVoid> BtRemoveFromDashboardClicked { get; }

    /// <summary>Where the panel stands, and whether the mode is on: set by the customise mode after every change.</summary>
    internal void Update(int index, int count, bool editing, bool customisable)
    {
        if (_index == index && _count == count && _isEditing == editing && _isCustomisable == customisable) return;
        _index = index;
        _count = count;
        _isEditing = editing;
        _isCustomisable = customisable;
        foreach (var name in Positional) this.RaisePropertyChanged(name);
        if (editing) ReadChoices();
        else CancelChoices();
    }

    /// <summary>The node's choices are read when the mode opens, never on a dashboard that is only being looked at.</summary>
    private void ReadChoices()
    {
        if (_choicesRead is not null) return;
        _choicesRead = new CancellationTokenSource();
        foreach (var editor in Settings) _ = editor.LoadChoicesAsync(_choicesRead.Token);
    }

    private void CancelChoices()
    {
        _choicesRead?.Cancel();
        _choicesRead?.Dispose();
        _choicesRead = null;
    }

    internal void OnPanelChanged()
    {
        this.RaisePropertyChanged(nameof(SelectedSize));
        this.RaisePropertyChanged(nameof(SizeText));
    }

    internal void OnStatusChanged() => this.RaisePropertyChanged(nameof(ShowsRemoveFromDashboard));

    public void Dispose()
    {
        CancelChoices();
        BtMoveBeforeClicked.Dispose();
        BtMoveAfterClicked.Dispose();
        BtRemoveClicked.Dispose();
        BtRemoveFromDashboardClicked.Dispose();
    }

    private static readonly string[] Positional =
    [
        nameof(IsEditing), nameof(IsCustomisable), nameof(Position), nameof(Count), nameof(CanMoveBefore),
        nameof(CanMoveAfter), nameof(CanResize), nameof(CanRemove), nameof(DragHandleToolTip), nameof(HasSettings),
        nameof(AccessibleName), nameof(ShowsRemoveFromDashboard)
    ];

    private string SizeLabel(DashboardPanelSize size) =>
        string.Format(_culture, Lookup(DashboardCustomiseTexts.SizeFormat), size.ColSpan, size.RowSpan);

    private string Named(string action, string title) =>
        string.Format(_culture, Lookup(DashboardCustomiseTexts.ActionFormat), action, title);

    private string Lookup(string key) => DashboardHostTexts.Lookup(_text, key);
}
