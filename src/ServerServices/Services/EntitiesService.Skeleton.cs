using System.Data;
using DAL.Context;
using Microsoft.EntityFrameworkCore;
using Model.Entities;
using SharedServices.DataPolicy;

namespace ServerServices.Services;

/// <summary>
/// The entity skeleton (T674, S81): the raw values <see cref="AgentEntityClassifier"/> reads and nothing else. It selects
/// rows and never decides a class, so the desktop's classifier stays the only one; <c>EntitySkeletonEquivalenceTest</c>
/// holds it to the classes the whole map gives.
/// </summary>
public partial class EntitiesService
{
    /// <summary>Above this many ids, a closure's rows are picked in memory instead of being listed in the SQL.</summary>
    private const int MaxListedIds = 1000;

    private sealed record SkeletonNode(int Id, int? Parent, string Type, string? Status, DateTime? Updated);

    public async Task<EntitySkeletonDto> GetSkeletonAsync(EntitySkeletonQuery query, bool includeCatalogue,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        await using var db = DalService.GetContext();
        // The in-memory provider has no transactions.
        if (!db.Database.IsRelational()) return await ReadSkeletonAsync(db, query, includeCatalogue, ct);

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async token =>
        {
            // One snapshot for tree, properties and catalogue: inheritance is never read across two states of the map. A
            // context per attempt, as every retried unit here; nothing is written, so the disposal's rollback ends it.
            await using var attempt = DalService.GetContext();
            await using var snapshot = await attempt.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
            return await ReadSkeletonAsync(attempt, query, includeCatalogue, token);
        }, ct);
    }

    /// <summary>The reads of <see cref="GetSkeletonAsync"/>, over the context the caller opened. Internal for its MariaDB test.</summary>
    internal static async Task<EntitySkeletonDto> ReadSkeletonAsync(NRDbContext db, EntitySkeletonQuery query,
        bool includeCatalogue, CancellationToken ct)
    {
        var summary = query.Fields == EntitySkeletonFields.Summary;

        // Read from the database every time, never from DalService.GetEntityTree: that tree is cached, and a node just moved
        // under a classified one would still be answered without what it inherits (S81 I3).
        var entities = db.Entities.AsNoTracking();
        var tree = (summary
                ? await entities.Select(e => new { e.Id, e.Parent, e.DefinitionName, Status = (string?)e.Status, Updated = (DateTime?)e.Updated })
                    .ToListAsync(ct)
                : await entities.Select(e => new { e.Id, e.Parent, e.DefinitionName, Status = (string?)null, Updated = (DateTime?)null })
                    .ToListAsync(ct))
            .ToDictionary(e => e.Id, e => new SkeletonNode(e.Id, e.Parent, e.DefinitionName, e.Status, e.Updated));

        var answerable = query.IsComplete ? null : Closure(tree, query);
        var types = summary
            ? new[] { AgentEntityClassifier.ClassificationProperty, AgentEntityClassifier.SensitiveProperty, NameProperty }
            : [AgentEntityClassifier.ClassificationProperty, AgentEntityClassifier.SensitiveProperty];
        var values = await ReadValuesAsync(db, types, answerable, ct);

        var context = new HashSet<int>();
        if (answerable is not null)
        {
            // The levels the closure's own rows point at, found with the classifier's parse. A value pointing at nothing, or
            // at something that is not a level, brings no row, and the classifier then withholds it like the whole map does.
            foreach (var value in answerable.SelectMany(id => ValuesOf(id, AgentEntityClassifier.ClassificationProperty) ?? []))
                if (AgentEntityClassifier.TryParseLevelId(value, out var levelId) && !answerable.Contains(levelId) &&
                    tree.TryGetValue(levelId, out var level) && level.Type == AgentEntityClassifier.LevelDefinition)
                    context.Add(levelId);
            foreach (var (key, marks) in await ReadValuesAsync(db, [AgentEntityClassifier.SensitiveProperty], context, ct))
                values[key] = marks;
        }

        var catalogue = includeCatalogue ? await ReadCatalogueAsync(db, answerable, ct) : [];

        return new EntitySkeletonDto
        {
            SchemaVersion = EntitySkeletonDto.CurrentSchemaVersion,
            CatalogueIncluded = includeCatalogue,
            Answerable = answerable?.Order().ToList(),
            Rows = (answerable is null ? tree.Values : answerable.Concat(context).Select(id => tree[id]))
                .OrderBy(n => n.Id).Select(Row).ToList()
        };

        List<string?>? ValuesOf(int id, string type) => values.GetValueOrDefault((id, type));

        EntitySkeletonRow Row(SkeletonNode node)
        {
            var row = new EntitySkeletonRow
            {
                Id = node.Id, ParentId = node.Parent, Type = node.Type,
                Sensitive = node.Type == AgentEntityClassifier.LevelDefinition
                    ? ValuesOf(node.Id, AgentEntityClassifier.SensitiveProperty)
                    : null
            };
            if (context.Contains(node.Id)) return row; // a level there as context: only its mark is needed

            row.Classification = ValuesOf(node.Id, AgentEntityClassifier.ClassificationProperty);
            if (includeCatalogue && node.Type == AgentEntityClassifier.DataRecordDefinition)
                row.Catalogue = catalogue.GetValueOrDefault(node.Id) ?? new EntitySkeletonCatalogue { Catalogued = false };
            if (!summary) return row;
            row.Name = ValuesOf(node.Id, NameProperty)?[0];
            row.Status = node.Status;
            row.UpdatedAt = node.Updated;
            return row;
        }
    }

    /// <summary>The entities asked for that exist, their direct children when asked for, and every ancestor of both.</summary>
    private static HashSet<int> Closure(IReadOnlyDictionary<int, SkeletonNode> tree, EntitySkeletonQuery query)
    {
        var seeds = query.Ids!.Where(tree.ContainsKey).ToHashSet();
        if (query.Children)
            seeds.UnionWith(tree.Values.Where(n => n.Parent is { } parent && query.Ids!.Contains(parent)).Select(n => n.Id).ToList());

        var closure = new HashSet<int>();
        foreach (var seed in seeds)
            // Stops at a node already walked, so a cycle ends; a parent that is not in the map stays absent and is withheld.
            for (int? current = seed; current is { } id && tree.TryGetValue(id, out var node) && closure.Add(id);)
                current = node.Parent;
        return closure;
    }

    /// <summary>
    /// The raw values of <paramref name="types"/> by property id, for <paramref name="ids"/> or for every entity. The column's
    /// collation ignores case and trailing spaces and the classifier does not: the key keeps the stored spelling, so a row only
    /// the collation matched is under a name nobody looks up.
    /// </summary>
    private static async Task<Dictionary<(int Entity, string Type), List<string?>>> ReadValuesAsync(NRDbContext db,
        string[] types, IReadOnlySet<int>? ids, CancellationToken ct)
    {
        if (ids is { Count: 0 }) return [];

        var properties = db.EntitiesProperties.AsNoTracking().Where(p => types.Contains(p.Type));
        if (ids is { Count: <= MaxListedIds })
        {
            var listed = ids.ToList();
            properties = properties.Where(p => listed.Contains(p.Entity));
        }

        var rows = await properties.OrderBy(p => p.Id).Select(p => new { p.Entity, p.Type, p.Value }).ToListAsync(ct);
        return rows.Where(p => ids?.Contains(p.Entity) != false)
            .GroupBy(p => (p.Entity, p.Type))
            .ToDictionary(g => g.Key, g => g.Select(p => (string?)p.Value).ToList());
    }

    /// <summary>The catalogue marks, by data record: five columns and no finding computed, unlike <c>GetRecordsAsync</c>.</summary>
    private static async Task<Dictionary<int, EntitySkeletonCatalogue>> ReadCatalogueAsync(NRDbContext db,
        IReadOnlySet<int>? ids, CancellationToken ct)
    {
        if (ids is { Count: 0 }) return [];

        var entries = db.DataCatalogueEntries.AsNoTracking();
        if (ids is { Count: <= MaxListedIds })
        {
            var listed = ids.ToList();
            entries = entries.Where(e => listed.Contains(e.EntityId));
        }

        return (await entries.Select(e => new { e.EntityId, e.PersonalData, e.InvolvesMinors, e.LargeVolume, e.StrategicResearch })
                .ToListAsync(ct))
            .ToDictionary(e => e.EntityId, e => new EntitySkeletonCatalogue
            {
                Catalogued = true, PersonalData = e.PersonalData, InvolvesMinors = e.InvolvesMinors,
                LargeVolume = e.LargeVolume, StrategicResearch = e.StrategicResearch
            });
    }
}
