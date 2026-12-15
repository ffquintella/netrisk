using System;
using System.Globalization;
using System.Linq;
using Microsoft.Extensions.Localization;

namespace GUIClient.Tools.Filtering;

/// <summary>
/// What the filter helper shows for a field, an operator, a value and a chip (M81, S69). Only the words are localized:
/// the wire names and values behind them never are, so a chip read in pt-BR sends what it sends in en-US. Every key is
/// written as a literal <c>Localizer["…"]</c>, which is what lets <c>LocalizationCoverageTest</c> prove each one resolves.
/// </summary>
public sealed class FilterHelperLabels(IStringLocalizer localizer, FilterFieldCatalog catalog)
{
    private IStringLocalizer Localizer { get; } = localizer;

    public FilterFieldCatalog Catalog { get; } = catalog;

    /// <summary>The label of a field; an unknown name is shown as itself.</summary>
    public string Field(string name) => name switch
    {
        FindingFilterFields.Impact => Localizer["FilterHelperFieldSeverity"],
        FindingFilterFields.Lifecycle => Localizer["FilterHelperFieldLifecycle"],
        FindingFilterFields.Assignee => Localizer["FilterHelperFieldAssignee"],
        FindingFilterFields.Analyst => Localizer["FilterHelperFieldAnalystId"],
        FindingFilterFields.Entity => Localizer["FilterHelperFieldEntity"],
        FindingFilterFields.Application => Localizer["FilterHelperFieldEntityId"],
        FindingFilterFields.Source => Localizer["FilterHelperFieldSource"],
        FindingFilterFields.Technology => Localizer["FilterHelperFieldTechnology"],
        FindingFilterFields.Host => Localizer["FilterHelperFieldHostId"],
        FindingFilterFields.Epss => Localizer["FilterHelperFieldEpss"],
        FindingFilterFields.EpssPercentile => Localizer["FilterHelperFieldEpssPercentile"],
        FindingFilterFields.Score => Localizer["FilterHelperFieldScore"],
        FindingFilterFields.Detections => Localizer["FilterHelperFieldDetections"],
        FindingFilterFields.FirstDetection => Localizer["FilterHelperFieldFirstDetection"],
        FindingFilterFields.LastDetection => Localizer["FilterHelperFieldLastDetection"],
        FindingFilterFields.Hostname => Localizer["FilterHelperFieldHostname"],
        FindingFilterFields.Cve => Localizer["FilterHelperFieldCve"],
        FindingFilterFields.Plugin => Localizer["FilterHelperFieldPlugin"],
        FindingFilterFields.Title => Localizer["FilterHelperFieldTitle"],
        FindingFilterFields.Id => Localizer["FilterHelperFieldId"],
        FindingFilterFields.Search => Localizer["FilterHelperFieldSearch"],
        _ => name
    };

    /// <summary>The words of an operator; dates read "on or after"/"before" rather than as inequalities.</summary>
    public string Operator(FilterOperator op, FilterFieldKind kind) => (op, kind) switch
    {
        (FilterOperator.GreaterOrEqual, FilterFieldKind.Date) => Localizer["FilterHelperOpOnOrAfter"],
        (FilterOperator.LessOrEqual, FilterFieldKind.Date) => Localizer["FilterHelperOpOnOrBefore"],
        (FilterOperator.GreaterThan, FilterFieldKind.Date) => Localizer["FilterHelperOpAfter"],
        (FilterOperator.LessThan, FilterFieldKind.Date) => Localizer["FilterHelperOpBefore"],
        (FilterOperator.Equals or FilterOperator.EqualsIgnoreCase, _) => Localizer["FilterHelperOpIs"],
        (FilterOperator.NotEquals or FilterOperator.NotEqualsIgnoreCase, _) => Localizer["FilterHelperOpIsNot"],
        (FilterOperator.Contains or FilterOperator.ContainsIgnoreCase, _) => Localizer["FilterHelperOpContains"],
        (FilterOperator.NotContains or FilterOperator.NotContainsIgnoreCase, _) => Localizer["FilterHelperOpNotContains"],
        (FilterOperator.StartsWith or FilterOperator.StartsWithIgnoreCase, _) => Localizer["FilterHelperOpStartsWith"],
        (FilterOperator.NotStartsWith or FilterOperator.NotStartsWithIgnoreCase, _) =>
            Localizer["FilterHelperOpNotStartsWith"],
        (FilterOperator.GreaterOrEqual, _) => Localizer["FilterHelperOpAtLeast"],
        (FilterOperator.LessOrEqual, _) => Localizer["FilterHelperOpAtMost"],
        (FilterOperator.GreaterThan, _) => Localizer["FilterHelperOpMoreThan"],
        (FilterOperator.LessThan, _) => Localizer["FilterHelperOpLessThan"],
        _ => SieveOperators.Token(op)
    };

    /// <summary>
    /// A wire value as the user reads it: a severity or lifecycle in words, "none" for null, a scaled number (EPSS
    /// 0.5 → 50%) in the user's culture. The wire value itself is never rewritten.
    /// </summary>
    public string Value(string field, string? value)
    {
        if (value is null) return Localizer["FilterHelperValueNone"];

        return field switch
        {
            FindingFilterFields.Impact => Severity(value),
            FindingFilterFields.Lifecycle => Lifecycle(value),
            _ when Catalog.Find(field) is { Kind: FilterFieldKind.Number, DisplayScale: not 1m } scaled
                   && scaled.ToDisplay(value) is { } display =>
                display.ToString("0.##", CultureInfo.CurrentCulture) + "%",
            _ => value
        };
    }

    public string Severity(string value) => value switch
    {
        "4" => Localizer["FilterHelperSeverityCritical"],
        "3" => Localizer["FilterHelperSeverityHigh"],
        "2" => Localizer["FilterHelperSeverityMedium"],
        "1" => Localizer["FilterHelperSeverityLow"],
        "0" => Localizer["FilterHelperSeverityNone"],
        _ => value
    };

    public string Lifecycle(string value) => value switch
    {
        "Active" => Localizer["FilterHelperLifecycleActive"],
        "Verified" => Localizer["FilterHelperLifecycleVerified"],
        "FalsePositive" => Localizer["FilterHelperLifecycleFalsePositive"],
        "OutOfScope" => Localizer["FilterHelperLifecycleOutOfScope"],
        "Duplicate" => Localizer["FilterHelperLifecycleDuplicate"],
        "RiskAccepted" => Localizer["FilterHelperLifecycleRiskAccepted"],
        "Mitigated" => Localizer["FilterHelperLifecycleMitigated"],
        _ => value
    };

    /// <summary>A chip: <c>Severity is Critical, High</c>, <c>EPSS ≥ 50%</c>; a raw term is its own text.</summary>
    public string Chip(FilterTerm term)
    {
        ArgumentNullException.ThrowIfNull(term);
        if (term.IsRaw) return term.RawText!.Trim();

        var kind = Catalog.Find(term.Field)?.Kind ?? FilterFieldKind.Text;
        var values = string.Join(", ", term.Values.Select(v => Value(term.Field, v)));

        return string.Format(CultureInfo.CurrentCulture, Localizer["FilterHelperChipFormat"], Field(term.Field),
            Operator(term.Operator, kind), values);
    }
}
