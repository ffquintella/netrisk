using System;
using System.Linq;
using System.Threading.Tasks;
using JetBrains.Annotations;
using ServerServices.Interfaces;
using ServerServices.Services;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Systemic;

/// <summary>
/// T683 (S82 D2): which types a token creates is declared in the entity configuration (2.11, <c>tokenCreatable</c> on a
/// type, <c>derivedFromParent</c> on the property that mirrors the parent), and the loader refuses a configuration that
/// would let a token create what it must never create, or create a type whose required properties it could not fill.
/// The configurations here are invented; the shipped one is read through <c>EntitiesService</c>.
/// </summary>
[TestSubject(typeof(EntitiesService))]
public class EntityTokenCreationConfigurationTest : InMemoryServiceTestBase
{
    /// <summary>A configuration of a root organization, a person and <c>unitA</c> under the organization.</summary>
    private static string Yaml(string unit) => $$"""
        version: "9.0"
        definitions:
          organization:
            isRoot: True
            allowedChildren:
              - unitA
            properties:
              name:
                type: String
                nullable: False
          person:
            isRoot: True
            properties:
              name:
                type: String
                nullable: False
          unitA:
        {{unit}}
        """;

    // A required name (a token writes it), a required parent mirror (derived), a required flag with a default, and a
    // required person reference (left empty: owner pending). Each is a way the server can fill a required property.
    private const string Unit = """
            isRoot: False
            tokenCreatable: True
            properties:
              name:
                type: String
                maxSize: 250
                nullable: False
                tokenWritable: True
              mainOrganization:
                type: Definition(organization)
                nullable: False
                defaultValue: "Parent"
                derivedFromParent: True
              isActive:
                type: Boolean
                nullable: False
                defaultValue: "True"
              owner:
                type: Definition(person)
                nullable: False
                defaultValue: ""
        """;

    [Fact]
    public void TestAWellFormedTokenCreatableTypeLoads()
    {
        var configuration = EntitiesService.ParseConfiguration(Yaml(Unit));

        Assert.True(configuration.Definitions["unitA"].TokenCreatable);
        Assert.True(configuration.Definitions["unitA"].Properties["mainOrganization"].DerivedFromParent);
        Assert.False(configuration.Definitions["organization"].TokenCreatable);
        Assert.False(configuration.Definitions["unitA"].Properties["name"].DerivedFromParent);
    }

    /// <summary>A person's record, the organization itself and its classification levels are never created by a token.</summary>
    [Theory]
    [InlineData("person")]
    [InlineData("organization")]
    [InlineData("securityClassificationLevel")]
    public void TestTokenCreatableOnAForbiddenTypeIsRefused(string forbidden)
    {
        var yaml = $$"""
            version: "9.0"
            definitions:
              {{forbidden}}:
                isRoot: True
                tokenCreatable: True
                properties:
                  name:
                    type: String
                    nullable: False
            """;

        var refused = Assert.Throws<InvalidOperationException>(() => EntitiesService.ParseConfiguration(yaml));

        Assert.Contains($"'{forbidden}'", refused.Message);
        Assert.Contains("tokenCreatable", refused.Message);
    }

    /// <summary>A required property a token cannot write, not derived, without a default and not a person: never filled.</summary>
    [Fact]
    public void TestATokenCreatableTypeWithARequiredPropertyNoOneFillsIsRefused()
    {
        var yaml = Yaml(Unit + "\n" + """
                  horizon:
                    type: Integer
                    nullable: False
                    defaultValue: ""
            """);

        var refused = Assert.Throws<InvalidOperationException>(() => EntitiesService.ParseConfiguration(yaml));

        Assert.Contains("'unitA'", refused.Message);
        Assert.Contains("'horizon'", refused.Message);
    }

    [Fact]
    public void TestDerivedFromParentOnAPropertyThatIsNotAReferenceIsRefused()
    {
        var yaml = Yaml(Unit.Replace("defaultValue: \"True\"", "defaultValue: \"True\"\n        derivedFromParent: True"));

        var refused = Assert.Throws<InvalidOperationException>(() => EntitiesService.ParseConfiguration(yaml));

        Assert.Contains("'isActive'", refused.Message);
        Assert.Contains("derivedFromParent", refused.Message);
    }

    /// <summary>A root has no parent to derive from, so a type that may be a root cannot require a derived property.</summary>
    [Fact]
    public void TestARequiredDerivedPropertyOnARootTypeIsRefused()
    {
        var yaml = Yaml(Unit.Replace("isRoot: False", "isRoot: True"));

        var refused = Assert.Throws<InvalidOperationException>(() => EntitiesService.ParseConfiguration(yaml));

        Assert.Contains("'mainOrganization'", refused.Message);
    }

    /// <summary>
    /// The shipped configuration (2.12, unchanged here since 2.11): the three types an old client already created, and T683's three. Written out by
    /// hand, so adding a creatable type is a visible change here.
    /// </summary>
    [Fact]
    public async Task TestTheShippedConfigurationDeclaresTheSixTokenCreatableTypes()
    {
        var configuration = await GetService<IEntitiesService>().GetEntitiesConfigurationAsync();

        Assert.Equal("2.12", configuration.Version);
        Assert.Equal(
            ["application", "applicationModule", "itService", "organizationData", "organizationUnit", "subOrganizationUnit"],
            configuration.Definitions.Where(d => d.Value.TokenCreatable).Select(d => d.Key).Order(StringComparer.Ordinal));
        Assert.Equal(
            [("organizationUnit", "mainOrganization"), ("subOrganizationUnit", "parentOrganizationUnit")],
            configuration.Definitions.SelectMany(d => d.Value.Properties.Where(p => p.Value.DerivedFromParent)
                    .Select(p => (d.Key, p.Key)))
                .Order());
    }
}
