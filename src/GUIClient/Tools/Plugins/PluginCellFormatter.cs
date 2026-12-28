using System;
using System.Collections.Generic;
using System.Globalization;
using Material.Icons;
using Model.Plugins;

namespace GUIClient.Tools.Plugins;

/// <summary>What the host needs to write a plugin's values: its own words, the user's culture and time zone.</summary>
public sealed record PluginTextContext(Func<string, string> Localize, CultureInfo Culture, TimeZoneInfo Zone);

/// <summary>One value ready to draw: plain text, inside a severity pill or beside a tone icon when its format asks for one.</summary>
public sealed class PluginCell
{
    public string Text { get; init; } = string.Empty;

    public string? SeverityClass { get; init; }

    public bool IsSeverity => SeverityClass is not null;

    public bool IsPlain => SeverityClass is null;

    public MaterialIconKind Icon { get; init; }

    public string? IconClass { get; init; }

    public bool HasIcon => IconClass is not null;

    /// <summary>More than text: a detail draws the rest as a wrapping value.</summary>
    public bool IsDecorated => IsSeverity || HasIcon;

    /// <summary>What a column of these sorts by; null, a value that is absent, sorts first.</summary>
    internal IComparable? SortKey { get; init; }
}

/// <summary>
/// Writes a plugin's value in its declared format (S79 D4.2, T618). The plugin sends the value and never a format string.
/// Pure; proven by <c>PluginCellFormatterTest</c>.
/// </summary>
public static class PluginCellFormatter
{
    private static readonly string[] SeverityKeys =
    [
        "FilterHelperSeverityNone", "FilterHelperSeverityLow", "FilterHelperSeverityMedium", "FilterHelperSeverityHigh",
        "FilterHelperSeverityCritical"
    ];

    /// <summary>The resource keys computed here, which the literal-key scan cannot see.</summary>
    public static IReadOnlyList<string> ComputedKeys { get; } = [.. SeverityKeys, "Yes", "No"];

    /// <summary>A value of another kind than its format, or none at all, draws empty: nothing is guessed.</summary>
    public static PluginCell Format(PluginUiFormat format, PluginValueView? value, PluginTextContext context) => format switch
    {
        PluginUiFormat.Text when value?.Text is { } text => Plain(text, text),
        PluginUiFormat.Status when value?.Text is { } text => new PluginCell
        {
            Text = text, SortKey = text,
            Icon = PluginToneClassMap.Icon(value.Tone ?? PluginUiTone.Neutral),
            IconClass = PluginToneClassMap.IconClass(value.Tone ?? PluginUiTone.Neutral)
        },
        PluginUiFormat.Number when value?.Number is { } number => Plain(Number(number, context.Culture), number),
        PluginUiFormat.Percent when value?.Number is { } number => Plain(Percent(number, context.Culture), number),
        PluginUiFormat.Date when value?.Date is { } date => Plain(date.ToString("d", context.Culture), date),
        PluginUiFormat.DateTime when value?.Date is { } date =>
            Plain(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(date, DateTimeKind.Utc), context.Zone)
                .ToString("g", context.Culture), date),
        PluginUiFormat.Boolean when value?.Flag is { } flag => Plain(context.Localize(flag ? "Yes" : "No"), flag),
        PluginUiFormat.Severity when value?.Severity is >= 0 and <= 4 => new PluginCell
        {
            Text = context.Localize(SeverityKeys[value.Severity.Value]), SortKey = value.Severity.Value,
            SeverityClass = PluginToneClassMap.SeverityClass(value.Severity.Value)
        },
        _ => new PluginCell()
    };

    public static string Number(double value, CultureInfo culture) => value.ToString("#,##0.##", culture);

    /// <summary>40 is written as 40 %: the value is already a percentage.</summary>
    public static string Percent(double value, CultureInfo culture) => Number(value, culture) + culture.NumberFormat.PercentSymbol;

    private static PluginCell Plain(string text, IComparable sortKey) => new() { Text = text, SortKey = sortKey };
}

/// <summary>Orders a table's rows by one column's value, not by its text: 10 comes after 9.</summary>
public sealed class PluginRowComparer(int column, CultureInfo culture) : IComparer<PluginTableRow>, System.Collections.IComparer
{
    public int Compare(PluginTableRow? x, PluginTableRow? y)
    {
        var left = x?.Cells[column].SortKey;
        var right = y?.Cells[column].SortKey;

        if (left is null || right is null) return (left is null ? 0 : 1) - (right is null ? 0 : 1);
        return left is string a && right is string b
            ? string.Compare(a, b, ignoreCase: true, culture)
            : left.CompareTo(right);
    }

    int System.Collections.IComparer.Compare(object? x, object? y) => Compare(x as PluginTableRow, y as PluginTableRow);
}
