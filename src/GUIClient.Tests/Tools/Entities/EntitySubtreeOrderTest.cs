using System.Linq;
using GUIClient.Tools.Entities;
using Xunit;

namespace GUIClient.Tests.Tools.Entities;

public class EntitySubtreeOrderTest
{
    private static readonly (int Id, int? Parent)[] Map =
    {
        (1, null), (2, 1), (3, 1), (4, 2), (5, 4), (6, 3), (99, null), (100, 99)
    };

    [Fact]
    public void ListsEveryDescendantBeforeItsParentAndTheRootLast()
    {
        var order = EntitySubtreeOrder.DeepestFirst(Map, 1);

        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6 }.OrderBy(x => x), order.OrderBy(x => x));
        Assert.Equal(1, order[^1]);
        foreach (var (id, parent) in Map.Where(e => order.Contains(e.Id) && e.Parent is not null))
            Assert.True(order.ToList().IndexOf(id) < order.ToList().IndexOf(parent!.Value), $"{id} must precede its parent {parent}");
    }

    [Fact]
    public void LeavesOtherSubtreesAlone()
    {
        var order = EntitySubtreeOrder.DeepestFirst(Map, 1);

        Assert.DoesNotContain(99, order);
        Assert.DoesNotContain(100, order);
    }

    [Fact]
    public void ALeafIsJustItself()
    {
        Assert.Equal(new[] { 5 }, EntitySubtreeOrder.DeepestFirst(Map, 5));
    }

    [Fact]
    public void ACycleInTheStoredMapIsWalkedOnce()
    {
        var cyclic = new (int Id, int? Parent)[] { (1, 3), (2, 1), (3, 2) };

        var order = EntitySubtreeOrder.DeepestFirst(cyclic, 1);

        Assert.Equal(3, order.Count);
        Assert.Equal(order.Count, order.Distinct().Count());
    }

    [Fact]
    public void AnUnknownRootStillYieldsItself()
    {
        Assert.Equal(new[] { 7 }, EntitySubtreeOrder.DeepestFirst(Map, 7));
    }
}
