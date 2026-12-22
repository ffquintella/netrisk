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
/// One step of one agent call downloads the whole entity tree once: the tool and the call's classification share it
/// (<see cref="AgentClassificationScope.ReadEntitiesAsync"/>). What must not move: after the user approves, the tree is read
/// again from the server, a change made meanwhile refuses, and the classification is taken afresh; a source that does not
/// read the tool's own service, or a scope that could not classify, keeps failing closed exactly as before.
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

    private static int TreeReads(IEntitiesService entities) =>
        entities.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IEntitiesService.GetAllFromServerAsync));

    private static int SingleReads(IEntitiesService entities) =>
        entities.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IEntitiesService.GetByIdFromServerAsync));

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
    [InlineData("move_entity", 2, 5)]
    [InlineData("attach_entity_document", 2, 4)]
    public async Task TestASourceThatDoesNotDeclareTheToolsServiceKeepsReadingItsOwnCopy(string tool, int beforeDialog, int total)
    {
        // ClassifiedWorld's own source wraps the same production source but declares nothing: nothing is shared with it.
        var world = new ClassifiedWorld();
        var atDialog = -1;

        var answer = await world.Rig(Approving(world, n => atDialog = n)).CallAsync(tool, world.EditArguments(tool, excluded: false));

        Assert.Equal("ok", answer.Status);
        Assert.Equal(beforeDialog, atDialog);
        Assert.Equal(total, TreeReads(world.EntitiesService));
    }

    [Theory]
    [InlineData("get_entity", "{\"entity_id\":22}")]
    [InlineData("get_entity_relationships", "{\"entity_id\":10}")]
    [InlineData("search_entities", "{}")]
    [InlineData("search_people", "{}")]                     // M99 (T632)
    [InlineData("get_person", "{\"person_id\":50}")]        // M99 (T632): what delete_person counts reads the same download
    public async Task TestAnEntityReadToolDownloadsTheTreeOnce(string tool, string arguments)
    {
        var world = new ClassifiedWorld();

        var answer = await SharingRig(world).CallAsync(tool, JsonNode.Parse(arguments)!.AsObject());

        Assert.Equal("ok", answer.Status);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        Assert.Equal(1, TreeReads(world.EntitiesService));
    }

    // ---- T572: with nothing excluded, a read tool asks the server for what it returns ---------------------------------

    private static int DefinitionReads(IEntitiesService entities) =>
        entities.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IEntitiesService.GetByDefinitionFromServerAsync));

    private static ClassifiedWorld NothingExcluded() => new() { Policy = AgentExclusionPolicy.None };

    [Fact]
    public async Task TestWithNothingExcludedGetEntityReadsThatEntityById()
    {
        var world = NothingExcluded();

        var answer = await SharingRig(world).CallAsync("get_entity", new JsonObject { ["entity_id"] = 22 });

        Assert.Equal("ok", answer.Status);
        Assert.Contains("Portal", answer.Body, StringComparison.Ordinal);
        Assert.Equal(0, TreeReads(world.EntitiesService)); // before: the whole map, to pick one entity out of it
        await world.EntitiesService.Received(1).GetByIdFromServerAsync(22);
        await world.Catalogue.DidNotReceive().GetRecordsAsync(Arg.Any<bool>());
    }

    [Fact]
    public async Task TestWithNothingExcludedGetEntityOfAnUnknownIdIsNotFound()
    {
        var world = NothingExcluded();

        var answer = await SharingRig(world).CallAsync("get_entity", new JsonObject { ["entity_id"] = 999 });

        Assert.Equal(AgentToolErrors.NotFound, answer.Status);
        Assert.Equal(0, TreeReads(world.EntitiesService));
        Assert.Equal(1, SingleReads(world.EntitiesService));
    }

    [Fact]
    public async Task TestWithNothingExcludedSearchByTypeAsksTheServerForThatType()
    {
        var world = NothingExcluded();

        var answer = await SharingRig(world).CallAsync("search_entities", new JsonObject { ["type"] = "application" });

        Assert.Equal("ok", answer.Status);
        Assert.Contains("Portal", answer.Body, StringComparison.Ordinal);
        Assert.Contains(ClassifiedWorld.Marker + " clinic", answer.Body, StringComparison.Ordinal); // nothing is excluded
        Assert.DoesNotContain(ClassifiedWorld.Marker + " module", answer.Body, StringComparison.Ordinal); // another type
        Assert.Equal(0, TreeReads(world.EntitiesService));
        await world.EntitiesService.Received(1).GetByDefinitionFromServerAsync("application");
    }

    [Fact]
    public async Task TestWithNothingExcludedATypeTheServerDoesNotKnowAsWrittenFallsBackToTheWholeMap()
    {
        // The server matches a definition exactly (404 otherwise); this tool has always ignored case, and still does.
        var world = NothingExcluded();

        var answer = await SharingRig(world).CallAsync("search_entities", new JsonObject { ["type"] = "Application" });

        Assert.Equal("ok", answer.Status);
        Assert.Contains("Portal", answer.Body, StringComparison.Ordinal);
        Assert.Equal(1, DefinitionReads(world.EntitiesService));
        Assert.Equal(1, TreeReads(world.EntitiesService));
    }

    [Fact]
    public async Task TestWithNothingExcludedASearchWithoutATypeStillReadsTheWholeMap()
    {
        var world = NothingExcluded();

        var answer = await SharingRig(world).CallAsync("search_entities", new JsonObject { ["query"] = "Portal" });

        Assert.Equal("ok", answer.Status);
        Assert.Equal(1, TreeReads(world.EntitiesService)); // the API has no search by name
        Assert.Equal(0, DefinitionReads(world.EntitiesService));
    }

    [Fact]
    public async Task TestWithAPolicyActiveGetEntityStillClassifiesThroughTheTreeAndWithholds()
    {
        var world = new ClassifiedWorld(); // the default policy: entity 20 sits at a sensitive level

        var answer = await SharingRig(world).CallAsync("get_entity", new JsonObject { ["entity_id"] = 20 });

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        Assert.Equal(1, TreeReads(world.EntitiesService));
        Assert.Equal(0, SingleReads(world.EntitiesService));
    }

    [Fact]
    public async Task TestWithAPolicyActiveSearchByTypeStillReadsTheTreeAndExcludesTheClassified()
    {
        var world = new ClassifiedWorld();

        var answer = await SharingRig(world).CallAsync("search_entities", new JsonObject { ["type"] = "application" });

        Assert.Equal("ok", answer.Status);
        Assert.Contains("Portal", answer.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        Assert.Equal(1, TreeReads(world.EntitiesService));
        Assert.Equal(0, DefinitionReads(world.EntitiesService));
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
        AgentExclusionPolicy? policy = null)
    {
        var catalogue = Substitute.For<IDataCatalogueService>();
        catalogue.GetRecordsAsync(Arg.Any<bool>()).Returns(_ => Task.FromResult(new List<DataRecordSummaryDto>()));
        var source = new ClientServicesClassificationSource(entities, catalogue, Substitute.For<IRiskFlagsService>(),
            Substitute.For<IHostsService>(), Substitute.For<IAssessmentsService>(), Substitute.For<IRiskChainService>());
        return (new AgentClassificationScope(new AgentClassificationOptions(source, () => policy ?? AgentExclusionPolicy.Default),
            new AgentWithholding()), catalogue);
    }

    /// <summary>A sensitive level (11), an application classified at it (20) and an unclassified one (22).</summary>
    private static List<Entity> Tree() => new()
    {
        AgentDataClassExclusionTest.Entity(10, "organization", "Org", null),
        AgentDataClassExclusionTest.Entity(11, "securityClassificationLevel", "Restricted", 10, ("sensitive", "True")),
        AgentDataClassExclusionTest.Entity(20, "application", "Clinic", 10, ("securityClassification", "11")),
        AgentDataClassExclusionTest.Entity(22, "application", "Portal", 10)
    };

    private static IEntitiesService Serving(Func<int, Task<List<Entity>>> answer)
    {
        var entities = Substitute.For<IEntitiesService>();
        var calls = 0;
        entities.GetAllFromServerAsync(Arg.Any<bool>()).Returns(_ => answer(++calls));
        return entities;
    }

    [Fact]
    public async Task TestASharedReadIsClassifiedAsItArrivedAndSparesTheScopesOwnDownload()
    {
        var entities = Serving(_ => Task.FromResult(Tree()));
        var (scope, _) = Scope(entities);

        var read = await scope.ReadEntitiesAsync(entities);
        // What the caller does with its list afterwards cannot move a class: they were computed from it as it arrived.
        read.Single(e => e.Id == 20).EntitiesProperties.Clear();

        Assert.True(await scope.IsEntityExcludedAsync(20));
        Assert.False(await scope.IsEntityExcludedAsync(22));
        Assert.Equal(1, TreeReads(entities));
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
        Assert.Equal(1, TreeReads(toolService));
        Assert.Equal(1, TreeReads(sourceService));
    }

    [Fact]
    public async Task TestAScopeThatCouldNotReadItsListIsNotRescuedByALaterSharedRead()
    {
        var entities = Serving(n => n == 1
            ? Task.FromException<List<Entity>>(new HttpRequestException("unreachable"))
            : Task.FromResult(Tree()));
        var (scope, _) = Scope(entities);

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
        Assert.Equal(1, TreeReads(entities));
    }

    [Fact]
    public async Task TestNoAnswerFailsTheToolAndLeavesTheScopeToReadItsOwn()
    {
        var entities = Serving(n => Task.FromResult(n == 1 ? null! : Tree()));
        var (scope, _) = Scope(entities);

        var refused = await Assert.ThrowsAsync<AgentToolException>(() => scope.ReadEntitiesAsync(entities));

        Assert.Equal(AgentToolErrors.NoAnswer, refused.Status);
        Assert.True(await scope.IsEntityExcludedAsync(20));
        Assert.False(await scope.IsEntityExcludedAsync(22));
        Assert.Equal(2, TreeReads(entities));
    }
}
