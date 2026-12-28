using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DAL.Entities;
using DAL.Enums;
using Model.DataCatalogue;
using Model.Entities;

namespace SharedServices.DataPolicy;

/// <summary>
/// The data classes an organisation may keep away from agents (T362, S55 risk table "data leaves the machine"). Each is a
/// term of the S52 catalogue of a data record (<c>organizationData</c>) or of the S46 security classification:
/// nothing here invents a classification, it reads the ones NetRisk already keeps.
/// </summary>
public enum AgentDataClass
{
    /// <summary>S52 <see cref="PersonalDataCategory.Personal"/> — personal data (LGPD art. 5º, I).</summary>
    PersonalData,

    /// <summary>S52 <see cref="PersonalDataCategory.SensitivePersonal"/> — sensitive personal data (art. 5º, II).</summary>
    SensitivePersonalData,

    /// <summary>S52 <c>involves_minors</c> — data of children or adolescents (art. 14).</summary>
    ChildrenData,

    /// <summary>S52 <c>large_volume</c> — a large volume of data (one of the three conditions of flag 5).</summary>
    LargeVolume,

    /// <summary>S52 <c>strategic_research</c> — strategic research (flag 5).</summary>
    StrategicResearch,

    /// <summary>S46 — classified at a <c>securityClassificationLevel</c> marked <c>sensitive</c>.</summary>
    SensitiveClassification
}

/// <summary>Names and sets of <see cref="AgentDataClass"/>.</summary>
public static class AgentDataClasses
{
    /// <summary>Every class. An item whose classification cannot be established is treated as holding all of them.</summary>
    public static IReadOnlySet<AgentDataClass> All { get; } = Enum.GetValues<AgentDataClass>().ToHashSet();

    public static IReadOnlySet<AgentDataClass> None { get; } = new HashSet<AgentDataClass>();

    /// <summary>
    /// What flag 5 (S46, widened by S52 D6) can mean: sensitive personal data, a large volume, strategic research, or a
    /// sensitive classification. The flag does not say which, so a flagged risk is taken to hold all four (fails closed).
    /// </summary>
    public static IReadOnlySet<AgentDataClass> SensitiveDataFlag { get; } = new HashSet<AgentDataClass>
    {
        AgentDataClass.SensitivePersonalData, AgentDataClass.LargeVolume, AgentDataClass.StrategicResearch,
        AgentDataClass.SensitiveClassification
    };

    private static readonly IReadOnlyDictionary<AgentDataClass, string> Names = new Dictionary<AgentDataClass, string>
    {
        [AgentDataClass.PersonalData] = "personal_data",
        [AgentDataClass.SensitivePersonalData] = "sensitive_personal_data",
        [AgentDataClass.ChildrenData] = "children_data",
        [AgentDataClass.LargeVolume] = "large_volume",
        [AgentDataClass.StrategicResearch] = "strategic_research",
        [AgentDataClass.SensitiveClassification] = "sensitive_classification"
    };

    /// <summary>The stored and documented name of a class.</summary>
    public static string NameOf(AgentDataClass dataClass) => Names[dataClass];

    /// <summary>The localization key of a class's label in the Agents window and the access dialog (all three .resx).</summary>
    public static string LabelKey(AgentDataClass dataClass) => "AgentDataClass" + dataClass;

    public static bool TryParse(string? name, out AgentDataClass dataClass)
    {
        foreach (var (key, value) in Names)
        {
            if (!string.Equals(value, name, StringComparison.Ordinal)) continue;
            dataClass = key;
            return true;
        }
        dataClass = default;
        return false;
    }
}

/// <summary>
/// All the classifier reads of one entity (S81 I1), whichever read it came from: the whole map's entity or a row of the
/// skeleton. A value list holds the raw values of that property, blanks included.
/// </summary>
public sealed record ClassifierNode(int Id, int? Parent, string? DefinitionName, IReadOnlyList<string?> ClassificationValues,
    IReadOnlyList<string?> SensitiveValues)
{
    public static ClassifierNode From(Entity entity) => new(entity.Id, entity.Parent, entity.DefinitionName,
        Values(entity, AgentEntityClassifier.ClassificationProperty), Values(entity, AgentEntityClassifier.SensitiveProperty));

    public static ClassifierNode From(EntitySkeletonRow row) => new(row.Id, row.ParentId, row.Type,
        row.Classification ?? [], row.Sensitive ?? []);

    private static IReadOnlyList<string?> Values(Entity entity, string type) =>
        (entity.EntitiesProperties ?? []).Where(p => p.Type == type).Select(p => (string?)p.Value).ToList();
}

/// <summary>
/// The classes of each entity (pure): its own — the S46 classification level it points at, and for a data record the S52
/// catalogue — plus every ancestor's, so whatever sits under a classified node is classified with it. Anything that cannot
/// be established reads as <see cref="AgentDataClasses.All"/>: S52 D4, "absent is never compliant". Shared with the server
/// (T677) so one test proves the whole map and the skeleton classify alike (<c>EntitySkeletonEquivalenceTest</c>); the
/// server selects rows with these names and never decides a class.
/// </summary>
public static class AgentEntityClassifier
{
    public const string DataRecordDefinition = "organizationData";
    public const string LevelDefinition = "securityClassificationLevel";
    public const string ClassificationProperty = "securityClassification";
    public const string SensitiveProperty = "sensitive";

    /// <param name="records">The catalogue; null when it could not be read (every data record is then unknown).</param>
    public static IReadOnlyDictionary<int, IReadOnlySet<AgentDataClass>> Classify(IReadOnlyList<Entity> entities,
        IReadOnlyList<DataRecordSummaryDto>? records) => Classify(entities.Select(ClassifierNode.From), records);

    /// <summary>
    /// The classes of every row of <paramref name="skeleton"/>. Of a closure, only those of its
    /// <see cref="EntitySkeletonDto.Answerable"/> ids are an entity's classes: the other rows are there as context.
    /// </summary>
    public static IReadOnlyDictionary<int, IReadOnlySet<AgentDataClass>> Classify(EntitySkeletonDto skeleton) =>
        Classify(skeleton.Rows.Select(ClassifierNode.From), skeleton.CatalogueIncluded
            ? skeleton.Rows.Where(r => r.Catalogue is not null).Select(r => new DataRecordSummaryDto
            {
                EntityId = r.Id, Catalogued = r.Catalogue!.Catalogued, PersonalData = r.Catalogue.PersonalData,
                InvolvesMinors = r.Catalogue.InvolvesMinors, LargeVolume = r.Catalogue.LargeVolume,
                StrategicResearch = r.Catalogue.StrategicResearch
            }).ToList()
            : null);

    private static IReadOnlyDictionary<int, IReadOnlySet<AgentDataClass>> Classify(IEnumerable<ClassifierNode> nodes,
        IReadOnlyList<DataRecordSummaryDto>? records)
    {
        var byId = new Dictionary<int, ClassifierNode>();
        foreach (var node in nodes) byId[node.Id] = node;
        // Duplicate rows for one record (not expected: the table is unique per node) are united, never one picked.
        var catalogue = records?.GroupBy(r => r.EntityId).ToDictionary(g => g.Key, g => (IReadOnlyList<DataRecordSummaryDto>)g.ToList());

        var own = byId.ToDictionary(p => p.Key, p => Own(p.Value, byId, catalogue));
        var effective = new Dictionary<int, IReadOnlySet<AgentDataClass>>();
        foreach (var id in byId.Keys) effective[id] = Effective(id, byId, own, effective);
        return effective;
    }

    /// <summary>The id of the level a raw <c>securityClassification</c> value points at; false when it is not one.</summary>
    public static bool TryParseLevelId(string? value, out int levelId) =>
        int.TryParse(value?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out levelId);

    private static IReadOnlySet<AgentDataClass> Effective(int id, IReadOnlyDictionary<int, ClassifierNode> byId,
        IReadOnlyDictionary<int, HashSet<AgentDataClass>> own, Dictionary<int, IReadOnlySet<AgentDataClass>> effective)
    {
        if (effective.TryGetValue(id, out var known)) return known;
        var classes = new HashSet<AgentDataClass>();
        var seen = new HashSet<int>();
        int? current = id;
        while (current is { } node)
        {
            if (!seen.Add(node) || !byId.TryGetValue(node, out var entity))
                return AgentDataClasses.All; // a cycle, or a parent that is not on the list
            if (node != id && effective.TryGetValue(node, out var ancestors))
            {
                classes.UnionWith(ancestors);
                break;
            }
            classes.UnionWith(own[node]);
            current = entity.Parent;
        }
        return classes;
    }

    private static HashSet<AgentDataClass> Own(ClassifierNode entity, IReadOnlyDictionary<int, ClassifierNode> byId,
        IReadOnlyDictionary<int, IReadOnlyList<DataRecordSummaryDto>>? catalogue)
    {
        var classes = new HashSet<AgentDataClass>();
        foreach (var value in entity.ClassificationValues)
        {
            if (string.IsNullOrWhiteSpace(value)) continue; // a nullable property saved empty: not classified (S46)
            if (!TryParseLevelId(value, out var levelId) ||
                !byId.TryGetValue(levelId, out var level) || level.DefinitionName != LevelDefinition)
                return AgentDataClasses.All.ToHashSet();
            switch (SensitiveMark(level))
            {
                case true: classes.Add(AgentDataClass.SensitiveClassification); break;
                case null: return AgentDataClasses.All.ToHashSet();
            }
        }

        if (entity.DefinitionName != DataRecordDefinition) return classes;
        if (catalogue is null || !catalogue.TryGetValue(entity.Id, out var rows))
            return AgentDataClasses.All.ToHashSet(); // not catalogued, or the catalogue unreadable (S52 D4)
        foreach (var record in rows)
        {
            if (Record(record) is not { } recordClasses) return AgentDataClasses.All.ToHashSet();
            classes.UnionWith(recordClasses);
        }
        return classes;
    }

    /// <summary>One catalogue row's classes; null when the row says nothing usable (not catalogued, category undeclared).</summary>
    private static HashSet<AgentDataClass>? Record(DataRecordSummaryDto record)
    {
        if (!record.Catalogued || record.PersonalData is null) return null;
        var classes = new HashSet<AgentDataClass>();
        switch (record.PersonalData)
        {
            case PersonalDataCategory.Personal: classes.Add(AgentDataClass.PersonalData); break;
            case PersonalDataCategory.SensitivePersonal: classes.Add(AgentDataClass.SensitivePersonalData); break;
            case PersonalDataCategory.NotPersonal or PersonalDataCategory.Anonymised: break;
            default: return null;
        }
        // Undeclared (or a server too old to say) is taken as declared: the mark that cannot be read is assumed set.
        if (record.InvolvesMinors is not false) classes.Add(AgentDataClass.ChildrenData);
        if (record.LargeVolume is not false) classes.Add(AgentDataClass.LargeVolume);
        if (record.StrategicResearch is not false) classes.Add(AgentDataClass.StrategicResearch);
        return classes;
    }

    /// <summary>
    /// M105 (T652): whether the record holds less after a change than before it — a class taken away, or a record that said
    /// nothing usable (which counts as every class) saying something. NetRisk derives a risk's flag 5 from these marks, and the
    /// flag withholds the risk (T362), so a write that lowers them would unlock items an agent may not read. Sensitive personal
    /// data is personal data too, so declaring "personal" as "sensitive" lowers nothing.
    /// </summary>
    public static bool Lowers(DataRecordSummaryDto before, DataRecordSummaryDto after) => !Held(after).IsSupersetOf(Held(before));

    private static IReadOnlySet<AgentDataClass> Held(DataRecordSummaryDto record)
    {
        if (Record(record) is not { } classes) return AgentDataClasses.All;
        if (classes.Contains(AgentDataClass.SensitivePersonalData)) classes.Add(AgentDataClass.PersonalData);
        return classes;
    }

    /// <summary>The level's <c>sensitive</c> mark: absent or blank is false (S46, the property's default), unreadable null.</summary>
    private static bool? SensitiveMark(ClassifierNode level)
    {
        var sensitive = false;
        foreach (var value in level.SensitiveValues)
        {
            if (string.IsNullOrWhiteSpace(value)) continue;
            if (!bool.TryParse(value.Trim(), out var mark)) return null;
            sensitive |= mark;
        }
        return sensitive;
    }
}
