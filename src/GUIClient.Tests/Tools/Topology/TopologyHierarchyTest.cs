using System.Collections.Generic;
using System.Linq;
using GUIClient.Tools.Severity;
using GUIClient.Tools.Topology;
using Model.Topology;
using Xunit;

namespace GUIClient.Tests.Tools.Topology;

public class TopologyHierarchyTest
{
    private static TopologyContainer Auto(string cidr) => new() { Key = $"auto:{cidr}", Name = cidr, Cidr = cidr, Automatic = true };

    private static TopologyGraph Graph(params string[] cidrs) => new() { Containers = cidrs.Select(Auto).ToList() };

    private static string? ParentOf(TopologyGraph g, string cidr) => g.Containers.Single(c => c.Key == $"auto:{cidr}").ParentKey;

    [Fact]
    public void Ipv4GroupsNestInTheirSixteenAndEight()
    {
        var g = TopologyHierarchy.Group(Graph("10.1.1.0/24", "10.1.2.0/24", "10.2.1.0/24", "192.168.5.0/24"));

        Assert.Equal("auto:10.1.0.0/16", ParentOf(g, "10.1.1.0/24"));
        Assert.Equal("auto:10.1.0.0/16", ParentOf(g, "10.1.2.0/24"));
        Assert.Equal("auto:10.0.0.0/8", ParentOf(g, "10.1.0.0/16"));
        // 10.2.1.0/24 is alone in its /16, so no /16 box is added for it; it sits directly in the /8.
        Assert.Equal("auto:10.0.0.0/8", ParentOf(g, "10.2.1.0/24"));
        // 192.168.5.0/24 is alone in its /8: no box wraps it.
        Assert.Null(ParentOf(g, "192.168.5.0/24"));
        Assert.DoesNotContain(g.Containers, c => c.Key == "auto:192.0.0.0/8");
    }

    [Fact]
    public void Ipv6GroupsNestInTheirFortyEightAndThirtyTwo()
    {
        var g = TopologyHierarchy.Group(Graph("2001:db8:1:1::/64", "2001:db8:1:2::/64", "2001:db8:2:1::/64"));

        Assert.Equal("auto:2001:db8:1::/48", ParentOf(g, "2001:db8:1:1::/64"));
        Assert.Equal("auto:2001:db8::/32", ParentOf(g, "2001:db8:1::/48"));
        Assert.Equal("auto:2001:db8::/32", ParentOf(g, "2001:db8:2:1::/64"));
    }

    [Fact]
    public void AGroupRollsUpTheWorstSeverityAndTheHostCountOfWhatItHolds()
    {
        var a = Auto("10.1.1.0/24"); a.HostCount = 2; a.WorstSeverity = 3;
        var b = Auto("10.1.2.0/24"); b.HostCount = 5; b.WorstSeverity = 4;
        var g = TopologyHierarchy.Group(new TopologyGraph { Containers = [a, b] });

        var parent = g.Containers.Single(c => c.Key == "auto:10.1.0.0/16");
        Assert.Equal(7, parent.HostCount);
        Assert.Equal(4, parent.WorstSeverity);
    }

    [Fact]
    public void TheInputGraphIsNotChanged()
    {
        var input = Graph("10.1.1.0/24", "10.1.2.0/24");
        TopologyHierarchy.Group(input);

        Assert.Equal(2, input.Containers.Count);
        Assert.All(input.Containers, c => Assert.Null(c.ParentKey));
    }

    [Fact]
    public void DeclaredSubnetsKeepTheirOwnParents()
    {
        var declared = new TopologyContainer { Key = "seg:1", Name = "Office", Cidr = "10.1.0.0/20" };
        var g = TopologyHierarchy.Group(new TopologyGraph { Containers = [declared, Auto("10.1.1.0/24"), Auto("10.1.2.0/24")] });

        Assert.Null(g.Containers.Single(c => c.Key == "seg:1").ParentKey);
    }

    [Fact]
    public void CollapsingAGroupHidesTheBoxesAndHostsInsideIt()
    {
        var graph = Graph("10.1.1.0/24", "10.1.2.0/24", "10.9.1.0/24");
        graph.Hosts = [new TopologyHostNode { HostId = 1, ContainerKey = "auto:10.1.1.0/24", Severity = 4 }];

        var visible = TopologyPresentation.Visible(graph, new SeverityFilterState(), new HashSet<string> { "auto:10.1.0.0/16" });

        Assert.Contains(visible.Containers, c => c.Key == "auto:10.1.0.0/16");
        Assert.DoesNotContain(visible.Containers, c => c.Key == "auto:10.1.1.0/24");
        Assert.Empty(visible.Hosts);
    }

    [Fact]
    public void ATitleNamesTheNetworkOnceWhenNameAndNetworkAreTheSame()
    {
        Assert.Equal("10.1.1.0/24", TopologyLayout.TitleOf(Auto("10.1.1.0/24")));
        Assert.Equal("Office 10.1.0.0/20",
            TopologyLayout.TitleOf(new TopologyContainer { Name = "Office", Cidr = "10.1.0.0/20" }));
        Assert.Equal("Office", TopologyLayout.TitleOf(new TopologyContainer { Name = "Office" }));
    }

    [Fact]
    public void EveryBoxIsWideEnoughForItsWholeTitle()
    {
        var g = TopologyHierarchy.Group(Graph("2001:db8:1:1::/64", "2001:db8:1:2::/64"));
        var layout = TopologyLayout.Layout(g);

        Assert.All(layout.Containers, c =>
            Assert.True(c.Rect.Width >= TopologyLayout.TitleOf(c.Container).Length * TopologyLayout.TitleCharWidth,
                $"{c.Container.Key} is {c.Rect.Width} wide"));
    }

    [Fact]
    public void ManyNestedBoxesWrapIntoRowsInsteadOfOneLongColumn()
    {
        var cidrs = Enumerable.Range(1, 30).Select(i => $"10.1.{i}.0/24").ToArray();
        var layout = TopologyLayout.Layout(TopologyHierarchy.Group(Graph(cidrs)));

        var parent = layout.Containers.Single(c => c.Container.Key == "auto:10.1.0.0/16");
        var kids = layout.Containers.Where(c => c.Container.ParentKey == "auto:10.1.0.0/16").ToList();
        Assert.True(kids.Select(k => k.Rect.Y).Distinct().Count() > 1, "children should span several rows");
        Assert.True(kids.Select(k => k.Rect.X).Distinct().Count() > 1, "children should span several columns");
        Assert.All(kids, k =>
        {
            Assert.True(k.Rect.X >= parent.Rect.X && k.Rect.Right <= parent.Rect.Right);
            Assert.True(k.Rect.Y >= parent.Rect.Y && k.Rect.Bottom <= parent.Rect.Bottom);
        });
    }
}
