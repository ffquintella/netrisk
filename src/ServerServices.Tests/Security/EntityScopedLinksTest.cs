using JetBrains.Annotations;
using Model.Entities;
using Xunit;

namespace ServerServices.Tests.Security;

/// <summary>T570: which ids a write adds to a process's or sub-process's application links (<see cref="EntityScopedLinks"/>).</summary>
[TestSubject(typeof(EntityScopedLinks))]
public class EntityScopedLinksTest
{
    private static (string, string?)[] Pairs(params (string Key, string? Value)[] pairs) => pairs;

    [Theory]
    [InlineData("businessProcess", true)]
    [InlineData("subProcess", true)]
    [InlineData("itService", false)]
    [InlineData("activity", false)]
    public void TestOnlyTheApplicationLinksOfTheTwoProcessTypesAreScoped(string definition, bool scoped)
    {
        Assert.Equal(scoped, EntityScopedLinks.IsScopedLink(definition, "applications"));
        Assert.False(EntityScopedLinks.IsScopedLink(definition, "strategicObjectives"));
        Assert.False(EntityScopedLinks.IsScopedLink(null, "applications"));
    }

    [Fact]
    public void TestAnAddedIdIsOneTheStoredSetDoesNotHoldComparedAsANumber()
    {
        var added = EntityScopedLinks.AddedIds("subProcess",
            Pairs(("applications", "25"), ("applications", "30"), ("name", "x")),
            Pairs(("applications", " 25"), ("applications", "40"), ("applications", "40"), ("applications", "41"),
                ("strategicObjectives", "99")),
            parent: 12);

        Assert.Equal([40, 41], added);
    }

    [Fact]
    public void TestTheParentValueStandsForTheParentAndANonNumberLinksNothing()
    {
        Assert.Equal([12], EntityScopedLinks.AddedIds("businessProcess", [],
            Pairs(("applications", "Parent"), ("applications", "abc"), ("applications", null)), parent: 12));
        Assert.Empty(EntityScopedLinks.AddedIds("businessProcess", [], Pairs(("applications", "Parent")), parent: null));
    }

    [Fact]
    public void TestAnotherTypeAddsNothing()
    {
        Assert.Empty(EntityScopedLinks.AddedIds("itService", [], Pairs(("applications", "40")), parent: null));
    }
}
