using System.Collections.Generic;
using System.Globalization;
using DAL.Entities;
using GUIClient.Tools.Entities;
using JetBrains.Annotations;
using Xunit;
using static GUIClient.Tests.Tools.Entities.EntityTreeFixtures;

namespace GUIClient.Tests.Tools.Entities;

/// <summary>S64 §4: a node stays when it matches or a descendant matches, and the path to each match is expanded.</summary>
[TestSubject(typeof(EntityTreeFiltering))]
public class EntityTreeFilteringTest
{
    private static IReadOnlyList<EntityTreeBranch> Forest() =>
        EntityTreeBuilder.Build(Items(), new EntityTypeOrder(Configuration()), EntityTreeSortMode.TypeThenName,
            CultureInfo.InvariantCulture);

    [Fact]
    public void TestNoFilterShowsEverythingAndExpandsNothing()
    {
        var result = EntityTreeFiltering.Apply(Forest(), EntityTreeFilter.None);

        Assert.Equal(7, result.Visible.Count);
        Assert.Equal(7, result.MatchCount);
        Assert.Equal(7, result.Total);
        Assert.Empty(result.AutoExpand);
        Assert.False(EntityTreeFilter.None.IsActive);
    }

    [Fact]
    public void TestANameMatchKeepsItsAncestorsAndExpandsThem()
    {
        var result = EntityTreeFiltering.Apply(Forest(), new EntityTreeFilter { Text = "ana" });

        Assert.Equal(new HashSet<int> { 6 }, result.Matches);
        Assert.Equal(new HashSet<int> { 1, 2, 4, 6 }, result.Visible);
        Assert.Equal(new HashSet<int> { 1, 2, 4 }, result.AutoExpand);
        Assert.False(result.IsVisible(3));
        Assert.False(result.IsVisible(7));
        Assert.Equal(1, result.MatchCount);
        Assert.Equal(7, result.Total);
    }

    [Fact]
    public void TestTheNameFilterIgnoresCaseAndAccents()
    {
        var items = new List<EntityTreeItem> { Item(1, null, "organization", "Gestão de Pessoas") };
        var forest = EntityTreeBuilder.Build(items, new EntityTypeOrder(Configuration()), EntityTreeSortMode.Name);

        Assert.Single(EntityTreeFiltering.Apply(forest, new EntityTreeFilter { Text = "GESTAO" }).Matches);
        Assert.Single(EntityTreeFiltering.Apply(forest, new EntityTreeFilter { Text = "  pessoas " }).Matches);
        Assert.Empty(EntityTreeFiltering.Apply(forest, new EntityTreeFilter { Text = "gestora" }).Matches);
    }

    [Fact]
    public void TestATypeFilterKeepsThePathToEachEntityOfThatType()
    {
        var filter = new EntityTreeFilter { Types = new HashSet<string> { "team" } };

        var result = EntityTreeFiltering.Apply(Forest(), filter);

        Assert.Equal(new HashSet<int> { 4 }, result.Matches);
        Assert.Equal(new HashSet<int> { 1, 2, 4 }, result.Visible);
        // The match itself is not expanded: its children (Ana) do not match and are hidden anyway.
        Assert.Equal(new HashSet<int> { 1, 2 }, result.AutoExpand);
    }

    [Fact]
    public void TestHidingInactiveEntitiesHidesThemButExpandsNothing()
    {
        var filter = new EntityTreeFilter { ShowInactive = false };

        var result = EntityTreeFiltering.Apply(Forest(), filter);

        Assert.True(filter.IsActive);
        Assert.False(filter.IsNarrowing);
        Assert.False(result.IsVisible(5));
        Assert.Equal(6, result.Visible.Count);
        Assert.Empty(result.AutoExpand);
    }

    [Fact]
    public void TestAnInactiveAncestorOfAMatchStaysAsPartOfThePath()
    {
        var items = new List<EntityTreeItem>
        {
            Item(1, null, "organization", "Old Co", active: false),
            Item(2, 1, "organizationUnit", "Sales")
        };
        var forest = EntityTreeBuilder.Build(items, new EntityTypeOrder(Configuration()), EntityTreeSortMode.Name);

        var result = EntityTreeFiltering.Apply(forest, new EntityTreeFilter { ShowInactive = false });

        Assert.Equal(new HashSet<int> { 2 }, result.Matches);
        Assert.Equal(new HashSet<int> { 1, 2 }, result.Visible);
    }

    [Theory]
    [InlineData("active", true)]
    [InlineData(" Active ", true)]
    [InlineData("", true)]
    [InlineData(null, true)]
    [InlineData("inactive", false)]
    [InlineData("archived", false)]
    public void TestOnlyAStatusOtherThanActiveMakesAnEntityInactive(string? status, bool active)
    {
        Assert.Equal(active, EntityTreeItem.IsActiveStatus(status));
    }

    /// <summary>T497: "left" is read from the person's linkStatus property, and leaves the record's own status alone.</summary>
    [Theory]
    [InlineData("person", "left", true)]
    [InlineData("person", "active", false)]
    [InlineData("person", null, false)]
    [InlineData("team", "left", false)]
    public void TestOnlyAPersonWhoseLinkStatusIsLeftIsReadAsLeft(string type, string? linkStatus, bool hasLeft)
    {
        var entity = Entity(6, type, name: "Ana");
        if (linkStatus is not null)
            entity.EntitiesProperties.Add(new EntitiesProperty { Type = "linkStatus", Value = linkStatus });

        var item = EntityTreeItem.From(entity);

        Assert.Equal(hasLeft, item.HasLeft);
        Assert.True(item.IsActive);
        Assert.Equal("Ana", item.Name);
    }
}
