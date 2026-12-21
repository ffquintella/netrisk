using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using GUIClient.Tests.Tools.RiskIndex;
using GUIClient.Tools.Dashboard;
using JetBrains.Annotations;
using Model.DTO.Statistics;
using Xunit;

namespace GUIClient.Tests.Tools.Dashboard;

/// <summary>
/// T459 (S61 §6.3): the <c>controls.security</c> panel — the frameworks with their controls and mean maturity, and the
/// controls whose open risks sum highest — formatted in the reader's culture, with its words in the three resource files.
/// </summary>
[TestSubject(typeof(SecurityControlsFormatter))]
public class SecurityControlsFormatterTest
{
    private static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-US");
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    private static FrameworkStatistic Framework(string name, int count, int maturity, int desired) =>
        new() { Framework = name, Count = count, TotalMaturity = maturity, TotalDesiredMaturity = desired };

    private static SecurityControlStatistic Control(string name, double risk, string reference = "", string number = "",
        string framework = "Framework A", bool deleted = false) =>
        new() { ControlName = name, TotalRisk = risk, ReferemceName = reference, ControlNumber = number, Framework = framework, Deleted = deleted };

    private static SecurityControlsStatistics Stats(FrameworkStatistic[]? frameworks, params SecurityControlStatistic[] controls) =>
        new() { FameworkStats = frameworks?.ToList(), SecurityControls = controls.ToList() };

    [Fact]
    public void TestAFrameworkShowsItsControlsAndTheMeanMaturityBesideTheMeanDesiredOne()
    {
        var view = SecurityControlsFormatter.View(Stats([Framework("Framework A", 1234, 3702, 4936)]), En);

        var row = Assert.Single(view.Frameworks);
        Assert.Equal("Framework A", row.Framework);
        Assert.Equal("1,234", row.ControlsText);
        Assert.Equal("3.0 / 4.0", row.MaturityText);
    }

    [Fact]
    public void TestTheNumbersFollowTheReadersCulture()
    {
        var view = SecurityControlsFormatter.View(Stats([Framework("Framework A", 1234, 3085, 4936)], Control("Policies", 1234.56)), PtBr);

        Assert.Equal("1.234", view.Frameworks[0].ControlsText);
        Assert.Equal("2,5 / 4,0", view.Frameworks[0].MaturityText);
        Assert.Equal("1.234,6", view.TopControls[0].RiskText);
    }

    [Fact]
    public void TestFrameworksAreOrderedByNameIgnoringCaseAndAnEmptyOneIsLeftOut()
    {
        var view = SecurityControlsFormatter.View(
            Stats([Framework("beta", 2, 4, 6), Framework("Empty", 0, 0, 0), Framework("Alpha", 1, 1, 1), Framework("Negative", -1, 0, 0)]), En);

        Assert.Equal(["Alpha", "beta"], view.Frameworks.Select(f => f.Framework));
    }

    [Fact]
    public void TestTheControlsWithTheMostOpenRiskComeFirstAndTieBreakByName()
    {
        var view = SecurityControlsFormatter.View(
            Stats(null, Control("low", 1), Control("zeta", 5), Control("Alpha", 5), Control("high", 9.26)), En);

        Assert.Equal(["high", "Alpha", "zeta", "low"], view.TopControls.Select(c => c.Control));
        Assert.Equal(["9.3", "5.0", "5.0", "1.0"], view.TopControls.Select(c => c.RiskText));
    }

    [Fact]
    public void TestADeletedControlAndOneWithoutOpenRiskAreNotListed()
    {
        var view = SecurityControlsFormatter.View(
            Stats(null, Control("Deleted", 50, deleted: true), Control("Zero", 0), Control("Negative", -2), Control("Kept", 1)), En);

        Assert.Equal(["Kept"], view.TopControls.Select(c => c.Control));
    }

    [Fact]
    public void TestOnlyTheFirstFiveControlsAreListed()
    {
        var controls = Enumerable.Range(1, 8).Select(i => Control("Control " + i, i)).ToArray();

        var view = SecurityControlsFormatter.View(Stats(null, controls), En);

        Assert.Equal(SecurityControlsFormatter.TopControlsLimit, view.TopControls.Count);
        Assert.Equal(["Control 8", "Control 7", "Control 6", "Control 5", "Control 4"], view.TopControls.Select(c => c.Control));
    }

    [Theory]
    [InlineData("A.5.1", "5.1", "Policies", "A.5.1 Policies")]
    [InlineData("  A.5.1 ", "", "  Policies ", "A.5.1 Policies")]
    [InlineData("", "5.1", "Policies", "5.1 Policies")]
    [InlineData("  ", "5.1", "Policies", "5.1 Policies")]
    [InlineData("", "", "Policies", "Policies")]
    [InlineData("A.5.1", "", "", "A.5.1")]
    [InlineData("", "", "", "")]
    public void TestAControlIsNamedByTheFrameworksReferenceElseItsNumberThenItsName(string reference, string number, string name,
        string expected)
    {
        var view = SecurityControlsFormatter.View(Stats(null, Control(name, 1, reference, number)), En);

        Assert.Equal(expected, view.TopControls[0].Control);
    }

    [Fact]
    public void TestAControlCarriesItsFramework()
    {
        var view = SecurityControlsFormatter.View(Stats(null, Control("Policies", 1, framework: "Framework B")), En);

        Assert.Equal("Framework B", view.TopControls[0].Framework);
    }

    [Fact]
    public void TestMissingListsAreAnEmptyPanel()
    {
        var statistics = new SecurityControlsStatistics { FameworkStats = null, SecurityControls = null! };

        var view = SecurityControlsFormatter.View(statistics, En);

        Assert.Empty(view.Frameworks);
        Assert.Empty(view.TopControls);
        Assert.False(view.HasData);
        Assert.False(view.HasTopControls);
    }

    [Fact]
    public void TestFrameworksWithoutControlsAtRiskStillHaveDataButNoTopList()
    {
        var view = SecurityControlsFormatter.View(Stats([Framework("Framework A", 3, 6, 9)]), En);

        Assert.True(view.HasData);
        Assert.False(view.HasTopControls);
    }

    [Fact]
    public void TestControlsAtRiskWithoutFrameworksStillHaveData()
    {
        var view = SecurityControlsFormatter.View(Stats(null, Control("Policies", 1)), En);

        Assert.True(view.HasData);
        Assert.True(view.HasTopControls);
    }

    [Fact]
    public void TestOnlyDeletedOrRiskFreeControlsAreAnEmptyPanel()
    {
        var view = SecurityControlsFormatter.View(Stats([Framework("Empty", 0, 0, 0)], Control("Deleted", 5, deleted: true), Control("Zero", 0)), En);

        Assert.False(view.HasData);
    }

    [Fact]
    public void TestViewRefusesNullArguments()
    {
        Assert.Throws<ArgumentNullException>(() => SecurityControlsFormatter.View(null!, En));
        Assert.Throws<ArgumentNullException>(() => SecurityControlsFormatter.View(Stats(null), null!));
    }

    [Fact]
    public void TestEveryKeyThePanelReadsIsInTheThreeResourceFiles()
    {
        Assert.Equal(7, SecurityControlsFormatter.AllKeys.Count);
        Assert.Equal(SecurityControlsFormatter.AllKeys.Count, SecurityControlsFormatter.AllKeys.Distinct().Count());
        foreach (var file in RiskIndexTestText.ResourceFiles)
        {
            var texts = RiskIndexTestText.Load(file);
            Assert.All(SecurityControlsFormatter.AllKeys, k => Assert.False(string.IsNullOrWhiteSpace(texts.GetValueOrDefault(k)), $"{file}: {k}"));
        }
    }

    [Fact]
    public void TestThePanelsWordsAreTranslated()
    {
        Assert.Equal("Controles", RiskIndexTestText.Portuguese(SecurityControlsFormatter.ControlsKey));
        Assert.Equal("Controls", RiskIndexTestText.English(SecurityControlsFormatter.ControlsKey));
        Assert.Equal("Controls", RiskIndexTestText.Lookup("Localization.en-US.resx")(SecurityControlsFormatter.ControlsKey));
        Assert.NotEqual(RiskIndexTestText.English(SecurityControlsFormatter.NoneKey), RiskIndexTestText.Portuguese(SecurityControlsFormatter.NoneKey));
    }
}
