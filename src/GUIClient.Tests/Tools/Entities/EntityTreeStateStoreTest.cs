using System;
using System.Collections.Generic;
using System.IO;
using GUIClient.Tools.Entities;
using JetBrains.Annotations;
using Xunit;

namespace GUIClient.Tests.Tools.Entities;

/// <summary>S64 §1: the screen's state outlives a restart, and a bad file never stops the screen from opening.</summary>
[TestSubject(typeof(EntityTreeStateStore))]
public sealed class EntityTreeStateStoreTest : IDisposable
{
    private readonly string _directory =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "nr-entities-state-" + Guid.NewGuid().ToString("N")))
            .FullName;

    private readonly List<string> _debug = new();

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private EntityTreeStateStore Store(string name = "state.json") =>
        new(Path.Combine(_directory, name), (message, _) => _debug.Add(message));

    [Fact]
    public void TestTheStateRoundTrips()
    {
        var saved = new EntityTreeViewState
        {
            SelectedEntityId = 42,
            ExpandedEntityIds = [1, 2, 3],
            TypeFilter = ["team", "person"],
            ShowInactive = false,
            SortMode = EntityTreeSortMode.Name,
            IsFilterVisible = true
        };

        Assert.True(Store().Save(saved));
        var loaded = Store().Load();

        Assert.Equal(42, loaded.SelectedEntityId);
        Assert.Equal(new HashSet<int> { 1, 2, 3 }, loaded.ExpandedEntityIds);
        Assert.Equal(["team", "person"], loaded.TypeFilter);
        Assert.False(loaded.ShowInactive);
        Assert.Equal(EntityTreeSortMode.Name, loaded.SortMode);
        Assert.True(loaded.IsFilterVisible);
        Assert.False(File.Exists(Path.Combine(_directory, "state.json.tmp")));
    }

    [Fact]
    public void TestTheFileHoldsIdsKeysAndFlagsOnly()
    {
        Store().Save(new EntityTreeViewState { SelectedEntityId = 7, TypeFilter = ["person"] });

        var json = File.ReadAllText(Path.Combine(_directory, "state.json"));

        Assert.Contains("\"selectedEntityId\": 7", json);
        Assert.Contains("\"sortMode\": \"TypeThenName\"", json);
        // The typed name filter is not part of the state: it may be a person's name.
        Assert.DoesNotContain("text", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TestAMissingFileStartsFromTheDefaults()
    {
        var loaded = Store("absent.json").Load();

        Assert.Null(loaded.SelectedEntityId);
        Assert.Empty(loaded.ExpandedEntityIds);
        Assert.True(loaded.ShowInactive);
        Assert.Equal(EntityTreeSortMode.TypeThenName, loaded.SortMode);
        Assert.Single(_debug);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("[1, 2, 3]")]
    [InlineData("{\"sortMode\": \"Sideways\"}")]
    [InlineData("")]
    public void TestACorruptFileIsIgnoredAndLogged(string content)
    {
        File.WriteAllText(Path.Combine(_directory, "state.json"), content);

        var loaded = Store().Load();

        Assert.Null(loaded.SelectedEntityId);
        Assert.Equal(EntityTreeSortMode.TypeThenName, loaded.SortMode);
        Assert.Single(_debug);
    }

    [Fact]
    public void TestAnOversizedFileIsNotRead()
    {
        File.WriteAllText(Path.Combine(_directory, "state.json"),
            "{\"selectedEntityId\": 5, \"pad\": \"" + new string('x', (int)EntityTreeStateStore.MaxFileBytes) + "\"}");

        Assert.Null(Store().Load().SelectedEntityId);
        Assert.Single(_debug);
    }

    [Fact]
    public void TestNullListsAndAnUndefinedSortModeAreRepaired()
    {
        File.WriteAllText(Path.Combine(_directory, "state.json"),
            "{\"expandedEntityIds\": null, \"typeFilter\": null, \"sortMode\": 9, \"selectedEntityId\": 3}");

        var loaded = Store().Load();

        Assert.Equal(3, loaded.SelectedEntityId);
        Assert.Empty(loaded.ExpandedEntityIds);
        Assert.Empty(loaded.TypeFilter);
        Assert.Equal(EntityTreeSortMode.TypeThenName, loaded.SortMode);
    }

    [Fact]
    public void TestPruningDropsEntitiesAndTypesThatNoLongerExist()
    {
        var state = new EntityTreeViewState
        {
            SelectedEntityId = 9,
            ExpandedEntityIds = [1, 2, 9],
            TypeFilter = ["team", "retiredType"]
        };

        var changed = state.PruneTo([1, 2, 3], ["team", "person"]);

        Assert.True(changed);
        Assert.Null(state.SelectedEntityId);
        Assert.Equal(new HashSet<int> { 1, 2 }, state.ExpandedEntityIds);
        Assert.Equal(["team"], state.TypeFilter);
        Assert.False(state.PruneTo([1, 2, 3], ["team", "person"]));
    }

    [Fact]
    public void TestTheDefaultFileIsPerUserUnderTheClientsDataDirectory()
    {
        var path = EntityTreeStateStore.DefaultPath(17, _directory);

        Assert.Equal(Path.Combine(_directory, "state", "entities-tree-17.json"), path);
        Assert.NotEqual(path, EntityTreeStateStore.DefaultPath(18, _directory));
        Assert.EndsWith(Path.Combine("NRGUIClient", "state", "entities-tree-17.json"),
            EntityTreeStateStore.DefaultPath(17));
    }

    [Fact]
    public void TestSavingCreatesTheStateDirectory()
    {
        var store = new EntityTreeStateStore(EntityTreeStateStore.DefaultPath(5, _directory));

        Assert.True(store.Save(new EntityTreeViewState { SelectedEntityId = 1 }));
        Assert.Equal(1, store.Load().SelectedEntityId);
    }
}
