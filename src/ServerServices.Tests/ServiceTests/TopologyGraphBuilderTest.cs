using System.Collections.Generic;
using System.Linq;
using DAL.Enums;
using JetBrains.Annotations;
using Model.Topology;
using ServerServices.Topology;
using Xunit;

namespace ServerServices.Tests.ServiceTests;

/// <summary>M112, T711 and T717 (S83): where each host is drawn, the automatic groups, the worst-severity roll-up, and determinism.</summary>
[TestSubject(typeof(TopologyGraphBuilder))]
public class TopologyGraphBuilderTest
{
    private static TopologyHostInput Host(int id, string? ip, int severity = 0, string? name = null, int findings = 0) =>
        new(id, name ?? $"h{id}", null, ip, null, false, severity, findings);

    private static TopologySegmentInput Seg(int id, string cidr, int? parent = null, int? location = null,
        NetworkSegmentKind kind = NetworkSegmentKind.Lan) => new(id, $"S{id}", cidr, location, kind, parent);

    private static TopologyGraph Build(IReadOnlyCollection<TopologyHostInput> hosts, params TopologySegmentInput[] segments) =>
        TopologyGraphBuilder.Build(hosts, segments, []);

    [Fact]
    public void A_host_sits_in_the_most_specific_declared_segment()
    {
        var graph = Build([Host(1, "10.1.2.3"), Host(2, "10.9.9.9")], Seg(1, "10.0.0.0/8"), Seg(2, "10.1.2.0/24", parent: 1));

        Assert.Equal("seg:2", graph.Hosts.Single(h => h.HostId == 1).ContainerKey);
        Assert.Equal("seg:1", graph.Hosts.Single(h => h.HostId == 2).ContainerKey);
    }

    [Fact]
    public void With_nothing_declared_hosts_fall_into_automatic_groups_by_address()
    {
        var graph = Build([Host(1, "192.0.2.10"), Host(2, "192.0.2.200"), Host(3, "198.51.100.4"), Host(4, "2001:db8:1:2::5")]);

        Assert.Equal(["auto:192.0.2.0/24", "auto:198.51.100.0/24", "auto:2001:db8:1:2::/64"],
            graph.Containers.Select(c => c.Key).OrderBy(k => k, System.StringComparer.Ordinal));
        Assert.All(graph.Containers, c => Assert.True(c.Automatic));
        Assert.Equal(2, graph.Containers.Single(c => c.Key == "auto:192.0.2.0/24").HostCount);
    }

    [Fact]
    public void A_host_with_no_readable_address_goes_to_the_one_unplaced_box()
    {
        var graph = Build([Host(1, null), Host(2, "not an address"), Host(3, "")]);

        var box = Assert.Single(graph.Containers);
        Assert.Equal(TopologyGraphBuilder.UnplacedKey, box.Key);
        Assert.Equal(3, box.HostCount);
    }

    [Fact]
    public void A_declared_segment_with_no_host_is_still_drawn()
    {
        var graph = Build([], Seg(1, "10.0.0.0/8"));

        var box = Assert.Single(graph.Containers);
        Assert.Equal(0, box.HostCount);
        Assert.False(box.Automatic);
    }

    [Fact]
    public void The_worst_severity_rolls_up_through_the_nesting_and_not_sideways()
    {
        var graph = Build([Host(1, "10.1.2.3", severity: 4), Host(2, "10.2.0.1", severity: 2), Host(3, "172.16.0.1", severity: 1)],
            Seg(1, "10.0.0.0/8"), Seg(2, "10.1.2.0/24", parent: 1), Seg(3, "10.2.0.0/16", parent: 1), Seg(4, "172.16.0.0/12"));

        int Worst(string key) => graph.Containers.Single(c => c.Key == key).WorstSeverity;

        Assert.Equal(4, Worst("seg:1"));
        Assert.Equal(4, Worst("seg:2"));
        Assert.Equal(2, Worst("seg:3"));
        Assert.Equal(1, Worst("seg:4"));
    }

    [Fact]
    public void A_parent_that_does_not_exist_is_ignored_rather_than_followed()
    {
        var graph = Build([Host(1, "10.1.2.3", severity: 3)], Seg(2, "10.1.2.0/24", parent: 99));

        Assert.Null(graph.Containers.Single().ParentKey);
    }

    [Fact]
    public void A_cycle_in_the_parent_links_does_not_hang_the_build()
    {
        var graph = Build([Host(1, "10.1.2.3", severity: 3)], Seg(1, "10.1.2.0/24", parent: 2), Seg(2, "10.1.0.0/16", parent: 1));

        Assert.Equal(2, graph.Containers.Count);
    }

    [Theory]
    [InlineData(-3, 0)]
    [InlineData(9, 4)]
    public void A_severity_outside_the_scale_is_clamped(int given, int expected) =>
        Assert.Equal(expected, Build([Host(1, "10.0.0.1", given)]).Hosts.Single().Severity);

    [Fact]
    public void A_host_is_named_by_name_then_fqdn_then_address()
    {
        var graph = Build([
            new TopologyHostInput(1, "alpha", "alpha.example.test", "10.0.0.1", null, false, 0, 0),
            new TopologyHostInput(2, " ", "bravo.example.test", "10.0.0.2", null, false, 0, 0),
            new TopologyHostInput(3, null, null, "10.0.0.3", null, false, 0, 0)]);

        Assert.Equal(["alpha", "bravo.example.test", "10.0.0.3"], graph.Hosts.Select(h => h.Name));
    }

    [Fact]
    public void The_same_input_in_another_order_gives_the_same_graph()
    {
        var hosts = new[] { Host(1, "10.1.2.3", 3), Host(2, "192.0.2.4"), Host(3, null, 1) };
        var segments = new[] { Seg(1, "10.0.0.0/8"), Seg(2, "10.1.2.0/24", parent: 1) };

        var a = Build(hosts, segments);
        var b = Build(hosts.Reverse().ToArray(), segments.Reverse().ToArray());

        Assert.Equal(a.Containers.Select(c => (c.Key, c.HostCount, c.WorstSeverity)), b.Containers.Select(c => (c.Key, c.HostCount, c.WorstSeverity)));
        Assert.Equal(a.Hosts.Select(h => (h.HostId, h.ContainerKey)), b.Hosts.Select(h => (h.HostId, h.ContainerKey)));
    }

    [Fact]
    public void Locations_come_back_sorted_by_name_and_routes_are_not_claimed_when_none_were_given()
    {
        var graph = TopologyGraphBuilder.Build([], [],
            [new NetworkLocationDto { Id = 2, Name = "b site" }, new NetworkLocationDto { Id = 1, Name = "A site" }]);

        Assert.Equal(["A site", "b site"], graph.Locations.Select(l => l.Name));
        Assert.False(graph.RoutesCollected);
    }
}
