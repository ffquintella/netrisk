using DAL.Context;
using DAL.Entities;
using Gridify;
using Microsoft.EntityFrameworkCore;
using Model.Assessments;
using Model.Exceptions;
using ServerServices.Filtering;

namespace ServerServices.Assessments;

/// <summary>
/// The entities an entity question offers (M85, T535, S71 D10): the caller's entity scope first and always, then the
/// question's filter, which can only narrow it. The entity map carries no query filter, so the scope is applied here.
/// </summary>
public static class AssessmentEntityCandidates
{
    /// <summary>The parameter name refusals of a filter carry.</summary>
    public const string FilterParameter = "entityFilterJson";

    /// <summary>
    /// The filter's Sieve fields, culture-free on purpose: a stored filter is evaluated under every request's culture,
    /// so it cannot depend on one (the list endpoints' maps are localised per request).
    /// </summary>
    public static IGridifyMapper<Entity> Mapper()
    {
        var mapper = new GridifyMapper<Entity>();
        mapper.AddMap("id", e => e.Id);
        mapper.AddMap("name", e => e.EntitiesProperties.Where(p => p.Type == "name").Select(p => p.Value));
        mapper.AddMap("type", e => e.DefinitionName);
        mapper.AddMap("status", e => e.Status);
        mapper.AddMap("parent", e => e.Parent);
        return mapper;
    }

    /// <summary>
    /// The canonical JSON of a filter about to be stored, or an <see cref="InvalidParameterException"/> naming what is
    /// wrong: malformed, unknown members, a root the caller cannot see (same answer as one that does not exist), a
    /// clause without an operator, a field outside <see cref="AssessmentEntityFilter.FilterFields"/>.
    /// </summary>
    public static string? Validate(NRDbContext db, EntityTree tree, EntityScope scope, string? json)
    {
        var filter = Parse(json);
        if (filter is null) return null;

        if (filter.RootEntityId is { } root && !(scope.Allows(root) && db.Entities.AsNoTracking().Any(e => e.Id == root)))
            throw new InvalidParameterException(FilterParameter, $"rootEntityId {root} is not an entity you can see.");

        // Run it once: Gridify builds the predicate eagerly, and running it also catches what only the provider refuses.
        var query = Query(db, tree, scope, filter);
        try
        {
            _ = query.Any();
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidParameterException(FilterParameter, "The filter cannot be applied: " + ex.Message);
        }

        return filter.ToJson();
    }

    /// <summary>A stored or submitted filter, or an <see cref="InvalidParameterException"/> with the reason.</summary>
    public static AssessmentEntityFilter? Parse(string? json)
    {
        var filter = AssessmentEntityFilter.Parse(json, out var error);
        if (error is not null) throw new InvalidParameterException(FilterParameter, error);
        if (filter is null) return null;

        if (SieveSyntaxTranslator.FirstClauseWithoutOperator(filter.Filter) is { } clause)
            throw new InvalidParameterException(FilterParameter, $"The clause '{clause}' has no Sieve operator (==, !=, @=, ...).");

        return filter;
    }

    /// <summary>
    /// The entities <paramref name="filter"/> offers a caller with <paramref name="scope"/>. A filter Gridify cannot
    /// apply is an <see cref="InvalidParameterException"/>.
    /// </summary>
    public static IQueryable<Entity> Query(NRDbContext db, EntityTree tree, EntityScope scope, AssessmentEntityFilter? filter)
    {
        var query = db.Entities.AsNoTracking();

        // The scope first: everything below can only take entities away from it.
        if (!scope.IsUnrestricted)
        {
            var allowed = scope.EntityIds.ToArray();
            query = query.Where(e => allowed.Contains(e.Id));
        }

        if (filter is null) return query;

        if (filter.RootEntityId is { } root)
        {
            var subtree = tree.SelfAndDescendants(root).Where(id => filter.IncludeRoot || id != root).ToArray();
            query = query.Where(e => subtree.Contains(e.Id));
        }

        if (filter.Types is { Count: > 0 } types)
        {
            var lowered = types.Select(t => t.Trim().ToLowerInvariant()).ToArray();
            query = query.Where(e => lowered.Contains(e.DefinitionName.ToLower()));
        }

        if (string.IsNullOrWhiteSpace(filter.Filter)) return query;

        try
        {
            return query.ApplySieveFilter(filter.Filter, Mapper());
        }
        catch (Exception ex) when (ex is GridifyMapperException or GridifyQueryException or GridifyFilteringException)
        {
            throw new InvalidParameterException(FilterParameter, "The filter cannot be applied: " + ex.Message);
        }
    }

    /// <summary>The options of <paramref name="query"/> as the picker shows them, by name then id.</summary>
    public static IQueryable<AssessmentEntityOption> Options(IQueryable<Entity> query) =>
        query.Select(e => new
            {
                e.Id,
                Name = e.EntitiesProperties.Where(p => p.Type == "name").Select(p => p.Value).FirstOrDefault(),
                e.DefinitionName
            })
            .OrderBy(e => e.Name).ThenBy(e => e.Id)
            .Select(e => new AssessmentEntityOption { Id = e.Id, Name = e.Name, Type = e.DefinitionName });
}
