using System;
using System.Linq;
using System.Threading.Tasks;
using Contracts.Importers;
using Model.Topology;
using DAL.Entities;
using JetBrains.Annotations;
using ServerServices.Importers;
using ServerServices.Interfaces;
using ServerServices.Topology;
using Xunit;

namespace ServerServices.Tests.ServiceTests;

/// <summary>M112, T716 (S83): reading a traceroute out of scanner output and keeping it, once per host and tool.</summary>
[TestSubject(typeof(TracerouteParser))]
public class TracerouteRouteHopTest : InMemoryServiceTestBase
{
    private const string Nessus = """
        For your information, here is the traceroute from 10.0.0.1 to 10.0.1.5 :
        10.0.0.1
        10.0.0.254
        10.0.1.5

        Hop Count: 3
        """;

    [Fact]
    public void TestParseKeepsOnlyAddressLinesInOrder() =>
        Assert.Equal(["10.0.0.1", "10.0.0.254", "10.0.1.5"], TracerouteParser.Parse(Nessus));

    [Fact]
    public void TestParseAcceptsNumberedLinesIpv6AndCollapsesRepeats() =>
        Assert.Equal(["192.0.2.1", "2001:db8::1"], TracerouteParser.Parse("1  192.0.2.1  0.4 ms\n2  192.0.2.1\n3. 2001:db8::1"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("A traceroute was performed.")]
    [InlineData("Hop Count: 3\n1\n300.1.1.1")]
    public void TestParseGivesNothingForUnreadableOutput(string? output) => Assert.Empty(TracerouteParser.Parse(output));

    [Fact]
    public void TestParseCapsTheHopCount()
    {
        var text = string.Join('\n', Enumerable.Range(1, 500).Select(i => $"10.1.{i / 250}.{i % 250 + 1}"));
        Assert.Equal(TracerouteParser.MaxHops, TracerouteParser.Parse(text).Count);
    }

    [Theory]
    [InlineData("10287", "Anything", true)]
    [InlineData(null, "Traceroute", true)]
    [InlineData("1", " traceroute ", true)]
    [InlineData("1", "Open port", false)]
    public void TestWhichFindingsAreTraceroutes(string? rule, string title, bool expected) =>
        Assert.Equal(expected, TracerouteParser.IsTracerouteFinding(rule, title));

    private static ImportIngestionRequest Request() => new()
    {
        Importer = "nessus", FileName = "r", UserId = 1, ImportedAt = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc)
    };

    private static ImportResult Scan(string evidence) => new()
    {
        Findings =
        {
            new NormalizedFinding
            {
                Tool = "nessus", RuleId = "10287", Title = "Traceroute Information", Severity = NormalizedSeverity.None,
                Evidence = evidence, Host = new NormalizedHost { Ip = "10.0.1.5" }
            }
        }
    };

    public TracerouteRouteHopTest() =>
        Seed(ctx => ctx.Users.Add(new User
        {
            Value = 1, Name = "analyst", Login = "analyst", Enabled = true, Type = "local", Salt = "s",
            Password = System.Text.Encoding.UTF8.GetBytes("p"), Email = "analyst@example.invalid"
        }));

    [Fact]
    public async Task TestImportingTheSameScanTwiceLeavesOneRoute()
    {
        var ingestion = GetService<IFindingIngestionService>();
        await ingestion.IngestAsync(Scan(Nessus), Request());
        await ingestion.IngestAsync(Scan(Nessus), Request());

        await using var db = OpenContext();
        var hops = db.HostRouteHops.OrderBy(h => h.HopIndex).ToList();
        Assert.Equal(["10.0.0.1", "10.0.0.254", "10.0.1.5"], hops.Select(h => h.HopIp));
        Assert.All(hops, h => Assert.Equal("nessus", h.Source));
    }

    [Fact]
    public async Task TestANewRouteReplacesTheOldOne()
    {
        var ingestion = GetService<IFindingIngestionService>();
        await ingestion.IngestAsync(Scan(Nessus), Request());
        await ingestion.IngestAsync(Scan("10.0.0.1\n10.0.2.1\n10.0.1.5"), Request());

        await using var db = OpenContext();
        Assert.Equal(["10.0.0.1", "10.0.2.1", "10.0.1.5"], db.HostRouteHops.OrderBy(h => h.HopIndex).Select(h => h.HopIp));
    }

    [Fact]
    public async Task TestUnreadableOutputKeepsTheOldRouteAndDoesNotFailTheImport()
    {
        var ingestion = GetService<IFindingIngestionService>();
        await ingestion.IngestAsync(Scan(Nessus), Request());
        await ingestion.IngestAsync(Scan("A traceroute was performed."), Request());

        await using var db = OpenContext();
        Assert.Equal(3, db.HostRouteHops.Count());
    }
}

/// <summary>M112, T717 (S83): the graph's edges come from the stored routes.</summary>
[TestSubject(typeof(TopologyGraphBuilder))]
public class TopologyRouteEdgesTest
{
    private static TopologyHostInput H(int id, string ip, int sev = 0) => new(id, "h" + id, null, ip, null, false, sev, sev);

    private static TopologyRouteInput R(int host, params string[] hops) => new(host, "nessus", hops);

    [Fact]
    public void TestNoRoutesMeansNoEdgesAndTheNoticeFlag()
    {
        var g = TopologyGraphBuilder.Build([H(1, "10.0.1.5")], [], []);
        Assert.False(g.RoutesCollected);
        Assert.Empty(g.Edges);
    }

    [Fact]
    public void TestKnownHostsAreMergedAndUnknownHopsBecomeInferredRouters()
    {
        var g = TopologyGraphBuilder.Build([H(1, "10.0.1.5", 4), H(2, "10.0.0.1")], [], [],
            [R(1, "10.0.0.1", "10.0.0.254", "10.0.1.5")]);

        Assert.True(g.RoutesCollected);
        var router = Assert.Single(g.Hosts, h => h.InferredRouter);
        Assert.Equal("10.0.0.254", router.Ip);
        Assert.True(router.HostId < 0);
        Assert.Equal(0, router.Severity);
        Assert.Equal(2, g.Edges.Count);
        Assert.Contains(g.Edges, e => e.From == "host:2" && e.To == $"host:{router.HostId}");
        Assert.Contains(g.Edges, e => e.From == $"host:{router.HostId}" && e.To == "host:1");
    }

    [Fact]
    public void TestRoutersDoNotCountAsHostsOrRaiseTheBoxSeverity()
    {
        var g = TopologyGraphBuilder.Build([H(1, "10.0.1.5")], [], [], [R(1, "10.0.1.1", "10.0.1.5")]);
        var box = Assert.Single(g.Containers);
        Assert.Equal(1, box.HostCount);
        Assert.Equal(0, box.WorstSeverity);
    }

    [Fact]
    public void TestRepeatedPairsAndSelfLinksAreDropped()
    {
        var g = TopologyGraphBuilder.Build([H(1, "10.0.1.5"), H(2, "10.0.1.6")], [], [],
            [R(1, "10.0.1.1", "10.0.1.5"), R(2, "10.0.1.1", "10.0.1.6"), new TopologyRouteInput(1, "openvas", ["10.0.1.5", "10.0.1.1", "10.0.1.1"])]);
        Assert.Equal(2, g.Edges.Count);
    }

    [Fact]
    public void TestRouterNumberingDoesNotDependOnInputOrder()
    {
        var a = TopologyGraphBuilder.Build([H(1, "10.0.1.5")], [], [], [R(1, "10.9.0.2", "10.9.0.1", "10.0.1.5")]);
        var b = TopologyGraphBuilder.Build([H(1, "10.0.1.5")], [], [], [R(1, "10.9.0.2", "10.9.0.1", "10.0.1.5")]);
        Assert.Equal(a.Hosts.Select(h => (h.HostId, h.Ip)), b.Hosts.Select(h => (h.HostId, h.Ip)));
        Assert.Equal(-1, a.Hosts.Single(h => h.Ip == "10.9.0.1").HostId);
    }
}

[TestSubject(typeof(TopologyGraphBuilder))]
public class TopologyManualLinkTest
{
    [Fact]
    public void TestALinkJoinsTwoBoxesAndOneToAMissingSubnetIsNotDrawn()
    {
        var segments = new[]
        {
            new TopologySegmentInput(1, "A", "10.0.0.0/24", null, DAL.Enums.NetworkSegmentKind.Lan, null),
            new TopologySegmentInput(2, "B", "10.0.1.0/24", null, DAL.Enums.NetworkSegmentKind.Lan, null),
        };
        var g = TopologyGraphBuilder.Build([], segments, [], null, [new TopologyLinkInput(1, 2), new TopologyLinkInput(1, 99)]);

        var edge = Assert.Single(g.Edges);
        Assert.Equal(("seg:1", "seg:2", "manual"), (edge.From, edge.To, edge.Kind));
        Assert.False(g.RoutesCollected);
    }
}
