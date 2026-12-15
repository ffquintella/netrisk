using System;
using System.Collections.Generic;
using System.Globalization;

namespace GUIClient.Tools.Filtering;

/// <summary>A one-click quick filter (S69 §Design 2): the terms it sets, computed for "now" so a date stays relative.</summary>
/// <param name="Key">A stable identifier, also how the view model picks its label.</param>
/// <param name="Terms">The whole filter the pill applies; it replaces the current set, never merges.</param>
public sealed record QuickFilterDefinition(string Key, Func<DateTime, IReadOnlyList<FilterTerm>> Terms);

/// <summary>
/// The findings screen's quick filters (M81, T526, S69). <c>ServerServices.Tests/Filtering/FilterHelperQueriesEndToEndTest</c>
/// proves the server reads each of these exact strings as meant.
/// </summary>
public static class FindingQuickFilters
{
    public const string CriticalAndOpen = "criticalAndOpen";
    public const string LikelyExploited = "likelyExploited";
    public const string Unassigned = "unassigned";
    public const string NewInSevenDays = "newInSevenDays";

    /// <summary>Severity Critical, lifecycle open (<c>FindingStatusExtensions.IsOpen</c>: Active or Verified).</summary>
    public static IReadOnlyList<FilterTerm> CriticalAndOpenTerms() =>
    [
        FilterTerm.Of(FindingFilterFields.Impact, FilterOperator.Equals, "4"),
        FilterTerm.Of(FindingFilterFields.Lifecycle, FilterOperator.Equals, "Active", "Verified")
    ];

    /// <summary>EPSS at least 50 % (0.5 on the wire, EPSS is stored as a fraction) and lifecycle Active.</summary>
    public static IReadOnlyList<FilterTerm> LikelyExploitedTerms() =>
    [
        FilterTerm.Of(FindingFilterFields.Epss, FilterOperator.GreaterOrEqual, "0.5"),
        FilterTerm.Of(FindingFilterFields.Lifecycle, FilterOperator.Equals, "Active")
    ];

    /// <summary>No analyst, by id: <c>analyst==null</c> is exact where the by-name field would depend on a join.</summary>
    public static IReadOnlyList<FilterTerm> UnassignedTerms() =>
        [FilterTerm.Of(FindingFilterFields.Analyst, FilterOperator.Equals, (string?)null)];

    /// <summary>First detected on or after the UTC day seven days before <paramref name="utcNow"/>.</summary>
    public static IReadOnlyList<FilterTerm> NewInSevenDaysTerms(DateTime utcNow) =>
    [
        FilterTerm.Of(FindingFilterFields.FirstDetection, FilterOperator.GreaterOrEqual,
            utcNow.Date.AddDays(-7).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
    ];

    public static IReadOnlyList<QuickFilterDefinition> All { get; } =
    [
        new(CriticalAndOpen, _ => CriticalAndOpenTerms()),
        new(LikelyExploited, _ => LikelyExploitedTerms()),
        new(Unassigned, _ => UnassignedTerms()),
        new(NewInSevenDays, NewInSevenDaysTerms)
    ];
}
