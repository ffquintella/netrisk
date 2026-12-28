using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Model.Entities;
using ServerServices.Interfaces;
using Xunit;

namespace ServerServices.Tests.ServiceTests;

/// <summary>
/// Entity-configuration version 2.7 (T242, S39 §5.2, §5.3, §10.2): <c>criticality</c> on process, application and the
/// two unit types, <c>internetFacing</c> on application, and the <c>activity</c> type under <c>businessProcess</c>.
/// Reads the real <c>EntitiesConfiguration.yaml</c> through <c>EntitiesService</c>, so the definitions asserted are
/// the ones the API serves and validates against.
/// </summary>
public class EntitiesConfigurationRiskContextTest : InMemoryServiceTestBase
{
    private readonly IEntitiesService _svc;

    public EntitiesConfigurationRiskContextTest()
    {
        _svc = GetService<IEntitiesService>();
    }

    private async Task<EntitiesConfiguration> Config() => await _svc.GetEntitiesConfigurationAsync();

    private static EntitiesPropertyDto Dto(string type, string value) => new() { Type = type, Value = value, Name = type };

    [Fact]
    public async Task TestTheConfigurationParsesAtVersion211()
    {
        var config = await Config();

        // 2.8 (T497) added the person's link properties, 2.9 (T517) the subProcess type, 2.10 (T560) the sub-process's
        // application link, 2.11 (T683) and 2.13 (T702) token-creation and 2.12 (T684) token-write declarations on top of 2.7; the
        // 2.7 definitions asserted here
        // are unchanged. Quoted in the YAML, so no reader takes "2.10" for the number 2.1.
        Assert.Equal("2.13", config.Version);
        Assert.Contains("activity", config.Definitions.Keys);
        Assert.Contains("subProcess", config.Definitions.Keys);
    }

    [Theory]
    [InlineData("businessProcess")]
    [InlineData("subProcess")]
    [InlineData("application")]
    [InlineData("organizationUnit")]
    [InlineData("subOrganizationUnit")]
    public async Task TestCriticalityIsAnOptionalSingleIntegerOn(string definition)
    {
        var criticality = (await Config()).Definitions[definition].Properties[RiskContextProperties.Criticality];

        Assert.Equal("Integer", criticality.Type);
        Assert.Equal("Criticality", criticality.Label);
        Assert.False(criticality.Multiple);
        Assert.True(criticality.Nullable);
    }

    [Fact]
    public async Task TestInternetFacingIsAnOptionalSingleBooleanOnApplicationOnly()
    {
        var config = await Config();

        var internetFacing = config.Definitions["application"].Properties[RiskContextProperties.InternetFacing];
        Assert.Equal("Boolean", internetFacing.Type);
        Assert.False(internetFacing.Multiple);
        Assert.True(internetFacing.Nullable);

        var others = config.Definitions
            .Where(d => d.Key != "application" && d.Value.Properties.ContainsKey(RiskContextProperties.InternetFacing))
            .Select(d => d.Key)
            .ToList();
        Assert.Empty(others);
    }

    [Fact]
    public async Task TestCriticalityIsOnlyOnTheTypesTheSpecificationsName()
    {
        var config = await Config();

        var carriers = config.Definitions
            .Where(d => d.Value.Properties.ContainsKey(RiskContextProperties.Criticality))
            .Select(d => d.Key)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        // The four of S39 §5.2, plus the sub-process of T517.
        Assert.Equal(["application", "businessProcess", "organizationUnit", "subOrganizationUnit", "subProcess"], carriers);
    }

    [Theory]
    [InlineData("organization")]
    [InlineData("organizationUnit")]
    [InlineData("subOrganizationUnit")]
    [InlineData("organizationDataGroup")]
    public async Task TestOrganizationDataCanBeCreatedUnder(string parent)
    {
        var config = await Config();

        Assert.Contains("organizationData", config.Definitions[parent].AllowedChildren ?? []);
    }

    [Theory]
    [InlineData("organization")]
    [InlineData("organizationUnit")]
    [InlineData("subOrganizationUnit")]
    public async Task TestStrategicObjectiveCanBeCreatedUnder(string parent)
    {
        var config = await Config();

        Assert.Contains("strategicObjective", config.Definitions[parent].AllowedChildren ?? []);
        Assert.True(config.Definitions["strategicObjective"].IsRoot);
    }

    [Theory]
    [InlineData("organization", "organizationDataGroup")]
    [InlineData("organization", "itService")]
    [InlineData("organization", "application")]
    [InlineData("organization", "businessProcess")]
    [InlineData("organization", "team")]
    [InlineData("organizationUnit", "itService")]
    [InlineData("subOrganizationUnit", "itService")]
    [InlineData("businessProcess", "subProcess")]
    [InlineData("businessProcess", "activity")]
    [InlineData("subProcess", "activity")]
    public async Task TestTheParentAcceptsTheChild(string parent, string child)
    {
        var config = await Config();

        Assert.Contains(child, config.Definitions[parent].AllowedChildren ?? []);
    }

    [Fact]
    public async Task TestEveryDefinitionExceptTheOrganizationHasAParent()
    {
        var config = await Config();
        var withParent = config.Definitions.Values.SelectMany(d => d.AllowedChildren ?? []).ToHashSet();

        var orphans = config.Definitions.Keys.Where(k => k != "organization" && !withParent.Contains(k)).ToList();

        Assert.Empty(orphans);
    }

    [Fact]
    public async Task TestActivityIsAllowedOnlyUnderABusinessProcessOrASubProcess()
    {
        var config = await Config();

        var parents = config.Definitions
            .Where(d => d.Value.AllowedChildren?.Contains("activity") == true)
            .Select(d => d.Key)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(["businessProcess", "subProcess"], parents);
        Assert.False(config.Definitions["activity"].IsRoot);
        Assert.Empty(config.Definitions["activity"].AllowedChildren ?? []);
    }

    /// <summary>T517: a sub-process is never a root, sits only under a process and holds only activities.</summary>
    [Fact]
    public async Task TestSubProcessIsAllowedOnlyUnderBusinessProcessAndHoldsOnlyActivities()
    {
        var config = await Config();

        var parents = config.Definitions
            .Where(d => d.Value.AllowedChildren?.Contains("subProcess") == true)
            .Select(d => d.Key)
            .ToList();

        Assert.Equal(["businessProcess"], parents);
        Assert.False(config.Definitions["subProcess"].IsRoot);
        Assert.Equal(["activity"], config.Definitions["subProcess"].AllowedChildren ?? []);
        // The process keeps its activities directly: the sub-process is a level that may be used, not one that must.
        Assert.Equal(["subProcess", "activity"], config.Definitions["businessProcess"].AllowedChildren ?? []);
        Assert.Equal("Sitemap", config.Definitions["subProcess"].IconKind);
    }

    [Fact]
    public async Task TestSubProcessCarriesTheActivityPropertiesAnApplicationLinkAndAnOptionalCriticality()
    {
        var properties = (await Config()).Definitions["subProcess"].Properties;

        // T560 added `applications` (2.10), in the place it holds on a business process: after isActive, before criticality.
        Assert.Equal(["name", "description", "isActive", "applications", "criticality"], properties.Keys);
        Assert.Equal(("String", 250, false), (properties["name"].Type, properties["name"].MaxSize, properties["name"].Nullable));
        Assert.Equal(("String", 250, true),
            (properties["description"].Type, properties["description"].MaxSize, properties["description"].Nullable));
        Assert.Equal(("Boolean", false, "True"),
            (properties["isActive"].Type, properties["isActive"].Nullable, properties["isActive"].DefaultValue));
        // Same shape as the criticality of application and organizationUnit.
        var criticality = properties[RiskContextProperties.Criticality];
        var application = (await Config()).Definitions["application"].Properties[RiskContextProperties.Criticality];
        Assert.Equal((application.Type, application.Label, application.Multiple, application.MaxSize, application.Nullable,
            application.DefaultValue), (criticality.Type, criticality.Label, criticality.Multiple, criticality.MaxSize,
            criticality.Nullable, criticality.DefaultValue));
    }

    /// <summary>
    /// T560: a sub-process links applications exactly as its process does — the same multi-valued, optional
    /// <c>Definition(application)</c> under the same key and label — so the Entities screen renders the same field, the agent
    /// tools find it by the same rule, and every sub-process saved under 2.9 (none listed) stays valid.
    /// </summary>
    [Fact]
    public async Task TestSubProcessCarriesTheApplicationLinkOfItsProcess()
    {
        var definitions = (await Config()).Definitions;

        var link = definitions["subProcess"].Properties["applications"];
        var process = definitions["businessProcess"].Properties["applications"];

        Assert.Equal(("Definition(application)", true, true), (link.Type, link.Multiple, link.Nullable));
        Assert.Equal((process.Type, process.Label, process.Multiple, process.MaxSize, process.Nullable, process.DefaultValue),
            (link.Type, link.Label, link.Multiple, link.MaxSize, link.Nullable, link.DefaultValue));
        Assert.False(RiskContextProperties.IsRiskContext("applications")); // entities_manage alone, as on the process
    }

    /// <summary>
    /// The types that link applications (S39 §10.1, M39, T560), each through exactly one multi-valued
    /// <c>Definition(application)</c> — the one field <c>link_entity_applications</c> may write. An activity has none.
    /// </summary>
    [Fact]
    public async Task TestApplicationLinksAreOnTheProcessTheSubProcessAndTheItServiceOnly()
    {
        var carriers = (await Config()).Definitions
            .Select(d => (d.Key, Links: d.Value.Properties.Count(p => p.Value.Multiple && p.Value.Type == "Definition(application)")))
            .Where(d => d.Links > 0)
            .OrderBy(d => d.Key, StringComparer.Ordinal)
            .ToList();

        Assert.Equal([("businessProcess", 1), ("itService", 1), ("subProcess", 1)], carriers);
    }

    [Fact]
    public void TestASubProcessTakesApplicationIdsAndStillSavesWithoutAny()
    {
        _svc.ValidatePropertyList("subProcess",
            [Dto("name", "Month-end close"), Dto("isActive", "true"), Dto("applications", "30"), Dto("applications", "31")]);
        _svc.ValidatePropertyList("subProcess", [Dto("name", "Month-end close"), Dto("isActive", "true")]);

        // A link holds an entity id; a name is refused, as on the process.
        Assert.Throws<Exception>(() => _svc.ValidatePropertyList("subProcess",
            [Dto("name", "Month-end close"), Dto("isActive", "true"), Dto("applications", "Payroll")]));
    }

    [Fact]
    public void TestASubProcessRequiresANameAndTakesAnIntegerCriticality()
    {
        _svc.ValidatePropertyList("subProcess", [Dto("name", "Month-end close"), Dto("isActive", "true")]);
        _svc.ValidatePropertyList("subProcess",
            [Dto("name", "Month-end close"), Dto("isActive", "true"), Dto(RiskContextProperties.Criticality, "4")]);

        Assert.Throws<Exception>(() => _svc.ValidatePropertyList("subProcess", [Dto("isActive", "true")]));
        Assert.Throws<Exception>(() => _svc.ValidatePropertyList("subProcess",
            [Dto("name", "Month-end close"), Dto("isActive", "true"), Dto(RiskContextProperties.Criticality, "high")]));
        Assert.ThrowsAny<Exception>(() => _svc.ValidatePropertyList("subProcess",
            [Dto("name", "Month-end close"), Dto("isActive", "true"), Dto(RiskContextProperties.InternetFacing, "true")]));
    }

    [Fact]
    public async Task TestActivityCarriesNeitherApplicationsNorRiskContext()
    {
        var properties = (await Config()).Definitions["activity"].Properties;

        // S39 §10.2: an activity has no `applications`, so its exposure reads "unavailable — requires M39".
        Assert.False(properties.ContainsKey("applications"));
        Assert.All(RiskContextProperties.Names, name => Assert.False(properties.ContainsKey(name)));
        Assert.False(properties["name"].Nullable);
    }

    [Fact]
    public async Task TestEveryRiskContextPropertyTheConfigurationDefinesIsKnownToTheWritePolicy()
    {
        // EntityWritePolicy keys the permission by property name: a definition whose name differs by a letter would
        // be writable without entity_risk_context.
        var config = await Config();

        foreach (var name in new[] { RiskContextProperties.Criticality, RiskContextProperties.InternetFacing })
        {
            Assert.Contains(config.Definitions, d => d.Value.Properties.ContainsKey(name));
            Assert.True(RiskContextProperties.IsRiskContext(name));
        }
    }

    [Fact]
    public async Task TestAnEntityStoredUnderTheEarlierVersionStillValidates()
    {
        // The new properties are nullable, so an application or process saved under 2.6 (no criticality, no
        // internetFacing) needs nothing re-entered. The stored definition_version is left as it was.
        await Config();

        _svc.ValidatePropertyList("application", [Dto("name", "Portal")]);
        _svc.ValidatePropertyList("organizationUnit", [Dto("name", "Unit"), Dto("mainOrganization", "Parent")]);
    }

    [Fact]
    public void TestTheNewPropertiesValidateByType()
    {
        _svc.ValidatePropertyList("application",
            [Dto("name", "Portal"), Dto(RiskContextProperties.Criticality, "5"), Dto(RiskContextProperties.InternetFacing, "true")]);

        Assert.Throws<Exception>(() => _svc.ValidatePropertyList("application",
            [Dto("name", "Portal"), Dto(RiskContextProperties.Criticality, "high")]));
        Assert.Throws<Exception>(() => _svc.ValidatePropertyList("application",
            [Dto("name", "Portal"), Dto(RiskContextProperties.InternetFacing, "sometimes")]));
    }

    [Fact]
    public void TestAnActivityRequiresANameAndRefusesACriticality()
    {
        _svc.ValidatePropertyList("activity", [Dto("name", "Reconcile payments"), Dto("isActive", "true")]);

        Assert.Throws<Exception>(() => _svc.ValidatePropertyList("activity", [Dto("isActive", "true")]));
        Assert.ThrowsAny<Exception>(() => _svc.ValidatePropertyList("activity",
            [Dto("name", "Reconcile payments"), Dto("isActive", "true"), Dto(RiskContextProperties.Criticality, "3")]));
    }
}
