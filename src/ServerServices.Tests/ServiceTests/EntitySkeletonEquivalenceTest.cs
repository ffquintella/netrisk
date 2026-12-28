using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Tests.Agents;
using JetBrains.Annotations;
using Model.DataCatalogue;
using Model.Entities;
using Serilog;
using ServerServices.Governance;
using ServerServices.Interfaces;
using ServerServices.Services;
using SharedServices.DataPolicy;
using Xunit;

namespace ServerServices.Tests.ServiceTests;

/// <summary>
/// T679 (S81 §5): the entity skeleton gives the desktop's classifier exactly the classes the whole map and the data catalogue
/// give it, for every entity and in both modes, and carries nothing else. The whole-map side is the production path the
/// desktop used before: <c>GetEntitiesAsync(null, true)</c> with <c>GetRecordsAsync</c>, through the same classifier.
/// </summary>
[TestSubject(typeof(EntitiesService))]
public class EntitySkeletonEquivalenceTest : InMemoryServiceTestBase
{
    private const string Marker = "MARKER";
    private static readonly DateTime Updated = new(2026, 3, 4, 5, 6, 7);

    private IEntitiesService Entities => GetService<IEntitiesService>();
    private int _propertyId;

    // ---- the two paths --------------------------------------------------------------------------------------------------

    private async Task<(List<Entity> Map, List<DataRecordSummaryDto>? Records)> WholeAsync(bool catalogue) =>
        (await Entities.GetEntitiesAsync(null, true), catalogue
            ? await new DataCatalogueService(GetService<ILogger>(), GetService<IDalService>()).GetRecordsAsync(false)
            : null);

    /// <summary>The skeleton as the desktop reads it: through JSON, and only when it says it answers the query.</summary>
    private async Task<EntitySkeletonDto> SkeletonAsync(EntitySkeletonQuery query, bool catalogue = true)
    {
        var json = EntitySkeletonProjection.ToJson(await Entities.GetSkeletonAsync(query, catalogue, TestContext.Current.CancellationToken));
        var read = JsonSerializer.Deserialize<EntitySkeletonDto>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.True(read.Answers(query), json);
        Assert.Equal(catalogue, read.CatalogueIncluded);
        return read;
    }

    private static string Names(IReadOnlySet<AgentDataClass> classes) => string.Join(",", classes.Order());

    private static void AssertSameClasses(IReadOnlyDictionary<int, IReadOnlySet<AgentDataClass>> expected,
        IReadOnlyDictionary<int, IReadOnlySet<AgentDataClass>> actual, IEnumerable<int> ids, string query)
    {
        foreach (var id in ids)
            Assert.True(expected[id].SetEquals(actual[id]),
                $"entity {id} ({query}): the whole map says [{Names(expected[id])}], the skeleton [{Names(actual[id])}]");
    }

    /// <summary>
    /// Every query over the tree — complete, and the closure of each id alone, with and without its children, and of random
    /// sets — against the whole map, with and without the catalogue; and the desktop tests' projection against both.
    /// </summary>
    private async Task<IReadOnlyDictionary<int, IReadOnlySet<AgentDataClass>>> AssertEquivalentAsync(Random random)
    {
        IReadOnlyDictionary<int, IReadOnlySet<AgentDataClass>> withCatalogue = null!;
        foreach (var catalogue in new[] { true, false })
        {
            var (map, records) = await WholeAsync(catalogue);
            var expected = AgentEntityClassifier.Classify(map, records);
            if (catalogue) withCatalogue = expected;
            var ids = map.Select(e => e.Id).Order().ToList();

            foreach (var fields in Enum.GetValues<EntitySkeletonFields>())
            {
                var query = EntitySkeletonQuery.Complete(fields);
                var skeleton = await SkeletonAsync(query, catalogue);
                Assert.Null(skeleton.Answerable);
                Assert.Equal(ids, skeleton.Rows.Select(r => r.Id));
                AssertSameClasses(expected, AgentEntityClassifier.Classify(skeleton), ids, query.ToString());
                AssertSameAsTheDesktopTests(map, records, query, skeleton);
            }

            var asked = ids.Select(id => new[] { id })
                .Concat(Enumerable.Range(0, 5).Select(_ => ids.OrderBy(_ => random.Next()).Take(random.Next(2, 8)).ToArray()))
                .Append([ids[0], 987654]); // one that does not exist
            foreach (var set in asked)
            foreach (var children in new[] { false, true })
            {
                var query = EntitySkeletonQuery.Closure(set, children, children ? EntitySkeletonFields.Summary : EntitySkeletonFields.Classification);
                var skeleton = await SkeletonAsync(query, catalogue);
                AssertClosure(map, set, children, skeleton);
                AssertSameClasses(expected, AgentEntityClassifier.Classify(skeleton), skeleton.Answerable!, query.ToString());
                AssertSameAsTheDesktopTests(map, records, query, skeleton);
            }
        }
        return withCatalogue;
    }

    private static void AssertClosure(IReadOnlyList<Entity> map, int[] asked, bool children, EntitySkeletonDto skeleton)
    {
        var byId = map.ToDictionary(e => e.Id);
        var answerable = skeleton.Answerable!.ToHashSet();
        Assert.Equal(skeleton.Rows.Select(r => r.Id).Order(), skeleton.Rows.Select(r => r.Id)); // ordered, for a stable answer
        Assert.All(asked.Where(byId.ContainsKey), id => Assert.Contains(id, answerable));
        Assert.All(answerable, id => Assert.True(byId[id].Parent is not { } p || !byId.ContainsKey(p) || answerable.Contains(p)));
        if (children) Assert.All(map.Where(e => e.Parent is { } p && asked.Contains(p)), e => Assert.Contains(e.Id, answerable));
        // Context is the levels the answerable rows point at, and brings nothing but its own mark.
        Assert.All(skeleton.Rows.Where(r => !answerable.Contains(r.Id)), r =>
        {
            Assert.Equal(AgentEntityClassifier.LevelDefinition, r.Type);
            Assert.Null(r.Classification ?? (object?)r.Name ?? r.Status);
            Assert.Null(r.UpdatedAt);
        });
    }

    private static void AssertSameAsTheDesktopTests(IReadOnlyList<Entity> map, IReadOnlyList<DataRecordSummaryDto>? records,
        EntitySkeletonQuery query, EntitySkeletonDto skeleton) =>
        Assert.Equal(EntitySkeletonProjection.ToJson(EntitySkeletonProjection.Of(map, records, query)),
            EntitySkeletonProjection.ToJson(skeleton));

    // ---- seeding --------------------------------------------------------------------------------------------------------

    private void Add(AuditableContext ctx, int id, string type, int? parent, params (string Type, string Value)[] properties)
    {
        ctx.Entities.Add(new Entity
        {
            Id = id, DefinitionName = type, DefinitionVersion = Marker, Status = "active", Parent = parent,
            Created = Updated, Updated = Updated.AddMinutes(id)
        });
        foreach (var (propertyType, value) in properties.Prepend(("name", $"Entity {id}")))
            ctx.EntitiesProperties.Add(new EntitiesProperty
            {
                Id = ++_propertyId, Entity = id, Type = propertyType, Value = value, OldValue = Marker, Name = Marker
            });
    }

    private static void Catalogue(AuditableContext ctx, int id, PersonalDataCategory? personal, bool? minors = false,
        bool large = false, bool strategic = false) =>
        ctx.DataCatalogueEntries.Add(new DataCatalogueEntry
        {
            EntityId = id, PersonalData = personal, InvolvesMinors = minors, LargeVolume = large, StrategicResearch = strategic,
            DataSubjects = Marker, DataCategories = Marker, CreatedAt = Updated
        });

    /// <summary>Every case the classifier distinguishes (S81 I1), one entity each.</summary>
    private void SeedEveryCase() => Seed(ctx =>
    {
        const string level = AgentEntityClassifier.LevelDefinition, record = AgentEntityClassifier.DataRecordDefinition;
        (string, string) Classified(string value) => (AgentEntityClassifier.ClassificationProperty, value);
        (string, string) Sensitive(string value) => (AgentEntityClassifier.SensitiveProperty, value);

        Add(ctx, 1, "organization", null);
        Add(ctx, 2, level, 1, Sensitive("True"));
        Add(ctx, 3, level, 1, Sensitive("False"));
        Add(ctx, 4, level, 1, Sensitive(""));
        Add(ctx, 5, level, 1, Sensitive("maybe"));
        Add(ctx, 6, level, 1, Sensitive("False"), Sensitive("true"));
        Add(ctx, 7, level, 1);
        Add(ctx, 8, level, 1, Sensitive(" true "));
        Add(ctx, 9, "SecurityClassificationLevel", 1, Sensitive("False")); // another definition: the names are case-sensitive

        Add(ctx, 10, "application", 1, Classified("2"));
        Add(ctx, 11, "applicationModule", 10);
        Add(ctx, 12, "applicationModule", 11, Classified("3")); // its own level is not sensitive, its grandparent's is
        Add(ctx, 13, "application", 1, Classified("3"));
        Add(ctx, 14, "application", 1, Classified(" 2 "));
        Add(ctx, 15, "application", 1, Classified(""));
        Add(ctx, 16, "application", 1, Classified("abc"));
        Add(ctx, 17, "application", 1, Classified("999"));
        Add(ctx, 18, "application", 1, Classified("13")); // an entity, not a level
        Add(ctx, 19, "application", 1, Classified("3"), Classified("2"));
        Add(ctx, 20, "application", 1, Classified("4"));
        Add(ctx, 21, "application", 1, Classified("5"));
        Add(ctx, 22, "application", 1, Classified("6"));
        Add(ctx, 23, "application", 1, Classified("7"));
        Add(ctx, 24, "application", 1, Classified("+2"));
        Add(ctx, 25, "application", 1, Classified("   "));
        Add(ctx, 26, "application", 1, Classified("8"));
        Add(ctx, 27, "application", 1, Classified("9"));
        Add(ctx, 28, "application", 1, ("SecurityClassification", "2")); // another property, case-sensitively
        Add(ctx, 29, "application", 1, Classified("99999999999999999999"));

        Add(ctx, 30, "application", 4040); // a parent that is not in the map
        Add(ctx, 31, "applicationModule", 30);
        Add(ctx, 32, "application", 33);
        Add(ctx, 33, "application", 32);
        Add(ctx, 34, "application", 34);
        Add(ctx, 35, "applicationModule", 33);

        for (var id = 40; id <= 49; id++) Add(ctx, id, record, 1);
        Catalogue(ctx, 40, PersonalDataCategory.Personal);
        Catalogue(ctx, 41, PersonalDataCategory.SensitivePersonal);
        Catalogue(ctx, 42, PersonalDataCategory.NotPersonal, minors: null); // undeclared is taken as declared
        Catalogue(ctx, 43, PersonalDataCategory.NotPersonal, large: true);
        Catalogue(ctx, 44, PersonalDataCategory.Anonymised, strategic: true);
        Catalogue(ctx, 45, PersonalDataCategory.Personal, minors: true);
        Catalogue(ctx, 46, null);
        Catalogue(ctx, 47, (PersonalDataCategory)99);
        Catalogue(ctx, 48, PersonalDataCategory.NotPersonal); // 49 is not catalogued
        Add(ctx, 50, record, 10); // under the sensitive application, and personal data itself
        Catalogue(ctx, 50, PersonalDataCategory.Personal);
        Add(ctx, 51, "businessProcess", 41); // under a data record
        Add(ctx, 52, "OrganizationData", 1); // another definition: not a data record

        Add(ctx, 60, level, 41, Sensitive("False"), Classified("2")); // a level that is itself classified and inherits
        Add(ctx, 61, "application", 1, Classified("60")); // points at it: only its mark counts, not its classes
    });

    /// <summary>A random tree with a fixed seed: broken links, cycles and unreadable values included, all at once.</summary>
    private void SeedRandom(Random random, int count) => Seed(ctx =>
    {
        string Pick(params string[] values) => values[random.Next(values.Length)];
        for (var id = 1; id <= count; id++)
        {
            var type = Pick("application", "businessProcess", AgentEntityClassifier.LevelDefinition,
                AgentEntityClassifier.DataRecordDefinition, "organizationUnit", "application");
            int? parent = random.Next(12) switch { 0 => null, 1 => count + 500, 2 => random.Next(1, count + 1), _ => id == 1 ? null : random.Next(1, id) };
            var properties = new List<(string, string)>();
            for (var n = random.Next(3); n > 0; n--)
                properties.Add((AgentEntityClassifier.ClassificationProperty,
                    random.Next(6) == 0 ? Pick("", " ", "x", "-1", "0", "7777") : random.Next(1, count + 1).ToString()));
            for (var n = random.Next(3); n > 0; n--)
                properties.Add((AgentEntityClassifier.SensitiveProperty, Pick("True", "False", "false", "", "no")));
            Add(ctx, id, type, parent, properties.ToArray());
            if (type == AgentEntityClassifier.DataRecordDefinition && random.Next(4) != 0)
                Catalogue(ctx, id, random.Next(6) == 0 ? null : (PersonalDataCategory)random.Next(1, 5),
                    random.Next(3) switch { 0 => null, 1 => true, _ => false }, random.Next(3) == 0, random.Next(3) == 0);
        }
    });

    // ---- the same decision (S81 I1, I2) ---------------------------------------------------------------------------------

    [Fact]
    public async Task TestEveryCaseClassifiesAsTheWholeMapDoes()
    {
        SeedEveryCase();

        var classes = await AssertEquivalentAsync(new Random(1));

        // The cases do reach every outcome: an equality of nothing with nothing would prove nothing.
        Assert.All(AgentDataClasses.All, c => Assert.Contains(classes.Values, v => v.Contains(c) && v.Count < AgentDataClasses.All.Count));
        Assert.All(new[] { 16, 17, 18, 21, 24, 27, 29, 30, 31, 32, 34, 35, 46, 47, 49 }, id => Assert.Equal(AgentDataClasses.All.Count, classes[id].Count));
        Assert.All(new[] { 1, 13, 15, 20, 23, 25, 28, 48, 52, 61 }, id => Assert.Empty(classes[id]));
        Assert.All(new[] { 10, 11, 12, 14, 19, 22, 26, 50 }, id => Assert.Contains(AgentDataClass.SensitiveClassification, classes[id]));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public async Task TestRandomTreesClassifyAsTheWholeMapDoes(int seed)
    {
        var random = new Random(seed);
        SeedRandom(random, 45);

        await AssertEquivalentAsync(random);
    }

    [Fact]
    public async Task TestWithoutTheCatalogueEveryDataRecordIsUnknownAndNoMarkIsSent()
    {
        SeedEveryCase();

        var skeleton = await SkeletonAsync(EntitySkeletonQuery.Complete(), catalogue: false);

        Assert.All(skeleton.Rows, r => Assert.Null(r.Catalogue));
        var classes = AgentEntityClassifier.Classify(skeleton);
        Assert.Equal(AgentDataClasses.All.Count, classes[48].Count); // catalogued as not personal, which this caller may not know
    }

    [Fact]
    public async Task TestAnUnknownIdHasNoRowAndIsNotAnswered()
    {
        SeedEveryCase();

        var skeleton = await SkeletonAsync(EntitySkeletonQuery.Closure([777, 888]));

        Assert.Empty(skeleton.Rows);
        Assert.Empty(skeleton.Answerable!);
    }

    /// <summary>S81 I3: nothing is kept between two reads, so a level marked in between is already in the second.</summary>
    [Fact]
    public async Task TestALevelMarkedBetweenTwoReadsIsInTheSecond()
    {
        SeedEveryCase();
        var query = EntitySkeletonQuery.Closure([13]);
        Assert.Empty(AgentEntityClassifier.Classify(await SkeletonAsync(query))[13]);

        Seed(ctx => ctx.EntitiesProperties.Single(p => p.Entity == 3 && p.Type == AgentEntityClassifier.SensitiveProperty).Value = "True");

        Assert.Equal([AgentDataClass.SensitiveClassification], AgentEntityClassifier.Classify(await SkeletonAsync(query))[13]);
        Assert.Equal([AgentDataClass.SensitiveClassification],
            AgentEntityClassifier.Classify(await SkeletonAsync(EntitySkeletonQuery.Complete()))[13]);
    }

    // ---- the same audience, less data (S81 I5, I7) ----------------------------------------------------------------------

    /// <summary>S81 I5: unscoped exactly as <c>ListAll</c> is; a narrower tree would lose ancestors, a wider one would leak.</summary>
    [Fact]
    public async Task TestAScopedCallerReadsTheRowsTheWholeMapGivesThem()
    {
        SeedEveryCase();
        var unrestricted = EntitySkeletonProjection.ToJson(await SkeletonAsync(EntitySkeletonQuery.Complete(EntitySkeletonFields.Summary)));

        ScopeTo(13);

        var scoped = await SkeletonAsync(EntitySkeletonQuery.Complete(EntitySkeletonFields.Summary));
        Assert.Equal(unrestricted, EntitySkeletonProjection.ToJson(scoped));
        Assert.Equal((await Entities.GetEntitiesAsync(null, true)).Select(e => e.Id).Order(), scoped.Rows.Select(r => r.Id));
    }

    [Theory]
    [InlineData(EntitySkeletonFields.Classification)]
    [InlineData(EntitySkeletonFields.Summary)]
    public async Task TestOnlyWhatTheContractNamesLeavesTheServer(EntitySkeletonFields fields)
    {
        SeedEveryCase();
        // Every other property, and a `sensitive` on something that is not a level, stays on the server.
        Seed(ctx => Add(ctx, 70, "application", 1, ("email", Marker), ("description", Marker), ("apiKey", Marker),
            (AgentEntityClassifier.SensitiveProperty, Marker), (AgentEntityClassifier.ClassificationProperty, "3")));

        foreach (var query in new[] { EntitySkeletonQuery.Complete(fields), EntitySkeletonQuery.Closure([70, 41], true, fields) })
        {
            var json = EntitySkeletonProjection.ToJson(await SkeletonAsync(query));

            Assert.DoesNotContain(Marker, json, StringComparison.Ordinal);
            Assert.Equal(fields == EntitySkeletonFields.Summary, json.Contains("Entity 70", StringComparison.Ordinal));
            using var document = JsonDocument.Parse(json);
            Assert.Equal(new[] { "answerable", "catalogueIncluded", "rows", "schemaVersion" },
                document.RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
            string[] summary = fields == EntitySkeletonFields.Summary ? ["name", "status", "updatedAt"] : [];
            foreach (var row in document.RootElement.GetProperty("rows").EnumerateArray())
            {
                Assert.Empty(row.EnumerateObject().Select(p => p.Name)
                    .Except(["id", "parentId", "type", "classification", "sensitive", "catalogue", .. summary]));
                var type = row.GetProperty("type").GetString();
                Assert.True(!row.TryGetProperty("sensitive", out _) || type == AgentEntityClassifier.LevelDefinition);
                Assert.Equal(type == AgentEntityClassifier.DataRecordDefinition, row.TryGetProperty("catalogue", out var marks));
                if (marks.ValueKind == JsonValueKind.Object)
                    Assert.Empty(marks.EnumerateObject().Select(p => p.Name)
                        .Except(["catalogued", "personalData", "involvesMinors", "largeVolume", "strategicResearch"]));
            }
        }
    }

    /// <summary>The whole map's answer grew with the square of the tree (T572); this one grows with the tree, whatever else it holds.</summary>
    [Fact]
    public async Task TestTheAnswerGrowsWithTheTreeAndNotWithItsOtherProperties()
    {
        void Units(int from, int count) => Seed(ctx =>
        {
            for (var id = from; id < from + count; id++)
                Add(ctx, id, "application", id == 1000 ? null : 1000, (AgentEntityClassifier.ClassificationProperty, "7777"));
        });
        async Task<int> Size() => EntitySkeletonProjection.ToJson(await SkeletonAsync(EntitySkeletonQuery.Complete())).Length;

        Units(1000, 200);
        var one = await Size();
        Seed(ctx =>
        {
            for (var id = 1000; id < 1200; id++)
            for (var n = 0; n < 50; n++)
                ctx.EntitiesProperties.Add(new EntitiesProperty
                    { Id = ++_propertyId, Entity = id, Type = "note" + n, Value = new string('x', 200), OldValue = "", Name = "n" });
        });
        Assert.Equal(one, await Size());

        Units(1200, 200);
        Assert.InRange(await Size(), one * 1.9, one * 2.1);
    }

    /// <summary>S81 D6: a value is sent as it is stored, however long; cutting it could turn an unreadable one into a readable one.</summary>
    [Fact]
    public async Task TestAValueIsNeverTruncated()
    {
        var value = "2" + new string(' ', 5000) + "x";
        Seed(ctx => Add(ctx, 1, "application", null, (AgentEntityClassifier.ClassificationProperty, value)));

        var row = Assert.Single((await SkeletonAsync(EntitySkeletonQuery.Complete())).Rows);

        Assert.Equal([value], row.Classification);
    }

    /// <summary>The name is the property of the lowest id, as in the systemic API: the whole map leaves that order to the database.</summary>
    [Fact]
    public async Task TestTheNameIsTheOneOfTheLowestPropertyId()
    {
        Seed(ctx =>
        {
            Add(ctx, 1, "application", null, ("name", "Second"));
            Add(ctx, 2, "application", null);
            ctx.EntitiesProperties.Local.Where(p => p.Entity == 2).ToList().ForEach(p => ctx.EntitiesProperties.Remove(p));
        });

        var rows = (await SkeletonAsync(EntitySkeletonQuery.Complete(EntitySkeletonFields.Summary))).Rows;

        Assert.Equal(["Entity 1", null], rows.Select(r => r.Name));
        Assert.Equal(["active", "active"], rows.Select(r => r.Status));
        Assert.Equal([Updated.AddMinutes(1), Updated.AddMinutes(2)], rows.Select(r => r.UpdatedAt));
    }

    /// <summary>A closure wider than the id list the SQL names is picked in memory, and answers the same.</summary>
    [Fact]
    public async Task TestAClosureOfMoreThanAThousandRowsIsStillWhole()
    {
        Seed(ctx =>
        {
            Add(ctx, 1, AgentEntityClassifier.LevelDefinition, null, (AgentEntityClassifier.SensitiveProperty, "True"));
            Add(ctx, 2, "organization", null);
            Add(ctx, 3, "application", null, (AgentEntityClassifier.ClassificationProperty, "7777")); // not asked for
            for (var id = 10; id < 1110; id++)
                Add(ctx, id, id % 2 == 0 ? "application" : AgentEntityClassifier.DataRecordDefinition, 2,
                    (AgentEntityClassifier.ClassificationProperty, "1"));
            Catalogue(ctx, 11, PersonalDataCategory.Personal);
        });
        var (map, records) = await WholeAsync(true);

        var skeleton = await SkeletonAsync(EntitySkeletonQuery.Closure([2], children: true));

        Assert.Equal(1102, skeleton.Rows.Count); // the organisation, its children and the level they point at
        AssertSameClasses(AgentEntityClassifier.Classify(map, records), AgentEntityClassifier.Classify(skeleton), skeleton.Answerable!, "wide");
        AssertSameAsTheDesktopTests(map, records, EntitySkeletonQuery.Closure([2], children: true), skeleton);
    }
}
