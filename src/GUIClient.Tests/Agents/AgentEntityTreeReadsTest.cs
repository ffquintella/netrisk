using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.Agents;
using JetBrains.Annotations;
using Model.DataCatalogue;
using Model.DTO;
using Model.Entities;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// One step of one agent call reads the entity tree once, shared by the tool and the call's classification. S55 as amended:
/// a read tool takes the client's cached list; an edit, and the step after the user's approval, read the server's
/// (<see cref="AgentFreshRead"/>), so a change made while the dialog was open still refuses. A source that does not read the
/// tool's own service, or a scope that could not classify, keeps failing closed exactly as before. T678: with a server that
/// has the entity skeleton, search_entities, get_entity and get_entity_relationships read that instead of the tree; what is
/// particular to it is in <see cref="AgentEntitySkeletonReadsTest"/>.
/// </summary>
[TestSubject(typeof(AgentClassificationScope))]
public class AgentEntityTreeReadsTest
{
    /// <summary>The production source over the world's own services: it declares the service the edit tools read.</summary>
    private static AgentReadRig SharingRig(ClassifiedWorld world, ScriptedPrompter? prompter = null) =>
        AgentReadRig.OverTools(world.Tools(),
            new AgentClassificationOptions(new ClientServicesClassificationSource(world.EntitiesService, world.Catalogue,
                world.Flags, world.HostsService, world.AssessmentsService, world.Chains), () => world.Policy),
            AgentReadRig.Everything(), prompter: prompter);

    /// <summary>Reads of the whole map from the server (<see cref="IEntitiesService.GetAllFromServerAsync"/>).</summary>
    private static int TreeReads(IEntitiesService entities) =>
        entities.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IEntitiesService.GetAllFromServerAsync));

    /// <summary>Reads of the client's cached list (<see cref="IEntitiesService.GetAllAsync"/>).</summary>
    private static int CachedReads(IEntitiesService entities) =>
        entities.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IEntitiesService.GetAllAsync));

    private static int SingleReads(IEntitiesService entities) =>
        entities.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IEntitiesService.GetByIdFromServerAsync));

    private static int SkeletonReads(IEntitiesService entities) =>
        entities.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IEntitiesService.GetSkeletonFromServerAsync));

    /// <summary>Approves every dialog and records how many downloads the step before it made.</summary>
    private static ScriptedPrompter Approving(ClassifiedWorld world, Action<int> atDialog, Action? meanwhile = null) => new()
    {
        OnWrite = (_, _) =>
        {
            atDialog(TreeReads(world.EntitiesService));
            meanwhile?.Invoke();
            return Task.FromResult(true);
        }
    };

    /// <summary>
    /// Downloads before the dialog and in all. Before: one more per step that classifies (the scope read its own copy) —
    /// move_entity 2 then 5, delete_entity 2 then 4, update_entity_fields 2 then 4, attach_entity_document 2 then 4,
    /// create_entity 2 then 4, create_entities 2 then 5. The reads after the approval are still made, and still fresh.
    /// </summary>
    [Theory]
    [InlineData("move_entity", 1, 3)]             // prepare; the re-read after approval; the read-back of the new version
    [InlineData("delete_entity", 1, 2)]           // prepare; the re-read after approval
    [InlineData("update_entity_fields", 1, 1)]    // prepare; T572: the re-read after approval and the read-back go by id
    [InlineData("attach_entity_document", 1, 2)]  // prepare; the re-read after approval
    [InlineData("create_entity", 1, 3)]           // prepare; still absent after approval; the read-back of what was made
    [InlineData("create_entities", 1, 3)]         // prepare; still absent after approval; the read-back of the batch
    [InlineData("link_entity_applications", 1, 3)]   // T559: prepare; the re-read after approval; the read-back
    [InlineData("unlink_entity_applications", 1, 3)]
    [InlineData("assign_entity_responsible", 1, 3)]    // T573: the T559 engine, read for read
    [InlineData("unassign_entity_responsible", 1, 3)]
    [InlineData("create_person", 1, 3)]                // T575: prepare; the re-read after approval; the read-back
    public async Task TestAnEntityEditDownloadsTheTreeOnceBeforeTheDialog(string tool, int beforeDialog, int total)
    {
        var world = new ClassifiedWorld();
        var atDialog = -1;

        var answer = await SharingRig(world, Approving(world, n => atDialog = n))
            .CallAsync(tool, world.EditArguments(tool, excluded: false));

        Assert.Equal("ok", answer.Status);
        Assert.True(world.Writes() > 0, answer.Body);
        Assert.Equal(beforeDialog, atDialog);
        Assert.Equal(total, TreeReads(world.EntitiesService));
        Assert.Equal(0, CachedReads(world.EntitiesService)); // marked fresh (AgentFreshRead.Edit, .AfterApproval): never the cache
        Assert.Equal(0, SkeletonReads(world.EntitiesService)); // the edit tools still read the tree, and classify from it
    }

    /// <summary>
    /// T572: after the approval, update_entity_fields reads the entity it writes, and then its new version, by id — two
    /// small reads where it downloaded the whole map twice (each of them hundreds of megabytes in production).
    /// </summary>
    [Fact]
    public async Task TestUpdateEntityFieldsReadsTheEntityByIdAfterTheApproval()
    {
        var world = new ClassifiedWorld();
        var atDialog = -1;

        var answer = await SharingRig(world, Approving(world, n => atDialog = n))
            .CallAsync("update_entity_fields", world.EditArguments("update_entity_fields", excluded: false));

        Assert.Equal("ok", answer.Status);
        Assert.Equal(1, atDialog);
        Assert.Equal(1, TreeReads(world.EntitiesService));
        Assert.Equal(2, SingleReads(world.EntitiesService)); // the re-read after the approval, then the read-back
    }

    [Theory]
    [InlineData("move_entity", false, 2, 5)]
    [InlineData("attach_entity_document", false, 2, 4)]
    [InlineData("move_entity", true, 1, 3)] // T677: the classification's own copy is the skeleton, no longer the tree
    [InlineData("attach_entity_document", true, 1, 2)]
    public async Task TestASourceThatDoesNotDeclareTheToolsServiceKeepsReadingItsOwnCopy(string tool, bool skeleton,
        int beforeDialog, int total)
    {
        // ClassifiedWorld's own source wraps the same production source but declares nothing: nothing is shared with it.
        var world = new ClassifiedWorld { ServesSkeleton = skeleton };
        var atDialog = -1;

        var answer = await world.Rig(Approving(world, n => atDialog = n)).CallAsync(tool, world.EditArguments(tool, excluded: false));

        Assert.Equal("ok", answer.Status);
        Assert.Equal(beforeDialog, atDialog);
        Assert.Equal(total, TreeReads(world.EntitiesService));
        Assert.Equal(2, SkeletonReads(world.EntitiesService)); // one per step, before and after the dialog; 404 on the older server
    }

    /// <summary>
    /// T678: a server without the skeleton answers 404 and the three tools read the cached tree as they did; get_entity has
    /// by then read the entity by id, and leaves that aside, so content and classification still come from one read.
    /// </summary>
    [Theory]
    [InlineData("get_entity", "{\"entity_id\":22}", 1)]
    [InlineData("get_entity_relationships", "{\"entity_id\":10}", 0)]
    [InlineData("search_entities", "{}", 0)]
    [InlineData("search_people", "{}", 0)]                     // M99 (T632)
    [InlineData("get_person", "{\"person_id\":50}", 0)]        // M99 (T632): what delete_person counts reads the same download
    public async Task TestOnAnOlderServerAnEntityReadToolReadsTheCachedTreeOnce(string tool, string arguments, int byId)
    {
        var world = new ClassifiedWorld { ServesSkeleton = false };

        var answer = await SharingRig(world).CallAsync(tool, JsonNode.Parse(arguments)!.AsObject());

        Assert.Equal("ok", answer.Status);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        Assert.Equal(1, CachedReads(world.EntitiesService)); // the tool and its classification share one list
        Assert.Equal(0, TreeReads(world.EntitiesService));   // before the S55 amendment: one server download per call
        Assert.Equal(byId, SingleReads(world.EntitiesService));
    }

    [Theory]
    [InlineData("get_entity", "{\"entity_id\":22}", 0, 1, 1)]
    [InlineData("get_entity_relationships", "{\"entity_id\":10}", 0, 0, 1)]
    [InlineData("search_entities", "{}", 0, 0, 1)]
    [InlineData("search_people", "{}", 1, 0, 0)] // the people tools still read the tree (S81 §4, a follow-up)
    [InlineData("get_person", "{\"person_id\":50}", 1, 0, 0)]
    public async Task TestAnEntityReadToolReadsOneSkeletonAndNoTree(string tool, string arguments, int cached, int byId, int skeletons)
    {
        var world = new ClassifiedWorld();

        var answer = await SharingRig(world).CallAsync(tool, JsonNode.Parse(arguments)!.AsObject());

        Assert.Equal("ok", answer.Status);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        Assert.Equal((cached, 0, byId, skeletons), (CachedReads(world.EntitiesService), TreeReads(world.EntitiesService),
            SingleReads(world.EntitiesService), SkeletonReads(world.EntitiesService))); // the tool and its classification share one
        await world.Catalogue.DidNotReceive().GetRecordsAsync(Arg.Is<bool>(_ => skeletons == 1)); // the marks came with it
    }

    // ---- S55 as amended: a read tool answers from the cached list, policy active or not ---------------------------------

    private static ClassifiedWorld NothingExcluded() => new() { Policy = AgentExclusionPolicy.None };

    [Fact]
    public async Task TestWithNothingExcludedGetEntityReadsTheCachedList()
    {
        var world = NothingExcluded();

        var answer = await SharingRig(world).CallAsync("get_entity", new JsonObject { ["entity_id"] = 22 });

        Assert.Equal("ok", answer.Status);
        Assert.Contains("Portal", answer.Body, StringComparison.Ordinal);
        Assert.Equal(1, CachedReads(world.EntitiesService));
        Assert.Equal(0, TreeReads(world.EntitiesService) + SingleReads(world.EntitiesService)); // T572's by-id read is gone
        await world.Catalogue.DidNotReceive().GetRecordsAsync(Arg.Any<bool>());
    }

    [Fact]
    public async Task TestWithNothingExcludedGetEntityOfAnUnknownIdIsNotFound()
    {
        var world = NothingExcluded();

        var answer = await SharingRig(world).CallAsync("get_entity", new JsonObject { ["entity_id"] = 999 });

        Assert.Equal(AgentToolErrors.NotFound, answer.Status);
        Assert.Equal(1, CachedReads(world.EntitiesService));
        Assert.Equal(0, TreeReads(world.EntitiesService) + SingleReads(world.EntitiesService));
    }

    [Theory]
    [InlineData("application", true)]
    [InlineData("Application", true)] // the tool has always ignored case
    [InlineData("application", false)]
    [InlineData("Application", false)]
    public async Task TestWithNothingExcludedSearchByTypeFiltersWhatItRead(string type, bool skeleton)
    {
        var world = NothingExcluded();
        world.ServesSkeleton = skeleton;

        var answer = await SharingRig(world).CallAsync("search_entities", new JsonObject { ["type"] = type });

        Assert.Equal("ok", answer.Status);
        Assert.Contains("Portal", answer.Body, StringComparison.Ordinal);
        Assert.Contains(ClassifiedWorld.Marker + " clinic", answer.Body, StringComparison.Ordinal); // nothing is excluded
        Assert.DoesNotContain(ClassifiedWorld.Marker + " module", answer.Body, StringComparison.Ordinal); // another type
        Assert.Equal(skeleton ? 0 : 1, CachedReads(world.EntitiesService));
        Assert.Equal(0, TreeReads(world.EntitiesService));
    }

    /// <summary>get_entity_relationships needed the whole map even with nothing to classify; now it asks for the entity's own.</summary>
    [Fact]
    public async Task TestWithNothingExcludedTheRelationshipsAreReadWithoutTheTree()
    {
        var world = NothingExcluded();

        var answer = await SharingRig(world).CallAsync("get_entity_relationships", new JsonObject { ["entity_id"] = 20 });

        Assert.Equal("ok", answer.Status);
        Assert.Contains("Org", answer.Body, StringComparison.Ordinal);                             // the parent
        Assert.Contains(ClassifiedWorld.Marker + " module", answer.Body, StringComparison.Ordinal); // the child: nothing is excluded
        Assert.Equal(0, CachedReads(world.EntitiesService) + TreeReads(world.EntitiesService));
        Assert.Equal(1, SkeletonReads(world.EntitiesService));
    }

    [Fact]
    public async Task TestOnAnOlderServerGetEntityStillClassifiesThroughTheTreeAndWithholds()
    {
        var world = new ClassifiedWorld { ServesSkeleton = false }; // the default policy: entity 20 sits at a sensitive level

        var answer = await SharingRig(world).CallAsync("get_entity", new JsonObject { ["entity_id"] = 20 });

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        Assert.Equal(1, CachedReads(world.EntitiesService));
        Assert.Equal(0, TreeReads(world.EntitiesService));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TestWithAPolicyActiveSearchByTypeExcludesTheClassified(bool skeleton)
    {
        var world = new ClassifiedWorld { ServesSkeleton = skeleton };

        var answer = await SharingRig(world).CallAsync("search_entities", new JsonObject { ["type"] = "application" });

        Assert.Equal("ok", answer.Status);
        Assert.Contains("Portal", answer.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        Assert.Equal(skeleton ? 0 : 1, CachedReads(world.EntitiesService));
        Assert.Equal(0, TreeReads(world.EntitiesService));
    }

    // ---- the post-approval read stays fresh ----------------------------------------------------------------------------

    /// <summary>The server's copy replaced while the dialog was open: only a new download after the approval can see it.</summary>
    private static void Replace(ClassifiedWorld world, Entity replacement) =>
        world.Entities[world.Entities.FindIndex(e => e.Id == replacement.Id)] = replacement;

    [Theory]
    [InlineData("entity")]
    [InlineData("parent")]
    public async Task TestMoveEntityReadsTheTreeAgainAfterTheApprovalAndRefusesAChangeMadeMeanwhile(string changed)
    {
        // Entity 31 (the public catalogue, under the organisation) is moved under the portal (22).
        var world = new ClassifiedWorld();
        var atDialog = -1;
        var prompter = Approving(world, n => atDialog = n, () =>
        {
            var replacement = changed == "entity"
                ? AgentDataClassExclusionTest.Entity(31, "organizationData", "Public catalogue", 10)
                : AgentDataClassExclusionTest.Entity(22, "application", "Portal renamed", 10, ("securityClassification", "12"));
            replacement.Updated = new DateTime(2026, 12, 1);
            Replace(world, replacement);
        });

        var answer = await SharingRig(world, prompter).CallAsync("move_entity", world.EditArguments("move_entity", excluded: false));

        Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        Assert.Equal(1, atDialog);
        Assert.Equal(2, TreeReads(world.EntitiesService));
        world.AssertNothingWritten();
    }

    [Fact]
    public async Task TestMoveEntityWithheldWhenTheNewParentWasClassifiedWhileTheDialogWasOpen()
    {
        // The portal's level (12) made sensitive by a new copy: the call's own classification, loaded before the dialog,
        // and the tree read before it both still say "not sensitive". Only a fresh read classified afresh refuses.
        var world = new ClassifiedWorld();
        var prompter = Approving(world, _ => { }, () => Replace(world,
            AgentDataClassExclusionTest.Entity(12, "securityClassificationLevel", "Internal", 10, ("sensitive", "True"))));

        var answer = await SharingRig(world, prompter).CallAsync("move_entity", world.EditArguments("move_entity", excluded: false));

        Assert.Single(prompter.WritePrompts);
        Assert.True(answer.IsError, answer.Body);
        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        world.AssertNothingWritten();
    }

    [Fact]
    public async Task TestAttachEntityDocumentWithheldWhenItsProcessWasClassifiedWhileTheDialogWasOpen()
    {
        // Process 42 sits under the portal (22); the portal's level becomes sensitive while the dialog is open.
        var world = new ClassifiedWorld();
        var prompter = Approving(world, _ => { }, () => Replace(world,
            AgentDataClassExclusionTest.Entity(12, "securityClassificationLevel", "Internal", 10, ("sensitive", "True"))));

        var answer = await SharingRig(world, prompter)
            .CallAsync("attach_entity_document", world.EditArguments("attach_entity_document", excluded: false));

        Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        world.AssertNothingWritten();
    }

    // ---- the classification still fails closed --------------------------------------------------------------------------

    [Theory]
    [InlineData("get_entity")]
    [InlineData("move_entity")]
    public async Task TestASourceThatCannotAnswerIsNeverHandedTheToolsRead(string tool)
    {
        // Unconfigured: the default policy over a source that answers nothing. The tool's own download must not stand in.
        var fixtures = new AgentEditFixtures();
        var prompter = new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) };
        var rig = AgentReadRig.OverAllFixtures(edits: fixtures, prompter: prompter,
            classification: AgentClassificationOptions.Unconfigured);
        var arguments = tool == "get_entity" ? new JsonObject { ["entity_id"] = 2 } : fixtures.ArgumentsFor(tool);

        var answer = await rig.CallAsync(tool, arguments);

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        await fixtures.Entities.DidNotReceive().SaveEntityAsync(Arg.Any<EntityDto>());
    }

    /// <summary>A scope over the production source of <paramref name="entities"/>, with no data records to catalogue.</summary>
    private static (AgentClassificationScope Scope, IDataCatalogueService Catalogue) Scope(IEntitiesService entities,
        AgentExclusionPolicy? policy = null, AgentFreshRead? reads = null)
    {
        var catalogue = Substitute.For<IDataCatalogueService>();
        catalogue.GetRecordsAsync(Arg.Any<bool>()).Returns(_ => Task.FromResult(new List<DataRecordSummaryDto>()));
        var source = new ClientServicesClassificationSource(entities, catalogue, Substitute.For<IRiskFlagsService>(),
            Substitute.For<IHostsService>(), Substitute.For<IAssessmentsService>(), Substitute.For<IRiskChainService>());
        return (new AgentClassificationScope(new AgentClassificationOptions(source, () => policy ?? AgentExclusionPolicy.Default),
            new AgentWithholding(), reads), catalogue);
    }

    /// <summary>The marks a scope may carry: none (the cache), an edit, the step after the approval.</summary>
    public static TheoryData<string?> Marks() => new() { null, nameof(AgentFreshRead.Edit), nameof(AgentFreshRead.AfterApproval) };

    private static AgentFreshRead? Mark(string? name) => AgentFreshRead.All.SingleOrDefault(r => r.Name == name);

    /// <summary>Reads of the whole map either way: the cache or the server.</summary>
    private static int MapReads(IEntitiesService entities) => CachedReads(entities) + TreeReads(entities);

    /// <summary>A sensitive level (11), an application classified at it (20) and an unclassified one (22).</summary>
    private static List<Entity> Tree() => new()
    {
        AgentDataClassExclusionTest.Entity(10, "organization", "Org", null),
        AgentDataClassExclusionTest.Entity(11, "securityClassificationLevel", "Restricted", 10, ("sensitive", "True")),
        AgentDataClassExclusionTest.Entity(20, "application", "Clinic", 10, ("securityClassification", "11")),
        AgentDataClassExclusionTest.Entity(22, "application", "Portal", 10)
    };

    /// <summary>The cache and the server answer the same, from one counter: a test sees which was asked, and how often.</summary>
    private static IEntitiesService Serving(Func<int, Task<List<Entity>>> answer)
    {
        var entities = Substitute.For<IEntitiesService>();
        var calls = 0;
        entities.GetAllFromServerAsync(Arg.Any<bool>()).Returns(_ => answer(++calls));
        entities.GetAllAsync(Arg.Any<string?>(), Arg.Any<bool>()).Returns(_ => answer(++calls));
        return entities;
    }

    [Theory]
    [MemberData(nameof(Marks))]
    public async Task TestASharedReadIsClassifiedAsItArrivedAndSparesTheScopesOwnDownload(string? mark)
    {
        var entities = Serving(_ => Task.FromResult(Tree()));
        var (scope, _) = Scope(entities, reads: Mark(mark));

        var read = await scope.ReadEntitiesAsync(entities);
        // What the caller does with its list afterwards cannot move a class: they were computed from it as it arrived.
        read.Single(e => e.Id == 20).EntitiesProperties.Clear();

        // The same withheld set whether the list came from the cache or from the server.
        Assert.True(await scope.IsEntityExcludedAsync(20));
        Assert.False(await scope.IsEntityExcludedAsync(22));
        Assert.Equal(1, MapReads(entities));
    }

    [Theory]
    [MemberData(nameof(Marks))]
    public async Task TestAnUnmarkedScopeReadsOnlyTheCacheAndAMarkedOneOnlyTheServer(string? mark)
    {
        // The classification's own read, and the tool's shared one, follow the scope's mark and nothing else.
        var entities = Serving(_ => Task.FromResult(Tree()));
        var (scope, _) = Scope(entities, reads: Mark(mark));
        var (own, _) = Scope(entities, reads: Mark(mark));

        await scope.ReadEntitiesAsync(entities);
        Assert.True(await own.IsEntityExcludedAsync(20)); // no shared read: the scope loads its own copy

        Assert.Equal(mark is null ? 2 : 0, CachedReads(entities));
        Assert.Equal(mark is null ? 0 : 2, TreeReads(entities));
        Assert.Same(Mark(mark), scope.EntityReads);
    }

    [Fact]
    public async Task TestAReadThroughAnotherServiceIsNotShared()
    {
        var sourceService = Serving(_ => Task.FromResult(Tree()));
        var toolService = Serving(_ => Task.FromResult(new List<Entity>
        {
            AgentDataClassExclusionTest.Entity(20, "application", "Clinic, unclassified elsewhere", null)
        }));
        var (scope, _) = Scope(sourceService);

        await scope.ReadEntitiesAsync(toolService);

        Assert.True(await scope.IsEntityExcludedAsync(20)); // classified by the source's own read, not the tool's list
        Assert.Equal(1, MapReads(toolService));
        Assert.Equal(1, MapReads(sourceService));
    }

    [Theory]
    [MemberData(nameof(Marks))]
    public async Task TestAScopeThatCouldNotReadItsListIsNotRescuedByALaterSharedRead(string? mark)
    {
        // A cache fill that failed is a failed read, as a refused server read is: withheld, never "nothing classified".
        var entities = Serving(n => n == 1
            ? Task.FromException<List<Entity>>(new HttpRequestException("unreachable"))
            : Task.FromResult(Tree()));
        var (scope, _) = Scope(entities, reads: Mark(mark));

        Assert.True(await scope.IsEntityExcludedAsync(22)); // could not classify: withheld
        var read = await scope.ReadEntitiesAsync(entities);

        Assert.Equal(4, read.Count);
        Assert.True(await scope.IsEntityExcludedAsync(22)); // and stays withheld for the rest of the step
    }

    [Fact]
    public async Task TestWithNothingExcludedASharedReadClassifiesNothing()
    {
        var entities = Serving(_ => Task.FromResult(Tree().Append(
            AgentDataClassExclusionTest.Entity(30, "organizationData", "Records", 10)).ToList()));
        var (scope, catalogue) = Scope(entities, AgentExclusionPolicy.None);

        var read = await scope.ReadEntitiesAsync(entities);

        Assert.Equal(5, read.Count);
        Assert.False(await scope.IsEntityExcludedAsync(20));
        await catalogue.DidNotReceive().GetRecordsAsync(Arg.Any<bool>());
        Assert.Equal(1, MapReads(entities));
    }

    [Theory]
    [MemberData(nameof(Marks))]
    public async Task TestNoAnswerFailsTheToolAndLeavesTheScopeToReadItsOwn(string? mark)
    {
        var entities = Serving(n => Task.FromResult(n == 1 ? null! : Tree()));
        var (scope, _) = Scope(entities, reads: Mark(mark));

        var refused = await Assert.ThrowsAsync<AgentToolException>(() => scope.ReadEntitiesAsync(entities));

        Assert.Equal(AgentToolErrors.NoAnswer, refused.Status);
        Assert.True(await scope.IsEntityExcludedAsync(20));
        Assert.False(await scope.IsEntityExcludedAsync(22));
        Assert.Equal(2, MapReads(entities));
    }
}
