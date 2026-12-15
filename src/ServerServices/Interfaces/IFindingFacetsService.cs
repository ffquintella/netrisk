using Model.Findings;

namespace ServerServices.Interfaces;

/// <summary>
/// The facets of the findings list (M81, T524, S69): per value of each requested field, how many findings match the
/// filter minus that field's own terms. Reads through the caller's entity scope, as the list does.
/// </summary>
public interface IFindingFacetsService
{
    /// <param name="filters">The list endpoint's <c>filters</c>, in the same syntax and with the same field names.</param>
    /// <param name="fields">Comma-separated, from <see cref="FindingFacetFields.All"/>.</param>
    /// <exception cref="Model.Exceptions.InvalidParameterException">
    /// No field, a field outside the allowlist, or a parameter over its length bound.
    /// </exception>
    /// <exception cref="Gridify.GridifyFilteringException">A filter value that does not fit its field.</exception>
    /// <exception cref="Gridify.GridifyMapperException">A filter naming a field the list does not filter on.</exception>
    Task<List<FindingFacet>> GetFacetsAsync(string? filters, string? fields, CancellationToken ct = default);
}
