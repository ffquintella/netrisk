using System.Text.RegularExpressions;
using ServerServices.Importers;
using ServerServices.Integrations.SecurityScorecard;
using ServerServices.Integrations.TrendMicro;

namespace ServerServices.Plugins;

/// <summary>
/// The <c>ConnectorKind</c> rules of connector spec S2 §2 and S4 §2 (T34). A kind is the <c>import_source</c> findings are
/// deduplicated and closed under, so a connector whose kind is an importer's name, a name the host itself writes under,
/// or another loaded connector's kind could ingest into, and close, that source's findings. Pure, so it is tested whole.
/// </summary>
public static partial class ConnectorKindRules
{
    public const int MaxKindLength = 64;

    /// <summary>Import sources the host writes under itself, plus the importer registry's auto-detect name.</summary>
    public static readonly IReadOnlyList<string> ReservedKinds =
    [
        ImporterRegistry.AutoDetectName,
        TrendMicroService.ImporterName,
        SecurityScorecardService.ImporterName
    ];

    /// <summary>Lower-case and URL-safe: a letter or digit, then letters, digits, '-', '.' or '_'.</summary>
    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{0,63}$")]
    private static partial Regex KindPattern();

    public static bool IsWellFormed(string? kind) => kind is not null && KindPattern().IsMatch(kind);

    /// <summary>
    /// The sentence that refuses <paramref name="kind"/> for the plugin <paramref name="pluginName"/>, or null when it may
    /// serve the kind. Every connector that declares a shared kind is refused, not only the second one loaded: there is
    /// no way to tell which of them the operator meant to own the source.
    /// </summary>
    public static string? Refusal(string pluginName, string? kind,
        IEnumerable<(string PluginName, string? Kind)> loadedConnectors, IEnumerable<string?> importerNames)
    {
        if (string.IsNullOrWhiteSpace(kind)) return "It declares no connector kind.";

        if (!IsWellFormed(kind))
            return $"Its connector kind '{Clip(kind)}' is not lower-case and URL-safe (a letter or digit, then letters, " +
                   $"digits, '-', '.' or '_', at most {MaxKindLength} characters).";

        if (ReservedKinds.Contains(kind, StringComparer.OrdinalIgnoreCase))
            return $"Its connector kind '{kind}' is reserved by NetRisk.";

        var importer = importerNames.FirstOrDefault(n => string.Equals(n, kind, StringComparison.OrdinalIgnoreCase));
        if (importer is not null)
            return $"Its connector kind '{kind}' collides with the importer '{importer}', whose findings it could write and close.";

        var other = loadedConnectors.FirstOrDefault(c =>
            !string.Equals(c.PluginName, pluginName, StringComparison.Ordinal) &&
            string.Equals(c.Kind, kind, StringComparison.OrdinalIgnoreCase));
        if (other.PluginName is not null)
            return $"Its connector kind '{kind}' is also declared by the plugin '{Clip(other.PluginName)}'; neither serves it " +
                   "until one of them is removed.";

        return null;
    }

    private static string Clip(string text)
    {
        var cleaned = new string(text.Where(c => !char.IsControl(c)).ToArray());
        return cleaned.Length <= MaxKindLength ? cleaned : cleaned[..(MaxKindLength - 1)] + "…";
    }
}
