using System;
using System.Linq;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Model.Exceptions;
using Model.Topology;
using ServerServices.Interfaces;
using ServerServices.Topology;
using Xunit;

namespace ServerServices.Tests.ServiceTests;

/// <summary>
/// M112, T710 to T712 (S83): the declared locations and subnets — validation, the canonical CIDR, duplicates, the parent
/// rules, deletion, the entity scope — and the graph the map reads from them and from the scoped hosts and findings.
/// </summary>
[TestSubject(typeof(NetworkTopologyService))]
public class NetworkTopologyServiceInMemoryTest : InMemoryServiceTestBase
{
    private readonly INetworkTopologyService _svc;

    public NetworkTopologyServiceInMemoryTest()
    {
        _svc = ActivatorUtilities.CreateInstance<NetworkTopologyService>(ServiceProvider);

        Seed(ctx =>
        {
            ctx.Entities.Add(new Entity { Id = 1, DefinitionName = "application", DefinitionVersion = "1", Status = "active" });
            ctx.Entities.Add(new Entity { Id = 2, DefinitionName = "application", DefinitionVersion = "1", Status = "active" });

            ctx.Hosts.Add(Host(1, "alpha", "10.1.2.3", 1));
            ctx.Hosts.Add(Host(2, "bravo", "10.1.2.4", 1));
            ctx.Hosts.Add(Host(3, "charlie", "192.0.2.9", 2));

            ctx.Vulnerabilities.Add(Finding(1, 1, "4", FindingStatus.Active));
            ctx.Vulnerabilities.Add(Finding(2, 1, "2", FindingStatus.Active));
            ctx.Vulnerabilities.Add(Finding(3, 1, "4", FindingStatus.Mitigated)); // closed: counts for nothing
            ctx.Vulnerabilities.Add(Finding(4, 2, "1", FindingStatus.Verified));
            ctx.Vulnerabilities.Add(Finding(5, 3, "4", FindingStatus.Active));
        });
    }

    private static Host Host(int id, string name, string ip, int entity) => new()
    {
        Id = id, HostName = name, Ip = ip, Status = 1, Source = "manual", RegistrationDate = new DateTime(2026, 1, 1), EntityId = entity
    };

    private static Vulnerability Finding(int id, int host, string severity, FindingStatus lifecycle) => new()
    {
        Id = id, Title = $"Finding {id}", Status = 1, DetectionCount = 1, FirstDetection = new DateTime(2026, 2, 1),
        LastDetection = new DateTime(2026, 2, 2), Severity = severity, LifecycleStatus = lifecycle, HostId = host, EntityId = 1
    };

    private static NetworkSegmentRequest Segment(string name, string cidr, int? entity = 1, int? parent = null, int? location = null) =>
        new() { Name = name, Cidr = cidr, EntityId = entity, ParentId = parent, LocationId = location, Kind = (int)NetworkSegmentKind.Lan };

    // ---- locations -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestALocationIsCreatedTrimmedAndListed()
    {
        var created = await _svc.CreateLocationAsync(new NetworkLocationRequest { Name = "  Main site ", Description = " HQ ", EntityId = 1 });

        Assert.Equal("Main site", created.Name);
        Assert.Equal("HQ", created.Description);
        Assert.Equal(["Main site"], (await _svc.GetLocationsAsync()).Select(l => l.Name));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task TestALocationNeedsAName(string? name) =>
        Assert.Equal("name", (await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.CreateLocationAsync(new NetworkLocationRequest { Name = name, EntityId = 1 }))).ParameterName);

    [Fact]
    public async Task TestANameOverTheLimitIsRefused() =>
        await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.CreateLocationAsync(new NetworkLocationRequest { Name = new string('x', 129), EntityId = 1 }));

    [Fact]
    public async Task TestALocationNeedsAnExistingParent() =>
        Assert.Equal("parentId", (await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.CreateLocationAsync(new NetworkLocationRequest { Name = "x", ParentId = 99, EntityId = 1 }))).ParameterName);

    [Fact]
    public async Task TestALocationCannotMoveInsideItself()
    {
        var a = await _svc.CreateLocationAsync(new NetworkLocationRequest { Name = "A", EntityId = 1 });
        var b = await _svc.CreateLocationAsync(new NetworkLocationRequest { Name = "B", ParentId = a.Id, EntityId = 1 });

        await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.UpdateLocationAsync(a.Id, new NetworkLocationRequest { Name = "A", ParentId = b.Id, EntityId = 1 }));
        await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.UpdateLocationAsync(a.Id, new NetworkLocationRequest { Name = "A", ParentId = a.Id, EntityId = 1 }));
    }

    [Fact]
    public async Task TestUpdatingAnUnknownLocationIsNotFound() =>
        await Assert.ThrowsAsync<DataNotFoundException>(() =>
            _svc.UpdateLocationAsync(99, new NetworkLocationRequest { Name = "x", EntityId = 1 }));

    [Fact]
    public async Task TestALocationWithAnotherInsideItIsNotDeleted()
    {
        var a = await _svc.CreateLocationAsync(new NetworkLocationRequest { Name = "A", EntityId = 1 });
        await _svc.CreateLocationAsync(new NetworkLocationRequest { Name = "B", ParentId = a.Id, EntityId = 1 });

        await Assert.ThrowsAsync<InvalidParameterException>(() => _svc.DeleteLocationAsync(a.Id));
        Assert.Equal(2, (await _svc.GetLocationsAsync()).Count);
    }

    [Fact]
    public async Task TestDeletingALocationKeepsItsSegments()
    {
        var site = await _svc.CreateLocationAsync(new NetworkLocationRequest { Name = "Site", EntityId = 1 });
        var seg = await _svc.CreateSegmentAsync(Segment("LAN", "10.0.0.0/8", location: site.Id));

        await _svc.DeleteLocationAsync(site.Id);

        Assert.Empty(await _svc.GetLocationsAsync());
        Assert.Equal(seg.Id, Assert.Single(await _svc.GetSegmentsAsync()).Id);
    }

    // ---- links (T718) ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestALinkIsStoredOncePerPairWhicheverWayItIsEntered()
    {
        var a = await _svc.CreateSegmentAsync(Segment("A", "10.0.0.0/24"));
        var b = await _svc.CreateSegmentAsync(Segment("B", "10.0.1.0/24"));

        var link = await _svc.CreateLinkAsync(new NetworkLinkRequest { FromSegmentId = b.Id, ToSegmentId = a.Id });
        Assert.Equal((a.Id, b.Id), (link.FromSegmentId, link.ToSegmentId));

        await Assert.ThrowsAsync<DataAlreadyExistsException>(() =>
            _svc.CreateLinkAsync(new NetworkLinkRequest { FromSegmentId = a.Id, ToSegmentId = b.Id }));
        Assert.Single(await _svc.GetLinksAsync());
    }

    [Fact]
    public async Task TestALinkNeedsTwoDifferentKnownSubnets()
    {
        var a = await _svc.CreateSegmentAsync(Segment("A", "10.0.0.0/24"));

        await Assert.ThrowsAsync<InvalidParameterException>(() => _svc.CreateLinkAsync(new NetworkLinkRequest { FromSegmentId = a.Id, ToSegmentId = a.Id }));
        await Assert.ThrowsAsync<InvalidParameterException>(() => _svc.CreateLinkAsync(new NetworkLinkRequest { FromSegmentId = a.Id, ToSegmentId = 999 }));
    }

    [Fact]
    public async Task TestALinkAppearsInTheGraphAsAManualEdgeAndCanBeDeleted()
    {
        var a = await _svc.CreateSegmentAsync(Segment("A", "10.0.0.0/24"));
        var b = await _svc.CreateSegmentAsync(Segment("B", "10.0.1.0/24"));
        var link = await _svc.CreateLinkAsync(new NetworkLinkRequest { FromSegmentId = a.Id, ToSegmentId = b.Id });

        var edge = Assert.Single((await _svc.GetGraphAsync()).Edges, e => e.Kind == "manual");
        Assert.Equal(($"seg:{a.Id}", $"seg:{b.Id}"), (edge.From, edge.To));

        await _svc.DeleteLinkAsync(link.Id);
        Assert.Empty(await _svc.GetLinksAsync());
        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.DeleteLinkAsync(link.Id));
    }

    [Fact]
    public async Task TestDeletingASubnetRemovesItsLinks()
    {
        var a = await _svc.CreateSegmentAsync(Segment("A", "10.0.0.0/24"));
        var b = await _svc.CreateSegmentAsync(Segment("B", "10.0.1.0/24"));
        await _svc.CreateLinkAsync(new NetworkLinkRequest { FromSegmentId = a.Id, ToSegmentId = b.Id });

        await _svc.DeleteSegmentAsync(a.Id);

        Assert.Empty(await _svc.GetLinksAsync());
    }

    // ---- segments --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestACidrIsStoredInCanonicalForm()
    {
        var created = await _svc.CreateSegmentAsync(Segment("One host", " 192.0.2.9 "));

        Assert.Equal("192.0.2.9/32", created.Cidr);
    }

    [Theory]
    [InlineData("10.1.2.3/24")]
    [InlineData("0.0.0.0/0")]
    [InlineData("example.com")]
    [InlineData("")]
    [InlineData(null)]
    public async Task TestACidrThatIsNotANetworkAddressIsRefused(string? cidr) =>
        Assert.Equal("cidr", (await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.CreateSegmentAsync(Segment("x", cidr!)))).ParameterName);

    [Fact]
    public async Task TestAnUnknownKindIsRefused() =>
        Assert.Equal("kind", (await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.CreateSegmentAsync(new NetworkSegmentRequest { Name = "x", Cidr = "10.0.0.0/8", Kind = 42, EntityId = 1 }))).ParameterName);

    [Fact]
    public async Task TestTheSameNetworkIsDeclaredOncePerEntity()
    {
        await _svc.CreateSegmentAsync(Segment("A", "10.0.0.0/8", entity: 1));

        await Assert.ThrowsAsync<DataAlreadyExistsException>(() => _svc.CreateSegmentAsync(Segment("B", "10.0.0.0/8", entity: 1)));
        // Another entity may declare it, and so may the organization (no entity), and twice-over is still refused there.
        await _svc.CreateSegmentAsync(Segment("C", "10.0.0.0/8", entity: 2));
        await _svc.CreateSegmentAsync(Segment("D", "10.0.0.0/8", entity: null));
        await Assert.ThrowsAsync<DataAlreadyExistsException>(() => _svc.CreateSegmentAsync(Segment("E", "10.0.0.0/8", entity: null)));
    }

    [Fact]
    public async Task TestASegmentMayBeSavedAgainWithItsOwnNetwork()
    {
        var a = await _svc.CreateSegmentAsync(Segment("A", "10.0.0.0/8"));

        var again = await _svc.UpdateSegmentAsync(a.Id, Segment("Renamed", "10.0.0.0/8"));

        Assert.Equal("Renamed", again.Name);
    }

    [Fact]
    public async Task TestAParentMustHoldTheSegment()
    {
        var big = await _svc.CreateSegmentAsync(Segment("Big", "10.0.0.0/8"));
        var other = await _svc.CreateSegmentAsync(Segment("Other", "192.0.2.0/24"));

        await _svc.CreateSegmentAsync(Segment("In", "10.1.0.0/16", parent: big.Id));
        Assert.Equal("parentId", (await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.CreateSegmentAsync(Segment("Out", "10.2.0.0/16", parent: other.Id)))).ParameterName);
        await Assert.ThrowsAsync<InvalidParameterException>(() => _svc.CreateSegmentAsync(Segment("Ghost", "10.3.0.0/16", parent: 99)));
    }

    [Fact]
    public async Task TestANetworkChangeMustKeepHoldingTheSegmentsInsideIt()
    {
        var big = await _svc.CreateSegmentAsync(Segment("Big", "10.0.0.0/8"));
        await _svc.CreateSegmentAsync(Segment("In", "10.1.0.0/16", parent: big.Id));

        Assert.Equal("cidr", (await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.UpdateSegmentAsync(big.Id, Segment("Big", "172.16.0.0/12")))).ParameterName);
    }

    [Fact]
    public async Task TestASegmentWithAnotherInsideItIsNotDeletedAndADeletedOneFreesItsHosts()
    {
        var big = await _svc.CreateSegmentAsync(Segment("Big", "10.0.0.0/8"));
        var small = await _svc.CreateSegmentAsync(Segment("Small", "10.1.2.0/24", parent: big.Id));

        await Assert.ThrowsAsync<InvalidParameterException>(() => _svc.DeleteSegmentAsync(big.Id));

        await _svc.DeleteSegmentAsync(small.Id);
        var graph = await _svc.GetGraphAsync();
        Assert.Equal($"seg:{big.Id}", graph.Hosts.Single(h => h.HostId == 1).ContainerKey);
        Assert.Equal(3, graph.Hosts.Count); // no host was deleted
    }

    [Fact]
    public async Task TestAHostCountForACidrIsLooseInputAndCountsOnlyTheCallersHosts()
    {
        ScopeTo(1);

        Assert.Equal(2, await _svc.CountHostsInAsync("10.0.0.0/8"));
        Assert.Equal(0, await _svc.CountHostsInAsync("192.0.2.0/24")); // charlie is entity 2's
        await Assert.ThrowsAsync<InvalidParameterException>(() => _svc.CountHostsInAsync("not a network"));
    }

    // ---- the graph -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestTheGraphColoursAHostByItsWorstOpenFindingAndCountsOnlyOpenOnes()
    {
        var graph = await _svc.GetGraphAsync();

        var alpha = graph.Hosts.Single(h => h.HostId == 1);
        Assert.Equal(4, alpha.Severity);
        Assert.Equal(2, alpha.OpenFindings); // the mitigated one is not counted
        Assert.Equal(1, graph.Hosts.Single(h => h.HostId == 2).Severity);
    }

    [Fact]
    public async Task TestTheGraphNeverShowsAHostOrAFindingOutsideTheCallersScope()
    {
        ScopeTo(1);

        var graph = await _svc.GetGraphAsync();

        Assert.DoesNotContain(graph.Hosts, h => h.HostId == 3);
        Assert.DoesNotContain(graph.Containers, c => c.Key == "auto:192.0.2.0/24");
    }

    [Fact]
    public async Task TestNoScopeGivesAnEmptyMap()
    {
        ScopeToNothing();

        var graph = await _svc.GetGraphAsync();

        Assert.Empty(graph.Hosts);
    }

    [Fact]
    public async Task TestAScopedCallerSeesTheOrganizationsSegmentsButNotAnotherEntitys()
    {
        ScopeToEverything();
        await _svc.CreateSegmentAsync(Segment("Mine", "10.0.0.0/8", entity: 1));
        await _svc.CreateSegmentAsync(Segment("Theirs", "172.16.0.0/12", entity: 2));
        await _svc.CreateSegmentAsync(Segment("Everyone's", "192.0.2.0/24", entity: null));

        ScopeTo(1);

        Assert.Equal(["Everyone's", "Mine"], (await _svc.GetSegmentsAsync()).Select(s => s.Name).Order());
    }
}
