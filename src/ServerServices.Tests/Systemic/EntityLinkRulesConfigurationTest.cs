using System;
using System.Linq;
using System.Threading.Tasks;
using JetBrains.Annotations;
using ServerServices.Interfaces;
using ServerServices.Tests.ServiceTests;
using SharedServices.DataPolicy;
using Xunit;

namespace ServerServices.Tests.Systemic;

/// <summary>
/// T685 (S82 D4): over the shipped entity configuration (2.12), which types the shared link rules give a responsible and
/// an application link — the same answer for the agent tools and the systemic API, read from the configuration, never from
/// a list of types in code. A person's record is in neither list as a holder.
/// </summary>
[TestSubject(typeof(EntityLinkRules))]
public class EntityLinkRulesConfigurationTest : InMemoryServiceTestBase
{
    private static readonly string[] Responsible =
        ["application", "organizationData", "organizationDataGroup", "organizationUnit", "subOrganizationUnit"];

    private static readonly string[] Applications = ["businessProcess", "itService", "subProcess"];

    [Fact]
    public async Task TestTheShippedConfigurationGivesTheseTypesAResponsible()
    {
        var configuration = await GetService<IEntitiesService>().GetEntitiesConfigurationAsync();

        var found = configuration.Definitions.Keys
            .Select(type => (type, property: EntityLinkRules.Resolve(EntityLinkRules.Responsible, configuration, type)))
            .Where(r => r.property.Status == EntityLinkPropertyStatus.Found)
            .ToList();

        Assert.Equal(Responsible, found.Select(r => r.type).Order(StringComparer.Ordinal).ToList());
        Assert.All(found, r => Assert.Equal("responsible", r.property.Key));
    }

    [Fact]
    public async Task TestTheShippedConfigurationGivesTheseTypesOneApplicationLink()
    {
        var configuration = await GetService<IEntitiesService>().GetEntitiesConfigurationAsync();

        var found = configuration.Definitions.Keys
            .Select(type => (type, property: EntityLinkRules.Resolve(EntityLinkRules.Applications, configuration, type)))
            .Where(r => r.property.Status == EntityLinkPropertyStatus.Found)
            .ToList();

        Assert.Equal(Applications, found.Select(r => r.type).Order(StringComparer.Ordinal).ToList());
        Assert.All(found, r => Assert.Equal("applications", r.property.Key));
        Assert.DoesNotContain(configuration.Definitions.Keys, type =>
            EntityLinkRules.Resolve(EntityLinkRules.Applications, configuration, type).Status == EntityLinkPropertyStatus.Several);
    }

    /// <summary>The person holding <c>leader</c> and <c>members</c> (a team) is never a responsible: only the key <c>responsible</c>.</summary>
    [Fact]
    public async Task TestATeamsLeaderAndMembersAreNotResponsible()
    {
        var configuration = await GetService<IEntitiesService>().GetEntitiesConfigurationAsync();

        Assert.Equal(EntityLinkPropertyStatus.None,
            EntityLinkRules.Resolve(EntityLinkRules.Responsible, configuration, "team").Status);
        Assert.Equal(EntityLinkPropertyStatus.None,
            EntityLinkRules.Resolve(EntityLinkRules.Responsible, configuration, "person").Status);
    }
}
