using System;
using System.Collections.Generic;

namespace Model.Plugins;

// What the desktop needs to draw a plugin's navigation items and windows (S79 D4, T615). The enumerations mirror
// Contracts.Extensions, which the desktop does not reference; PluginUiCatalogProjectionTest keeps the two equal.

public enum PluginUiComponentKind
{
    Text = 0,
    Metrics = 1,
    Table = 2,
    Detail = 3,
    Chart = 4,
    Filters = 5,
    Link = 6
}

public enum PluginUiFormat
{
    Text = 0,
    Number = 1,
    Date = 2,
    DateTime = 3,
    Percent = 4,
    Severity = 5,
    Status = 6,
    Boolean = 7
}

public enum PluginUiTone
{
    Neutral = 0,
    Info = 1,
    Success = 2,
    Warning = 3,
    Danger = 4
}

public enum PluginUiChartKind
{
    Bar = 0,
    Line = 1,
    Pie = 2
}

public enum PluginUiFilterKind
{
    Text = 0,
    Choice = 1,
    Toggle = 2,
    Number = 3,
    Date = 4
}

public enum PluginUiWindowSize
{
    Standard = 0,
    Large = 1
}

public enum PluginUiPresentation
{
    Auxiliary = 0,
    Modal = 1
}

/// <summary>What one user may see of the installed plugins, in one culture (S79 D4.4). Never a grant and never a reason.</summary>
public sealed class PluginUiCatalogView
{
    public List<PluginUiNavItemView> Items { get; set; } = new();

    public List<PluginUiWindowView> Windows { get; set; } = new();
}

public sealed class PluginUiNavItemView
{
    public string PluginKey { get; set; } = string.Empty;

    public string PluginName { get; set; } = string.Empty;

    public string ItemId { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;

    /// <summary>One of <see cref="PluginUiIcons.Allowed"/>, or the fallback.</summary>
    public string Icon { get; set; } = PluginUiIcons.Fallback;

    public string WindowId { get; set; } = string.Empty;
}

public sealed class PluginUiWindowView
{
    public string PluginKey { get; set; } = string.Empty;

    /// <summary>Shown in every plugin window as a host badge, so it cannot pass for a host window.</summary>
    public string PluginName { get; set; } = string.Empty;

    public string WindowId { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public PluginUiWindowSize Size { get; set; }

    public PluginUiPresentation Presentation { get; set; }

    /// <summary>
    /// Whether a component reads incidents, so the desktop verifies the user's face before opening it. A convenience: the
    /// server asks again at every read.
    /// </summary>
    public bool ReadsIncidents { get; set; }

    /// <summary>The hosts a link of this window may open, as granted.</summary>
    public List<string> LinkHosts { get; set; } = new();

    public List<PluginUiComponentView> Components { get; set; } = new();
}

/// <summary>One component: which members are set depends on <see cref="Kind"/>.</summary>
public sealed class PluginUiComponentView
{
    public string Id { get; set; } = string.Empty;

    public PluginUiComponentKind Kind { get; set; }

    public string? Title { get; set; }

    public string? SourceId { get; set; }

    public string? Text { get; set; }

    public List<PluginUiFieldView> Fields { get; set; } = new();

    public List<PluginUiColumnView> Columns { get; set; } = new();

    /// <summary>Null when the table declares none, or when the window it opens is not offered to this user.</summary>
    public PluginUiRowActionView? RowAction { get; set; }

    public PluginUiChartKind? Chart { get; set; }

    public string? Label { get; set; }

    public string? Url { get; set; }
}

public sealed class PluginUiFieldView
{
    public string Key { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;

    public string? Help { get; set; }

    public PluginUiFilterKind Kind { get; set; }

    public bool Required { get; set; }

    public List<PluginUiFieldOptionView> Options { get; set; } = new();
}

public sealed class PluginUiFieldOptionView
{
    public string Value { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;
}

public sealed class PluginUiColumnView
{
    public string Key { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;

    public PluginUiFormat Format { get; set; }
}

public sealed class PluginUiRowActionView
{
    public string WindowId { get; set; } = string.Empty;

    public string Parameter { get; set; } = string.Empty;
}

/// <summary>The body of a plugin query: a body and not a query string, so filter values stay out of the access log.</summary>
public sealed class PluginQueryInput
{
    /// <summary>The longest value a parameter or a text filter may have.</summary>
    public const int MaxValueLength = 256;

    /// <summary>What a date filter is written as, in the invariant culture.</summary>
    public const string DateFormat = "yyyy-MM-dd";

    public Dictionary<string, string?> Parameters { get; set; } = new();

    public Dictionary<string, string?> Filters { get; set; } = new();
}

/// <summary>How a query that was accepted ended. A query that was refused is an HTTP status and a <see cref="PluginQueryError"/>.</summary>
public enum PluginQueryOutcome
{
    Ok = 0,

    /// <summary>The plugin or the user may not read what the source needs, or the host could not serve it.</summary>
    Unavailable = 1,

    /// <summary>The plugin threw, is not loaded, or answered with something that does not read.</summary>
    Failed = 2,

    TimedOut = 3
}

/// <summary>
/// A query's answer as the host accepted it (S79 D4.6): only what the source's components draw, only declared columns,
/// every text cleaned, every value typed by its declared format.
/// </summary>
public sealed class PluginQueryResultView
{
    public PluginQueryOutcome Outcome { get; set; }

    /// <summary>The plugin's one line, cleaned. Set only when <see cref="Outcome"/> is <see cref="PluginQueryOutcome.Ok"/>.</summary>
    public string? Message { get; set; }

    public List<PluginRowView>? Rows { get; set; }

    public List<PluginDetailFieldView>? Row { get; set; }

    public List<PluginMetricView>? Metrics { get; set; }

    public List<PluginSeriesView>? Series { get; set; }

    /// <summary>True when the plugin answered with more than the host shows.</summary>
    public bool Truncated { get; set; }
}

public sealed class PluginRowView
{
    /// <summary>By column key; a column with no value, or one of another kind than its format, is absent.</summary>
    public Dictionary<string, PluginValueView> Values { get; set; } = new();

    public string? ActionValue { get; set; }
}

/// <summary>A value of one format: exactly the member the format reads is set.</summary>
public sealed class PluginValueView
{
    public string? Text { get; set; }

    public double? Number { get; set; }

    public DateTime? Date { get; set; }

    public bool? Flag { get; set; }

    /// <summary>0 (informational) to 4 (critical).</summary>
    public int? Severity { get; set; }

    public PluginUiTone? Tone { get; set; }
}

public sealed class PluginDetailFieldView
{
    public string Label { get; set; } = string.Empty;

    public PluginUiFormat Format { get; set; }

    public PluginValueView? Value { get; set; }
}

public sealed class PluginMetricView
{
    public string Label { get; set; } = string.Empty;

    public double? Value { get; set; }

    public bool IsPercent { get; set; }

    public PluginUiTone Tone { get; set; }
}

public sealed class PluginSeriesView
{
    public string Name { get; set; } = string.Empty;

    public List<PluginPointView> Points { get; set; } = new();
}

public sealed class PluginPointView
{
    public string Label { get; set; } = string.Empty;

    public double Value { get; set; }
}

/// <summary>Why a query was refused: a stable code and the host's own sentence.</summary>
public sealed class PluginQueryError
{
    /// <summary>The window is not offered to this user, or not any more.</summary>
    public const string NotOffered = "not_offered";

    public const string UnknownSource = "unknown_source";

    public const string InvalidInput = "invalid_input";

    public const string RateLimited = "rate_limited";

    public string Code { get; set; } = string.Empty;

    public string Message { get; set; } = string.Empty;
}

/// <summary>What the desktop client gets back from a plugin query: the answer, or why there is none.</summary>
public sealed class PluginQueryResponse
{
    public PluginQueryResultView? Result { get; init; }

    public PluginQueryError? Error { get; init; }
}
