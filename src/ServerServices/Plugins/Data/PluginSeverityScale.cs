using Contracts.Importers;
using ServerServices.Importers;

namespace ServerServices.Plugins.Data;

/// <summary>
/// The severity a plugin sees and the one it filters by, from one table so they cannot disagree.
/// <c>vulnerabilities.severity</c> is free text, so the filter is a list of spellings the database compares and a CVSS band
/// for the rows whose spelling says nothing. Equal to <c>SlaService.ParseSeverity</c> on every known spelling
/// (<c>PluginSeverityScaleTest</c>).
/// </summary>
internal static class PluginSeverityScale
{
    private static readonly IReadOnlyDictionary<string, NormalizedSeverity> Spellings = Enum.GetValues<NormalizedSeverity>()
        .SelectMany(s => new[] { (Text: ((int)s).ToString(), Severity: s), (Text: s.ToString().ToLowerInvariant(), Severity: s) })
        .Concat(SeverityMapper.CvssWords.Select(w => (Text: w.Key.ToLowerInvariant(), Severity: w.Value)))
        .DistinctBy(p => p.Text)
        .ToDictionary(p => p.Text, p => p.Severity, StringComparer.Ordinal);

    /// <summary>Every spelling the table knows, lower case.</summary>
    public static readonly IReadOnlyList<string> Known = Spellings.Keys.ToList();

    /// <summary>The spellings that mean <paramref name="minimum"/> or worse, lower case.</summary>
    public static IReadOnlyList<string> AtLeast(NormalizedSeverity minimum) =>
        Spellings.Where(s => s.Value >= minimum).Select(s => s.Key).ToList();

    /// <summary>The CVSS base score the band starts at; <see cref="NormalizedSeverity.Low"/> starts just above it.</summary>
    public static float CvssFloor(NormalizedSeverity minimum) => minimum switch
    {
        >= NormalizedSeverity.Critical => 9.0f,
        NormalizedSeverity.High => 7.0f,
        NormalizedSeverity.Medium => 4.0f,
        _ => 0f
    };

    public static NormalizedSeverity Of(string? raw, double? cvssBaseScore) =>
        raw is not null && Spellings.TryGetValue(raw.Trim().ToLowerInvariant(), out var severity)
            ? severity
            : SeverityMapper.FromCvssScore(cvssBaseScore);
}
