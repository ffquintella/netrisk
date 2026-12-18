using System;
using System.Collections.Generic;
using System.Linq;
using GUIClient.Models.Dashboard;
using GUIClient.Tools.Dashboard;
using JetBrains.Annotations;
using Model.Layouts;
using Xunit;
using static GUIClient.Tests.Tools.Dashboard.DashboardTestSupport;
using C = GUIClient.Tools.Dashboard.DashboardPanelCatalog;
using ClientRules = GUIClient.Tools.Dashboard.DashboardLayoutRules;

namespace GUIClient.Tests.Tools.Dashboard;

/// <summary>T455 (S61 §7.2, §8.1): the wire contract of <c>/DashboardLayouts</c> and the client's layout, both ways.</summary>
[TestSubject(typeof(DashboardLayoutConversion))]
public class DashboardLayoutConversionTest
{
    private static readonly DateTime At = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void TestAStoredLayoutReadsInItsOrderWithItsSizesSettingsAndSchema()
    {
        var dto = new DashboardLayoutDto("main", 1, 3, At,
        [
            new("b", C.VulnerabilitiesStats, 6, 2, new Dictionary<string, string>()),
            new("a", C.RisksOverTime, 12, 3, new Dictionary<string, string> { ["windowDays"] = "365" })
        ]);

        var layout = DashboardLayoutConversion.FromDto(dto);

        Assert.Equal(["b", "a"], layout.Panels.Select(p => p.Id));
        Assert.Equal(new DashboardPanelSize(12, 3), layout.Panels[1].Size);
        Assert.Equal("365", layout.Panels[1].Setting("windowDays"));
        Assert.Equal(DashboardLayout.CurrentSchema, layout.Schema);
        Assert.Empty(ClientRules.ShapeViolations(layout));
    }

    [Fact]
    public void TestAMissingPanelListIsEmptyAndANullPanelIsSkipped()
    {
        Assert.Empty(DashboardLayoutConversion.FromDto(new DashboardLayoutDto("main", 1, 1, At, null!)).Panels);

        var layout = DashboardLayoutConversion.FromDto(new DashboardLayoutDto("main", 1, 1, At,
            [null!, new DashboardPanelDto("a", C.RisksPanel, 6, 2, new Dictionary<string, string>())]));

        Assert.Equal(["a"], layout.Panels.Select(p => p.Id));
    }

    /// <summary>The conversion never repairs: a broken entry or another schema reaches the rules, which refuse it.</summary>
    [Fact]
    public void TestABrokenEntryOrAnotherSchemaIsReadAsItCameAndTheRulesRefuseIt()
    {
        var broken = DashboardLayoutConversion.FromDto(new DashboardLayoutDto("main", 1, 1, At,
            [new DashboardPanelDto(null!, null!, 6, 2, null!)]));
        Assert.Equal(("", ""), (broken.Panels[0].Id, broken.Panels[0].Type));
        Assert.NotEmpty(ClientRules.ShapeViolations(broken));

        var newer = DashboardLayoutConversion.FromDto(new DashboardLayoutDto("main", 2, 1, At, []));
        Assert.Equal(2, newer.Schema);
        Assert.NotEmpty(ClientRules.ShapeViolations(newer));
    }

    [Fact]
    public void TestASaveCarriesEveryEntryUnknownTypesIncludedInTheFormatThisVersionWrites()
    {
        var layout = Layout(Panel("a", FutureType, 5, 2, ("mode", "dense")), Panel("b", C.RisksOverTime, 6, 2, ("windowDays", "30")));

        var request = DashboardLayoutConversion.ToSaveRequest(layout, 7);

        Assert.Equal((DashboardLayout.CurrentSchema, (int?)7), (request.Schema, request.Revision));
        Assert.Equal(["a", "b"], request.Panels.Select(p => p.Id));
        Assert.Equal((FutureType, 5, 2, "dense"), (request.Panels[0].Type, request.Panels[0].ColSpan, request.Panels[0].RowSpan, request.Panels[0].Settings["mode"]));
        Assert.Equal("30", request.Panels[1].Settings["windowDays"]);
        Assert.Null(DashboardLayoutConversion.ToSaveRequest(layout, null).Revision);
    }

    [Fact]
    public void TestALayoutSurvivesTheRoundTrip()
    {
        var layout = Five();

        var back = DashboardLayoutConversion.FromDto(new DashboardLayoutDto("main", 1, 2, At,
            DashboardLayoutConversion.ToSaveRequest(layout, 1).Panels));

        Assert.Equal(layout, back);
    }

    [Fact]
    public void TestNullArgumentsAreRefused()
    {
        Assert.Throws<ArgumentNullException>(() => DashboardLayoutConversion.FromDto((DashboardLayoutDto)null!));
        Assert.Throws<ArgumentNullException>(() => DashboardLayoutConversion.FromDto((DashboardPanelDto)null!));
        Assert.Throws<ArgumentNullException>(() => DashboardLayoutConversion.ToDto(null!));
        Assert.Throws<ArgumentNullException>(() => DashboardLayoutConversion.ToSaveRequest(null!, 1));
    }
}
