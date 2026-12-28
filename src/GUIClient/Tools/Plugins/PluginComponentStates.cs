using System.Collections.Generic;
using System.Linq;
using Material.Icons;
using Model.Plugins;
using ReactiveUI;

namespace GUIClient.Tools.Plugins;

/// <summary>
/// One component of a plugin window as the host draws it (S79 D4.2, T618): one class per kind, one template per class in
/// <c>PluginWindow.axaml</c>. Holds text, numbers and names of host classes, and nothing the plugin could style or run.
/// </summary>
public abstract class PluginComponentState(PluginUiComponentView view) : ReactiveObject
{
    public string? Title => view.Title;

    public bool HasTitle => !string.IsNullOrWhiteSpace(view.Title);

    /// <summary>The source whose answer this draws, or null when the manifest says it all.</summary>
    public string? SourceId => view.SourceId;

    /// <summary>A tab needs a name: the host's word where the manifest gives the component no title.</summary>
    public bool IsUntitledTable => !HasTitle && view.Kind == PluginUiComponentKind.Table;

    public bool IsUntitledChart => !HasTitle && view.Kind == PluginUiComponentKind.Chart;

    protected PluginUiComponentView View => view;

    /// <summary>Draws the source's answer; null when there is none, which clears what was drawn.</summary>
    public virtual void Show(PluginQueryResultView? answer)
    {
    }
}

public sealed class PluginTextState(PluginUiComponentView view) : PluginComponentState(view)
{
    public string Text => View.Text ?? string.Empty;
}

/// <summary>Built only for a link <see cref="PluginLinkPolicy"/> admits.</summary>
public sealed class PluginLinkState(PluginUiComponentView view, string url) : PluginComponentState(view)
{
    /// <summary>The label, or the address itself when the plugin gave none.</summary>
    public string Label => string.IsNullOrWhiteSpace(View.Label) ? Url : View.Label;

    /// <summary>Shown as the tooltip, so where the link goes never depends on what its label says.</summary>
    public string Url { get; } = url;
}

public sealed class PluginFiltersState(PluginUiComponentView view) : PluginComponentState(view)
{
    public IReadOnlyList<PluginFieldState> Fields { get; } = view.Fields.Select(PluginFieldState.ForFilter).ToList();
}

/// <summary>One number and its label.</summary>
public sealed record PluginMetricTile(string Label, string Value, MaterialIconKind Icon, string? IconClass)
{
    public bool HasIcon => IconClass is not null;
}

public sealed class PluginMetricsState(PluginUiComponentView view, PluginTextContext context) : PluginComponentState(view)
{
    private IReadOnlyList<PluginMetricTile> _tiles = [];

    public IReadOnlyList<PluginMetricTile> Tiles
    {
        get => _tiles;
        private set => this.RaiseAndSetIfChanged(ref _tiles, value);
    }

    public override void Show(PluginQueryResultView? answer) =>
        Tiles = (answer?.Metrics ?? []).Select(m => new PluginMetricTile(m.Label,
            m.Value is not { } value ? NoValue
            : m.IsPercent ? PluginCellFormatter.Percent(value, context.Culture)
            : PluginCellFormatter.Number(value, context.Culture),
            PluginToneClassMap.Icon(m.Tone), PluginToneClassMap.IconClass(m.Tone))).ToList();

    /// <summary>A tile with no number still shows its label, so it needs something under it that is not a number.</summary>
    private const string NoValue = "–";
}

public sealed record PluginDetailLine(string Label, PluginCell Cell);

public sealed class PluginDetailState(PluginUiComponentView view, PluginTextContext context) : PluginComponentState(view)
{
    private IReadOnlyList<PluginDetailLine> _lines = [];

    public IReadOnlyList<PluginDetailLine> Lines
    {
        get => _lines;
        private set
        {
            this.RaiseAndSetIfChanged(ref _lines, value);
            this.RaisePropertyChanged(nameof(IsEmpty));
        }
    }

    public bool IsEmpty => Lines.Count == 0;

    public override void Show(PluginQueryResultView? answer) =>
        Lines = (answer?.Row ?? []).Select(f =>
            new PluginDetailLine(f.Label, PluginCellFormatter.Format(f.Format, f.Value, context))).ToList();
}

/// <summary>One row, its cells in the declared order of the columns.</summary>
public sealed record PluginTableRow(IReadOnlyList<PluginCell> Cells, string? ActionValue);

public sealed class PluginTableState(PluginUiComponentView view, PluginTextContext context) : PluginComponentState(view)
{
    private IReadOnlyList<PluginTableRow> _rows = [];
    private PluginTableRow? _selected;

    public IReadOnlyList<PluginUiColumnView> Columns => View.Columns;

    public IReadOnlyList<PluginRowComparer> Comparers { get; } =
        view.Columns.Select((_, i) => new PluginRowComparer(i, context.Culture)).ToList();

    public IReadOnlyList<PluginTableRow> Rows
    {
        get => _rows;
        private set
        {
            this.RaiseAndSetIfChanged(ref _rows, value);
            this.RaisePropertyChanged(nameof(IsEmpty));
        }
    }

    public bool IsEmpty => Rows.Count == 0;

    /// <summary>Whether this table's rows open a window at all.</summary>
    public bool HasRowAction => View.RowAction is not null;

    public PluginTableRow? Selected
    {
        get => _selected;
        set
        {
            this.RaiseAndSetIfChanged(ref _selected, value);
            this.RaisePropertyChanged(nameof(IsOpenEnabled));
        }
    }

    public bool IsOpenEnabled => OpenedBy(Selected) is not null;

    /// <summary>The window a row opens and the parameter it passes; null when it opens none, such as a row with no value.</summary>
    public (string WindowId, IReadOnlyDictionary<string, string> Parameters)? OpenedBy(PluginTableRow? row) =>
        View.RowAction is { } action && !string.IsNullOrEmpty(row?.ActionValue)
            ? (action.WindowId, new Dictionary<string, string> { [action.Parameter] = row.ActionValue })
            : null;

    public override void Show(PluginQueryResultView? answer)
    {
        Selected = null;
        Rows = (answer?.Rows ?? []).Select(r => new PluginTableRow(
            View.Columns.Select(c => PluginCellFormatter.Format(c.Format, r.Values.GetValueOrDefault(c.Key), context)).ToList(),
            r.ActionValue)).ToList();
    }
}

public sealed class PluginChartState(PluginUiComponentView view, PluginTextContext context) : PluginComponentState(view)
{
    private PluginChartData _data = new(view.Chart ?? PluginUiChartKind.Bar, [], []);

    public PluginChartData Data
    {
        get => _data;
        private set
        {
            this.RaiseAndSetIfChanged(ref _data, value);
            this.RaisePropertyChanged(nameof(IsEmpty));
        }
    }

    public bool IsEmpty => Data.IsEmpty;

    public override void Show(PluginQueryResultView? answer) =>
        Data = PluginChartData.Build(View.Chart ?? PluginUiChartKind.Bar, answer?.Series, context.Localize("PluginChartOther"));
}
