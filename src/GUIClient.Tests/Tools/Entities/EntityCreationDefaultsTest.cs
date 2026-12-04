using System.Collections.Generic;
using DAL.Entities;
using GUIClient.Tools.Entities;
using JetBrains.Annotations;
using Model.Entities;
using Xunit;
using static GUIClient.Tests.Tools.Entities.EntityTreeFixtures;

namespace GUIClient.Tests.Tools.Entities;

/// <summary>S64 §2: the create dialog used to open with no type and no parent whatever was selected.</summary>
[TestSubject(typeof(EntityCreationDefaults))]
public class EntityCreationDefaultsTest
{
    private static readonly EntitiesConfiguration Schema = Configuration();

    private static readonly List<Entity> All =
    [
        Entity(1, "organization"),
        Entity(2, "organizationUnit", parent: 1),
        Entity(4, "team", parent: 2),
        Entity(5, "person", parent: 1),
        Entity(6, "person", parent: 4),
        Entity(7, "person")
    ];

    [Fact]
    public void TestNothingSelectedChoosesNothing()
    {
        Assert.Equal(EntityCreationDefault.None, EntityCreationDefaults.For(null, All, Schema));
    }

    [Fact]
    public void TestASelectionThatAllowsChildrenBecomesTheParentOfItsFirstAllowedType()
    {
        var result = EntityCreationDefaults.For(All[0], All, Schema);

        Assert.Equal(new EntityCreationDefault("organizationUnit", 1), result);
    }

    [Fact]
    public void TestAnAllowedChildThatIsNotADefinedTypeIsSkipped()
    {
        var schema = Configuration();
        schema.Definitions["organization"].AllowedChildren = ["retiredType", "person"];

        Assert.Equal(new EntityCreationDefault("person", 1), EntityCreationDefaults.For(All[0], All, schema));
    }

    [Fact]
    public void TestALeafTypeAddsASiblingUnderTheSameParent()
    {
        // A person allows no children: the new entity is another person under the same team.
        var result = EntityCreationDefaults.For(All[4], All, Schema);

        Assert.Equal(new EntityCreationDefault("person", 4), result);
    }

    [Fact]
    public void TestALeafAtTheRootAddsARootSibling()
    {
        Assert.Equal(new EntityCreationDefault("person", null), EntityCreationDefaults.For(All[5], All, Schema));
    }

    [Fact]
    public void TestASiblingWhoseParentTheUserCannotReadGetsNoParent()
    {
        var outOfScope = Entity(8, "person", parent: 99);

        Assert.Equal(new EntityCreationDefault("person", null),
            EntityCreationDefaults.For(outOfScope, [.. All, outOfScope], Schema));
    }

    [Fact]
    public void TestASelectionOfAnUndefinedTypeChoosesNothing()
    {
        var legacy = Entity(9, "legacyThing");

        Assert.Equal(EntityCreationDefault.None, EntityCreationDefaults.For(legacy, [.. All, legacy], Schema));
    }
}
