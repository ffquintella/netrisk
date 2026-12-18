using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GUIClient.Models.Dashboard;
using GUIClient.Tools.RiskIndex;
using Model.Authentication;
using ReactiveUI;

namespace GUIClient.Tools.Dashboard;

/// <summary>What the host needs from its surroundings: words, culture, clock, the content factory and two optional hooks.</summary>
public sealed class DashboardHostOptions
{
    public required TextLookup Text { get; init; }

    public CultureInfo Culture { get; init; } = CultureInfo.CurrentCulture;

    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>The type's view-model, or null when this version has no view for the type (the registry, §9.1).</summary>
    public required Func<DashboardPanel, DashboardPanelDescriptor, IDashboardPanelContent?> CreateContent { get; init; }

    /// <summary>
    /// The version of the latest index snapshot — its day, and anything else whose change must reread the index panels —
    /// or null when there is none. Read on the index panels' cadence (§6.7); null when the client has no such read.
    /// </summary>
    public Func<CancellationToken, Task<string?>>? LatestSnapshotStamp { get; init; }

    /// <summary>Records a failed read (what failed, the exception); the panel's state is set by the host either way.</summary>
    public Action<string, Exception>? ReportFailure { get; init; }

    /// <summary>The values of the settings without a closed list (the node, §6.4); none offered when null.</summary>
    public DashboardSettingChoices? SettingChoices { get; init; }
}

/// <summary>
/// The main dashboard as a panel host (S61 §6.6, §6.7): one <see cref="DashboardPanelSlot"/> per layout entry, each
/// loading and failing on its own, each on its type's cadence, reads shared through one cache. Pure: the Avalonia
/// view-model only drives <see cref="RefreshAsync"/> from a timer and forwards visibility; the customise mode
/// (<see cref="DashboardCustomisation"/>, T455) starts it, calls <see cref="Show"/> with the edited layout and
/// <see cref="SetEditingAsync"/> around the edit.
/// </summary>
public sealed class DashboardHost : ReactiveObject, IDisposable
{
    /// <summary>The read the index panels' cadence is gated by (§6.7); exempt from the shadow rule.</summary>
    public const string LatestSnapshotRoute = "/RiskIndex/Snapshots/Latest";

    private readonly DashboardHostOptions _options;
    private readonly ObservableCollection<DashboardPanelSlot> _slots = [];
    private readonly DashboardReadCache _cache = new();
    private IDashboardPanelEditActions? _editActions;
    private DashboardLayout _layout = DashboardLayout.Empty;
    private DateTimeOffset? _lastUpdatedAt;
    private bool _started;
    private bool _visible = true;
    private bool _editing;
    private bool _disposed;

    public DashboardHost(DashboardHostOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        Slots = new ReadOnlyObservableCollection<DashboardPanelSlot>(_slots);
    }

    /// <summary>The panels in layout order, which is the reading and the tab order (§9.2).</summary>
    public ReadOnlyObservableCollection<DashboardPanelSlot> Slots { get; }

    /// <summary>The layout shown, unknown entries included: what a save would send (§6.6, preserved as they came).</summary>
    public DashboardLayout Layout
    {
        get => _layout;
        private set => this.RaiseAndSetIfChanged(ref _layout, value);
    }

    public AuthenticatedUserInfo? User { get; private set; }

    /// <summary>A session started and nothing is left to show (§6.5: welcome text, and [Customise] from T455).</summary>
    public bool IsEmpty => _started && _slots.Count == 0;

    /// <summary>When the last successful load ended, for the header.</summary>
    public DateTimeOffset? LastUpdatedAt
    {
        get => _lastUpdatedAt;
        private set
        {
            if (_lastUpdatedAt == value) return;
            _lastUpdatedAt = value;
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(LastUpdatedText));
        }
    }

    public string? LastUpdatedText =>
        DashboardHostTexts.LastUpdatedText(_lastUpdatedAt, _options.Text, _options.Culture, _options.Clock.LocalTimeZone);

    /// <summary>No load starts while the dashboard is not on screen (§6.7) or is being customised (§6.2).</summary>
    public bool IsRefreshSuspended => !_visible || _editing;

    /// <summary>The layout is being customised (§6.2): set by the customise mode through <see cref="SetEditingAsync"/>.</summary>
    public bool IsEditing => _editing;

    /// <summary>
    /// T455: gives every panel created from now on an edit bar acting through <paramref name="actions"/> — the customise
    /// mode, which attaches itself once, before the first <see cref="Start"/>.
    /// </summary>
    internal void AttachEditor(IDashboardPanelEditActions actions) =>
        _editActions = actions ?? throw new ArgumentNullException(nameof(actions));

    internal DashboardReadCache Cache => _cache;

    /// <summary>A new session — sign-in, or another user: everything cached and shown belongs to the previous one.</summary>
    public void Start(AuthenticatedUserInfo? user, DashboardLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ObjectDisposedException.ThrowIf(_disposed, this);
        _cache.Clear();
        foreach (var slot in _slots) slot.Dispose();
        _slots.Clear();
        User = user;
        _started = true;
        _editing = false; // a new session is never in the middle of a customisation
        LastUpdatedAt = null;
        Show(layout);
    }

    /// <summary>
    /// Shows <paramref name="layout"/>. An entry that reads what it read before (same id, type and settings) keeps its
    /// slot, state and content, so moving or resizing a panel does not read it again; anything else gets a new slot.
    /// </summary>
    public void Show(DashboardLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ObjectDisposedException.ThrowIf(_disposed, this);
        var previous = _slots.ToDictionary(s => s.Id, StringComparer.Ordinal);
        var next = new List<DashboardPanelSlot>(layout.Count);

        foreach (var panel in layout.Panels)
        {
            if (previous.Remove(panel.Id, out var kept))
            {
                if (ReadsTheSame(kept.Panel, panel))
                {
                    kept.Panel = panel;
                    next.Add(kept);
                    continue;
                }

                kept.Dispose();
            }

            next.Add(CreateSlot(panel));
        }

        foreach (var dropped in previous.Values) dropped.Dispose();
        Synchronise(next);
        Layout = layout;
        this.RaisePropertyChanged(nameof(IsEmpty));
    }

    /// <summary>
    /// Loads every readable panel that is due (§6.7): a <c>/Statistics</c> or vendor panel when its interval has passed,
    /// an index panel when its interval has passed and the latest snapshot changed — or its last load did not settle.
    /// Panels load side by side; one that fails or hangs holds up none of the others.
    /// </summary>
    public async Task RefreshAsync()
    {
        if (_disposed || IsRefreshSuspended) return;
        var now = _options.Clock.GetUtcNow();
        var due = _slots.Where(s => s.IsReadable && !s.InFlight && IsDue(s, now)).ToList();
        if (due.Count == 0) return;
        foreach (var slot in due) slot.InFlight = true; // reserved, so a tick during the probe does not pick them again

        var gated = due.Where(s => s.Descriptor!.Refresh.GatedBySnapshotDate).ToHashSet();
        string? stamp = null;
        var probed = false;
        if (gated.Count > 0 && _options.LatestSnapshotStamp is { } probe)
        {
            try
            {
                stamp = await _cache.GetAsync(DashboardReadKey.Of(LatestSnapshotRoute), now, DashboardPanelRefresh.RiskIndex.Interval, probe);
                probed = true;
            }
            catch (Exception ex)
            {
                // Without the stamp the gate cannot say "unchanged": the due index panels read, and report for themselves.
                _options.ReportFailure?.Invoke(LatestSnapshotRoute, ex);
            }
        }

        var loads = new List<Task>(due.Count);
        foreach (var slot in due)
        {
            if (_disposed || !_slots.Contains(slot)) continue; // left the layout, or a new session began, during the probe
            var isGated = gated.Contains(slot);
            if (isGated && probed && slot.Status.IsSettled && slot.LoadedStamp is not null &&
                string.Equals(slot.LoadedStamp, stamp, StringComparison.Ordinal))
            {
                slot.LastStartedAt = now; // checked: the snapshot is the one shown, nothing to read
                slot.InFlight = false;
                continue;
            }

            loads.Add(LoadAsync(slot, now, isGated && probed ? stamp : null));
        }

        await Task.WhenAll(loads);
    }

    /// <summary>"Try again" (§6.6): reads the panel now, whatever its cadence says — but not while the cadence is suspended.</summary>
    public Task RetryAsync(DashboardPanelSlot slot)
    {
        ArgumentNullException.ThrowIfNull(slot);
        if (_disposed || IsRefreshSuspended || !slot.IsReadable || slot.InFlight || !_slots.Contains(slot))
            return Task.CompletedTask;
        return LoadAsync(slot, _options.Clock.GetUtcNow(), null);
    }

    /// <summary>Leaving the module pauses the cadence; coming back loads what fell due meanwhile (§6.7).</summary>
    public Task SetVisibleAsync(bool visible)
    {
        _visible = visible;
        return RefreshAsync();
    }

    /// <summary>While the layout is customised no panel reloads (§6.2); leaving the mode loads what fell due.</summary>
    public Task SetEditingAsync(bool editing)
    {
        _editing = editing;
        return RefreshAsync();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var slot in _slots) slot.Dispose();
        _slots.Clear();
        _cache.Dispose();
    }

    private DashboardPanelSlot CreateSlot(DashboardPanel panel)
    {
        var descriptor = DashboardPanelCatalog.Find(panel.Type);
        IDashboardPanelContent? content = null;
        DashboardPanelStatus status;

        if (descriptor is null)
            status = DashboardPanelStatus.UnavailableInVersion;
        else if (!DashboardPanelAccess.CanRead(descriptor, User))
            status = DashboardPanelStatus.PermissionMissing; // a layout never grants: the route is not even asked (§4.1)
        else if ((content = _options.CreateContent(panel, descriptor)) is null)
            status = DashboardPanelStatus.UnavailableInVersion;
        else
            status = DashboardPanelStatus.Initial;

        return new DashboardPanelSlot(panel, descriptor, content, status, content is not null, User, _options.Text,
            _options.Culture, _options.Clock.LocalTimeZone, RetryAsync, _editActions, _options.SettingChoices,
            _options.ReportFailure);
    }

    private static bool IsDue(DashboardPanelSlot slot, DateTimeOffset now) =>
        slot.LastStartedAt is not { } started || now < started || now - started >= slot.Descriptor!.Refresh.Interval;

    private static bool ReadsTheSame(DashboardPanel shown, DashboardPanel next) =>
        (shown with { ColSpan = next.ColSpan, RowSpan = next.RowSpan }).Equals(next);

    private async Task LoadAsync(DashboardPanelSlot slot, DateTimeOffset now, string? stamp)
    {
        slot.Load?.Cancel();
        slot.Load?.Dispose();
        var load = new CancellationTokenSource();
        var token = load.Token;
        slot.Load = load;
        slot.InFlight = true;
        slot.LastStartedAt = now;
        slot.Status = slot.Status.BeginLoad();

        try
        {
            var data = await slot.Content!.LoadAsync(new DashboardPanelLoad(slot.Panel, slot.Descriptor!, now, _cache), token)
                       ?? throw new InvalidOperationException($"The {slot.Panel.Type} panel returned no result.");
            if (token.IsCancellationRequested) return;
            slot.Status = slot.Status.Complete(data);
            slot.LoadedStamp = stamp;
            LastUpdatedAt = _options.Clock.GetUtcNow();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Superseded by a newer load of this panel, or the panel left the layout: the newer state stands.
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            _options.ReportFailure?.Invoke($"{slot.Panel.Type}#{slot.Panel.Id}", ex);
            slot.Status = slot.Status.Fail(DashboardPanelFailures.Classify(ex));
            slot.LoadedStamp = null;
        }
        finally
        {
            if (ReferenceEquals(slot.Load, load)) slot.InFlight = false;
        }
    }

    /// <summary>Brings the collection to <paramref name="next"/> by moves and inserts, so a kept panel's view survives.</summary>
    private void Synchronise(IReadOnlyList<DashboardPanelSlot> next)
    {
        for (var i = 0; i < next.Count; i++)
        {
            if (i < _slots.Count && ReferenceEquals(_slots[i], next[i])) continue;
            var at = _slots.IndexOf(next[i]);
            if (at > i) _slots.Move(at, i);
            else _slots.Insert(i, next[i]);
        }

        while (_slots.Count > next.Count) _slots.RemoveAt(_slots.Count - 1);
    }
}
