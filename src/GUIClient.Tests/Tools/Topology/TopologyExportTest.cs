using System.Linq;
using GUIClient.Tools.Topology;
using Model.Topology;
using Xunit;

namespace GUIClient.Tests.Tools.Topology;

public class TopologyExportTest
{
    private static TopologyGraph Graph() => new()
    {
        Locations = [new NetworkLocationDto { Id = 1, Name = "Site A" }],
        Containers = [new TopologyContainer { Key = "seg:1", Name = "Office", Cidr = "10.0.0.0/24", LocationId = 1 }],
        Hosts =
        [
            new TopologyHostNode { HostId = 1, Name = "=cmd|x", Ip = "10.0.0.5", ContainerKey = "seg:1", Severity = 4, OpenFindings = 2, InternetFacing = true },
            new TopologyHostNode { HostId = -1, Name = "10.0.0.1", Ip = "10.0.0.1", ContainerKey = "seg:1", InferredRouter = true },
        ],
    };

    [Fact]
    public void CsvHasHeaderOneRowPerRealHostAndNoRouters()
    {
        var lines = TopologyExport.ToCsv(Graph()).TrimEnd().Split("\r\n");
        Assert.Equal(string.Join(',', TopologyExport.CsvColumns), lines[0]);
        Assert.Equal(2, lines.Length);
        Assert.Contains("\"Office\",\"10.0.0.0/24\",\"Site A\",4,2,1", lines[1]);
    }

    [Theory]
    [InlineData("=1+1", "\"'=1+1\"")]
    [InlineData("@x", "\"'@x\"")]
    [InlineData("a\"b", "\"a\"\"b\"")]
    [InlineData(null, "\"\"")]
    public void CellDefusesFormulasAndQuotes(string? input, string expected) => Assert.Equal(expected, TopologyExport.Cell(input));

    [Fact]
    public void SvgDrawsEveryHostWithTheCallersColoursAndEscapesNames()
    {
        var g = Graph();
        g.Hosts[0].Name = "<b>&";
        var svg = TopologyExport.ToSvg(TopologyLayout.Layout(g), c => c == "s4" ? "#ff0000" : "#101010");
        Assert.StartsWith("<svg", svg);
        Assert.Contains("fill=\"#ff0000\"", svg);
        Assert.Contains("&lt;b&gt;&amp;", svg);
        Assert.DoesNotContain("<b>", svg);
        // the internet-facing host has a ring and a disc, the router a disc
        Assert.Equal(3, svg.Split("<circle").Length - 1);
    }

    [Theory]
    [InlineData("s0", "NrCriticalityUnset")]
    [InlineData("s1", "NrCriticality2")]
    [InlineData("s4", "NrCriticality5")]
    [InlineData("router", "NrCriticalityUnset")]
    public void BrushKeysMatchThePills(string cls, string key) => Assert.Equal(key, TopologyAppearance.BrushKey(cls));
}
