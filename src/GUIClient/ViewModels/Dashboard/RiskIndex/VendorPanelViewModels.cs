using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Tools.Dashboard;
using GUIClient.Tools.RiskIndex;
using ReactiveUI;

namespace GUIClient.ViewModels.Dashboard.RiskIndex;

/// <summary>
/// <c>vendor.v1cri</c> (S61 §5.2, §5.6, §6.3; T459): one Vision One connection's CRI on the vendor's scale, its level, its
/// three categories, and the CRI's own series — NetRisk's record of the daily posture sync, since T461 found no history
/// route; under two readings the panel says when it started. Never the ICR's series, band or colour. Avalonia-free for
/// <c>GUIClient.Tests</c>: the chart is drawn by <c>VisionOneCriChartPanelViewModel</c> from <see cref="OnSeriesChanged"/>,
/// and the states around the content (§6.6) are the host's, from what <see cref="LoadAsync"/> returns or throws.
/// </summary>
public class VisionOneCriPanelViewModel : ReactiveObject, IDashboardPanelContent, IDisposable
{
    private readonly IRiskIndexService _service;
    private readonly TextLookup _text;
    private readonly CultureInfo _culture;
    private VisionOneCriCard? _card;
    private ReferenceSeries? _series;

    public VisionOneCriPanelViewModel(IRiskIndexService service, TextLookup text, CultureInfo culture)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _text = text ?? throw new ArgumentNullException(nameof(text));
        _culture = culture ?? throw new ArgumentNullException(nameof(culture));
    }

    /// <summary>The reading's card; null while the panel shows an empty state instead.</summary>
    public VisionOneCriCard? Card
    {
        get => _card;
        private set
        {
            this.RaiseAndSetIfChanged(ref _card, value);
            this.RaisePropertyChanged(nameof(HasCard));
            this.RaisePropertyChanged(nameof(Parts));
            this.RaisePropertyChanged(nameof(HasConnectionName));
        }
    }

    public bool HasCard => _card is not null;

    /// <summary>Exposure, Attack and Security Configuration, in the vendor's order.</summary>
    public IReadOnlyList<ReferencePartRow> Parts => _card?.Parts ?? [];

    public bool HasConnectionName => !string.IsNullOrWhiteSpace(_card?.ConnectionName);

    /// <summary>The CRI's own series over the configured window; null while the panel shows an empty state.</summary>
    public ReferenceSeries? Series
    {
        get => _series;
        private set
        {
            this.RaiseAndSetIfChanged(ref _series, value);
            this.RaisePropertyChanged(nameof(HasChart));
            this.RaisePropertyChanged(nameof(SeriesNote));
            this.RaisePropertyChanged(nameof(HasSeriesNote));
        }
    }

    /// <summary>Two days carry a reading: the series is drawn.</summary>
    public bool HasChart => _series?.HasChart ?? false;

    /// <summary>"Series recorded since ‹date›: the vendor keeps no history", before the series has two readings.</summary>
    public string? SeriesNote => _series?.StartedNote;

    public bool HasSeriesNote => SeriesNote is not null;

    public async Task<DashboardPanelData> LoadAsync(DashboardPanelLoad load, CancellationToken cancellationToken)
    {
        var read = await DashboardVendorReads.VisionOneCriAsync(load, _service, cancellationToken);
        if (read.Indicator is { } indicator)
        {
            Card = ReferenceIndicatorFormatter.VisionOneCri(indicator, _text, _culture);
            Series = ReferenceIndicatorFormatter.Series(read.History, indicator.ReadAtUtc, _text, _culture);
        }
        else
        {
            // An empty answer leaves nothing of the previous reading behind: the host shows the reason instead.
            Card = null;
            Series = null;
        }

        OnSeriesChanged(Series);
        return read.Data;
    }

    /// <summary>Called after every load with the series now shown (null when none): where the chart is drawn.</summary>
    protected virtual void OnSeriesChanged(ReferenceSeries? series)
    {
    }

    public virtual void Dispose() => GC.SuppressFinalize(this);
}

/// <summary>
/// <c>vendor.indicators</c> (S61 §5.1, §6.3; T459): the reference indicators other than the Vision One CRI — SecurityScorecard
/// rating, Tenable CES, Vision One feature adoption and attack intensity, asset-group subindex — each named by its source
/// and dated by its reading, at the configured node. Beside the index, never part of it: no band, no comparison.
/// </summary>
public sealed class ReferenceIndicatorsPanelViewModel : ReactiveObject, IDashboardPanelContent
{
    private readonly IRiskIndexService _service;
    private readonly TextLookup _text;
    private readonly CultureInfo _culture;
    private readonly TimeZoneInfo _zone;
    private IReadOnlyList<ReferenceIndicatorRow> _rows = [];

    public ReferenceIndicatorsPanelViewModel(IRiskIndexService service, TextLookup text, CultureInfo culture, TimeZoneInfo zone)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _text = text ?? throw new ArgumentNullException(nameof(text));
        _culture = culture ?? throw new ArgumentNullException(nameof(culture));
        _zone = zone ?? throw new ArgumentNullException(nameof(zone));
    }

    /// <summary>The readings in the strip's order; empty while the panel shows an empty state.</summary>
    public IReadOnlyList<ReferenceIndicatorRow> Rows
    {
        get => _rows;
        private set => this.RaiseAndSetIfChanged(ref _rows, value);
    }

    public async Task<DashboardPanelData> LoadAsync(DashboardPanelLoad load, CancellationToken cancellationToken)
    {
        var read = await DashboardVendorReads.OtherIndicatorsAsync(load, _service, cancellationToken);
        Rows = read.Data.HasData ? ReferenceIndicatorFormatter.Rows(read.Indicators, _text, _culture, _zone) : [];
        return read.Data;
    }
}
