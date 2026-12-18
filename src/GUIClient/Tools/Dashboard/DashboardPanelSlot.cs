using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using GUIClient.Models.Dashboard;
using GUIClient.Tools.RiskIndex;
using Material.Icons;
using Model.Authentication;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.Tools.Dashboard;

/// <summary>
/// The view-model of one panel type's content (S61 §9.1, one per type under <c>ViewModels/Dashboard/Panels</c>). The host
/// calls <see cref="LoadAsync"/> on the panel's cadence; the content reads through <see cref="DashboardPanelLoad.ReadAsync"/>
/// so equal reads are shared, updates what it shows, and says what it got. A failure is thrown, never swallowed: the
/// host turns it into the panel's state, so one panel failing never touches another (§4.2).
/// </summary>
public interface IDashboardPanelContent
{
    Task<DashboardPanelData> LoadAsync(DashboardPanelLoad load, CancellationToken cancellationToken);
}

/// <summary>One load of one panel: the entry, its type, its effective settings, the tick time and the shared read cache.</summary>
public sealed class DashboardPanelLoad
{
    private readonly DashboardReadCache _cache;

    public DashboardPanelLoad(DashboardPanel panel, DashboardPanelDescriptor descriptor, DateTimeOffset now, DashboardReadCache cache)
    {
        Panel = panel ?? throw new ArgumentNullException(nameof(panel));
        Descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
        Now = now;
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
    }

    public DashboardPanel Panel { get; }

    public DashboardPanelDescriptor Descriptor { get; }

    /// <summary>The host's tick time: the moment the data is "as of" and the start of the cache entries this load creates.</summary>
    public DateTimeOffset Now { get; }

    /// <summary>Each declared setting's value as the type reads it: the stored one when valid, else the type's default (§6.4).</summary>
    public IReadOnlyDictionary<string, string?> Settings => DashboardPanelSettings.Effective(Descriptor, Panel);

    /// <summary>A read of <paramref name="route"/> through the dashboard cache, valid for this type's cadence (§6.7).</summary>
    public Task<T> ReadAsync<T>(string route, Func<CancellationToken, Task<T>> read, CancellationToken cancellationToken,
        params (string Name, string? Value)[] parameters) =>
        _cache.GetAsync(DashboardReadKey.Of(route, parameters), Now, Descriptor.Refresh.Interval, read, cancellationToken);

    /// <summary>Data read now.</summary>
    public DashboardPanelData Loaded() => DashboardPanelData.Loaded(Now);

    /// <summary>The source answered without data; <paramref name="reasonKey"/> says what is missing.</summary>
    public DashboardPanelData NoData(string? reasonKey = null) => DashboardPanelData.NoData(Now, reasonKey);
}

/// <summary>
/// One entry of the layout as the host shows it (S61 §6.6, §9.2): the frame's title, state, message, qualifiers and footer,
/// and the content. Pure ReactiveUI, no Avalonia: <c>Views/Dashboard/DashboardPanelHost</c> binds it and the grid sizes it
/// from <see cref="ColSpan"/> and <see cref="RowSpan"/>. Its scheduling fields belong to <see cref="DashboardHost"/>.
/// </summary>
public sealed class DashboardPanelSlot : ReactiveObject, IDisposable
{
    private readonly TextLookup _text;
    private readonly CultureInfo _culture;
    private readonly TimeZoneInfo _zone;
    private readonly AuthenticatedUserInfo? _user;
    private DashboardPanel _panel;
    private DashboardPanelStatus _status;

    internal DashboardPanelSlot(DashboardPanel panel, DashboardPanelDescriptor? descriptor, IDashboardPanelContent? content,
        DashboardPanelStatus status, bool isReadable, AuthenticatedUserInfo? user, TextLookup text, CultureInfo culture,
        TimeZoneInfo zone, Func<DashboardPanelSlot, Task> retry, IDashboardPanelEditActions? editActions = null,
        DashboardSettingChoices? settingChoices = null, Action<string, Exception>? reportFailure = null)
    {
        _panel = panel;
        Descriptor = descriptor;
        Content = content;
        _status = status;
        _user = user;
        _text = text;
        _culture = culture;
        _zone = zone;
        IsReadable = isReadable;
        StrTitle = DashboardHostTexts.Title(panel, descriptor, text);
        StrRetry = DashboardHostTexts.Lookup(text, DashboardHostTexts.Retry);
        StrLoading = DashboardHostTexts.Lookup(text, DashboardHostTexts.Loading);
        StrPartial = DashboardHostTexts.Lookup(text, DashboardHostTexts.Partial);
        StrUnofficial = DashboardHostTexts.Lookup(text, DashboardHostTexts.Unofficial);
        BtRetryClicked = ReactiveCommand.CreateFromTask(() => retry(this));
        Edit = editActions is null
            ? null
            : new DashboardPanelEditBar(this, editActions, text, culture, settingChoices, reportFailure);
    }

    /// <summary>The layout entry; replaced in place when only its size changed, so the content is not read again.</summary>
    public DashboardPanel Panel
    {
        get => _panel;
        internal set
        {
            if (Equals(_panel, value)) return;
            _panel = value;
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(ColSpan));
            this.RaisePropertyChanged(nameof(RowSpan));
            Edit?.OnPanelChanged();
        }
    }

    public string Id => _panel.Id;

    /// <summary>The catalogue type; null for a type this version does not know.</summary>
    public DashboardPanelDescriptor? Descriptor { get; }

    /// <summary>The type's view-model; null when this version has no view for the type.</summary>
    public IDashboardPanelContent? Content { get; }

    /// <summary>Whether the host ever reads this panel: a known, viewable type the user's permissions admit.</summary>
    public bool IsReadable { get; }

    public int ColSpan => _panel.ColSpan;

    public int RowSpan => _panel.RowSpan;

    public DashboardPanelStatus Status
    {
        get => _status;
        internal set
        {
            if (Equals(_status, value)) return;
            _status = value;
            this.RaisePropertyChanged();
            foreach (var name in Derived) this.RaisePropertyChanged(name);
            Edit?.OnStatusChanged();
        }
    }

    public string StrTitle { get; }

    public string StrRetry { get; }

    public string StrLoading { get; }

    public string StrPartial { get; }

    public string StrUnofficial { get; }

    public bool IsLoading => _status.State == DashboardPanelState.Loading;

    public bool IsRefreshing => _status.IsRefreshing;

    public bool ShowsContent => _status.ShowsContent;

    /// <summary>A message card instead of content: empty, shadow, no access, error, unavailable.</summary>
    public bool HasMessage => _status.State is not (DashboardPanelState.Loading or DashboardPanelState.Ready);

    public bool IsError => _status.State == DashboardPanelState.Error;

    public bool IsPartial => _status.ShowsContent && _status.IsPartial;

    /// <summary>The fixed "not official" alert (§5.1): follows the data, and nothing but a new load clears it.</summary>
    public bool IsUnofficial => _status.IsUnofficial && (_status.State is DashboardPanelState.Ready or DashboardPanelState.Empty);

    public string? StateText => DashboardHostTexts.StateText(_status, Descriptor, _user, _text, _culture);

    public string? DataDateText => DashboardHostTexts.DataDateText(_status, _text, _culture, _zone);

    public bool HasDataDate => DataDateText is not null;

    /// <summary>The message card's glyph: state is shape and text, never colour alone (S39 §4.5).</summary>
    public MaterialIconKind StateIcon => _status.State switch
    {
        DashboardPanelState.Shadow => MaterialIconKind.EyeOffOutline,
        DashboardPanelState.NoAccess => MaterialIconKind.LockOutline,
        DashboardPanelState.Error => MaterialIconKind.AlertCircleOutline,
        DashboardPanelState.Unavailable => MaterialIconKind.PuzzleOutline,
        _ => MaterialIconKind.InformationOutline
    };

    /// <summary>"Try again" on the error card.</summary>
    public ReactiveCommand<RxVoid, RxVoid> BtRetryClicked { get; }

    /// <summary>The customise-mode chrome (T455, S61 §6.2); null on a host without a customise mode.</summary>
    public DashboardPanelEditBar? Edit { get; }

    // Scheduling, owned by the host.
    internal DateTimeOffset? LastStartedAt { get; set; }
    internal string? LoadedStamp { get; set; }
    internal bool InFlight { get; set; }
    internal CancellationTokenSource? Load { get; set; }

    private static readonly string[] Derived =
    [
        nameof(IsLoading), nameof(IsRefreshing), nameof(ShowsContent), nameof(HasMessage), nameof(IsError), nameof(IsPartial),
        nameof(IsUnofficial), nameof(StateText), nameof(DataDateText), nameof(HasDataDate), nameof(StateIcon)
    ];

    public void Dispose()
    {
        Load?.Cancel();
        Load?.Dispose();
        Load = null;
        BtRetryClicked.Dispose();
        Edit?.Dispose();
        (Content as IDisposable)?.Dispose();
    }
}
