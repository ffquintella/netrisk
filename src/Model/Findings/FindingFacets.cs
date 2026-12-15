using System;
using System.Collections.Generic;
using System.Linq;

namespace Model.Findings;

/// <summary>
/// One facet of the findings list (M81, T524, S69): how many findings carry each value of <see cref="Field"/> under the
/// current filter minus that field's own terms. Answered by <c>GET /Vulnerabilities/Facets</c>.
/// </summary>
public class FindingFacet
{
    /// <summary>The facet field as the request named it, in its invariant spelling (one of <see cref="FindingFacetFields.All"/>).</summary>
    public string Field { get; set; } = string.Empty;

    /// <summary>The values, most frequent first, at most <see cref="FindingFacetFields.MaxValuesPerField"/> of them.</summary>
    public List<FindingFacetValue> Values { get; set; } = [];
}

/// <summary>A value of a facet and the number of findings that carry it. A null value is "none" (no analyst, no entity).</summary>
public class FindingFacetValue
{
    /// <summary>
    /// The value as the filter would name it: a severity, a lifecycle status name, a user or entity name, an id written
    /// in the invariant culture. Null for findings without one.
    /// </summary>
    public string? Value { get; set; }

    public int Count { get; set; }
}

/// <summary>
/// The fields <c>GET /Vulnerabilities/Facets</c> accepts (S69, T524) — an allowlist: any other name is a 400. Every one
/// of them is also a filter field of the findings list, so a value read here can be put back into the filter.
/// </summary>
public static class FindingFacetFields
{
    public const string Impact = "impact";
    public const string Lifecycle = "lifecycle";
    public const string Analyst = "analyst";
    public const string Assignee = "assignee";
    public const string Source = "source";
    public const string Technology = "technology";
    public const string Entity = "entity";
    public const string Application = "application";

    /// <summary>Every facetable field, in its invariant spelling.</summary>
    public static readonly IReadOnlyList<string> All =
        [Impact, Lifecycle, Analyst, Assignee, Source, Technology, Entity, Application];

    /// <summary>The most values one facet answers with; the rarest are dropped past it.</summary>
    public const int MaxValuesPerField = 100;

    /// <summary>The longest <c>fields</c> parameter accepted.</summary>
    public const int MaxFieldsParameterLength = 500;

    /// <summary>
    /// The filter fields that describe the same dimension as a facet field. The facet rule drops every one of them, so
    /// filtering by <c>analyst</c> (the id) does not narrow the counts of <c>assignee</c> (the same analyst, by name).
    /// </summary>
    public static IReadOnlyList<string> SameDimension(string field) => field.ToLowerInvariant() switch
    {
        Analyst or Assignee => [Analyst, Assignee],
        Application or Entity => [Application, Entity],
        _ => [field]
    };

    /// <summary>The invariant spelling of <paramref name="field"/> when it is facetable, otherwise null.</summary>
    public static string? Canonical(string? field) =>
        field is null ? null : All.FirstOrDefault(f => string.Equals(f, field.Trim(), StringComparison.OrdinalIgnoreCase));
}
