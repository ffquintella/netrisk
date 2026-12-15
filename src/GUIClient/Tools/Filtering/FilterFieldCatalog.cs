using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace GUIClient.Tools.Filtering;

/// <summary>How a field is filtered, which decides its value picker (S69 §Design 4).</summary>
public enum FilterFieldKind
{
    /// <summary>A set of values: a check list, <em>is any of</em>, with counts where the server has a facet.</summary>
    Choice,

    /// <summary>A number: slider plus exact entry.</summary>
    Number,

    /// <summary>Free text: <em>contains</em> or <em>is</em>.</summary>
    Text,

    /// <summary>A date, written <c>yyyy-MM-dd</c> whatever the culture.</summary>
    Date,

    /// <summary>The search box's clause, an OR over several names (<c>(title|cve|hostname)@=*x</c>). Never offered as a chip.</summary>
    Search
}

/// <summary>
/// One filterable field of a list, by its <b>invariant</b> wire name — the server's mapper also accepts a localized
/// name, but a filter written with one would stop working for a user in another culture, so the helper never writes
/// one (S69: a view saved in pt-BR must work in en-US).
/// </summary>
public sealed class FilterFieldDefinition
{
    private static readonly string[] DateFormats =
        ["yyyy-MM-dd", "yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ssZ", "yyyy-MM-dd HH:mm:ss"];

    public FilterFieldDefinition(string name, FilterFieldKind kind, IReadOnlyList<FilterOperator> operators,
        IReadOnlyList<FilterOperator>? pickerOperators = null, bool isOffered = true, bool hasFacet = false,
        IReadOnlyList<string>? fixedValues = null, bool idValues = false, decimal displayScale = 1m,
        decimal minimum = 0m, decimal maximum = 100m, decimal step = 1m, bool isInteger = false)
    {
        if (operators.Count == 0) throw new ArgumentException("A field needs at least one operator.", nameof(operators));

        Name = name;
        Kind = kind;
        Operators = operators;
        PickerOperators = pickerOperators ?? operators;
        IsOffered = isOffered;
        HasFacet = hasFacet;
        FixedValues = fixedValues;
        IdValues = idValues;
        DisplayScale = displayScale;
        Minimum = minimum;
        Maximum = maximum;
        Step = step;
        IsInteger = isInteger;
    }

    /// <summary>The invariant name the server maps (<c>impact</c>, <c>first_detection</c>, <c>Score</c>).</summary>
    public string Name { get; }

    public FilterFieldKind Kind { get; }

    /// <summary>The operators a chip of this field may carry; a term with another one stays a raw chip.</summary>
    public IReadOnlyList<FilterOperator> Operators { get; }

    /// <summary>The operators the value picker offers, the first being its default.</summary>
    public IReadOnlyList<FilterOperator> PickerOperators { get; }

    /// <summary>Listed in the add-filter popover. The others (ids from navigation, the search clause) still parse as chips.</summary>
    public bool IsOffered { get; }

    /// <summary>The server answers counts per value for it (<c>Model.Findings.FindingFacetFields</c>).</summary>
    public bool HasFacet { get; }

    /// <summary>The closed set of wire values, when the field has one (severity, lifecycle); null when open.</summary>
    public IReadOnlyList<string>? FixedValues { get; }

    /// <summary>The values are record ids (<c>analyst</c>, <c>host</c>): non-negative integers.</summary>
    public bool IdValues { get; }

    /// <summary>Screen value = wire value × this: 100 for EPSS, stored as a 0–1 fraction and shown as a percentage.</summary>
    public decimal DisplayScale { get; }

    /// <summary>The picker's range and step, in screen units.</summary>
    public decimal Minimum { get; }

    public decimal Maximum { get; }

    public decimal Step { get; }

    public bool IsInteger { get; }

    /// <summary>
    /// <paramref name="value"/> in its canonical wire form, or false when it is not a value of this field — which keeps
    /// the term a raw chip rather than a chip that would misrepresent it. Null is Sieve's <c>null</c> ("none"), allowed
    /// only with an equality operator and never for the lifecycle (the server refuses it).
    /// </summary>
    public bool TryNormalize(string? value, FilterOperator op, out string? canonical)
    {
        canonical = null;

        if (value is null)
            return op is FilterOperator.Equals or FilterOperator.NotEquals
                   && Kind is not FilterFieldKind.Search && Name != FindingFilterFields.Lifecycle;

        if (value.Length == 0 || value.Trim().Length != value.Length) return false;

        switch (Kind)
        {
            case FilterFieldKind.Choice when FixedValues is { } fixedValues:
                canonical = fixedValues.FirstOrDefault(v => string.Equals(v, value, StringComparison.OrdinalIgnoreCase));
                return canonical is not null;

            case FilterFieldKind.Choice when IdValues:
            case FilterFieldKind.Number when IsInteger:
                canonical = value;
                return value.All(char.IsAsciiDigit) && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out _);

            case FilterFieldKind.Number:
                canonical = value;
                return decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out _);

            case FilterFieldKind.Date:
                canonical = value;
                return DateTime.TryParseExact(value, DateFormats, CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out _);

            default:
                canonical = value;
                return true;
        }
    }

    /// <summary>A wire number as the screen shows it (EPSS 0.5 → 50), or null when it is not one.</summary>
    public decimal? ToDisplay(string? wire) =>
        decimal.TryParse(wire, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var number)
            ? number * DisplayScale
            : null;

    /// <summary>A screen number as the wire carries it (EPSS 50 → <c>0.5</c>), invariant, no exponent, no trailing zeros.</summary>
    public string ToWire(decimal display)
    {
        var wire = DisplayScale == 1m ? display : display / DisplayScale;
        if (IsInteger) wire = decimal.Round(wire, 0, MidpointRounding.AwayFromZero);
        return wire.ToString("0.############", CultureInfo.InvariantCulture);
    }
}

/// <summary>The filterable fields of one list, looked up by name the way the server's mapper does (case-insensitively).</summary>
public sealed class FilterFieldCatalog(IReadOnlyList<FilterFieldDefinition> fields)
{
    public IReadOnlyList<FilterFieldDefinition> All { get; } = fields;

    /// <summary>The fields the add-filter popover lists, in catalogue order.</summary>
    public IReadOnlyList<FilterFieldDefinition> Offered { get; } = fields.Where(f => f.IsOffered).ToList();

    public FilterFieldDefinition? Find(string? name) =>
        name is null ? null : All.FirstOrDefault(f => string.Equals(f.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The field of the search box's clause, if the list has one.</summary>
    public FilterFieldDefinition? Search => All.FirstOrDefault(f => f.Kind == FilterFieldKind.Search);
}

/// <summary>
/// The findings list's filter fields (M81, T523 server map; S69). Severity is stored as the normalized band's number
/// (<c>"4"</c> Critical … <c>"0"</c> None), so its wire values are those digits, never the English names; the
/// lifecycle is filtered by <c>FindingStatus</c> member name. The legacy <c>status</c> column is deliberately absent:
/// S69 keeps it reachable in query mode only, where it is a raw chip.
/// </summary>
public static class FindingFilterFields
{
    public const string Impact = "impact";
    public const string Lifecycle = "lifecycle";
    public const string Assignee = "assignee";
    public const string Analyst = "analyst";
    public const string Entity = "entity";
    public const string Application = "application";
    public const string Source = "source";
    public const string Technology = "technology";
    public const string Host = "host";
    public const string Epss = "epss";
    public const string EpssPercentile = "epssPercentile";
    public const string Score = "Score";
    public const string Detections = "detections";
    public const string FirstDetection = "first_detection";
    public const string LastDetection = "last_detection";
    public const string Hostname = "hostname";
    public const string Cve = "cve";
    public const string Plugin = "plugin";
    public const string Title = "title";
    public const string Id = "id";

    /// <summary>The search box: title, CVE or host name contains the text (S69 §Design 1).</summary>
    public const string Search = "(title|cve|hostname)";

    /// <summary>Severity bands, most severe first.</summary>
    public static readonly IReadOnlyList<string> SeverityValues = ["4", "3", "2", "1", "0"];

    /// <summary>The <c>FindingStatus</c> member names, in the enum's order.</summary>
    public static readonly IReadOnlyList<string> LifecycleValues =
        ["Active", "Verified", "FalsePositive", "OutOfScope", "Duplicate", "RiskAccepted", "Mitigated"];

    private static readonly FilterOperator[] Equality = [FilterOperator.Equals, FilterOperator.NotEquals];

    private static readonly FilterOperator[] Ordering =
    [
        FilterOperator.GreaterOrEqual, FilterOperator.LessOrEqual, FilterOperator.GreaterThan, FilterOperator.LessThan,
        FilterOperator.Equals, FilterOperator.NotEquals
    ];

    private static readonly FilterOperator[] Dates =
        [FilterOperator.GreaterOrEqual, FilterOperator.LessThan, FilterOperator.LessOrEqual, FilterOperator.GreaterThan];

    private static readonly FilterOperator[] Texts =
    [
        FilterOperator.ContainsIgnoreCase, FilterOperator.Equals, FilterOperator.Contains, FilterOperator.NotEquals,
        FilterOperator.EqualsIgnoreCase, FilterOperator.NotEqualsIgnoreCase, FilterOperator.NotContains,
        FilterOperator.NotContainsIgnoreCase, FilterOperator.StartsWith, FilterOperator.StartsWithIgnoreCase,
        FilterOperator.NotStartsWith, FilterOperator.NotStartsWithIgnoreCase
    ];

    private static readonly FilterOperator[] TextPicker = [FilterOperator.ContainsIgnoreCase, FilterOperator.Equals];

    public static FilterFieldCatalog Catalog { get; } = new(
    [
        new(Impact, FilterFieldKind.Choice, Equality, hasFacet: true, fixedValues: SeverityValues),
        new(Lifecycle, FilterFieldKind.Choice, Equality, hasFacet: true, fixedValues: LifecycleValues),
        new(Assignee, FilterFieldKind.Choice, Equality, hasFacet: true),
        new(Entity, FilterFieldKind.Choice, Equality, hasFacet: true),
        new(Source, FilterFieldKind.Choice, Equality, hasFacet: true),
        new(Technology, FilterFieldKind.Choice, Equality, hasFacet: true),
        new(Epss, FilterFieldKind.Number, Ordering, [FilterOperator.GreaterOrEqual], displayScale: 100m),
        new(Score, FilterFieldKind.Number, Ordering, [FilterOperator.GreaterOrEqual, FilterOperator.LessOrEqual],
            maximum: 10m, step: 0.1m),
        new(Detections, FilterFieldKind.Number, Ordering, [FilterOperator.GreaterOrEqual], maximum: 1000m,
            isInteger: true),
        new(FirstDetection, FilterFieldKind.Date, Dates),
        new(LastDetection, FilterFieldKind.Date, Dates),
        new(Hostname, FilterFieldKind.Text, Texts, TextPicker),
        new(Cve, FilterFieldKind.Text, Texts, TextPicker),
        new(Plugin, FilterFieldKind.Text, Texts, TextPicker),
        new(Title, FilterFieldKind.Text, Texts, TextPicker),

        // Known, so they read as chips, but not offered: ids written by navigation and the quick filters, the
        // percentile, and the search box's clause.
        new(Analyst, FilterFieldKind.Choice, Equality, isOffered: false, hasFacet: true, idValues: true),
        new(Application, FilterFieldKind.Choice, Equality, isOffered: false, hasFacet: true, idValues: true),
        new(Host, FilterFieldKind.Choice, Equality, isOffered: false, idValues: true),
        new(Id, FilterFieldKind.Number, Equality, isOffered: false, isInteger: true),
        new(EpssPercentile, FilterFieldKind.Number, Ordering, [FilterOperator.GreaterOrEqual], isOffered: false,
            displayScale: 100m),
        new(Search, FilterFieldKind.Search, [FilterOperator.ContainsIgnoreCase], isOffered: false)
    ]);
}
