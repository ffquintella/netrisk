using Gridify;

using ServerServices.Filtering;

namespace ServerServices.Filtering;

/// <summary>
/// Applies a <see cref="ListQuery"/> to a queryable: filter, count, sort, page. Replaces the
/// two-call <c>SieveProcessor.Apply</c> idiom, which ran the filter twice — once with paging
/// suppressed to get the total, once for the rows.
/// </summary>
public static class EntityFilterExtensions
{
    /// <summary>
    /// Filter only — no sort, no paging. The export endpoint streams every matching row.
    /// </summary>
    public static IQueryable<T> ApplyListFilter<T>(
        this IQueryable<T> source, ListQuery query, IGridifyMapper<T> mapper) =>
        source.ApplySieveFilter(query.Filters, mapper);

    /// <summary>
    /// Applies a filter in the list endpoints' <c>filters</c> syntax (Sieve's, see <see cref="SieveSyntaxTranslator"/>).
    /// Gridify builds the predicate eagerly from the caller's text, so a failure here is the caller's error: a non-number
    /// for an integer column (<c>id=abc</c>, <see cref="ArgumentException"/>) or an ordering operator on an enumeration
    /// (<see cref="InvalidOperationException"/>) used to be a 500 and is raised as Gridify's own 400 exception.
    /// </summary>
    public static IQueryable<T> ApplySieveFilter<T>(
        this IQueryable<T> source, string? sieveFilter, IGridifyMapper<T> mapper)
    {
        var filter = SieveSyntaxTranslator.TranslateFilter(sieveFilter);

        try
        {
            return source.ApplyFiltering(filter, mapper);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or FormatException
                                       or OverflowException)
        {
            throw new GridifyFilteringException($"The filter '{filter}' does not fit its field: {ex.Message}");
        }
    }

    /// <summary>
    /// The requested page and the total number of rows matching the filter before paging.
    /// </summary>
    public static (List<T> Rows, int TotalCount) ApplyListQuery<T>(
        this IQueryable<T> source, ListQuery query, IGridifyMapper<T> mapper)
    {
        var filtered = source.ApplySieveFilter(query.Filters, mapper);

        // Counted before paging: the client renders "n of total", not "n of this page".
        var totalCount = filtered.Count();

        var sort = SieveSyntaxTranslator.TranslateSort(query.Sorts);
        if (!string.IsNullOrWhiteSpace(sort)) filtered = filtered.ApplyOrdering(sort, mapper);

        var pageSize = FilterBounds.ResolvePageSize(query.PageSize);
        var page = FilterBounds.ResolvePage(query.Page);

        return (filtered.Skip((page - 1) * pageSize).Take(pageSize).ToList(), totalCount);
    }
}
