#nullable enable
using System.Collections.Generic;
using JetBrains.Annotations;
using Model.Entities;
using SharedServices.DataPolicy;
using Xunit;

namespace SharedServices.Tests.DataPolicy;

/// <summary>
/// T685 (S82 D4): the rules of the responsible and application links, moved out of the desktop agent tools so the tools
/// and the systemic API read one rule set — which property of a type holds the links, how many one call names, how many a
/// property may hold, which stored values are references, and when two people are namesakes. Every definition and name
/// here is invented; the shipped configuration is checked by <c>EntityLinkRulesConfigurationTest</c>.
/// </summary>
[TestSubject(typeof(EntityLinkRules))]
public class EntityLinkRulesTest
{
    private static EntityType Links(string target, bool multiple = true, bool nullable = true) =>
        new() { Type = $"Definition({target})", Multiple = multiple, Nullable = nullable, MaxSize = 250 };

    private static EntitiesConfiguration Configuration(string type, Dictionary<string, EntityType> properties) =>
        new() { Version = "9.0", Definitions = { [type] = new EntityDefinition { Properties = properties } } };

    // ---- the two families ------------------------------------------------------------------------------------------

    [Fact]
    public void TestTheResponsibleFamilyNamesOneToFivePeopleAndHoldsAtMostFive()
    {
        var family = EntityLinkRules.Responsible;

        Assert.Equal(("person", 5, 5, false), (family.TargetDefinition, family.MaxPerCall, family.MaxTotal, family.RefusesSelf));
        Assert.True(family.AcceptsKey("responsible"));
        Assert.False(family.AcceptsKey("members"));
        Assert.False(family.AcceptsKey("leader"));
        Assert.False(family.AcceptsKey("technicalOwner"));
    }

    [Fact]
    public void TestTheApplicationFamilyNamesOneToTwentyApplicationsWithNoTotalAndNeverItself()
    {
        var family = EntityLinkRules.Applications;

        Assert.Equal(("application", 20, (int?)null, true),
            (family.TargetDefinition, family.MaxPerCall, family.MaxTotal, family.RefusesSelf));
        Assert.True(family.AcceptsKey("applications"));
        Assert.False(family.AcceptsKey("criticality"));
        Assert.False(family.AcceptsKey("internetFacing"));
        Assert.False(family.AcceptsKey("securityClassification"));
    }

    // ---- the property of a type ------------------------------------------------------------------------------------

    [Fact]
    public void TestTheOneMultiValuedReviewedReferenceToTheTargetIsTheProperty()
    {
        var configuration = Configuration("serviceA", new Dictionary<string, EntityType>
        {
            ["applications"] = Links("application"), ["processes"] = Links("businessProcess"),
            ["parentApplication"] = Links("application", multiple: false), ["technicalOwner"] = Links("person", multiple: false)
        });

        var property = EntityLinkRules.Resolve(EntityLinkRules.Applications, configuration, "serviceA");

        Assert.Equal(EntityLinkPropertyStatus.Found, property.Status);
        Assert.Equal("applications", property.Key);
        Assert.Same(configuration.Definitions["serviceA"], property.Definition);
    }

    [Fact]
    public void TestATypeTheConfigurationDoesNotDeclareIsNotConfigured()
    {
        var configuration = Configuration("serviceA", new Dictionary<string, EntityType>());

        var property = EntityLinkRules.Resolve(EntityLinkRules.Responsible, configuration, "unitB");

        Assert.Equal(EntityLinkPropertyStatus.TypeNotConfigured, property.Status);
        Assert.Null(property.Key);
    }

    /// <summary>
    /// None qualifies: a single-valued reference, a reference to another type, a key off the reviewed lists (an agent could
    /// not read it, so its version would not cover it) and a key the family does not accept — <c>members</c> for people.
    /// </summary>
    [Theory]
    [InlineData("single")]
    [InlineData("otherTarget")]
    [InlineData("unreviewed")]
    [InlineData("notAccepted")]
    public void TestAPropertyThatFailsOneConditionIsNoProperty(string shape)
    {
        var properties = shape switch
        {
            "single" => new Dictionary<string, EntityType> { ["responsible"] = Links("person", multiple: false) },
            "otherTarget" => new Dictionary<string, EntityType> { ["responsible"] = Links("organizationUnit") },
            "unreviewed" => new Dictionary<string, EntityType> { ["owners"] = Links("person") },
            _ => new Dictionary<string, EntityType> { ["members"] = Links("person") }
        };

        var property = EntityLinkRules.Resolve(EntityLinkRules.Responsible, Configuration("unitA", properties), "unitA");

        Assert.Equal(EntityLinkPropertyStatus.None, property.Status);
        Assert.Null(property.Key);
    }

    /// <summary>Two qualifying properties: the rule never guesses which field the caller means.</summary>
    [Fact]
    public void TestTwoQualifyingPropertiesAreSeveral()
    {
        var configuration = Configuration("serviceA", new Dictionary<string, EntityType>
        {
            ["applications"] = Links("application"), ["data"] = Links("application")
        });

        var property = EntityLinkRules.Resolve(EntityLinkRules.Applications, configuration, "serviceA");

        Assert.Equal(EntityLinkPropertyStatus.Several, property.Status);
        Assert.Null(property.Key);
    }

    [Theory]
    [InlineData("Definition(application)", "application")]
    [InlineData("Definition(person)", "person")]
    [InlineData("String", null)]
    [InlineData("Definition(person", null)]
    [InlineData(null, null)]
    public void TestTheReferencedTypeIsReadFromTheDefinitionType(string? type, string? expected) =>
        Assert.Equal(expected, EntityLinkRules.ReferencedType(type));

    // ---- stored values ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("12", 12)]
    [InlineData(" 12 ", 12)]
    [InlineData("0", null)]
    [InlineData("-3", null)]
    [InlineData("+3", null)]
    [InlineData("1e3", null)]
    [InlineData("Pat Example", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void TestAStoredValueIsAReferenceOnlyAsAPositiveWholeNumber(string? value, int? expected) =>
        Assert.Equal(expected, EntityLinkRules.ReferenceId(value));

    [Fact]
    public void TestTheReferencesAreTheStoredIdsInOrderEachOnce() =>
        Assert.Equal([12, 4, 7], EntityLinkRules.References(["12", "x", "4", "12", null, "7", "0"]));

    // ---- counts ----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(4, 1, false)]
    [InlineData(5, 0, false)]
    [InlineData(5, 1, true)]
    [InlineData(0, 5, false)]
    [InlineData(0, 6, true)]
    [InlineData(3, 3, true)]
    public void TestResponsibleHoldsAtMostFiveInTotal(int holding, int adding, bool exceeds) =>
        Assert.Equal(exceeds, EntityLinkRules.ExceedsTotal(EntityLinkRules.Responsible, holding, adding));

    [Fact]
    public void TestApplicationsHaveNoTotal() =>
        Assert.False(EntityLinkRules.ExceedsTotal(EntityLinkRules.Applications, 500, 20));

    /// <summary>Removing every stored reference of a required property leaves it empty; a value that is not an id stays.</summary>
    [Theory]
    [InlineData(new[] { "4", "7" }, new[] { 4, 7 }, false, true)]
    [InlineData(new[] { "4", "7" }, new[] { 4 }, false, false)]
    [InlineData(new[] { "4", "7" }, new[] { 4, 7 }, true, false)]
    [InlineData(new[] { "4", "legacy" }, new[] { 4 }, false, false)]
    public void TestRemovingTheLastReferenceOfARequiredPropertyLeavesItEmpty(string[] stored, int[] removing,
        bool nullable, bool leavesRequiredEmpty)
    {
        var property = Links("person", nullable: nullable);

        Assert.Equal(leavesRequiredEmpty, EntityLinkRules.LeavesRequiredEmpty(property, stored, removing));
        Assert.Equal(removing.Length == 2 && stored[1] == "7", EntityLinkRules.LeavesNone(stored, removing));
    }

    // ---- namesakes -------------------------------------------------------------------------------------------------

    /// <summary>Accents, case, look-alike Cyrillic and Greek letters and spacing do not tell two names apart.</summary>
    [Theory]
    [InlineData("Ana Example", "ana example")]
    [InlineData("Ána Éxample", "Ana Example")]
    [InlineData("\u0410na Example", "Ana Example")]
    [InlineData("Ana  Example ", "Ana Example")]
    [InlineData("Ana\u200B Example", "Ana Example")]
    [InlineData("Ana\nExample", "Ana Example")]
    public void TestNamesakesShareANameKey(string one, string other) =>
        Assert.Equal(EntityLinkRules.NameKey(one), EntityLinkRules.NameKey(other));

    [Fact]
    public void TestDifferentNamesHaveDifferentKeys() =>
        Assert.NotEqual(EntityLinkRules.NameKey("Ana Example"), EntityLinkRules.NameKey("Ana Exemple"));

    [Fact]
    public void TestTheHomonymKeyOfALineKeepsItsSpacingAsTheDesktopShowsIt()
    {
        Assert.Equal("ana example", EntityLinkRules.HomonymKey("Ána Example"));
        Assert.Equal("", EntityLinkRules.HomonymKey(null));
        Assert.Equal("ana  example", EntityLinkRules.HomonymKey("Ana  Example"));
    }

    [Fact]
    public void TestAPersonIsAHomonymOnlyWhenAnotherPersonSharesTheKey()
    {
        var counts = EntityLinkRules.HomonymCounts([(9, "ana example"), (10, "ana example"), (11, "person example"), (11, "person example")]);

        Assert.True(EntityLinkRules.IsHomonym(counts, "ana example"));
        Assert.False(EntityLinkRules.IsHomonym(counts, "person example"));
        Assert.False(EntityLinkRules.IsHomonym(counts, "other example"));
    }
}
