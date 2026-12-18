using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using GUIClient.Tests.Tools.RiskIndex;
using Xunit;

namespace GUIClient.Tests.Views;

/// <summary>
/// T448 (S40 §5.2.4, S61 §5.1, §5.3): the reference-indicator strip is read in the shadow pilot, so the page must not hide it
/// with the index's empty state; and it is never shown as part of the index — no band pill, no chart, no dismissable alert.
/// Source scans, because this project does not load Avalonia.
/// </summary>
public class RiskReferenceIndicatorsStripTest
{
    private static string ViewsDirectory() => Path.Combine(RiskIndexTestText.ClientDirectory(), "Views", "RiskOverview");

    [Fact]
    public void TestTheStripIsOnThePageOnceAndNotBehindTheIndexEmptyState()
    {
        var page = XDocument.Load(Path.Combine(ViewsDirectory(), "RiskOverviewView.axaml"));
        var placed = page.Descendants().Where(e => e.Name.LocalName == "RiskReferenceIndicatorsStrip").ToList();

        Assert.Single(placed);
        Assert.Equal("{Binding References}", placed[0].Attribute("DataContext")?.Value);
        foreach (var element in placed[0].AncestorsAndSelf())
        {
            Assert.NotEqual("Expander", element.Name.LocalName);
            Assert.DoesNotContain("HasEmptyState", element.Attribute("IsVisible")?.Value ?? "", StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TestTheStripShowsNoBandNoChartAndAnAlertThatCannotBeClosed()
    {
        var text = File.ReadAllText(Path.Combine(ViewsDirectory(), "RiskReferenceIndicatorsStrip.axaml"));

        Assert.DoesNotContain("riskBand", text, StringComparison.Ordinal);
        Assert.DoesNotContain("CartesianChart", text, StringComparison.Ordinal);
        // The alert is text and glyph (never colour only), and the strip's one command is "try again".
        Assert.Matches(@"IsVisible=""\{Binding ShowsUnofficialAlert\}""[\s\S]*?Kind=""AlertOutline""[\s\S]*?StrUnofficial", text);
        Assert.Equal(["BtRetryClicked"],
            Regex.Matches(text, @"Command=""\{Binding (?<name>\w+)").Select(m => m.Groups["name"].Value).ToArray());
    }

    [Fact]
    public void TestThePageLoadsTheStripInTheShadowStateAndForEveryNode()
    {
        var source = File.ReadAllText(Path.Combine(RiskIndexTestText.ClientDirectory(), "ViewModels", "RiskOverview",
            "RiskOverviewViewModel.cs"));
        var emptyState = Regex.Match(source, @"private void ShowEmptyState\(RiskOverviewEmptyState state\)\s*\{(?<body>[\s\S]*?)\n    \}");

        Assert.True(emptyState.Success, "ShowEmptyState not found");
        Assert.Contains("References.LoadAsync(", emptyState.Groups["body"].Value, StringComparison.Ordinal);
        Assert.Contains("References.LoadAsync(overview.Node.Key", source, StringComparison.Ordinal);
        Assert.Contains("References.ShowMyScope()", source, StringComparison.Ordinal);
    }
}
