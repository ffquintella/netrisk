using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.Agents;
using JetBrains.Annotations;
using Model.DataCatalogue;
using Model.Entities;
using Model.Exceptions;
using NSubstitute;
using SharedServices.DataPolicy;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// T677–T679 (S81 I1–I4, D5, D7): the agent classification and the three entity read tools over the entity skeleton. What
/// cannot be read, or does not answer what was asked, withholds and is never replaced by another read; only a server without
/// the route falls back to the whole map; a closure answers for the ids it says it does and for no other.
/// </summary>
[TestSubject(typeof(AgentClassificationScope))]
public class AgentEntitySkeletonReadsTest
{
    private static readonly string[] MapReads =
        [nameof(IEntitiesService.GetAllAsync), nameof(IEntitiesService.GetAllFromServerAsync)];

    private static int Calls(ClassifiedWorld world, params string[] methods) =>
        world.EntitiesService.ReceivedCalls().Count(c => methods.Contains(c.GetMethodInfo().Name));

    private static List<EntitySkeletonQuery> Queries(ClassifiedWorld world) => world.EntitiesService.ReceivedCalls()
        .Where(c => c.GetMethodInfo().Name == nameof(IEntitiesService.GetSkeletonFromServerAsync))
        .Select(c => (EntitySkeletonQuery)c.GetArguments()[0]!).ToList();

    /// <summary>The production source over the world's own services, which the tools read too.</summary>
    private static AgentClassificationOptions Production(ClassifiedWorld world) => new(new ClientServicesClassificationSource(
        world.EntitiesService, world.Catalogue, world.Flags, world.HostsService, world.AssessmentsService, world.Chains), () => world.Policy);

    private static AgentReadRig Rig(ClassifiedWorld world) =>
        AgentReadRig.OverTools(world.Tools(), Production(world), AgentReadRig.Everything());

    private static AgentClassificationScope Scope(ClassifiedWorld world) => new(Production(world), new AgentWithholding(), null);

    private static JsonObject Entity(int id) => new() { ["entity_id"] = id };

    public static TheoryData<string, string> EntityTools() => new()
    {
        { "get_entity", "{\"entity_id\":22}" }, { "get_entity_relationships", "{\"entity_id\":10}" }, { "search_entities", "{}" }
    };

    // ---- the same answer from both sources ------------------------------------------------------------------------------

    public static TheoryData<string, string> EveryEntityCall()
    {
        var data = new TheoryData<string, string>
        {
            { "search_entities", "{}" }, { "search_entities", "{\"type\":\"application\"}" },
            { "search_entities", "{\"type\":\"organizationData\",\"page\":2,\"page_size\":1}" },
            { "search_entities", "{\"query\":\"a\"}" }, { "search_entities", $"{{\"query\":\"{ClassifiedWorld.Marker}\"}}" }
        };
        foreach (var id in new[] { 10, 11, 12, 20, 21, 22, 30, 31, 32, 33, 40, 50, 999 })
        {
            data.Add("get_entity", $"{{\"entity_id\":{id}}}");
            data.Add("get_entity_relationships", $"{{\"entity_id\":{id}}}");
        }
        return data;
    }

    /// <summary>Word for word what the whole map answers: items, order, names, withheld count, versions and refusals.</summary>
    [Theory]
    [MemberData(nameof(EveryEntityCall))]
    public async Task TestTheAnswerIsTheOneTheWholeMapGives(string tool, string arguments)
    {
        foreach (var policy in new[] { AgentExclusionPolicy.Default, AgentExclusionPolicy.All, AgentExclusionPolicy.None })
        foreach (var refusesCatalogue in new[] { false, true })
        {
            var skeleton = await Rig(new ClassifiedWorld { Policy = policy, RefusesCatalogue = refusesCatalogue })
                .CallAsync(tool, JsonNode.Parse(arguments)!.AsObject());
            var map = await Rig(new ClassifiedWorld { Policy = policy, RefusesCatalogue = refusesCatalogue, ServesSkeleton = false })
                .CallAsync(tool, JsonNode.Parse(arguments)!.AsObject());

            Assert.Equal(map.Status, skeleton.Status);
            Assert.Equal(map.Structured.ToJsonString(), skeleton.Structured.ToJsonString());
        }
    }

    // ---- fails closed (S81 I2) --------------------------------------------------------------------------------------------

    public static TheoryData<string> UnreadableAnswers() => new()
        { "schemaVersion 2", "a closure for a complete query and the reverse", "no rows", "a row without its type", "rows without their summary" };

    private static Func<EntitySkeletonQuery, EntitySkeletonDto?> Unreadable(ClassifiedWorld world, string how) => query =>
    {
        var skeleton = world.Skeleton(query);
        switch (how)
        {
            case "schemaVersion 2": skeleton.SchemaVersion = 2; break;
            case "a closure for a complete query and the reverse":
                skeleton.Answerable = query.IsComplete ? skeleton.Rows.Select(r => r.Id).ToList() : null;
                break;
            case "no rows": skeleton.Rows = null!; break;
            case "a row without its type": skeleton.Rows[0].Type = null!; break;
            case "rows without their summary": skeleton.Rows.ForEach(r => r.UpdatedAt = null); break;
        }
        return skeleton;
    };

    [Theory]
    [MemberData(nameof(UnreadableAnswers))]
    public async Task TestAnAnswerThatCannotBeReadIsNoAnswerAndIsNotReplacedByTheMap(string how)
    {
        foreach (var row in EntityTools())
        {
            var (tool, arguments) = row.Data;
            if (how == "rows without their summary" && tool == "get_entity") continue; // it asks for none
            var world = new ClassifiedWorld();
            world.SkeletonAnswer = Unreadable(world, how);

            var answer = await Rig(world).CallAsync(tool, JsonNode.Parse(arguments)!.AsObject());

            Assert.Equal(AgentToolErrors.NoAnswer, answer.Status);
            Assert.DoesNotContain("Portal", answer.Body, StringComparison.Ordinal);
            Assert.Equal(0, Calls(world, MapReads));
        }
    }

    [Theory]
    [MemberData(nameof(UnreadableAnswers))]
    public async Task TestAClassificationThatCannotBeReadWithholdsAndIsNotReplacedByTheMap(string how)
    {
        if (how == "rows without their summary") return; // the classification asks for none, and must not need one
        var world = new ClassifiedWorld();
        world.SkeletonAnswer = Unreadable(world, how);

        Assert.Equal(AgentToolErrors.Withheld, (await Rig(world).CallAsync("get_host", new JsonObject { ["host_id"] = 1 })).Status);
        Assert.Equal(0, Calls(world, MapReads));
        Assert.Single(Queries(world)); // and it is not asked again within the step
    }

    /// <summary>S81 D7: a refusal, an error and no answer are not "no such route": the whole map is not read instead.</summary>
    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(null)]
    public async Task TestOnlyAMissingRouteFallsBackToTheWholeMap(HttpStatusCode? status)
    {
        foreach (var row in EntityTools())
        {
            var (tool, arguments) = row.Data;
            var world = Failing(status);
            var answer = await Rig(world).CallAsync(tool, JsonNode.Parse(arguments)!.AsObject());

            Assert.True(answer.IsError, answer.Body);
            Assert.DoesNotContain("Portal", answer.Body, StringComparison.Ordinal);
            Assert.Equal(0, Calls(world, MapReads));
        }

        var classifying = Failing(status);
        Assert.Equal(AgentToolErrors.Withheld, (await Rig(classifying).CallAsync("get_host", new JsonObject { ["host_id"] = 1 })).Status);
        Assert.Equal(0, Calls(classifying, MapReads));

        // The control: the same calls answer from the map when the route does not exist.
        var older = new ClassifiedWorld { ServesSkeleton = false };
        Assert.Equal("ok", (await Rig(older).CallAsync("get_host", new JsonObject { ["host_id"] = 1 })).Status);
        Assert.Equal(1, Calls(older, MapReads));
    }

    private static ClassifiedWorld Failing(HttpStatusCode? status) => new()
    {
        SkeletonAnswer = _ => throw new RestComunicationException("Error getting the entity skeleton",
            new HttpRequestException("refused", null, status))
    };

    // ---- a closure answers only for what it says (S81 I2) -----------------------------------------------------------------

    [Fact]
    public async Task TestAnIdAClosureDoesNotAnswerForIsReadFromTheCompleteSkeleton()
    {
        var world = new ClassifiedWorld();
        var scope = Scope(world);
        await scope.ReadSkeletonAsync(world.EntitiesService, EntitySkeletonQuery.Closure([22]));

        // 22 and its ancestor 10 are answered for.
        Assert.False(await scope.IsEntityExcludedAsync(22));
        Assert.False(await scope.IsEntityExcludedAsync(10));
        Assert.Single(Queries(world));

        // 12 is there as context — the level 22 points at — and 20 is not there at all: neither is told from partial data.
        Assert.False(await scope.IsEntityExcludedAsync(12));
        Assert.True(await scope.IsEntityExcludedAsync(20));
        Assert.Equal([false, true], Queries(world).Select(q => q.IsComplete)); // one complete read, for both
    }

    /// <summary>
    /// A level under a record of health data inherits its classes. As the context of something that points at it, it says
    /// only its own mark; read as an answer for itself it would come out unclassified.
    /// </summary>
    [Fact]
    public async Task TestALevelReadAsContextIsNeverClassifiedFromIt()
    {
        var world = new ClassifiedWorld();
        world.Entities.Add(AgentDataClassExclusionTest.Entity(13, "securityClassificationLevel", "Inner", 30, ("sensitive", "False")));
        world.Entities.Add(AgentDataClassExclusionTest.Entity(23, "application", "Kiosk", 10, ("securityClassification", "13")));
        var scope = Scope(world);
        var skeleton = await scope.ReadSkeletonAsync(world.EntitiesService, EntitySkeletonQuery.Closure([23]));
        Assert.Contains(skeleton!.Rows, r => r.Id == 13);
        Assert.DoesNotContain(13, skeleton.Answerable!);

        Assert.False(await scope.IsEntityExcludedAsync(23));
        Assert.True(await scope.IsEntityExcludedAsync(13));
    }

    [Fact]
    public async Task TestAnIdAskedForThatDoesNotExistIsADanglingLinkWithoutAnotherRead()
    {
        var world = new ClassifiedWorld();
        var scope = Scope(world);

        await scope.ReadSkeletonAsync(world.EntitiesService, EntitySkeletonQuery.Closure([22, 999]));

        Assert.True(await scope.IsEntityExcludedAsync(999));
        Assert.False(await scope.IsEntityExcludedAsync(22));
        Assert.Single(Queries(world));
    }

    [Fact]
    public async Task TestAScopeThatCouldNotClassifyIsNotRescuedByALaterSkeleton()
    {
        var world = new ClassifiedWorld();
        var fail = true;
        world.SkeletonAnswer = q => fail ? throw new HttpRequestException("unreachable") : world.Skeleton(q);
        var scope = Scope(world);

        Assert.True(await scope.IsEntityExcludedAsync(22));
        fail = false;
        Assert.NotNull(await scope.ReadSkeletonAsync(world.EntitiesService, EntitySkeletonQuery.Closure([22])));

        Assert.True(await scope.IsEntityExcludedAsync(22)); // withheld for the rest of the step
    }

    /// <summary>The skeleton of another service instance is not the source's answer: the scope reads its own.</summary>
    [Fact]
    public async Task TestASkeletonReadThroughAnotherServiceIsNotShared()
    {
        var world = new ClassifiedWorld();
        var elsewhere = Substitute.For<IEntitiesService>();
        elsewhere.GetSkeletonFromServerAsync(Arg.Any<EntitySkeletonQuery>()).Returns(c => EntitySkeletonProjection.Of(
            [AgentDataClassExclusionTest.Entity(20, "application", "Unclassified elsewhere", null)], [], c.Arg<EntitySkeletonQuery>()));
        var scope = Scope(world);

        await scope.ReadSkeletonAsync(elsewhere, EntitySkeletonQuery.Complete());

        Assert.True(await scope.IsEntityExcludedAsync(20));
        Assert.Single(Queries(world));
    }

    // ---- get_entity in two reads (S81 D5) ---------------------------------------------------------------------------------

    /// <summary>The entity first, then the skeleton that decides: a classification made in between withholds what was read.</summary>
    [Fact]
    public async Task TestGetEntityDecidesOnAStateReadAfterTheEntity()
    {
        var world = new ClassifiedWorld();
        world.EntitiesService.GetByIdFromServerAsync(22).Returns(_ =>
        {
            var read = world.Entities.First(e => e.Id == 22);
            world.Entities[world.Entities.FindIndex(e => e.Id == 12)] =
                AgentDataClassExclusionTest.Entity(12, "securityClassificationLevel", "Internal", 10, ("sensitive", "True"));
            return read;
        });

        var answer = await Rig(world).CallAsync("get_entity", Entity(22));

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain("Portal", answer.Body, StringComparison.Ordinal);
        Assert.Equal(new[] { nameof(IEntitiesService.GetByIdFromServerAsync), nameof(IEntitiesService.GetSkeletonFromServerAsync) },
            world.EntitiesService.ReceivedCalls().Select(c => c.GetMethodInfo().Name));
    }

    [Fact]
    public async Task TestGetEntityAsksOnlyForItselfAndWhatItRefersTo()
    {
        var world = new ClassifiedWorld();

        var answer = await Rig(world).CallAsync("get_entity", Entity(40)); // refers to the data records 30 and 31

        Assert.Equal("ok", answer.Status);
        Assert.Equal("ids=30,31,40&fields=classification", Assert.Single(Queries(world)).ToString());
        Assert.DoesNotContain("30", answer.Data!["properties"]!.ToJsonString(), StringComparison.Ordinal); // withheld, and not named
    }

    [Theory]
    [InlineData(99, false)]
    [InlineData(100, true)] // with the entity itself, one more than a closure takes
    public async Task TestGetEntityWithTooManyReferencesReadsTheCompleteSkeleton(int references, bool complete)
    {
        var world = new ClassifiedWorld();
        world.Entities.Add(AgentDataClassExclusionTest.Entity(60, "businessProcess", "Hub", 10,
            Enumerable.Range(1000, references).Select(i => ("data", i.ToString())).ToArray()));

        Assert.Equal("ok", (await Rig(world).CallAsync("get_entity", Entity(60))).Status);

        Assert.Equal(complete, Assert.Single(Queries(world)).IsComplete);
    }

    /// <summary>
    /// On an older server the by-id read is newer than the cached map that classifies: what is returned is the map's entity,
    /// so nothing leaves that was classified in a state it was not read in.
    /// </summary>
    [Fact]
    public async Task TestOnAnOlderServerTheEntityReturnedIsTheOneThatWasClassified()
    {
        var world = new ClassifiedWorld { ServesSkeleton = false };
        world.EntitiesService.GetByIdFromServerAsync(22).Returns(AgentDataClassExclusionTest.Entity(22, "application",
            ClassifiedWorld.Marker + " since the map was cached", 10, ("securityClassification", "11")));

        var answer = await Rig(world).CallAsync("get_entity", Entity(22));

        Assert.Equal("ok", answer.Status);
        Assert.Contains("Portal", answer.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestGetEntityOfAnUnknownIdAsksForNoSkeleton()
    {
        var world = new ClassifiedWorld();

        Assert.Equal(AgentToolErrors.NotFound, (await Rig(world).CallAsync("get_entity", Entity(999))).Status);
        Assert.Empty(Queries(world));
    }

    // ---- one read per step (T572, S81 §3) ---------------------------------------------------------------------------------

    [Fact]
    public async Task TestAClassificationReadsOneCompleteSkeletonAndNeitherTheMapNorTheCatalogue()
    {
        var world = new ClassifiedWorld();

        Assert.Equal("ok", (await Rig(world).CallAsync("search_findings", new JsonObject())).Status);

        Assert.Equal("fields=classification", Assert.Single(Queries(world)).ToString());
        Assert.Equal(0, Calls(world, MapReads));
        await world.Catalogue.DidNotReceive().GetRecordsAsync(Arg.Any<bool>());
    }
}
