using System.Globalization;
using System.Linq.Expressions;
using DAL;
using DAL.Entities;
using Gridify;
using Microsoft.EntityFrameworkCore;
using Model.Exceptions;
using Model.Findings;
using ServerServices.Filtering;
using ServerServices.Interfaces;
using ServerServices.Services;
using ILogger = Serilog.ILogger;

namespace ServerServices.Findings;

/// <summary>
/// The facets of the findings list (M81, T524, S69). Each requested field is counted over the list's own query — the
/// context the caller's entity scope narrows, the list's filter mapper — under the filter minus every clause of that
/// field's dimension (<see cref="FindingFacetFields.SameDimension"/>), so ticking a second severity does not zero the first.
/// </summary>
public class FindingFacetsService(
    ILogger logger,
    IDalService dalService,
    IEntityFilterMapperProvider filterMappers,
    ILocalizationService localization)
    : ServiceBase(logger, dalService), IFindingFacetsService
{
    public async Task<List<FindingFacet>> GetFacetsAsync(string? filters, string? fields, CancellationToken ct = default)
    {
        var requested = ParseFields(fields);

        if (filters is { Length: > FindingFilterViewRules.MaxFilterLength })
            throw new InvalidParameterException("filters",
                $"The filter is longer than {FindingFilterViewRules.MaxFilterLength} characters.");

        var mapper = filterMappers.For<Vulnerability>();

        await using var dbContext = DalService.GetContext();
        var findings = dbContext.Vulnerabilities.AsNoTracking();

        // Built whole once, though no facet applies it whole: a bad term of a requested field is dropped from that
        // field's count, and must still be a 400 rather than silently ignored.
        _ = findings.ApplySieveFilter(filters, mapper);

        var facets = new List<FindingFacet>(requested.Count);
        foreach (var field in requested)
        {
            var others = SieveSyntaxTranslator.WithoutFields(filters, DimensionNames(field));
            var matching = findings.ApplySieveFilter(others, mapper);

            facets.Add(new FindingFacet { Field = field, Values = await CountAsync(dbContext, matching, field, ct) });
        }

        return facets;
    }

    /// <summary>The requested fields in their invariant spelling, once each, in request order; 400 on anything else.</summary>
    private static List<string> ParseFields(string? fields)
    {
        if (string.IsNullOrWhiteSpace(fields))
            throw new InvalidParameterException("fields",
                $"Name at least one facet field: {string.Join(", ", FindingFacetFields.All)}.");

        if (fields.Length > FindingFacetFields.MaxFieldsParameterLength)
            throw new InvalidParameterException("fields",
                $"The fields parameter is longer than {FindingFacetFields.MaxFieldsParameterLength} characters.");

        var requested = new List<string>();
        foreach (var name in fields.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var canonical = FindingFacetFields.Canonical(name)
                            ?? throw new InvalidParameterException("fields",
                                $"'{name}' is not a facet field. Facet fields: {string.Join(", ", FindingFacetFields.All)}.");

            if (!requested.Contains(canonical)) requested.Add(canonical);
        }

        if (requested.Count == 0)
            throw new InvalidParameterException("fields",
                $"Name at least one facet field: {string.Join(", ", FindingFacetFields.All)}.");

        return requested;
    }

    /// <summary>
    /// Every name a clause of <paramref name="field"/>'s dimension can use: the invariant ones and their translations,
    /// which the mapper also accepts (<c>ApplicationEntityFilterMapperProvider</c> maps <c>localizer[name]</c> too).
    /// </summary>
    private List<string> DimensionNames(string field)
    {
        var localizer = localization.GetLocalizer();
        var names = new List<string>();

        foreach (var name in FindingFacetFields.SameDimension(field))
        {
            names.Add(name);

            // A translation spelled like another facet field's invariant name is that field's, never this one's.
            var localized = localizer[name].Value;
            if (!string.IsNullOrWhiteSpace(localized) && FindingFacetFields.Canonical(localized) is null)
                names.Add(localized);
        }

        return names;
    }

    private static Task<List<FindingFacetValue>> CountAsync(DAL.Context.AuditableContext dbContext,
        IQueryable<Vulnerability> matching, string field, CancellationToken ct) => field switch
    {
        FindingFacetFields.Impact => TopAsync(matching, v => v.Severity, s => s, ct),
        FindingFacetFields.Lifecycle => TopAsync(matching, v => v.LifecycleStatus, s => s.ToString(), ct),
        FindingFacetFields.Analyst => TopAsync(matching, v => v.AnalystId, Invariant, ct),
        FindingFacetFields.Source => TopAsync(matching, v => v.ImportSource, s => s, ct),
        FindingFacetFields.Technology => TopAsync(matching, v => v.Technology, s => s, ct),
        FindingFacetFields.Application => TopAsync(matching, v => v.EntityId, Invariant, ct),
        FindingFacetFields.Assignee => ByNameAsync(matching, v => v.AnalystId, ids => dbContext.Users.AsNoTracking()
            .Where(u => ids.Contains(u.Value)).Select(u => new IdName(u.Value, u.Name)), ct),
        FindingFacetFields.Entity => ByNameAsync(matching, v => v.EntityId, ids => dbContext.EntitiesProperties
            .AsNoTracking().Where(p => p.Type == "name" && ids.Contains(p.Entity)).OrderBy(p => p.Id)
            .Select(p => new IdName(p.Entity, p.Value)), ct),
        _ => throw new InvalidParameterException("fields", $"'{field}' is not a facet field.")
    };

    private static string? Invariant(int? id) => id?.ToString(CultureInfo.InvariantCulture);

    private sealed record IdName(int Id, string? Name);

    /// <summary>The most frequent values of <paramref name="key"/>, grouped by the database, ties by value.</summary>
    private static async Task<List<FindingFacetValue>> TopAsync<TKey>(IQueryable<Vulnerability> matching,
        Expression<Func<Vulnerability, TKey>> key, Func<TKey, string?> format, CancellationToken ct)
    {
        var rows = await matching.GroupBy(key)
            .Select(g => new { g.Key, Count = g.Count() })
            .OrderByDescending(g => g.Count).ThenBy(g => g.Key)
            .Take(FindingFacetFields.MaxValuesPerField)
            .ToListAsync(ct);

        return rows.Select(r => new FindingFacetValue { Value = format(r.Key), Count = r.Count }).ToList();
    }

    /// <summary>
    /// A field filtered by name but stored by id: grouped by the id (which every provider translates), then named from
    /// <paramref name="names"/>, merging ids that share a name. An id with no name counts as null, as the name filter
    /// would see it; the first name wins when one id has several.
    /// </summary>
    private static async Task<List<FindingFacetValue>> ByNameAsync(IQueryable<Vulnerability> matching,
        Expression<Func<Vulnerability, int?>> key, Func<List<int>, IQueryable<IdName>> names, CancellationToken ct)
    {
        var byId = await matching.GroupBy(key)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToListAsync(ct);

        var ids = byId.Where(r => r.Key != null).Select(r => r.Key!.Value).ToList();
        var nameOf = new Dictionary<int, string?>();
        if (ids.Count > 0)
            foreach (var row in await names(ids).ToListAsync(ct))
                nameOf.TryAdd(row.Id, row.Name);

        return byId
            .GroupBy(r => r.Key is { } id && nameOf.TryGetValue(id, out var name) ? name : null)
            .Select(g => new FindingFacetValue { Value = g.Key, Count = g.Sum(r => r.Count) })
            .OrderByDescending(v => v.Count).ThenBy(v => v.Value, StringComparer.Ordinal)
            .Take(FindingFacetFields.MaxValuesPerField)
            .ToList();
    }
}
