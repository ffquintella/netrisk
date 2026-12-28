using System.Globalization;
using Model.Plugins;
using ServerServices.Plugins.Manifest;

namespace ServerServices.Plugins.Extensions;

/// <summary>
/// Checks a query's parameters and filter values against their declarations (S79 D4.6 step 3) and rewrites each in the one
/// form a plugin gets. Stricter than <c>PluginFieldSpecProjection.Validate</c> in two ways: a key that is not declared is
/// refused instead of ignored, and a choice must be one of its options, which here are known. Says nothing about whether an
/// id names a record the caller may see: the data reader answers that. Pure; proven by <c>PluginExtensionQueryTest</c>.
/// </summary>
internal static class PluginQueryInputRules
{
    /// <summary>What is wrong, or null with both dictionaries filled. Names a key only when the manifest declares it.</summary>
    public static string? Validate(PluginOfferedWindow window, PluginQueryInput? input,
        out Dictionary<string, string> parameters, out Dictionary<string, string> filters)
    {
        parameters = new Dictionary<string, string>(StringComparer.Ordinal);
        filters = new Dictionary<string, string>(StringComparer.Ordinal);
        var given = input?.Parameters ?? [];
        var chosen = input?.Filters ?? [];
        var fields = window.Filters.ToList();

        if (given.Keys.Any(key => window.Window.Parameters.All(p => p.Key != key))) return "A parameter is not one this window declares.";
        if (chosen.Keys.Any(key => fields.All(f => f.Key != key))) return "A filter is not one this window declares.";

        foreach (var parameter in window.Window.Parameters)
        {
            if (!given.TryGetValue(parameter.Key, out var value) || string.IsNullOrEmpty(value)) continue;

            var canonical = parameter.Type == "int" ? Integer(value, int.MinValue, int.MaxValue) : Plain(value);
            if (canonical is null) return $"The parameter '{parameter.Key}' is not a valid {parameter.Type}.";
            parameters[parameter.Key] = canonical;
        }

        foreach (var field in fields)
        {
            if (!chosen.TryGetValue(field.Key, out var value) || string.IsNullOrWhiteSpace(value))
            {
                if (field.Required) return $"The filter '{field.Key}' is required.";
                continue;
            }

            var canonical = PluginUiCatalogProjection.Word<PluginUiFilterKind>(field.Kind) switch
            {
                PluginUiFilterKind.Text => Plain(value),
                PluginUiFilterKind.Choice => field.Options.Any(o => o.Value == value) ? value : null,
                PluginUiFilterKind.Toggle => bool.TryParse(value, out var flag) ? flag ? "true" : "false" : null,
                PluginUiFilterKind.Number => Integer(value, long.MinValue, long.MaxValue),
                PluginUiFilterKind.Date => DateOnly.TryParseExact(value, PluginQueryInput.DateFormat, CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var date) ? date.ToString(PluginQueryInput.DateFormat, CultureInfo.InvariantCulture) : null,
                _ => null
            };
            if (canonical is null) return $"The filter '{field.Key}' is not a valid {field.Kind}.";
            filters[field.Key] = canonical;
        }

        return null;
    }

    /// <summary>Text as it was typed, or null when it is too long or holds a control or format character.</summary>
    internal static string? Plain(string value) =>
        value.Length <= PluginQueryInput.MaxValueLength &&
        !value.Any(c => char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format)
            ? value
            : null;

    private static string? Integer(string value, long min, long max) =>
        value.Length <= 20 && long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) &&
        number >= min && number <= max
            ? number.ToString(CultureInfo.InvariantCulture)
            : null;
}
