using System;
using System.Linq;
using System.Threading.Tasks;
using JetBrains.Annotations;
using ServerServices.Interfaces;
using ServerServices.Services;
using ServerServices.Tests.ServiceTests;
using SharedServices.DataPolicy;
using Xunit;

namespace ServerServices.Tests.Systemic;

/// <summary>
/// T684 (S82 D3): what a token writes is declared per property in the entity configuration (2.12, <c>tokenWritable</c>),
/// within the property's own type and <c>maxSize</c>, and the loader refuses the declaration on a property a token must
/// never write — one test per forbidden class. The configurations here are invented; the shipped one is read through
/// <c>EntitiesService</c>.
/// </summary>
[TestSubject(typeof(EntitiesService))]
public class EntitiesConfigurationTokenWritableTest : InMemoryServiceTestBase
{
    /// <summary>A root organization, a person and <c>unitA</c> under the organization, with <paramref name="properties"/> added to <c>unitA</c>.</summary>
    private static string Yaml(string properties) => $$"""
        version: "9.0"
        definitions:
          organization:
            isRoot: True
            allowedChildren:
              - unitA
            properties:
              name:
                type: String
                maxSize: 250
                nullable: False
                tokenWritable: True
          person:
            isRoot: True
            properties:
              name:
                type: String
                maxSize: 250
                nullable: False
          unitA:
            isRoot: False
            properties:
              name:
                type: String
                maxSize: 250
                nullable: False
                tokenWritable: True
        {{properties}}
        """;

    /// <summary>One <c>unitA</c> property, nullable, declared <c>tokenWritable</c>, with <paramref name="more"/> attributes.</summary>
    private static string Property(string key, string type, int maxSize, string more = "") =>
        $"      {key}:\n        type: {type}\n        maxSize: {maxSize}\n        nullable: True\n        tokenWritable: True\n{more}";

    [Fact]
    public void TestTextAndBooleanPropertiesLoadWithTheirTypeAndLimit()
    {
        var configuration = EntitiesService.ParseConfiguration(
            Yaml(Property("environment", "String", 64) + Property("active", "Boolean", -1)));

        Assert.Equal(
            [
                new TokenWritableProperty("active", "boolean", null),
                new TokenWritableProperty("environment", "text", 64),
                new TokenWritableProperty("name", "text", 250)
            ],
            EntityPropertyPolicy.TokenWritableProperties(configuration.Definitions["unitA"]));
        Assert.True(configuration.Definitions["unitA"].Properties["environment"].TokenWritable);
        Assert.False(configuration.Definitions["person"].Properties["name"].TokenWritable);
    }

    /// <summary>Each class of property a token never writes, isolated: the rest of the declaration would be accepted.</summary>
    [Theory]
    [InlineData("owner", "Definition(person)", -1, "reference to a person")]
    [InlineData("securityClassificationLabel", "String", 64, "classification")]
    [InlineData("criticality", "String", 10, "criticality")]
    [InlineData("internetFacing", "Boolean", -1, "internet exposure")]
    [InlineData("responsible", "String", 64, "responsibility")]
    [InlineData("apiKey", "String", 64, "credential")]
    [InlineData("email", "String", 64, "personal contact")]
    [InlineData("nickname", "String", 64, "declares safe")]
    [InlineData("numberOfEmployees", "Integer", -1, "type 'Integer'")]
    [InlineData("applications", "Definition(application)", 250, "type 'Definition(application)'")]
    [InlineData("description", "String", -1, "maxSize")]
    [InlineData("description", "String", 4001, "maxSize")]
    public void TestTokenWritableOnAForbiddenPropertyIsRefused(string key, string type, int maxSize, string reason)
    {
        var refused = Assert.Throws<InvalidOperationException>(
            () => EntitiesService.ParseConfiguration(Yaml(Property(key, type, maxSize))));

        Assert.Contains($"'{key}' of 'unitA'", refused.Message);
        Assert.Contains("tokenWritable", refused.Message);
        Assert.Contains(reason, refused.Message);
    }

    /// <summary>
    /// T692: the loader reads <c>format: Url</c> and <c>singleLine: True</c> on a text property, and the policy turns them
    /// into the <c>url</c> kind and a one-line text — declared in the configuration, decided nowhere else.
    /// </summary>
    [Fact]
    public void TestAUrlFormatAndASingleLineTextLoad()
    {
        var configuration = EntitiesService.ParseConfiguration(Yaml(
            Property("url", "String", 2000, "        format: Url\n") + Property("version", "String", 64, "        singleLine: True\n")));

        Assert.Equal(
            [
                new TokenWritableProperty("name", "text", 250),
                new TokenWritableProperty("url", "url", 2000, SingleLine: true),
                new TokenWritableProperty("version", "text", 64, SingleLine: true)
            ],
            EntityPropertyPolicy.TokenWritableProperties(configuration.Definitions["unitA"]));
        Assert.Equal("Url", configuration.Definitions["unitA"].Properties["url"].Format);
        Assert.True(configuration.Definitions["unitA"].Properties["version"].SingleLine);
        Assert.Null(configuration.Definitions["unitA"].Properties["name"].Format);
    }

    /// <summary>T692: a format the policy does not know, a format on a flag, or a URL without a limit does not load.</summary>
    [Theory]
    [InlineData("url", "String", 2000, "Email", "format 'Email'")]
    [InlineData("usesAI", "Boolean", -1, "Url", "format 'Url'")]
    [InlineData("url", "String", -1, "Url", "maxSize")]
    [InlineData("url", "String", 4001, "Url", "maxSize")]
    public void TestABadFormatIsRefused(string key, string type, int maxSize, string format, string reason)
    {
        var refused = Assert.Throws<InvalidOperationException>(() => EntitiesService.ParseConfiguration(
            Yaml(Property(key, type, maxSize, $"        format: {format}\n"))));

        Assert.Contains($"'{key}' of 'unitA'", refused.Message);
        Assert.Contains(reason, refused.Message);
    }

    /// <summary>
    /// T702: a person's properties follow the rules above like any type's — the name may be declared, and a contact field
    /// is refused as it is on <c>unitA</c>.
    /// </summary>
    [Fact]
    public void TestAPersonsPropertiesFollowTheSameRules()
    {
        var named = EntitiesService.ParseConfiguration(Person("name"));
        var refused = Assert.Throws<InvalidOperationException>(() => EntitiesService.ParseConfiguration(Person("email")));

        Assert.True(named.Definitions["person"].Properties["name"].TokenWritable);
        Assert.Contains("'email' of 'person'", refused.Message);
        Assert.Contains("personal contact", refused.Message);
    }

    /// <summary>A configuration whose <c>person</c> declares <paramref name="key"/>, a text, <c>tokenWritable</c>.</summary>
    private static string Person(string key) => $$"""
        version: "9.0"
        definitions:
          person:
            isRoot: True
            properties:
              {{key}}:
                type: String
                maxSize: 250
                nullable: False
                tokenWritable: True
        """;

    /// <summary>The server fills a property that mirrors the parent; a token never names it.</summary>
    [Fact]
    public void TestTokenWritableOnADerivedPropertyIsRefused()
    {
        var refused = Assert.Throws<InvalidOperationException>(() => EntitiesService.ParseConfiguration(
            Yaml(Property("mainOrganization", "Definition(organization)", -1, "        derivedFromParent: True\n"))));

        Assert.Contains("'mainOrganization' of 'unitA'", refused.Message);
        Assert.Contains("derivedFromParent", refused.Message);
    }

    /// <summary>
    /// A token create fills a required property only if the configuration lets a token write it: a required name without
    /// <c>tokenWritable</c> makes a <c>tokenCreatable</c> type one a token could never create.
    /// </summary>
    [Fact]
    public void TestATokenCreatableTypeWhoseRequiredNameIsNotTokenWritableIsRefused()
    {
        var yaml = Yaml("").Replace("""
              unitA:
                isRoot: False
                properties:
                  name:
                    type: String
                    maxSize: 250
                    nullable: False
                    tokenWritable: True
            """, """
              unitA:
                isRoot: False
                tokenCreatable: True
                properties:
                  name:
                    type: String
                    maxSize: 250
                    nullable: False
            """);

        var refused = Assert.Throws<InvalidOperationException>(() => EntitiesService.ParseConfiguration(yaml));

        Assert.Contains("'unitA' is tokenCreatable", refused.Message);
        Assert.Contains("'name'", refused.Message);
    }

    /// <summary>
    /// The shipped configuration (2.13): the descriptive four exactly where a token wrote them before, plus the
    /// application's <c>environment</c> and <c>active</c> (T684), its descriptive properties (T692) and a person's name
    /// (T702). Written out by hand, so a new writable property is a visible change.
    /// </summary>
    [Fact]
    public async Task TestTheShippedConfigurationDeclaresWhatATokenWrites()
    {
        var configuration = await GetService<IEntitiesService>().GetEntitiesConfigurationAsync();

        Assert.Equal("2.13", configuration.Version);
        Assert.Equal(
            [
                ("activity", "description"), ("activity", "name"),
                ("application", "active"), ("application", "cloud"), ("application", "description"),
                ("application", "environment"), ("application", "name"), ("application", "origin"),
                ("application", "repository"), ("application", "technology"), ("application", "url"),
                ("application", "usesAI"), ("application", "version"),
                ("applicationModule", "name"), ("applicationModule", "technology"),
                ("businessProcess", "description"), ("businessProcess", "name"), ("businessProcess", "objective"),
                ("itService", "description"), ("itService", "name"),
                ("organization", "name"),
                ("organizationData", "description"), ("organizationData", "name"),
                ("organizationDataGroup", "description"), ("organizationDataGroup", "name"),
                ("organizationUnit", "name"),
                ("person", "name"),
                ("securityClassificationLevel", "description"), ("securityClassificationLevel", "name"),
                ("strategicObjective", "description"), ("strategicObjective", "name"),
                ("subOrganizationUnit", "name"),
                ("subProcess", "description"), ("subProcess", "name"),
                ("team", "name")
            ],
            configuration.Definitions
                .SelectMany(d => d.Value.Properties.Where(p => p.Value.TokenWritable).Select(p => (Type: d.Key, Key: p.Key)))
                .OrderBy(p => p.Type, StringComparer.Ordinal).ThenBy(p => p.Key, StringComparer.Ordinal));
        Assert.Equal(
            [
                new TokenWritableProperty("active", "boolean", null),
                new TokenWritableProperty("cloud", "text", 64, SingleLine: true),
                new TokenWritableProperty("description", "text", 4000),
                new TokenWritableProperty("environment", "text", 64),
                new TokenWritableProperty("name", "text", 250),
                new TokenWritableProperty("origin", "text", 64, SingleLine: true),
                new TokenWritableProperty("repository", "url", 2000, SingleLine: true),
                new TokenWritableProperty("technology", "text", 250),
                new TokenWritableProperty("url", "url", 2000, SingleLine: true),
                new TokenWritableProperty("usesAI", "boolean", null),
                new TokenWritableProperty("version", "text", 64, SingleLine: true)
            ],
            EntityPropertyPolicy.TokenWritableProperties(configuration.Definitions["application"]));
        // Additive (T692): every new property is nullable, so an application saved before reads as it did.
        Assert.All(new[] { "cloud", "description", "origin", "repository", "url", "usesAI", "version" },
            key => Assert.True(configuration.Definitions["application"].Properties[key].Nullable, key));
    }
}
