using System.Globalization;
using System.Text.Json;
using Model.RiskIndex;
using static Model.RiskIndex.RiskIndexReferenceIndicatorKeys;

namespace ServerServices.RiskIndex.Read;

/// <summary>
/// The pure half of the reference indicators (S61 §5.1–§5.2; T448, T449): the tolerant reading of a vendor's stored
/// <c>details</c> into parts, the staleness rule and the daily expansion of piecewise-constant readings. Vendor text never
/// fails a response: an unrecognised shape reads as no parts, and only bounded, named fields leave this class.
/// </summary>
internal static class RiskIndexReferenceIndicatorReader
{
    /// <summary>The longest vendor text a part carries (a level, a feature, a severity, a group name).</summary>
    public const int MaxText = 64;

    /// <summary>
    /// The CRI categories: the part, the status objects the vendor may send at the root, and the keys that may name the
    /// category inside a <c>riskCategoryLevel</c> object. The payload was never observed against a live tenant (T271's note),
    /// so every spelling here is pinned by a test.
    /// </summary>
    private static readonly (string Part, string[] Status, string[] Level)[] CriCategories =
    [
        (PartExposure, ["exposureStatus", "exposure"], ["exposure", "exposureLevel", "exposureRiskLevel"]),
        (PartAttack, ["attackStatus", "attack"], ["attack", "attackLevel", "attackRiskLevel"]),
        (PartSecurityConfiguration, ["securityConfigurationStatus", "securityConfiguration"],
            ["securityConfiguration", "securityConfigurationLevel", "securityConfigurationRiskLevel"])
    ];

    private static readonly string[] LevelFields = ["riskLevel", "level", "riskCategoryLevel", "status"];
    private static readonly string[] ValueFields = ["riskScore", "score", "riskIndex", "value", "index"];
    private static readonly string[] SeverityOrder = ["critical", "high", "medium", "low", "info", "unknown"];

    /// <summary>The Exposure, Attack and Security Configuration parts of a V1Cri reading, in that order.</summary>
    public static IReadOnlyList<RiskIndexReferenceIndicatorPartDto> CriParts(string? details)
    {
        if (Parse(details) is not { ValueKind: JsonValueKind.Object } root) return [];
        var levels = Property(root, "riskCategoryLevel") is { ValueKind: JsonValueKind.Object } l ? l : (JsonElement?)null;

        var parts = new List<RiskIndexReferenceIndicatorPartDto>();
        foreach (var (part, statusNames, levelNames) in CriCategories)
        {
            string? level = null;
            double? value = null;
            foreach (var name in statusNames)
            {
                if (Property(root, name) is not { } status) continue;
                (level, value) = Read(status);
                if (level is not null || value is not null) break;
            }

            if (level is null && levels is { } byCategory)
                foreach (var name in levelNames)
                {
                    if (Property(byCategory, name) is not { } entry) continue;
                    var (l2, v2) = Read(entry);
                    level ??= l2;
                    value ??= v2;
                    if (level is not null) break;
                }

            if (level is not null || value is not null) parts.Add(new RiskIndexReferenceIndicatorPartDto(part, value, level));
        }

        return parts;
    }

    /// <summary>One part per agent feature of a V1SecurityConfig reading: the feature's adoption rate (0–1).</summary>
    public static IReadOnlyList<RiskIndexReferenceIndicatorPartDto> SecurityConfigParts(string? details)
    {
        if (Parse(details) is not { ValueKind: JsonValueKind.Array } root) return [];
        var parts = new List<RiskIndexReferenceIndicatorPartDto>();
        foreach (var item in root.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var name = FirstText(item, "feature", "featureName", "name");
            if (name is null) continue;
            parts.Add(new RiskIndexReferenceIndicatorPartDto(name, FirstNumber(item, "adoptionRate", "rate", "value"), null));
        }

        return parts;
    }

    /// <summary>One part per severity of a V1AttackIntensity reading (its <c>bySeverity</c> counts), most severe first.</summary>
    public static IReadOnlyList<RiskIndexReferenceIndicatorPartDto> AttackIntensityParts(string? details)
    {
        if (Parse(details) is not { ValueKind: JsonValueKind.Object } root ||
            Property(root, "bySeverity") is not { ValueKind: JsonValueKind.Object } bySeverity)
            return [];

        return bySeverity.EnumerateObject()
            .Where(p => p.Value.ValueKind == JsonValueKind.Number && Bounded(p.Name) is not null)
            .Select(p => new RiskIndexReferenceIndicatorPartDto(Bounded(p.Name)!, p.Value.GetDouble(), null))
            .OrderBy(p => Rank(p.Key)).ThenBy(p => p.Key, StringComparer.Ordinal)
            .ToList();

        static int Rank(string severity)
        {
            var index = Array.FindIndex(SeverityOrder, s => string.Equals(s, severity, StringComparison.OrdinalIgnoreCase));
            return index < 0 ? SeverityOrder.Length : index;
        }
    }

    /// <summary>The group's name of a V1AssetGroup reading, as the level of a <c>name</c> part (S61 §5.1).</summary>
    public static IReadOnlyList<RiskIndexReferenceIndicatorPartDto> AssetGroupParts(string? details) =>
        Parse(details) is { ValueKind: JsonValueKind.Object } root && FirstText(root, "name", "groupName") is { } name
            ? [new RiskIndexReferenceIndicatorPartDto(PartName, null, name)]
            : [];

    /// <summary>Stale once the reading is older than twice the source's validity window <c>W</c> (S40 §5.2.4: "após 2W").</summary>
    public static bool IsStale(DateTime? readAtUtc, DateTime asOfUtc, int freshnessDays) =>
        readAtUtc is { } read && read < asOfUtc.AddDays(-2.0 * Math.Max(1, freshnessDays));

    /// <summary>A stretch of one series: a piecewise-constant reading, or one capture (first = last).</summary>
    public sealed record Segment(DateTime FirstUtc, DateTime LastUtc, double? Value, string? Level);

    /// <summary>
    /// The daily series of [<paramref name="from"/>, <paramref name="to"/>]: a day inside a stretch takes the value of the
    /// stretch that started last; a day inside none — or inside one without a value — is a gap, never interpolated.
    /// </summary>
    public static IReadOnlyList<RiskIndexReferenceIndicatorPointDto> Expand(IReadOnlyList<Segment> segments, DateOnly from,
        DateOnly to)
    {
        var points = new List<RiskIndexReferenceIndicatorPointDto>();
        for (var day = from; day <= to; day = day.AddDays(1))
        {
            var current = day;
            var covering = segments
                .Where(s => DateOnly.FromDateTime(s.FirstUtc) <= current && current <= DateOnly.FromDateTime(s.LastUtc))
                .MaxBy(s => s.FirstUtc);
            points.Add(covering?.Value is { } value
                ? new RiskIndexReferenceIndicatorPointDto(day, value, covering.Level, false)
                : new RiskIndexReferenceIndicatorPointDto(day, null, null, true));
        }

        return points;
    }

    // --- JSON, tolerant -------------------------------------------------------------------------------------------------

    private static JsonElement? Parse(string? details)
    {
        if (string.IsNullOrWhiteSpace(details)) return null;
        try
        {
            using var document = JsonDocument.Parse(details);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A level and a value from a status: a bare string is a level, a bare number a value, an object either field.</summary>
    private static (string? Level, double? Value) Read(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => (Bounded(element.GetString()), null),
        JsonValueKind.Number => (null, element.GetDouble()),
        JsonValueKind.Object => (FirstText(element, LevelFields), FirstNumber(element, ValueFields)),
        _ => (null, null)
    };

    /// <summary>A property by name, ignoring case; the vendor's casing was never observed.</summary>
    private static JsonElement? Property(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        foreach (var property in element.EnumerateObject())
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                return property.Value;
        return null;
    }

    private static string? FirstText(JsonElement element, params string[] names)
    {
        foreach (var name in names)
            if (Property(element, name) is { ValueKind: JsonValueKind.String } value && Bounded(value.GetString()) is { } text)
                return text;
        return null;
    }

    private static double? FirstNumber(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (Property(element, name) is not { } value) continue;
            if (value.ValueKind == JsonValueKind.Number) return value.GetDouble();
            if (value.ValueKind == JsonValueKind.String &&
                double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                return parsed;
        }

        return null;
    }

    private static string? Bounded(string? text)
    {
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;
        return trimmed.Length <= MaxText ? trimmed : trimmed[..MaxText];
    }
}
