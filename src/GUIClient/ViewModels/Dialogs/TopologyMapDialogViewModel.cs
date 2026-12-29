using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using ClientServices.Interfaces;
using GUIClient.Models;
using GUIClient.Navigation;
using GUIClient.Tools.Severity;
using GUIClient.Tools.Topology;
using GUIClient.ViewModels.Dialogs.Results;
using Model.Topology;
using ReactiveUI;
using ReactiveUI.Binding;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.ViewModels.Dialogs;

/// <summary>A pick-list entry: a value and the words for it.</summary>
public sealed record TopologyChoice(int? Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>A legend row: the style class the swatch takes and its label.</summary>
public sealed record TopologyLegendRow(string StyleClass, string Label);

/// <summary>
/// The network topology map (S83, M112, T713, T715, T718): the map of hosts coloured by their worst open finding, and the
/// tab where the user names locations and subnets. Every refusal the server words ("this network is already declared",
/// "the parent does not contain it") is shown as it comes. The severity filter is the shell's (<see cref="SeverityFilterState"/>).
/// </summary>
public class TopologyMapDialogViewModel : DialogViewModelBase<TopologyMapDialogResult>
{
    #region LANGUAGE

    public string StrTitle { get; } = Localizer["TopologyMap"];
    public string StrTabMap { get; } = Localizer["TopologyTabMap"];
    public string StrTabDefinitions { get; } = Localizer["TopologyTabDefinitions"];
    public string StrReload { get; } = Localizer["Reload"];
    public string StrClose { get; } = Localizer["Close"];
    public string StrZoomIn { get; } = Localizer["TopologyZoomIn"];
    public string StrZoomOut { get; } = Localizer["TopologyZoomOut"];
    public string StrZoomReset { get; } = Localizer["TopologyZoomReset"];
    public string StrExportPng { get; } = Localizer["TopologyExportPng"];
    public string StrExportSvg { get; } = Localizer["TopologyExportSvg"];
    public string StrExportCsv { get; } = Localizer["TopologyExportCsv"];
    public string StrRoutesNotCollected { get; } = Localizer["TopologyRoutesNotCollected"];
    public string StrEmpty { get; } = Localizer["TopologyEmpty"];
    public string StrHint { get; } = Localizer["TopologyCollapseHint"];
    public string StrNothingSelected { get; } = Localizer["TopologyNothingSelected"];
    public string StrLocations { get; } = Localizer["TopologyLocations"];
    public string StrSegments { get; } = Localizer["TopologySegments"];
    public string StrName { get; } = Localizer["Name"];
    public string StrDescription { get; } = Localizer["Description"];
    public string StrCidr { get; } = Localizer["TopologyCidr"];
    public string StrLocation { get; } = Localizer["TopologyLocation"];
    public string StrKind { get; } = Localizer["TopologyKind"];
    public string StrParent { get; } = Localizer["TopologyParent"];
    public string StrNew { get; } = Localizer["TopologyNew"];
    public string StrSave { get; } = Localizer["Save"];
    public string StrDelete { get; } = Localizer["Delete"];
    public string StrAutomaticGroups { get; } = Localizer["TopologyAutomaticGroups"];
    public string StrCreateFromGroup { get; } = Localizer["TopologyCreateFromGroup"];
    public string StrSegmentPanel { get; } = Localizer["TopologySegmentPanel"];
    public string StrSegmentHosts { get; } = Localizer["TopologySegmentHosts"];
    public string StrSegmentOpen { get; } = Localizer["TopologySegmentOpen"];
    public string StrSegmentWorst { get; } = Localizer["TopologySegmentWorst"];
    public string StrLegendS0 { get; } = Localizer["TopologyLegendS0"];
    public string StrLegendS1 { get; } = Localizer["TopologyLegendS1"];
    public string StrLegendS2 { get; } = Localizer["TopologyLegendS2"];
    public string StrLegendS3 { get; } = Localizer["TopologyLegendS3"];
    public string StrLegendS4 { get; } = Localizer["TopologyLegendS4"];
    public string StrLegendRouter { get; } = Localizer["TopologyLegendRouter"];
    public string StrLegendInternet { get; } = Localizer["TopologyLegendInternet"];
    public string StrLinks { get; } = Localizer["TopologyLinks"];
    public string StrLinkFrom { get; } = Localizer["TopologyLinkFrom"];
    public string StrLinkTo { get; } = Localizer["TopologyLinkTo"];
    public string StrLinkAdd { get; } = Localizer["TopologyLinkAdd"];
    public string StrLinkManual { get; } = Localizer["TopologyLinkManual"];

    #endregion

    private readonly INetworkTopologyService _service = GetService<INetworkTopologyService>();
    private readonly SeverityFilterState _filter = GetService<SeverityFilterState>();
    private readonly HashSet<string> _collapsed = new(StringComparer.Ordinal);
    private TopologyGraph _graph = new();
    private int _countVersion;

    public TopologyMapDialogViewModel()
    {
        Legend =
        [
            .. TopologyAppearance.Legend.Select(l => new TopologyLegendRow(l.StyleClass, Localizer[l.LabelKey])),
            new TopologyLegendRow(TopologyAppearance.RouterClass, Localizer["TopologyLegendRouter"]),
        ];
        KindChoices =
        [
            new TopologyChoice(0, Localizer["TopologyKindLan"]), new TopologyChoice(1, Localizer["TopologyKindDmz"]),
            new TopologyChoice(2, Localizer["TopologyKindCloud"]), new TopologyChoice(3, Localizer["TopologyKindOt"]),
            new TopologyChoice(9, Localizer["TopologyKindOther"]),
        ];
        _segmentKind = KindChoices[0];
        _segmentLocation = _segmentParent = _locationParent = NoChoice;

        BtReloadClicked = ReactiveCommand.CreateFromTask(LoadAsync);
        BtZoomInClicked = ReactiveCommand.Create(() => { Zoom *= 1.2; });
        BtZoomOutClicked = ReactiveCommand.Create(() => { Zoom /= 1.2; });
        BtZoomResetClicked = ReactiveCommand.Create(() => { ResetRequested?.Invoke(this, EventArgs.Empty); });
        BtNewLocationClicked = ReactiveCommand.Create(NewLocation);
        BtSaveLocationClicked = ReactiveCommand.CreateFromTask(SaveLocationAsync);
        BtDeleteLocationClicked = ReactiveCommand.CreateFromTask(DeleteLocationAsync, this.WhenAnyValue(vm => vm.SelectedLocationRow).Select(l => l is not null));
        BtNewSegmentClicked = ReactiveCommand.Create(NewSegment);
        BtSaveSegmentClicked = ReactiveCommand.CreateFromTask(SaveSegmentAsync);
        BtDeleteSegmentClicked = ReactiveCommand.CreateFromTask(DeleteSegmentAsync, this.WhenAnyValue(vm => vm.SelectedSegmentRow).Select(s => s is not null));
        BtCreateFromGroupClicked = ReactiveCommand.Create(CreateFromGroup, this.WhenAnyValue(vm => vm.SelectedGroup).Select(g => g is not null));
        BtAddLinkClicked = ReactiveCommand.CreateFromTask(AddLinkAsync,
            this.WhenAnyValue(vm => vm.LinkFrom, vm => vm.LinkTo, (f, t) => f?.Value is not null && t?.Value is not null && f.Value != t.Value));
        BtCloseClicked = ReactiveCommand.Create(() => Close(new TopologyMapDialogResult()));
        BtOpenHostClicked = ReactiveCommand.Create(OpenHost, this.WhenAnyValue(vm => vm.HasSelectedHost));

        // The shell's filter moves the map without another round trip.
        Observable.FromEventPattern<int>(h => _filter.Changed += h, h => _filter.Changed -= h)
            .Subscribe(_ => Dispatcher.UIThread.Post(Redraw));
        this.WhenAnyValue(vm => vm.SegmentCidr).Throttle(TimeSpan.FromMilliseconds(400))
            .Subscribe(_ => Dispatcher.UIThread.Post(RefreshMatch));
        this.WhenAnyValue(vm => vm.SelectedHostId).Subscribe(_ => RaiseSelection());

        _ = LoadAsync();
    }

    public static readonly TopologyChoice NoChoice = new(null, string.Empty);

    public event EventHandler? ResetRequested;

    #region COMMANDS

    public ReactiveCommand<RxVoid, RxVoid> BtReloadClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtZoomInClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtZoomOutClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtZoomResetClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtNewLocationClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtSaveLocationClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtDeleteLocationClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtNewSegmentClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtSaveSegmentClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtDeleteSegmentClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtCreateFromGroupClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtAddLinkClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtCloseClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtOpenHostClicked { get; }

    /// <summary>Closes the map asking the caller to open the selected host's details (its name in the side panel is the link).</summary>
    private void OpenHost()
    {
        if (SelectedHost is not { InferredRouter: false } h) return;
        Close(new TopologyMapDialogResult { Action = ResultActions.Ok, Target = new NavigationTarget(AvaliableViews.Devices, h.HostId) });
    }
    public string StrOpenHostTip { get; } = Localizer["TopologyOpenHostTip"];

    #endregion

    #region MAP

    public IReadOnlyList<TopologyLegendRow> Legend { get; }

    private TopologyLayoutResult? _layout;
    public TopologyLayoutResult? Layout { get => _layout; private set => this.RaiseAndSetIfChanged(ref _layout, value); }

    private double _zoom = 1;
    public double Zoom { get => _zoom; set => this.RaiseAndSetIfChanged(ref _zoom, Math.Clamp(value, 0.25, 4)); }

    private int? _selectedHostId;
    public int? SelectedHostId { get => _selectedHostId; set => this.RaiseAndSetIfChanged(ref _selectedHostId, value); }

    private bool _routesNotCollected;
    public bool RoutesNotCollected { get => _routesNotCollected; private set => this.RaiseAndSetIfChanged(ref _routesNotCollected, value); }

    private bool _isEmpty;
    public bool IsEmpty { get => _isEmpty; private set => this.RaiseAndSetIfChanged(ref _isEmpty, value); }

    public TopologyHostNode? SelectedHost => SelectedHostId is { } id ? _graph.Hosts.FirstOrDefault(h => h.HostId == id) : null;

    public bool HasSelectedHost => SelectedHost is { InferredRouter: false };

    public string SelectedHostText
    {
        get
        {
            if (SelectedHost is not { } h) return string.Empty;
            var text = string.IsNullOrWhiteSpace(h.Ip) || h.Ip == h.Name ? h.Name : $"{h.Name} ({h.Ip})";
            if (h.InferredRouter) return text;
            text += $" — {h.OpenFindings} {Localizer["TopologyOpenFindings"]}";
            return h.InternetFacing ? $"{text} — {Localizer["TopologyInternetFacing"]}" : text;
        }
    }

    public string SelectedHostClass => SelectedHost is { } h ? TopologyAppearance.HostClass(h) : "s0";

    // The per-subnet panel (T718): the box of the selected host.
    public bool HasSegmentPanel => SelectedHost is { } h && _graph.Containers.Any(c => c.Key == h.ContainerKey);

    public string SegmentPanelTitle => SelectedHost is { } h ? _graph.Containers.FirstOrDefault(c => c.Key == h.ContainerKey) is { } c
        ? TopologyLayout.TitleOf(c) : string.Empty : string.Empty;

    public TopologyBoxSummary SegmentSummary => SelectedHost is { } h ? TopologyPresentation.Summarize(_graph, h.ContainerKey) : new(0, 0, 0);
    public string SegmentHosts => SegmentSummary.Hosts.ToString();
    public string SegmentOpen => SegmentSummary.OpenFindings.ToString();
    public string SegmentWorstText => Localizer[TopologyAppearance.Legend[SegmentSummary.WorstSeverity].LabelKey];
    public string SegmentWorstClass => SeverityScale.SeverityClass(SegmentSummary.WorstSeverity);

    private void RaiseSelection()
    {
        foreach (var n in new[]
                 {
                     nameof(SelectedHost), nameof(HasSelectedHost), nameof(SelectedHostText), nameof(SelectedHostClass), nameof(HasSegmentPanel),
                     nameof(SegmentPanelTitle), nameof(SegmentSummary), nameof(SegmentHosts), nameof(SegmentOpen), nameof(SegmentWorstText),
                     nameof(SegmentWorstClass)
                 })
            this.RaisePropertyChanged(n);
    }

    /// <summary>A click on a box title collapses or expands it.</summary>
    public void ToggleBox(string key)
    {
        if (!_collapsed.Remove(key)) _collapsed.Add(key);
        Redraw();
    }

    public TopologyGraph CurrentGraph => _graph;

    public string BuildCsv() => TopologyExport.ToCsv(_graph);

    public string BuildSvg(Func<string, string> colourOf) =>
        TopologyExport.ToSvg(TopologyLayout.Layout(TopologyPresentation.Visible(_graph, _filter, _collapsed)), colourOf);

    private void Redraw()
    {
        var visible = TopologyPresentation.Visible(_graph, _filter, _collapsed);
        Layout = TopologyLayout.Layout(visible);
        IsEmpty = _graph.Hosts.All(h => h.InferredRouter);
        RoutesNotCollected = !_graph.RoutesCollected && !IsEmpty;
        RaiseSelection();
    }

    #endregion

    #region DEFINITIONS

    public ObservableCollection<NetworkLocationDto> Locations { get; } = [];
    public ObservableCollection<NetworkSegmentDto> Segments { get; } = [];
    public ObservableCollection<TopologyChoice> LocationChoices { get; } = [NoChoice];
    public ObservableCollection<TopologyChoice> SegmentChoices { get; } = [NoChoice];
    public ObservableCollection<TopologyChoice> LocationParentChoices { get; } = [NoChoice];
    public ObservableCollection<TopologyContainer> AutomaticGroups { get; } = [];
    public ObservableCollection<TopologyChoice> LinkChoices { get; } = [];
    public IReadOnlyList<TopologyChoice> KindChoices { get; }

    private NetworkLocationDto? _selectedLocationRow;
    public NetworkLocationDto? SelectedLocationRow
    {
        get => _selectedLocationRow;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedLocationRow, value);
            if (value is null) return;
            LocationName = value.Name;
            LocationDescription = value.Description ?? string.Empty;
            LocationParent = LocationParentChoices.FirstOrDefault(c => c.Value == value.ParentId) ?? NoChoice;
        }
    }

    private string _locationName = string.Empty;
    public string LocationName { get => _locationName; set => this.RaiseAndSetIfChanged(ref _locationName, value); }

    private string _locationDescription = string.Empty;
    public string LocationDescription { get => _locationDescription; set => this.RaiseAndSetIfChanged(ref _locationDescription, value); }

    private TopologyChoice _locationParent;
    public TopologyChoice LocationParent { get => _locationParent; set => this.RaiseAndSetIfChanged(ref _locationParent, value ?? NoChoice); }

    private NetworkSegmentDto? _selectedSegmentRow;
    public NetworkSegmentDto? SelectedSegmentRow
    {
        get => _selectedSegmentRow;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedSegmentRow, value);
            if (value is null) return;
            SegmentName = value.Name;
            SegmentCidr = value.Cidr;
            SegmentKind = KindChoices.FirstOrDefault(k => k.Value == value.Kind) ?? KindChoices[0];
            SegmentLocation = LocationChoices.FirstOrDefault(c => c.Value == value.LocationId) ?? NoChoice;
            SegmentParent = SegmentChoices.FirstOrDefault(c => c.Value == value.ParentId) ?? NoChoice;
        }
    }

    private string _segmentName = string.Empty;
    public string SegmentName { get => _segmentName; set => this.RaiseAndSetIfChanged(ref _segmentName, value); }

    private string _segmentCidr = string.Empty;
    public string SegmentCidr { get => _segmentCidr; set => this.RaiseAndSetIfChanged(ref _segmentCidr, value); }

    private TopologyChoice _segmentKind;
    public TopologyChoice SegmentKind { get => _segmentKind; set => this.RaiseAndSetIfChanged(ref _segmentKind, value ?? KindChoices[0]); }

    private TopologyChoice _segmentLocation;
    public TopologyChoice SegmentLocation { get => _segmentLocation; set => this.RaiseAndSetIfChanged(ref _segmentLocation, value ?? NoChoice); }

    private TopologyChoice _segmentParent;
    public TopologyChoice SegmentParent { get => _segmentParent; set => this.RaiseAndSetIfChanged(ref _segmentParent, value ?? NoChoice); }

    private string _matchText = string.Empty;

    /// <summary>"N hosts matched" for the CIDR being typed, empty when it does not parse (the server answers 0 or refuses).</summary>
    public string MatchText { get => _matchText; private set => this.RaiseAndSetIfChanged(ref _matchText, value); }

    private TopologyContainer? _selectedGroup;
    public TopologyContainer? SelectedGroup { get => _selectedGroup; set => this.RaiseAndSetIfChanged(ref _selectedGroup, value); }

    private TopologyChoice? _linkFrom;
    public TopologyChoice? LinkFrom { get => _linkFrom; set => this.RaiseAndSetIfChanged(ref _linkFrom, value); }

    private TopologyChoice? _linkTo;
    public TopologyChoice? LinkTo { get => _linkTo; set => this.RaiseAndSetIfChanged(ref _linkTo, value); }

    private void NewLocation()
    {
        _selectedLocationRow = null;
        this.RaisePropertyChanged(nameof(SelectedLocationRow));
        LocationName = LocationDescription = string.Empty;
        LocationParent = NoChoice;
    }

    private void NewSegment()
    {
        _selectedSegmentRow = null;
        this.RaisePropertyChanged(nameof(SelectedSegmentRow));
        SegmentName = SegmentCidr = string.Empty;
        SegmentKind = KindChoices[0];
        SegmentLocation = SegmentParent = NoChoice;
    }

    /// <summary>An automatic group becomes a declared subnet to name: the form takes its network.</summary>
    private void CreateFromGroup()
    {
        if (SelectedGroup?.Cidr is not { } cidr) return;
        NewSegment();
        SegmentCidr = cidr;
        SegmentName = cidr;
    }

    private async void RefreshMatch() => await RefreshMatchAsync();

    private async Task RefreshMatchAsync()
    {
        var cidr = SegmentCidr.Trim();
        var version = ++_countVersion;
        if (cidr.Length == 0) { MatchText = string.Empty; return; }

        try
        {
            var count = await _service.CountHostsInAsync(cidr);
            // A slower answer for an older text must not overwrite the one for what is typed now.
            if (version == _countVersion) MatchText = $"{count} {Localizer["TopologyHostsMatched"]}";
        }
        catch (Exception ex)
        {
            Logger.Debug("Topology match count refused: {Message}", ex.Message);
            if (version == _countVersion) MatchText = string.Empty;
        }
    }

    private Task SaveLocationAsync() => RunAsync(string.Empty, async () =>
    {
        var request = new NetworkLocationRequest
        {
            Name = LocationName.Trim(), Description = string.IsNullOrWhiteSpace(LocationDescription) ? null : LocationDescription.Trim(),
            ParentId = LocationParent.Value
        };
        if (SelectedLocationRow is { } row) await _service.UpdateLocationAsync(row.Id, request);
        else await _service.CreateLocationAsync(request);
        await LoadAsync();
    });

    private Task DeleteLocationAsync() => RunAsync(string.Empty, async () =>
    {
        if (SelectedLocationRow is not { } row) return;
        await _service.DeleteLocationAsync(row.Id);
        NewLocation();
        await LoadAsync();
    });

    private Task SaveSegmentAsync() => RunAsync(string.Empty, async () =>
    {
        var request = new NetworkSegmentRequest
        {
            Name = SegmentName.Trim(), Cidr = SegmentCidr.Trim(), Kind = SegmentKind.Value ?? 0,
            LocationId = SegmentLocation.Value, ParentId = SegmentParent.Value
        };
        if (SelectedSegmentRow is { } row) await _service.UpdateSegmentAsync(row.Id, request);
        else await _service.CreateSegmentAsync(request);
        await LoadAsync();
    });

    private Task DeleteSegmentAsync() => RunAsync(string.Empty, async () =>
    {
        if (SelectedSegmentRow is not { } row) return;
        await _service.DeleteSegmentAsync(row.Id);
        NewSegment();
        await LoadAsync();
    });

    private Task AddLinkAsync() => RunAsync(string.Empty, async () =>
    {
        if (LinkFrom?.Value is not { } from || LinkTo?.Value is not { } to) return;
        await _service.CreateLinkAsync(new NetworkLinkRequest { FromSegmentId = from, ToSegmentId = to });
        await LoadAsync();
    });

    #endregion

    private async Task LoadAsync()
    {
        await RunAsync(string.Empty, async () =>
        {
            _graph = await _service.GetGraphAsync();
            var locations = await _service.GetLocationsAsync();
            var segments = await _service.GetSegmentsAsync();

            Replace(Locations, locations);
            Replace(Segments, segments);
            Replace(LocationChoices, [NoChoice, .. locations.Select(l => new TopologyChoice(l.Id, l.Name))]);
            Replace(LocationParentChoices, [NoChoice, .. locations.Select(l => new TopologyChoice(l.Id, l.Name))]);
            Replace(SegmentChoices, [NoChoice, .. segments.Select(s => new TopologyChoice(s.Id, $"{s.Name} {s.Cidr}".Trim()))]);
            Replace(LinkChoices, segments.Select(s => new TopologyChoice(s.Id, $"{s.Name} {s.Cidr}".Trim())));
            Replace(AutomaticGroups, _graph.Containers.Where(c => c.Automatic && c.Cidr is not null));

            _collapsed.RemoveWhere(k => _graph.Containers.All(c => c.Key != k));
            Redraw();
        });
    }

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var item in items) target.Add(item);
    }
}
