using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using ClientServices.Services;
using DAL.Entities;
using GUIClient.Agents;
using GUIClient.Agents.ReadTools;
using JetBrains.Annotations;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// The entity reads of the agent tools over the real ClientServices and the real memory cache. S55 as amended on
/// 2026-12-22: a read tool answers from the client's cache within one session; a session change (sign-in, expiry) drops
/// it, so one user's entities never reach the next; an edit and its post-approval checks read the server, and what the
/// agent writes is in the cache it reads next. Hosts and the assignee list keep their explicit "never a cache" reads.
/// Unless a test gives its server the entity skeleton (T678), the server is one without it, and every entity read goes
/// through the cached list; with it, <c>search_entities</c>, <c>get_entity_relationships</c> and the classification ask the
/// server each time and never download the list.
/// </summary>
[TestSubject(typeof(AgentReadToolCatalog))]
[Collection(ClientServicesAccessorCollection.Name)]
public class AgentToolSessionCacheTest
{
    private static (HttpStatusCode, string) Json(object value) => (HttpStatusCode.OK, JsonSerializer.Serialize(value));

    /// <summary>How often the whole entity list was asked of the server.</summary>
    private static int ListReads(RefusingRestService api) => api.Requests.Count(r => r == "GET /Entities");

    /// <summary>What the GUI's <c>SessionCacheReset</c> does on every sign-in and every expired session.</summary>
    private static void SessionChanges(RealClientServices services) => new SessionCacheReset(services.Cache, services.Hosts).Reset();

    private static Entity Entity(int id, string definition, string name, int? parent = null,
        params (string Type, string Value)[] properties) =>
        AgentDataClassExclusionTest.Entity(id, definition, name, parent, properties);

    /// <summary>An organisation, a sensitive level, an application classified at it, an unclassified one and a person.</summary>
    private static List<Entity> Tree() => new()
    {
        Entity(10, "organization", "Org"),
        Entity(11, "securityClassificationLevel", "Restricted", 10, ("sensitive", "True")),
        Entity(20, "application", "Clinic records", 10, ("securityClassification", "11")),
        Entity(22, "application", "Portal", 10),
        Entity(40, "person", "Person A", 10)
    };

    [Fact]
    public async Task TestGetHostAsksTheApiAndNeverServesAnotherSessionsCachedHost()
    {
        var api = new RefusingRestService();
        var services = new RealClientServices(api);
        api.Responder = (_, path) => path == "/Hosts"
            ? Json(new List<Host> { new() { Id = 1, HostName = "alice-db", Source = "scan" } })
            : null;
        await services.Hosts.GetAllAsync();                                // user A's session fills the host cache
        Assert.Equal("alice-db", services.Hosts.GetOne(1)!.HostName);

        // User B can read hosts, but host 1 is outside B's scope: the list by id comes back empty.
        api.Responder = (_, path) => path switch
        {
            "/Hosts/Filtered" => Json(new List<Host>()),
            "/Hosts/1/Services" => Json(new List<HostsService>()),
            "/Hosts/1/VulnerabilitySummary" => Json(new { hostId = 1 }),
            _ => null
        };
        var before = api.Requests.Count;
        var answer = await AgentReadRig.OverRealServices(services).CallAsync("get_host");

        Assert.Contains(api.Requests.Skip(before), r => r.EndsWith("/Hosts/Filtered", StringComparison.Ordinal));
        Assert.Equal(AgentToolErrors.NotFound, answer.Status);
        Assert.DoesNotContain("alice-db", answer.Body);
    }

    [Theory]
    [InlineData("get_entity")]
    [InlineData("get_entity_relationships")]
    [InlineData("search_entities")]
    // M99 (T632): the person reads go through the same list.
    [InlineData("get_person")]
    [InlineData("search_people")]
    public async Task TestASessionChangeDropsTheCacheSoEntityToolsNeverServeAnotherSessionsEntities(string tool)
    {
        var api = new RefusingRestService();
        var services = new RealClientServices(api);
        var person = tool is "get_person" or "search_people";
        var alice = new Entity
        {
            Id = person ? 3 : 1, DefinitionName = person ? "person" : "application", Status = "Active",
            EntitiesProperties = new List<EntitiesProperty> { new() { Type = "name", Value = "alice-payroll" } }
        };
        api.Responder = (_, path) => path == "/Entities" ? Json(new List<Entity> { alice }) : null;
        await services.Entities.GetAllAsync();                             // user A's session fills the 60-minute cache
        Assert.True(services.Cache.HasCache<List<Entity>>("All"));

        SessionChanges(services);                                          // user B signs in
        api.Responder = (_, path) => path == "/Entities" ? Json(new List<Entity>()) : null; // user B sees none
        var answer = await AgentReadRig.OverRealServices(services).CallAsync(tool);

        Assert.Equal(2, ListReads(api));
        Assert.DoesNotContain("alice-payroll", answer.Body);
        if (tool is not ("search_entities" or "search_people")) Assert.Equal(AgentToolErrors.NotFound, answer.Status);
        else Assert.Equal(0, (int)answer.Data!["total"]!);
    }

    [Fact]
    public async Task TestEntityReadsOfOneSessionAskTheServerForTheListOnce()
    {
        var api = new RefusingRestService();
        var services = new RealClientServices(api);
        api.Responder = (_, path) => path == "/Entities" ? Json(Tree()) : null;
        var rig = AgentReadRig.OverRealServices(services);

        foreach (var (tool, arguments) in new[]
                 {
                     ("search_entities", "{}"), ("get_entity", "{\"entity_id\":22}"),
                     ("get_entity_relationships", "{\"entity_id\":10}"), ("search_people", "{}"),
                     ("search_entities", "{\"type\":\"application\"}")
                 })
            Assert.Equal("ok", (await rig.CallAsync(tool, JsonNode.Parse(arguments)!.AsObject())).Status);

        Assert.Equal(1, ListReads(api)); // before the S55 amendment: one download per call, five in all
    }

    [Fact]
    public async Task TestTheClassificationReadsTheSameCachedListAndWithholdsTheSameItems()
    {
        var api = new RefusingRestService();
        var services = new RealClientServices(api);
        // With a policy active get_entity reads the entity by id before it learns the server has no skeleton (T678).
        api.Responder = (_, path) => path switch
        {
            "/Entities" => Json(Tree()), "/Entities/20" => Json(Tree().Single(e => e.Id == 20)),
            "/Entities/22" => Json(Tree().Single(e => e.Id == 22)), _ => null
        };
        var source = new ClientServicesClassificationSource(services.Entities, Substitute.For<IDataCatalogueService>(),
            Substitute.For<IRiskFlagsService>(), services.Hosts, Substitute.For<IAssessmentsService>(),
            Substitute.For<IRiskChainService>());
        var rig = AgentReadRig.OverTools(services.Catalog,
            new AgentClassificationOptions(source, () => AgentExclusionPolicy.Default));

        var first = await rig.CallAsync("search_entities", new JsonObject());
        var second = await rig.CallAsync("search_entities", new JsonObject());
        var withheld = await rig.CallAsync("get_entity", new JsonObject { ["entity_id"] = 20 });
        var visible = await rig.CallAsync("get_entity", new JsonObject { ["entity_id"] = 22 });

        Assert.Contains("Portal", first.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Clinic records", first.Body + second.Body + withheld.Body, StringComparison.Ordinal);
        Assert.True((int)first.Structured["withheld_classified_items"]! > 0);
        Assert.Equal((int)first.Structured["withheld_classified_items"]!, (int)second.Structured["withheld_classified_items"]!);
        Assert.Equal(AgentToolErrors.Withheld, withheld.Status);
        Assert.Equal("ok", visible.Status);
        Assert.Equal(1, ListReads(api));
    }

    /// <summary>T676–T678 through the real REST client: with the skeleton no entity read tool downloads the whole map.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TestWithTheSkeletonNoEntityReadDownloadsTheWholeMapAndTheSameItemsAreWithheld(bool cached)
    {
        var api = new RefusingRestService
        {
            Skeleton = query => (HttpStatusCode.OK, EntitySkeletonProjection.ToJson(
                EntitySkeletonProjection.Of(Tree(), Array.Empty<Model.DataCatalogue.DataRecordSummaryDto>(), query)))
        };
        var services = new RealClientServices(api);
        api.Responder = (_, path) => path switch
        {
            "/Entities" => Json(Tree()), "/Entities/20" => Json(Tree().Single(e => e.Id == 20)),
            "/Entities/22" => Json(Tree().Single(e => e.Id == 22)), _ => null
        };
        if (cached) await services.Entities.GetAllAsync(); // a warm cache changes nothing: the skeleton is never read from it
        var listReads = ListReads(api);
        var rig = AgentReadRig.OverTools(services.Catalog, new AgentClassificationOptions(
            new ClientServicesClassificationSource(services.Entities, Substitute.For<IDataCatalogueService>(),
                Substitute.For<IRiskFlagsService>(), services.Hosts, Substitute.For<IAssessmentsService>(),
                Substitute.For<IRiskChainService>()), () => AgentExclusionPolicy.Default));

        var search = await rig.CallAsync("search_entities", new JsonObject());
        var children = await rig.CallAsync("get_entity_relationships", new JsonObject { ["entity_id"] = 10 });
        var withheld = await rig.CallAsync("get_entity", new JsonObject { ["entity_id"] = 20 });
        var visible = await rig.CallAsync("get_entity", new JsonObject { ["entity_id"] = 22 });

        Assert.Equal(new[] { "ok", "ok", AgentToolErrors.Withheld, "ok" },
            new[] { search.Status, children.Status, withheld.Status, visible.Status });
        Assert.All(new[] { search, children, visible }, a => Assert.Contains("Portal", a.Body, StringComparison.Ordinal));
        Assert.All(new[] { search, children }, a => Assert.Equal(1, (int)a.Structured["withheld_classified_items"]!));
        Assert.All(new[] { search, children, withheld, visible }, a => Assert.DoesNotContain("Clinic records", a.Body, StringComparison.Ordinal));
        Assert.Equal(listReads, ListReads(api));
        Assert.Equal(4, api.Requests.Count(r => r == RefusingRestService.SkeletonRequest)); // one per call
    }

    [Fact]
    public async Task TestAWarmCacheAnswersWithoutTheServerUntilTheSessionChanges()
    {
        // The consequence the amendment accepts: within a session the server is not asked again, so it cannot refuse.
        var api = new RefusingRestService();
        var services = new RealClientServices(api);
        api.Responder = (_, path) => path == "/Entities" ? Json(Tree()) : null;
        var rig = AgentReadRig.OverRealServices(services);
        Assert.Equal("ok", (await rig.CallAsync("get_entity", new JsonObject { ["entity_id"] = 22 })).Status);

        api.Responder = null; // the server now refuses this session everything
        var cached = await rig.CallAsync("get_entity", new JsonObject { ["entity_id"] = 22 });
        SessionChanges(services);
        var refused = await rig.CallAsync("get_entity", new JsonObject { ["entity_id"] = 22 });

        Assert.Equal("ok", cached.Status);
        Assert.Equal(AgentToolErrors.Refused, refused.Status);
        Assert.DoesNotContain("Portal", refused.Body, StringComparison.Ordinal);
        Assert.Equal(2, ListReads(api));
    }

    [Fact]
    public async Task TestARefusedFillCachesNothingAndTheNextCallAsksAgain()
    {
        var api = new RefusingRestService();
        var services = new RealClientServices(api);
        var rig = AgentReadRig.OverRealServices(services);

        var refused = await rig.CallAsync("get_entity", new JsonObject { ["entity_id"] = 22 });
        Assert.Equal(AgentToolErrors.Refused, refused.Status);
        Assert.False(services.Cache.HasCache<List<Entity>>("All"));

        api.Responder = (_, path) => path == "/Entities" ? Json(Tree()) : null;
        Assert.Equal("ok", (await rig.CallAsync("get_entity", new JsonObject { ["entity_id"] = 22 })).Status);
        Assert.Equal(2, ListReads(api));
    }

    /// <summary>The server of one application: its list, the entity by id, and a PUT that stores <see cref="Next"/>.</summary>
    private sealed class OneApplication
    {
        public Entity Current { get; set; } = Entity(1, "application", "Portal");
        public Entity? Next { get; set; }

        public static Entity Named(string name, int day)
        {
            var entity = Entity(1, "application", name);
            entity.Updated = new DateTime(2026, 12, day);
            return entity;
        }

        public (HttpStatusCode, string)? Answer(string method, string path) => (method, path) switch
        {
            ("GET", "/Entities") => Json(new List<Entity> { Current }),
            ("GET", "/Entities/1") => Json(Current),
            ("PUT", "/Entities/1") when Next is not null => Json(Current = Next),
            _ => null
        };
    }

    [Fact]
    public async Task TestWhatAnAgentWritesIsInTheCacheItReadsNext()
    {
        var api = new RefusingRestService();
        var services = new RealClientServices(api);
        var server = new OneApplication { Next = OneApplication.Named("Portal renamed", 20) };
        api.Responder = server.Answer;
        var rig = AgentReadRig.OverAllRealServices(services);
        Assert.Equal("ok", (await rig.CallAsync("get_entity", new JsonObject { ["entity_id"] = 1 })).Status);

        var edit = await rig.CallAsync("update_entity_fields", new JsonObject
        {
            ["entity_id"] = 1, ["version"] = AgentVersions.Entity(server.Current), ["name"] = "Portal renamed"
        });
        var listReadsAfterTheEdit = ListReads(api);
        var after = await rig.CallAsync("get_entity", new JsonObject { ["entity_id"] = 1 });

        Assert.Equal("ok", edit.Status);
        Assert.Equal(2, listReadsAfterTheEdit); // the first read, and the edit's own prepare (AgentFreshRead.Edit)
        Assert.Contains("PUT /Entities/1", api.Requests);
        Assert.Contains("Portal renamed", after.Body, StringComparison.Ordinal);
        Assert.Equal(listReadsAfterTheEdit, ListReads(api)); // the cache the PUT updated, not the server
    }

    [Fact]
    public async Task TestAnEditThatFindsTheCacheStaleDropsItSoTheReadItAsksForIsTheServers()
    {
        // Without the drop, get_entity would hand back the stale version for the cache's lifetime and every edit refuse.
        var api = new RefusingRestService();
        var services = new RealClientServices(api);
        var server = new OneApplication();
        api.Responder = server.Answer;
        var rig = AgentReadRig.OverAllRealServices(services);
        var seen = AgentVersions.Entity(server.Current);
        Assert.Equal("ok", (await rig.CallAsync("get_entity", new JsonObject { ["entity_id"] = 1 })).Status);

        server.Current = OneApplication.Named("Portal changed elsewhere", 21); // another user, another desktop
        var stale = await rig.CallAsync("get_entity", new JsonObject { ["entity_id"] = 1 });
        var edit = await rig.CallAsync("update_entity_fields", new JsonObject
        {
            ["entity_id"] = 1, ["version"] = seen, ["name"] = "Portal by an agent"
        });
        var reread = await rig.CallAsync("get_entity", new JsonObject { ["entity_id"] = 1 });

        Assert.Contains("\"Portal\"", stale.Body, StringComparison.Ordinal); // the cache's copy, as accepted
        Assert.Equal(AgentToolErrors.Stale, edit.Status);
        Assert.DoesNotContain("PUT /Entities/1", api.Requests);
        Assert.Contains("Portal changed elsewhere", reread.Body, StringComparison.Ordinal);
        Assert.Equal(3, ListReads(api)); // the first read, the edit's, and the re-read after the drop
    }

    [Fact]
    public async Task TestTheAssigneeListAsksTheApiAndNeverServesAnotherSessionsCachedUsers()
    {
        // M72: UsersRestService keeps the user list for the whole process once read. The people the agent may name as a
        // risk's owner or manager are this session's list, asked for every time (an explicit mark, kept under S55 as amended).
        var api = new RefusingRestService();
        var services = new RealClientServices(api);
        api.Responder = (_, path) => path == "/Users/Listings"
            ? Json(new List<Model.DTO.UserListing> { new() { Id = 1, Name = "Alice Previous-Session", Username = "alice" } })
            : null;
        await services.Read.Users.GetAllAsync();                           // user A's session fills the user cache

        api.Responder = (_, path) => path == "/Users/Listings" ? Json(new List<Model.DTO.UserListing>()) : null;
        var before = api.Requests.Count;
        var answer = await AgentReadRig.OverRealServices(services).CallAsync("list_risk_assignees");

        Assert.Contains(api.Requests.Skip(before), r => r.EndsWith("/Users/Listings", StringComparison.Ordinal));
        Assert.DoesNotContain("Alice", answer.Body);
        Assert.Equal(0, (int)answer.Data!["total"]!);
    }
}
