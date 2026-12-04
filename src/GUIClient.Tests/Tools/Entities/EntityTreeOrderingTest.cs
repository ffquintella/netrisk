using System.Globalization;
using System.Linq;
using GUIClient.Tools.Entities;
using JetBrains.Annotations;
using Xunit;
using static GUIClient.Tests.Tools.Entities.EntityTreeFixtures;

namespace GUIClient.Tests.Tools.Entities;

/// <summary>S64 §3: siblings are grouped by type, then ordered by name; the old tree ordered by name only.</summary>
[TestSubject(typeof(EntityTreeOrdering))]
public class EntityTreeOrderingTest
{
    private static readonly EntityTypeOrder Order = new(Configuration());

    [Fact]
    public void TestSiblingsFollowTheParentsAllowedChildrenBeforeTheirNames()
    {
        // organization allows organizationUnit before person, although the YAML defines person first.
        var siblings = new[]
        {
            Item(5, 1, "person", "Alice"),
            Item(3, 1, "organizationUnit", "IT"),
            Item(2, 1, "organizationUnit", "Finance")
        };

        var ordered = EntityTreeOrdering.OrderSiblings(siblings, "organization", Order, EntityTreeSortMode.TypeThenName,
            CultureInfo.InvariantCulture);

        Assert.Equal([2, 3, 5], ordered.Select(i => i.Id));
    }

    [Fact]
    public void TestATypeTheParentDoesNotListComesAfterTheListedOnesInYamlOrder()
    {
        Assert.Equal(0, Order.Rank("organization", "organizationUnit"));
        Assert.Equal(1, Order.Rank("organization", "person"));
        // team is not allowed under organization: after the two allowed types, then by its YAML position (2).
        Assert.Equal(2 + 2, Order.Rank("organization", "team"));
    }

    [Fact]
    public void TestRootsFollowTheYamlOrderAndAnUnknownTypeGoesLast()
    {
        var roots = new[]
        {
            Item(9, null, "legacyThing", "Aardvark"),
            Item(7, null, "person", "Zed"),
            Item(1, null, "organization", "ACME")
        };

        var ordered = EntityTreeOrdering.OrderSiblings(roots, null, Order, EntityTreeSortMode.TypeThenName,
            CultureInfo.InvariantCulture);

        Assert.Equal([1, 7, 9], ordered.Select(i => i.Id));
    }

    [Fact]
    public void TestNameOnlyModeIgnoresTheType()
    {
        var siblings = new[] { Item(5, 1, "person", "Alice"), Item(3, 1, "organizationUnit", "IT") };

        var ordered = EntityTreeOrdering.OrderSiblings(siblings, "organization", Order, EntityTreeSortMode.Name,
            CultureInfo.InvariantCulture);

        Assert.Equal([5, 3], ordered.Select(i => i.Id));
    }

    [Fact]
    public void TestNamesCompareWithoutCaseAndTheIdBreaksTies()
    {
        var siblings = new[]
        {
            Item(4, 1, "organizationUnit", "beta"),
            Item(3, 1, "organizationUnit", "Alpha"),
            Item(2, 1, "organizationUnit", "Beta")
        };

        var ordered = EntityTreeOrdering.OrderSiblings(siblings, "organization", Order, EntityTreeSortMode.TypeThenName,
            CultureInfo.InvariantCulture);

        Assert.Equal([3, 2, 4], ordered.Select(i => i.Id));
    }

    [Fact]
    public void TestTheBuilderOrdersEveryLevel()
    {
        var forest = EntityTreeBuilder.Build(Items(), Order, EntityTreeSortMode.TypeThenName,
            CultureInfo.InvariantCulture);

        Assert.Equal([1, 7], Ids(forest));
        Assert.Equal([2, 3, 5], Ids(forest[0].Children));
        Assert.Equal([4], Ids(forest[0].Children[0].Children));
        Assert.Equal(7, EntityTreeBuilder.Flatten(forest).Count());
    }

    [Fact]
    public void TestTheBuilderCutsACycleAndLeavesAnEntityWithAnUnreadableParentOut()
    {
        var items = new[]
        {
            Item(1, null, "organization", "ACME"),
            Item(2, 3, "organizationUnit", "Loop A"),
            Item(3, 2, "organizationUnit", "Loop B"),
            Item(4, 99, "team", "Orphan")
        };

        var forest = EntityTreeBuilder.Build(items, Order, EntityTreeSortMode.TypeThenName);

        Assert.Equal([1], EntityTreeBuilder.Flatten(forest).Select(b => b.Item.Id));
    }
}
