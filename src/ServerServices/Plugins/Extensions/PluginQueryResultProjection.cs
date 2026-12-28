using System.Globalization;
using System.Text.Json;
using Contracts.Extensions;
using Contracts.Importers;
using Model.Plugins;
using ServerServices.Plugins.Manifest;

namespace ServerServices.Plugins.Extensions;

/// <summary>
/// Turns what a plugin answered into what the desktop may draw (S79 D4.2, D4.6 step 5): only the parts the source's
/// components draw, only declared columns, each value read by its declared format, every text cleaned and cut, the whole at
/// most <see cref="MaxRows"/> rows and <see cref="MaxBytes"/> bytes. A value that does not fit is left out, never guessed.
///
/// <para>The collections are the plugin's own and may be computed as they are read, so this runs inside the query's time
/// and its guard, and never reads further than its caps.</para>
/// Pure; proven by <c>PluginQueryResultProjectionTest</c>.
/// </summary>
internal static class PluginQueryResultProjection
{
    public const int MaxRows = 1000;
    public const int MaxBytes = 1024 * 1024;
    public const int MaxDetailFields = 40;

    /// <summary>The host palette has six series colours, and a seventh series would repeat one.</summary>
    public const int MaxSeries = 6;

    private const int TextCap = PluginManifestReader.DescriptionCap;
    private const int MessageCap = PluginManifestReader.HelpCap;
    private const int LabelCap = PluginManifestReader.LabelCap;

    /// <param name="components">The components of the window that draw the source.</param>
    /// <param name="culture">The caller's, for the labels the manifest declares.</param>
    public static PluginQueryResultView Project(PluginQueryResult? result, IReadOnlyCollection<PluginManifestComponent> components,
        CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(result);
        var view = new PluginQueryResultView { Outcome = PluginQueryOutcome.Ok, Message = PluginText.Sanitize(result.Message, MessageCap) };
        var budget = new Budget();

        var tables = components.Where(c => c.Kind == "table").ToList();
        if (tables.Count > 0) view.Rows = Rows(result.Rows, tables, budget);
        if (components.Any(c => c.Kind == "detail")) view.Row = Detail(result.Row, budget);
        if (components.Where(c => c.Kind == "metrics").ToList() is { Count: > 0 } metrics)
            view.Metrics = Metrics(result.Metrics, metrics.SelectMany(c => c.Metrics).DistinctBy(m => m.Key).ToList(), culture, budget);
        if (components.Any(c => c.Kind == "chart")) view.Series = Series(result.Series, budget);

        view.Truncated = budget.Truncated;
        return view;
    }

    private static List<PluginRowView> Rows(IReadOnlyList<PluginRow>? rows, List<PluginManifestComponent> tables, Budget budget)
    {
        // Two tables over one source may declare the same key; the first declaration's format reads it.
        var columns = tables.SelectMany(t => t.Columns).DistinctBy(c => c.Key)
            .Select(c => (c.Key, Format: PluginUiCatalogProjection.Word<PluginUiFormat>(c.Format))).ToList();
        var opens = tables.Any(t => t.RowAction is not null);
        var projected = new List<PluginRowView>();

        foreach (var row in Bounded(rows, MaxRows, budget))
        {
            var view = new PluginRowView { ActionValue = opens ? ActionValue(row.ActionValue) : null };
            foreach (var (key, format) in columns)
                if (row.Values.TryGetValue(key, out var value) && Value(value, format) is { } typed)
                    view.Values[key] = typed;

            if (!budget.Take(view)) break;
            projected.Add(view);
        }

        return projected;
    }

    private static List<PluginDetailFieldView> Detail(IReadOnlyList<PluginDetailField>? fields, Budget budget)
    {
        var projected = new List<PluginDetailFieldView>();
        foreach (var field in Bounded(fields, MaxDetailFields, budget))
        {
            if (PluginText.Sanitize(field.Label, LabelCap) is not { } label) continue;
            var format = Enum.IsDefined(field.Format) ? (PluginUiFormat)(int)field.Format : PluginUiFormat.Text;
            var view = new PluginDetailFieldView { Label = label, Format = format, Value = Value(field.Value, format) };
            if (!budget.Take(view)) break;
            projected.Add(view);
        }

        return projected;
    }

    /// <summary>Declared metrics in their declared order; where none is declared, the plugin's own, up to the cap.</summary>
    private static List<PluginMetricView> Metrics(IReadOnlyList<PluginMetric>? metrics, List<PluginManifestMetric> declared,
        CultureInfo culture, Budget budget)
    {
        // Looked through once and no further than a plugin that answers what it declared can need.
        var answered = Bounded(metrics, Math.Max(PluginManifestReader.MaxMetrics, declared.Count), budget).ToList();
        if (declared.Count == 0)
            return answered.Select(m => Metric(PluginText.Sanitize(m.Label, LabelCap), m, null)).OfType<PluginMetricView>()
                .TakeWhile(budget.Take).ToList();

        return declared.Select(d => answered.FirstOrDefault(m => m.Key == d.Key) is { } metric ? (d, metric) : default)
            .Where(pair => pair.metric is not null)
            .Select(pair => Metric(PluginUiCatalogProjection.Text(pair.d.Label, culture), pair.metric, pair.d)).OfType<PluginMetricView>().TakeWhile(budget.Take).ToList();
    }

    private static PluginMetricView? Metric(string? label, PluginMetric metric, PluginManifestMetric? declared) => label is null
        ? null
        : new PluginMetricView
        {
            Label = label, Value = Finite(metric.Value), IsPercent = metric.IsPercent,
            Tone = Tone(metric.Tone) ?? (declared?.Tone is { } tone ? PluginUiCatalogProjection.Word<PluginUiTone>(tone) : PluginUiTone.Neutral)
        };

    private static List<PluginSeriesView> Series(IReadOnlyList<PluginSeries>? series, Budget budget)
    {
        var projected = new List<PluginSeriesView>();
        var points = MaxRows;
        foreach (var one in Bounded(series, MaxSeries, budget))
        {
            var view = new PluginSeriesView { Name = PluginText.Sanitize(one.Name, LabelCap) ?? string.Empty };
            foreach (var point in Bounded(one.Points, points, budget))
            {
                if (PluginText.Sanitize(point.Label, LabelCap) is not { } label || Finite(point.Value) is not { } value) continue;
                view.Points.Add(new PluginPointView { Label = label, Value = value });
            }

            points -= view.Points.Count;
            if (!budget.Take(view)) break;
            projected.Add(view);
        }

        return projected;
    }

    /// <summary>The one member <paramref name="format"/> reads, or null when the plugin gave another or none.</summary>
    internal static PluginValueView? Value(PluginValue? value, PluginUiFormat format) => value is null ? null : format switch
    {
        PluginUiFormat.Text => PluginText.Sanitize(value.Text, TextCap) is { } text ? new PluginValueView { Text = text } : null,
        PluginUiFormat.Status => PluginText.Sanitize(value.Text, LabelCap) is { } status
            ? new PluginValueView { Text = status, Tone = Tone(value.Tone) ?? PluginUiTone.Neutral }
            : null,
        PluginUiFormat.Number or PluginUiFormat.Percent => Finite(value.Number) is { } number ? new PluginValueView { Number = number } : null,
        PluginUiFormat.Date or PluginUiFormat.DateTime => value.Date is { } date
            ? new PluginValueView { Date = date.Kind == DateTimeKind.Local ? date.ToUniversalTime() : DateTime.SpecifyKind(date, DateTimeKind.Utc) }
            : null,
        PluginUiFormat.Severity => value.Severity is { } severity && Enum.IsDefined<NormalizedSeverity>(severity)
            ? new PluginValueView { Severity = (int)severity }
            : null,
        PluginUiFormat.Boolean => value.Flag is { } flag ? new PluginValueView { Flag = flag } : null,
        _ => null
    };

    /// <summary>As the plugin gave it, or not at all: a cleaned or cut id would name another record.</summary>
    private static string? ActionValue(string? value) => string.IsNullOrEmpty(value) ? null : PluginQueryInputRules.Plain(value);

    /// <summary>JSON has no number for these, and neither has a chart.</summary>
    private static double? Finite(double? value) => value is { } number && double.IsFinite(number) ? number : null;

    private static PluginUiTone? Tone(PluginTone? tone) =>
        tone is { } known && Enum.IsDefined(known) ? (PluginUiTone)(int)known : null;

    /// <summary>The first <paramref name="max"/> items that are not null, noting when there were more.</summary>
    private static IEnumerable<T> Bounded<T>(IEnumerable<T?>? items, int max, Budget budget) where T : class
    {
        if (items is null) yield break;

        var seen = 0;
        foreach (var item in items)
        {
            if (seen++ == max)
            {
                budget.Truncated = true;
                yield break;
            }

            if (item is not null) yield return item;
        }
    }

    /// <summary>The bytes left of <see cref="MaxBytes"/>, counted as the answer is written.</summary>
    private sealed class Budget
    {
        private int _bytes = MaxBytes;

        public bool Truncated { get; set; }

        public bool Take<T>(T part)
        {
            _bytes -= JsonSerializer.SerializeToUtf8Bytes(part, JsonSerializerOptions.Web).Length + 1;
            if (_bytes >= 0) return true;

            Truncated = true;
            return false;
        }
    }
}
