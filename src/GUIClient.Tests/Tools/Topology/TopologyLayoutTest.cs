using System.Linq;
using GUIClient.Tools.Severity;
using GUIClient.Tools.Topology;
using Model.Topology;
using Xunit;

namespace GUIClient.Tests.Tools.Topology;

public class TopologyLayoutTest
{
    private static TopologyContainer Box(string key, string name, string? parent = null, int? location = null, bool auto = false, int worst = 0) =>
        new() { Key = key, Name = name, ParentKey = parent, LocationId = location, Automatic = auto, WorstSeverity = worst };

    private static TopologyHostNode Host(int id, string container, int severity = 0, int findings = 0) =>
        new() { HostId = id, Name = "h" + id, ContainerKey = container, Severity = severity, OpenFindings = findings };

    private static TopologyGraph Sample() => new()
    {
        Locations = [new NetworkLocationDto { Id = 1, Name = "Site A" }],
        Containers =
        [
            Box("seg:1", "Office", location: 1),
            Box("seg:2", "Servers", parent: "seg:1", location: 1),
            Box("auto:10.9.9.0/24", "10.9.9.0/24", auto: true),
        ],
        Hosts = [Host(1, "seg:1"), Host(2, "seg:2", 4, 9), Host(3, "seg:2", 1, 1), Host(4, "auto:10.9.9.0/24", 2, 3)],
    };

    [Fact]
    public void SameGraphGivesSameLayout()
    {
        var a = TopologyLayout.Layout(Sample());
        var b = TopologyLayout.Layout(Sample());
        Assert.Equal(a.Containers.Select(c => c.Rect), b.Containers.Select(c => c.Rect));
        Assert.Equal(a.Hosts.Select(h => h.Center), b.Hosts.Select(h => h.Center));
    }

    [Fact]
    public void InputOrderDoesNotMatter()
    {
        var g = Sample();
        var r = Sample();
        r.Containers.Reverse();
        r.Hosts.Reverse();
        var a = TopologyLayout.Layout(g);
        var b = TopologyLayout.Layout(r);
        Assert.Equal(a.Containers.OrderBy(c => c.Container.Key).Select(c => c.Rect), b.Containers.OrderBy(c => c.Container.Key).Select(c => c.Rect));
        Assert.Equal(a.Hosts.OrderBy(h => h.Host.HostId).Select(h => h.Center), b.Hosts.OrderBy(h => h.Host.HostId).Select(h => h.Center));
    }

    [Fact]
    public void EveryHostLandsInsideItsBox()
    {
        var result = TopologyLayout.Layout(Sample());
        foreach (var h in result.Hosts)
        {
            var box = result.Containers.Single(c => c.Container.Key == h.Host.ContainerKey);
            Assert.True(box.Rect.Contains(h.Center.X, h.Center.Y), $"host {h.Host.HostId} outside {box.Container.Key}");
        }
    }

    [Fact]
    public void ChildBoxSitsInsideItsParent()
    {
        var result = TopologyLayout.Layout(Sample());
        var parent = result.Containers.Single(c => c.Container.Key == "seg:1");
        var child = result.Containers.Single(c => c.Container.Key == "seg:2");
        Assert.True(child.Rect.X >= parent.Rect.X && child.Rect.Right <= parent.Rect.Right);
        Assert.True(child.Rect.Y >= parent.Rect.Y && child.Rect.Bottom <= parent.Rect.Bottom);
        Assert.Equal(1, child.Depth);
    }

    [Fact]
    public void TopLevelBoxesDoNotOverlap()
    {
        var result = TopologyLayout.Layout(Sample());
        var roots = result.Containers.Where(c => c.Depth == 0).ToList();
        for (var i = 0; i < roots.Count; i++)
            for (var j = i + 1; j < roots.Count; j++)
            {
                var a = roots[i].Rect; var b = roots[j].Rect;
                var apart = a.Right <= b.X || b.Right <= a.X || a.Bottom <= b.Y || b.Bottom <= a.Y;
                Assert.True(apart);
            }
    }

    [Fact]
    public void LocationFrameEnclosesItsBoxes()
    {
        var result = TopologyLayout.Layout(Sample());
        var frame = Assert.Single(result.Locations).Rect;
        var office = result.Containers.Single(c => c.Container.Key == "seg:1").Rect;
        Assert.True(office.X >= frame.X && office.Right <= frame.Right && office.Y >= frame.Y && office.Bottom <= frame.Bottom);
    }

    [Fact]
    public void RadiusGrowsWithFindingsAndIsCapped()
    {
        Assert.Equal(TopologyLayout.MinRadius, TopologyLayout.RadiusFor(0));
        Assert.True(TopologyLayout.RadiusFor(4) > TopologyLayout.RadiusFor(1));
        Assert.Equal(TopologyLayout.MaxRadius, TopologyLayout.RadiusFor(100000));
        Assert.Equal(TopologyLayout.MinRadius, TopologyLayout.RadiusFor(-5));
    }

    [Fact]
    public void EdgesJoinHostCentresAndDropUnknownEnds()
    {
        var g = Sample();
        g.Edges.Add(new TopologyEdge { From = "host:2", To = "host:4" });
        g.Edges.Add(new TopologyEdge { From = "host:2", To = "host:999" });
        var result = TopologyLayout.Layout(g);
        var edge = Assert.Single(result.Edges);
        Assert.Equal(result.Hosts.Single(h => h.Host.HostId == 2).Center, edge.From);
        Assert.Equal(result.Hosts.Single(h => h.Host.HostId == 4).Center, edge.To);
    }

    [Fact]
    public void ParentCycleTerminates()
    {
        var g = new TopologyGraph { Containers = [Box("a", "A", parent: "b"), Box("b", "B", parent: "a")], Hosts = [Host(1, "a")] };
        var result = TopologyLayout.Layout(g);
        Assert.NotNull(result);
    }

    [Fact]
    public void EmptyGraphHasPositiveCanvas()
    {
        var result = TopologyLayout.Layout(new TopologyGraph());
        Assert.Empty(result.Containers);
        Assert.True(result.Width > 0 && result.Height > 0);
    }

    [Fact]
    public void ManyHostsWrapIntoColumns()
    {
        var g = new TopologyGraph { Containers = [Box("seg:1", "Big")], Hosts = Enumerable.Range(1, 100).Select(i => Host(i, "seg:1")).ToList() };
        var result = TopologyLayout.Layout(g);
        var box = result.Containers.Single().Rect;
        Assert.True(box.Width <= 2 * TopologyLayout.Pad + TopologyLayout.MaxColumns * TopologyLayout.HostCell + 1);
        Assert.Equal(100, result.Hosts.Count);
    }
}

public class TopologyAppearanceTest
{
    [Theory]
    [InlineData(0, "s0")]
    [InlineData(3, "s3")]
    [InlineData(9, "s4")]
    public void HostClassFollowsSeverity(int sev, string cls) =>
        Assert.Equal(cls, TopologyAppearance.HostClass(new TopologyHostNode { Severity = sev }));

    [Fact]
    public void ContainerClassFollowsWorstSeverity() =>
        Assert.Equal("s4", TopologyAppearance.ContainerClass(new TopologyContainer { WorstSeverity = 4 }));

    [Fact]
    public void LegendCoversEveryLevelOnce()
    {
        Assert.Equal(5, TopologyAppearance.Legend.Count);
        Assert.Equal(new[] { "s0", "s1", "s2", "s3", "s4" }, TopologyAppearance.Legend.Select(l => l.StyleClass));
    }

    [Fact]
    public void FilterHidesHostsBelowTheMinimum()
    {
        var f = new SeverityFilterState { Minimum = 3 };
        Assert.False(TopologyAppearance.Visible(new TopologyHostNode { Severity = 2 }, f));
        Assert.True(TopologyAppearance.Visible(new TopologyHostNode { Severity = 3 }, f));
    }
}

public class TopologyRouterAppearanceTest
{
    [Fact]
    public void AnInferredRouterIsGreyNotRiskColouredAndAlwaysShown()
    {
        var router = new TopologyHostNode { InferredRouter = true, Severity = 4 };
        Assert.Equal("router", TopologyAppearance.HostClass(router));
        Assert.True(TopologyAppearance.Visible(router, new SeverityFilterState { Minimum = 4 }));
    }
}

public class TopologyHitTestTest
{
    private static TopologyLayoutResult Layout()
    {
        var g = new TopologyGraph
        {
            Containers = [new TopologyContainer { Key = "seg:1", Name = "A" }, new TopologyContainer { Key = "seg:2", Name = "B", ParentKey = "seg:1" }],
            Hosts = [new TopologyHostNode { HostId = 1, ContainerKey = "seg:1" }, new TopologyHostNode { HostId = 2, ContainerKey = "seg:2" }],
        };
        return TopologyLayout.Layout(g);
    }

    [Fact]
    public void AClickOnADiscFindsItsHost()
    {
        var l = Layout();
        var h = l.Hosts[0];
        Assert.Equal(h.Host.HostId, TopologyHitTest.HostAt(l, h.Center.X + 1, h.Center.Y)!.Host.HostId);
        Assert.Null(TopologyHitTest.HostAt(l, -50, -50));
    }

    [Fact]
    public void AClickOnATitleFindsTheInnermostBox()
    {
        var l = Layout();
        var inner = l.Containers.Single(c => c.Container.Key == "seg:2");
        Assert.Equal("seg:2", TopologyHitTest.TitleAt(l, inner.Rect.X + 5, inner.Rect.Y + 5)!.Container.Key);
        Assert.Null(TopologyHitTest.TitleAt(l, inner.Rect.X + 5, inner.Rect.Bottom - 1));
    }
}

public class TopologyPresentationTest
{
    private static TopologyGraph G() => new()
    {
        Containers =
        [
            new TopologyContainer { Key = "seg:1", Name = "A" },
            new TopologyContainer { Key = "seg:2", Name = "B", ParentKey = "seg:1" },
            new TopologyContainer { Key = "seg:3", Name = "C" },
        ],
        Hosts =
        [
            new TopologyHostNode { HostId = 1, ContainerKey = "seg:1", Severity = 1, OpenFindings = 1 },
            new TopologyHostNode { HostId = 2, ContainerKey = "seg:2", Severity = 4, OpenFindings = 5 },
            new TopologyHostNode { HostId = 3, ContainerKey = "seg:3", Severity = 3, OpenFindings = 2 },
            new TopologyHostNode { HostId = -1, ContainerKey = "seg:3", InferredRouter = true },
        ],
    };

    [Fact]
    public void TheFilterDropsHostsBelowTheMinimumButKeepsRouters()
    {
        var v = TopologyPresentation.Visible(G(), new SeverityFilterState { Minimum = 3 }, new System.Collections.Generic.HashSet<string>());
        Assert.Equal(new[] { -1, 2, 3 }, v.Hosts.Select(h => h.HostId).OrderBy(i => i));
    }

    [Fact]
    public void CollapsingABoxHidesItsHostsAndThoseOfNestedBoxes()
    {
        var v = TopologyPresentation.Visible(G(), new SeverityFilterState(), new System.Collections.Generic.HashSet<string> { "seg:1" });
        Assert.Equal(new[] { -1, 3 }, v.Hosts.Select(h => h.HostId).OrderBy(i => i));
    }

    [Fact]
    public void TheInputGraphIsNotChanged()
    {
        var g = G();
        TopologyPresentation.Visible(g, new SeverityFilterState { Minimum = 4 }, new System.Collections.Generic.HashSet<string> { "seg:3" });
        Assert.Equal(4, g.Hosts.Count);
    }

    [Fact]
    public void ASummaryCountsNestedHostsAndIgnoresRouters()
    {
        Assert.Equal(new TopologyBoxSummary(2, 6, 4), TopologyPresentation.Summarize(G(), "seg:1"));
        Assert.Equal(new TopologyBoxSummary(1, 2, 3), TopologyPresentation.Summarize(G(), "seg:3"));
        Assert.Equal(new TopologyBoxSummary(0, 0, 0), TopologyPresentation.Summarize(G(), "nope"));
    }
}
