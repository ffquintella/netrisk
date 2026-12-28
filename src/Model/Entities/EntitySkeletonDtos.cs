using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Serialization;
using DAL.Enums;

namespace Model.Entities;

/// <summary>What each row of the entity skeleton carries besides what the data classification reads.</summary>
public enum EntitySkeletonFields
{
    /// <summary>Only what the classification reads.</summary>
    Classification,

    /// <summary>And the entity's name, status and last update.</summary>
    Summary
}

/// <summary>
/// A read of <c>GET /Entities/Skeleton</c> (S81 §3): every entity (<see cref="Ids"/> null), or the closure of up to
/// <see cref="MaxIds"/> of them — what classifying them takes, their direct children included on request. There is
/// deliberately no filter by type or name: a count of withheld items would then test the filter (S81 I4).
/// </summary>
public sealed class EntitySkeletonQuery
{
    public const int MaxIds = 100;

    private EntitySkeletonQuery(IReadOnlyList<int>? ids, bool children, EntitySkeletonFields fields)
    {
        Ids = ids;
        Children = children;
        Fields = fields;
    }

    /// <summary>The entities asked for, distinct and ascending; null for every entity.</summary>
    public IReadOnlyList<int>? Ids { get; }

    /// <summary>Whether the direct children of <see cref="Ids"/> are asked for too.</summary>
    public bool Children { get; }

    public EntitySkeletonFields Fields { get; }

    public bool IsComplete => Ids is null;

    public static EntitySkeletonQuery Complete(EntitySkeletonFields fields = EntitySkeletonFields.Classification) =>
        new(null, false, fields);

    /// <exception cref="ArgumentException">No id, more than <see cref="MaxIds"/>, or one that is not positive.</exception>
    public static EntitySkeletonQuery Closure(IEnumerable<int> ids, bool children = false,
        EntitySkeletonFields fields = EntitySkeletonFields.Classification)
    {
        var distinct = ids.Distinct().Order().ToArray();
        if (distinct.Length is 0 or > MaxIds || distinct[0] <= 0)
            throw new ArgumentException($"A closure takes 1 to {MaxIds} positive ids.", nameof(ids));
        return new EntitySkeletonQuery(distinct, children, fields);
    }

    /// <summary>
    /// The query the request's raw parameters say (S81 I8); null means the parameter was not sent. Anything the contract does
    /// not name is refused, an empty <c>ids</c> included: read as "not sent", it would answer every entity instead of none.
    /// </summary>
    public static bool TryParse(string? ids, string? children, string? fields, out EntitySkeletonQuery? query,
        out string error, out string message)
    {
        query = null;
        (error, message) = ("", "");

        EntitySkeletonFields wanted;
        switch (fields)
        {
            case null or "classification": wanted = EntitySkeletonFields.Classification; break;
            case "summary": wanted = EntitySkeletonFields.Summary; break;
            default:
                (error, message) = ("invalid_fields", "'fields' is 'classification' or 'summary'.");
                return false;
        }

        var withChildren = false;
        if (children is not null && !bool.TryParse(children, out withChildren))
        {
            (error, message) = ("invalid_children", "'children' is 'true' or 'false'.");
            return false;
        }

        if (ids is null)
        {
            if (children is not null)
            {
                (error, message) = ("children_requires_ids", "'children' is only valid together with 'ids'.");
                return false;
            }

            query = Complete(wanted);
            return true;
        }

        // One more than the limit is enough to refuse the list without splitting the rest of it.
        var parts = ids.Split(',', MaxIds + 1);
        if (parts.Length > MaxIds)
        {
            (error, message) = ("too_many_ids", $"'ids' takes at most {MaxIds} entity ids.");
            return false;
        }

        var parsed = new List<int>(parts.Length);
        foreach (var part in parts)
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
            {
                (error, message) = ("invalid_ids", "'ids' is a comma-separated list of positive entity ids.");
                return false;
            }
            parsed.Add(id);
        }

        query = Closure(parsed, withChildren, wanted);
        return true;
    }

    /// <summary>The query's parameters as the endpoint takes them; two equal queries have the same ones.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Parameters()
    {
        var parameters = new List<KeyValuePair<string, string>>();
        if (Ids is not null)
            parameters.Add(new("ids", string.Join(",", Ids.Select(i => i.ToString(CultureInfo.InvariantCulture)))));
        if (Children) parameters.Add(new("children", "true"));
        parameters.Add(new("fields", Fields == EntitySkeletonFields.Summary ? "summary" : "classification"));
        return parameters;
    }

    /// <summary>The parameters as one string: equal for equal queries, so it can key a shared request.</summary>
    public override string ToString() => string.Join("&", Parameters().Select(p => $"{p.Key}={p.Value}"));
}

/// <summary>
/// The entity skeleton (S81 §3): for each entity, only what the agent data classification reads, with raw values the
/// server never interprets. The members a reader cannot do without are required, so a body missing one is unreadable
/// rather than read as "not classified".
/// </summary>
public sealed class EntitySkeletonDto
{
    /// <summary>The one version a reader classifies from; any other is unreadable (S81 I2).</summary>
    public const int CurrentSchemaVersion = 1;

    [JsonRequired] public int SchemaVersion { get; set; }

    /// <summary>False when the caller may not read the data catalogue: every data record is then unknown, not unmarked.</summary>
    [JsonRequired] public bool CatalogueIncluded { get; set; }

    /// <summary>
    /// For a closure, the ids whose classification these rows establish: those asked for that exist, the children asked for,
    /// and every ancestor. The other rows are the classification levels they point at, there as context only. Null for a
    /// complete skeleton, which answers for every row.
    /// </summary>
    [JsonRequired] public List<int>? Answerable { get; set; }

    [JsonRequired] public List<EntitySkeletonRow> Rows { get; set; } = [];

    /// <summary>
    /// Whether this can be read as the answer to <paramref name="query"/>: the version this reader knows, whole rows (with
    /// their summary when it was asked for), and <see cref="Answerable"/> said exactly when a closure was asked for — a
    /// partial answer never passes for a complete one.
    /// </summary>
    public bool Answers(EntitySkeletonQuery query)
    {
        if (SchemaVersion != CurrentSchemaVersion || Rows is null || Rows.Any(r => r?.Type is null) ||
            query.IsComplete != (Answerable is null)) return false;
        if (query.Fields == EntitySkeletonFields.Classification) return true;
        var answerable = Answerable?.ToHashSet(); // the levels a closure brings as context carry no summary
        return Rows.All(r => r.UpdatedAt is not null || answerable?.Contains(r.Id) == false);
    }
}

/// <summary>One entity of an <see cref="EntitySkeletonDto"/>. An absent optional member means the entity has none.</summary>
public sealed class EntitySkeletonRow
{
    [JsonRequired] public int Id { get; set; }

    /// <summary>Required even when null: a row without it would read as a root, and lose what it inherits.</summary>
    [JsonRequired] public int? ParentId { get; set; }

    /// <summary>The entity's definition name.</summary>
    [JsonRequired] public string Type { get; set; } = "";

    /// <summary>Every raw <c>securityClassification</c> value, by property id.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string?>? Classification { get; set; }

    /// <summary>Every raw <c>sensitive</c> value, by property id; only on a <c>securityClassificationLevel</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string?>? Sensitive { get; set; }

    /// <summary>Only on an <c>organizationData</c>, and only when <see cref="EntitySkeletonDto.CatalogueIncluded"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EntitySkeletonCatalogue? Catalogue { get; set; }

    /// <summary>With <see cref="EntitySkeletonFields.Summary"/>: the entity's name, the property of the lowest id.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; set; }

    /// <summary>With <see cref="EntitySkeletonFields.Summary"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Status { get; set; }

    /// <summary>With <see cref="EntitySkeletonFields.Summary"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? UpdatedAt { get; set; }
}

/// <summary>
/// The marks of a data record's catalogue entry (S52 §4.2), as <c>DataRecordSummaryDto</c> carries them: null when not
/// declared or not catalogued, which a reader takes as unknown and never as "no".
/// </summary>
public sealed class EntitySkeletonCatalogue
{
    [JsonRequired] public bool Catalogued { get; set; }
    public PersonalDataCategory? PersonalData { get; set; }
    public bool? InvolvesMinors { get; set; }
    public bool? LargeVolume { get; set; }
    public bool? StrategicResearch { get; set; }
}
