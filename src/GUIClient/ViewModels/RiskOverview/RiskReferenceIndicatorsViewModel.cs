using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Tools.RiskIndex;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.ViewModels.RiskOverview;

/// <summary>
/// "Indicadores de referência — fora do ICR" (S40 §5.2.4, S61 §5.1, §5.3; T448): the vendors' own readings beside the
/// index, each with its source and the date of its reading, never part of the number. It reads <c>GET /RiskIndex/Indicators</c>
/// on its own, so it also shows in the shadow pilot (P-1) under the fixed "not yet official" alert. Self-contained: its own
/// read, cancellation and states; the wording is <see cref="ReferenceIndicatorFormatter"/>'s.
/// </summary>
public class RiskReferenceIndicatorsViewModel : ViewModelBase
{
    #region LANGUAGE

    public string StrTitle { get; } = Localizer["RiskReferenceTitle"];
    public string StrOutsideNote { get; } = Localizer["RiskReferenceOutsideNote"];
    public string StrUnofficial { get; } = Localizer["RiskReferenceUnofficialMSG"];
    public string StrStale { get; } = Localizer["RiskReferenceStale"];
    public string StrRetry { get; } = Localizer["RiskOverviewRetry"];

    #endregion

    private static TextLookup Text => RiskHeadlineViewModel.Text;

    private IRiskIndexService RiskIndexService { get; } = GetService<IRiskIndexService>();

    private string? _node;
    private DateOnly? _date;
    private CancellationTokenSource? _read;
    private int _generation;

    public RiskReferenceIndicatorsViewModel()
    {
        BtRetryClicked = ReactiveCommand.CreateFromTask(ReadAsync);
    }

    public ReactiveCommand<RxVoid, RxVoid> BtRetryClicked { get; }

    #region PROPERTIES

    private ReferenceStripView _view = ReferenceStripView.Hidden;

    /// <summary>The strip's state; every property the view binds derives from it.</summary>
    public ReferenceStripView View
    {
        get => _view;
        private set
        {
            this.RaiseAndSetIfChanged(ref _view, value);
            this.RaisePropertyChanged(nameof(IsActive));
            this.RaisePropertyChanged(nameof(Items));
            this.RaisePropertyChanged(nameof(ShowsItems));
            this.RaisePropertyChanged(nameof(ShowsUnofficialAlert));
            this.RaisePropertyChanged(nameof(HasMessage));
            this.RaisePropertyChanged(nameof(Message));
            this.RaisePropertyChanged(nameof(HasError));
            IsBusy = value.IsLoading;
        }
    }

    /// <summary>The strip is on screen: something was read, is being read, or failed — never before the page's first load.</summary>
    public bool IsActive => View.IsVisible;

    public IReadOnlyList<ReferenceIndicatorItem> Items => View.Items;

    public bool ShowsItems => View.ShowsItems;

    /// <summary>The fixed alert of S61 §5.1 (P-1): text and glyph, never dismissable, gone once the index is published.</summary>
    public bool ShowsUnofficialAlert => View.ShowsUnofficialAlert;

    public bool HasMessage => View.HasMessage;

    public string? Message => View.Message;

    public bool HasError => View.HasError;

    #endregion

    /// <summary>Hides the strip and drops any read in flight.</summary>
    public void Clear()
    {
        _generation++;
        _read?.Cancel();
        _node = null;
        _date = null;
        View = ReferenceStripView.Hidden;
    }

    /// <summary>"Meu escopo" (§5.1): readings belong to a node, so the strip asks to open one of the scope's entities.</summary>
    public void ShowMyScope()
    {
        Clear();
        View = ReferenceIndicatorFormatter.MyScope(Text);
    }

    /// <summary>
    /// Reads the indicators of <paramref name="node"/> (null: the organization, the server's default) as of
    /// <paramref name="date"/> (null: the latest readings). The previous node's readings leave the screen at once.
    /// </summary>
    public Task LoadAsync(string? node, DateOnly? date)
    {
        _node = node;
        _date = date;
        return ReadAsync();
    }

    private async Task ReadAsync()
    {
        var generation = ++_generation;
        _read?.Cancel();
        var source = new CancellationTokenSource();
        _read = source;
        var token = source.Token;
        View = ReferenceStripView.Loading;
        try
        {
            var response = await RiskIndexService.GetIndicatorsAsync(_node, _date, token);
            if (generation != _generation || token.IsCancellationRequested) return;
            View = ReferenceIndicatorFormatter.FromResponse(response, Text, CultureInfo.CurrentCulture, TimeZoneInfo.Local);
        }
        catch (Exception ex) when (generation == _generation && !token.IsCancellationRequested)
        {
            Logger.Error(ex, "Error loading the risk index reference indicators");
            View = ReferenceIndicatorFormatter.FromFailure(ex, Text);
        }
        catch (Exception ex)
        {
            Logger.Debug("A superseded read of the reference indicators ended: {Message}", ex.Message);
        }
    }
}
