using System.Collections.Generic;
using JetBrains.Annotations;
using Model.Entities;
using SharedServices.DataPolicy;
using Xunit;

namespace SharedServices.Tests.DataPolicy;

/// <summary>
/// T684 (S82 D3): the set of properties a token writes is built from the entity configuration, never from a list in code,
/// and the policy keeps a floor under it at run time: a property the loader would refuse stays out even when a definition
/// built without the loader flags it. Every definition here is invented.
/// </summary>
[TestSubject(typeof(EntityPropertyPolicy))]
public class EntityPropertyPolicyTokenWritableTest
{
    private static EntityType Text(int maxSize, bool writable = true) =>
        new() { Type = "String", MaxSize = maxSize, Nullable = true, TokenWritable = writable };

    private static EntityType Flag(bool writable = true) =>
        new() { Type = "Boolean", MaxSize = -1, Nullable = true, TokenWritable = writable };

    [Fact]
    public void TestTheSetIsTheFlaggedPropertiesWithTheirTypeAndLimitInKeyOrder()
    {
        var definition = new EntityDefinition
        {
            Properties = new Dictionary<string, EntityType>
            {
                ["technology"] = Text(250, writable: false), ["name"] = Text(250), ["environment"] = Text(64),
                ["active"] = Flag()
            }
        };

        Assert.Equal(
            [
                new TokenWritableProperty("active", EntityPropertyPolicy.BooleanKind, null),
                new TokenWritableProperty("environment", EntityPropertyPolicy.TextKind, 64),
                new TokenWritableProperty("name", EntityPropertyPolicy.TextKind, 250)
            ],
            EntityPropertyPolicy.TokenWritableProperties(definition));
        Assert.Equal(("text", "boolean"), (EntityPropertyPolicy.TextKind, EntityPropertyPolicy.BooleanKind));
    }

    /// <summary>
    /// T702: a person's type follows the rules of every other type — a property is writable when flagged and no general rule
    /// refuses it, so a flagged name is and a flagged contact field, on this type as on any, is not.
    /// </summary>
    [Fact]
    public void TestAPersonsTypeFollowsTheSameRulesAsAnyOther()
    {
        var person = new EntityDefinition
        {
            Properties = new Dictionary<string, EntityType>
                { ["name"] = Text(250), ["description"] = Text(250, writable: false), ["email"] = Text(250), ["phoneNumber"] = Text(250) }
        };

        Assert.Equal([new TokenWritableProperty("name", EntityPropertyPolicy.TextKind, 250)],
            EntityPropertyPolicy.TokenWritableProperties(person));
    }

    /// <summary>A refused property stays out of the set even when flagged, so a configuration that skipped the loader writes nothing more.</summary>
    [Fact]
    public void TestARefusedPropertyIsLeftOutEvenWhenFlagged()
    {
        var definition = new EntityDefinition
        {
            Properties = new Dictionary<string, EntityType>
            {
                ["internetFacing"] = Flag(), ["email"] = Text(250), ["description"] = Text(-1),
                ["criticality"] = new() { Type = "Integer", MaxSize = -1, Nullable = true, TokenWritable = true },
                ["responsible"] = new() { Type = "Definition(person)", MaxSize = 250, Nullable = true, TokenWritable = true }
            }
        };

        Assert.Empty(EntityPropertyPolicy.TokenWritableProperties(definition));
        Assert.All(definition.Properties,
            p => Assert.NotNull(EntityPropertyPolicy.TokenWritableRefusal(p.Key, p.Value)));
    }

    [Fact]
    public void TestAnAllowedPropertyHasNoRefusal()
    {
        Assert.Null(EntityPropertyPolicy.TokenWritableRefusal("environment", Text(64)));
        Assert.Null(EntityPropertyPolicy.TokenWritableRefusal("active", Flag()));
    }

    // ---- T692 (S82 D3, N5): URLs and single-line text --------------------------------------------------------------

    private static EntityType Url(int maxSize, string format = EntityPropertyTypes.UrlFormat) =>
        new() { Type = "String", Format = format, MaxSize = maxSize, Nullable = true, TokenWritable = true };

    /// <summary>
    /// A text property declared <c>format: Url</c> is the <c>url</c> kind within its own limit, always one line; a text
    /// property declared <c>singleLine</c> stays <c>text</c> and says it is one line. Neither is a branch per type.
    /// </summary>
    [Fact]
    public void TestAUrlFormatIsTheUrlKindAndSingleLineIsReported()
    {
        var definition = new EntityDefinition
        {
            Properties = new Dictionary<string, EntityType>
            {
                ["url"] = Url(2000),
                ["version"] = new() { Type = "String", MaxSize = 64, Nullable = true, TokenWritable = true, SingleLine = true },
                ["description"] = Text(4000), ["usesAI"] = Flag()
            }
        };

        Assert.Equal(
            [
                new TokenWritableProperty("description", EntityPropertyPolicy.TextKind, 4000),
                new TokenWritableProperty("url", EntityPropertyPolicy.UrlKind, 2000, SingleLine: true),
                new TokenWritableProperty("usesAI", EntityPropertyPolicy.BooleanKind, null),
                new TokenWritableProperty("version", EntityPropertyPolicy.TextKind, 64, SingleLine: true)
            ],
            EntityPropertyPolicy.TokenWritableProperties(definition));
        Assert.Equal(("url", "Url"), (EntityPropertyPolicy.UrlKind, EntityPropertyTypes.UrlFormat));
    }

    /// <summary>
    /// The new application names (T692) clear every name rule of the screen — none reads like a credential, personal contact
    /// data or a person-only property — and are reviewed as safe to return, so a token reads back what it writes.
    /// </summary>
    [Theory]
    [InlineData("url")]
    [InlineData("repository")]
    [InlineData("version")]
    [InlineData("origin")]
    [InlineData("cloud")]
    [InlineData("usesAI")]
    [InlineData("description")]
    public void TestTheDescriptiveApplicationNamesPassTheScreen(string key)
    {
        Assert.False(CredentialNames.IsCredentialLike(key));
        Assert.False(EntityPropertyPolicy.IsPersonalContactName(key));
        Assert.Contains(key, EntityPropertyPolicy.SafeEntityProperties);
        Assert.Null(EntityPropertyPolicy.Screen(key, null));
        Assert.Null(EntityPropertyPolicy.TokenWritableRefusal(key,
            key == "usesAI" ? Flag() : key is "url" or "repository" ? Url(2000) : Text(64)));
    }

    /// <summary>A format the policy does not know, or one on a flag, is not a kind a token writes.</summary>
    [Theory]
    [InlineData("String", "Email")]
    [InlineData("String", "url")]
    [InlineData("Boolean", "Url")]
    public void TestAnUnknownFormatOrAFormatOnAFlagIsRefused(string type, string format)
    {
        var property = new EntityType { Type = type, Format = format, MaxSize = 64, Nullable = true, TokenWritable = true };

        Assert.Contains($"format '{format}'", EntityPropertyPolicy.TokenWritableRefusal("origin", property));
        Assert.Empty(EntityPropertyPolicy.TokenWritableProperties(
            new EntityDefinition { Properties = new Dictionary<string, EntityType> { ["origin"] = property } }));
    }

    /// <summary>A URL keeps the text limit rule: a maxSize from 1 to 4000.</summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(4001)]
    public void TestAUrlWithoutALimitIsRefused(int maxSize)
    {
        Assert.Contains("maxSize", EntityPropertyPolicy.TokenWritableRefusal("url", Url(maxSize)));
    }
}
