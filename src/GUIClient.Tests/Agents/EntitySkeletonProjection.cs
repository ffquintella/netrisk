using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using DAL.Entities;
using Model.DataCatalogue;
using Model.Entities;

namespace GUIClient.Tests.Agents;

/// <summary>
/// T679: what <c>GET /Entities/Skeleton</c> answers over a test's own entities and catalogue, written from the contract
/// (S81 §3) and as the desktop receives it: through JSON. ServerServices.Tests compiles this file too, and
/// <c>EntitySkeletonEquivalenceTest</c> holds it to the real service's answer byte for byte, so the agent tool tests that
/// read it stand on what the server says and not on this file's opinion of it.
/// </summary>
internal static class EntitySkeletonProjection
{
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);

    /// <param name="records">The catalogue the caller may read; null for a caller who may not read it.</param>
    public static EntitySkeletonDto Of(IReadOnlyList<Entity> entities, IReadOnlyList<DataRecordSummaryDto>? records,
        EntitySkeletonQuery query) =>
        JsonSerializer.Deserialize<EntitySkeletonDto>(ToJson(Project(entities, records, query)), Wire)!;

    public static string ToJson(EntitySkeletonDto skeleton) => JsonSerializer.Serialize(skeleton, Wire);

    private static EntitySkeletonDto Project(IReadOnlyList<Entity> entities, IReadOnlyList<DataRecordSummaryDto>? records,
        EntitySkeletonQuery query)
    {
        var byId = entities.ToDictionary(e => e.Id);
        var answered = new SortedSet<int>();
        var pending = new Queue<int>(query.Ids is null
            ? byId.Keys
            : query.Ids.Concat(entities.Where(e => query.Children && e.Parent is { } p && query.Ids.Contains(p)).Select(e => e.Id)));
        while (pending.TryDequeue(out var id))
            if (byId.TryGetValue(id, out var entity) && answered.Add(id) && entity.Parent is { } parent)
                pending.Enqueue(parent);

        var levels = answered.SelectMany(id => Values(byId[id], "securityClassification") ?? [])
            .Select(v => int.TryParse(v?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var level) ? level : 0)
            .Where(id => byId.TryGetValue(id, out var level) && level.DefinitionName == "securityClassificationLevel")
            .Except(answered).ToHashSet();

        return new EntitySkeletonDto
        {
            SchemaVersion = 1,
            CatalogueIncluded = records is not null,
            Answerable = query.Ids is null ? null : answered.ToList(),
            Rows = answered.Concat(levels).Order().Select(id => Row(byId[id], levels.Contains(id), records, query.Fields)).ToList()
        };
    }

    private static EntitySkeletonRow Row(Entity entity, bool contextOnly, IReadOnlyList<DataRecordSummaryDto>? records,
        EntitySkeletonFields fields)
    {
        var row = new EntitySkeletonRow { Id = entity.Id, ParentId = entity.Parent, Type = entity.DefinitionName };
        if (entity.DefinitionName == "securityClassificationLevel") row.Sensitive = Values(entity, "sensitive");
        if (contextOnly) return row;
        row.Classification = Values(entity, "securityClassification");
        if (entity.DefinitionName == "organizationData" && records is not null)
        {
            var record = records.FirstOrDefault(r => r.EntityId == entity.Id);
            row.Catalogue = new EntitySkeletonCatalogue
            {
                Catalogued = record?.Catalogued ?? false, PersonalData = record?.PersonalData,
                InvolvesMinors = record?.InvolvesMinors, LargeVolume = record?.LargeVolume,
                StrategicResearch = record?.StrategicResearch
            };
        }

        if (fields != EntitySkeletonFields.Summary) return row;
        (row.Name, row.Status, row.UpdatedAt) = (Values(entity, "name")?[0], entity.Status, entity.Updated);
        return row;
    }

    /// <summary>The raw values of a property by property id; null when the entity has none.</summary>
    private static List<string?>? Values(Entity entity, string type)
    {
        var values = (entity.EntitiesProperties ?? []).Where(p => p.Type == type).OrderBy(p => p.Id)
            .Select(p => (string?)p.Value).ToList();
        return values.Count == 0 ? null : values;
    }
}
