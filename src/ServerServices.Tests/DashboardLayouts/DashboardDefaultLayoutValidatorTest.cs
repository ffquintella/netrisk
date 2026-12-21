using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using JetBrains.Annotations;
using Model.Layouts;
using ServerServices.DashboardLayouts;
using Xunit;

namespace ServerServices.Tests.DashboardLayouts;

/// <summary>
/// M71, T460 (S61 §6.5, §10) — the organisation default's own gate on top of S61 §7.3: a node other than <c>org</c> is
/// refused with <c>default_layout_node_not_allowed</c>, under any spelling of the key, and a stored row naming a unit is
/// read back without it.
/// </summary>
[TestSubject(typeof(DashboardLayoutValidator))]
public class DashboardDefaultLayoutValidatorTest
{
    private static ReadOnlyMemory<byte> Bytes(string json) => Encoding.UTF8.GetBytes(json);

    private static string Layout(string settings) =>
        """{"schema":1,"revision":null,"panels":[{"id":"p1","type":"icr.headline","colSpan":3,"rowSpan":1,"settings":"""
        + settings + "}]}";

    private static string Refused(string json) =>
        Assert.Throws<DashboardLayoutRefusedException>(() => DashboardLayoutValidator.ValidateDefault(Bytes(json))).Code;

    [Theory]
    [InlineData("""{"node":"org"}""")]
    [InlineData("""{"node":"org","windowDays":"90"}""")]
    [InlineData("""{"windowDays":"90"}""")]
    [InlineData("{}")]
    [InlineData("null")]
    public void TestTheOrganisationOrNoNodeIsAccepted(string settings)
    {
        var layout = DashboardLayoutValidator.ValidateDefault(Bytes(Layout(settings)));

        Assert.Equal("icr.headline", Assert.Single(layout.Panels).Type);
    }

    /// <summary>
    /// A unit (<c>e:12</c>), a unit with filters, a filter-only key, the scope root, an empty value and a spacing variant
    /// of <c>org</c>: none is the organisation, so each is refused. <c>Node</c> and <c>NODE</c> are the same key to the rule.
    /// </summary>
    [Theory]
    [InlineData("""{"node":"e:12"}""")]
    [InlineData("""{"node":"e:12;c:server"}""")]
    [InlineData("""{"node":"c:server"}""")]
    [InlineData("""{"node":"scope"}""")]
    [InlineData("""{"node":""}""")]
    [InlineData("""{"node":" org"}""")]
    [InlineData("""{"node":"ORG"}""")]
    [InlineData("""{"Node":"e:12"}""")]
    [InlineData("""{"NODE":"e:12"}""")]
    public void TestANodeOtherThanTheOrganisationIsRefused(string settings)
    {
        Assert.Equal(DashboardLayoutRules.DefaultLayoutNodeNotAllowed, Refused(Layout(settings)));
    }

    [Fact]
    public void TestTheRefusalNamesThePanelButNeverTheUnit()
    {
        var ex = Assert.Throws<DashboardLayoutRefusedException>(() => DashboardLayoutValidator.ValidateDefault(Bytes(
            """{"schema":1,"panels":[{"id":"p1","type":"risks.panel","colSpan":6,"rowSpan":2},""" +
            """{"id":"p2","type":"icr.trend","colSpan":6,"rowSpan":1,"settings":{"node":"e:4711"}}]}""")));

        Assert.Equal(DashboardLayoutRules.DefaultLayoutNodeNotAllowed, ex.Code);
        Assert.Contains("panels[1]", ex.Message);
        Assert.DoesNotContain("4711", ex.Message);
    }

    /// <summary>The shape rules come first: a layout S61 §7.3 refuses is refused for that, whatever its node.</summary>
    [Fact]
    public void TestAShapeRefusalWinsOverTheNodeRule()
    {
        Assert.Equal(DashboardLayoutRules.LayoutSchemaUnsupported,
            Refused("""{"schema":2,"panels":[{"id":"p1","type":"icr.headline","colSpan":3,"rowSpan":1,"settings":{"node":"e:1"}}]}"""));
        Assert.Equal(DashboardLayoutRules.LayoutInvalid,
            Refused("""{"schema":1,"panels":[{"id":"p1","type":"icr.headline","colSpan":5,"rowSpan":1,"settings":{"node":"e:1"}}]}"""));
        Assert.Equal(DashboardLayoutRules.LayoutTooLarge,
            Refused(Layout("""{"node":"org"}""") + new string(' ', DashboardLayoutRules.MaxBodyBytes)));
    }

    /// <summary>The per-user gate is unchanged: a user's own layout may name the unit they chose.</summary>
    [Fact]
    public void TestAUsersOwnLayoutMayStillNameAUnit()
    {
        var layout = DashboardLayoutValidator.Validate(Bytes(Layout("""{"node":"e:12"}""")));

        Assert.Equal("e:12", Assert.Single(layout.Panels).Settings["node"]);
    }

    [Fact]
    public void TestWithoutUnitsDropsOnlyTheUnitNamingNodes()
    {
        IReadOnlyList<DashboardPanelDto> panels =
        [
            new("p1", "icr.headline", 3, 1, new Dictionary<string, string> { ["node"] = "org" }),
            new("p2", "icr.trend", 6, 1, new Dictionary<string, string> { ["node"] = "e:12", ["windowDays"] = "90" }),
            new("p3", "risks.panel", 6, 2, new Dictionary<string, string>()),
            new("p4", "icr.categories", 6, 1, new Dictionary<string, string> { ["Node"] = "e:13" })
        ];

        var result = DashboardLayoutValidator.WithoutUnits(panels, out var redacted);

        Assert.Equal(2, redacted);
        Assert.Equal("org", result[0].Settings["node"]);
        Assert.Equal(["windowDays"], result[1].Settings.Keys);
        Assert.Equal("90", result[1].Settings["windowDays"]);
        Assert.Empty(result[2].Settings);
        Assert.Empty(result[3].Settings);
        Assert.Equal(panels.Select(p => (p.Id, p.Type, p.ColSpan, p.RowSpan)),
            result.Select(p => (p.Id, p.Type, p.ColSpan, p.RowSpan)));
        Assert.DoesNotContain(result, p => p.Settings.Values.Any(v => v.StartsWith("e:", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("org", false)]
    [InlineData("e:1", true)]
    [InlineData("scope", true)]
    public void TestNamesAUnitIsTheSharedRule(string? node, bool names)
    {
        var settings = node is null
            ? new Dictionary<string, string> { ["windowDays"] = "30" }
            : new Dictionary<string, string> { ["node"] = node };

        Assert.Equal(names, DashboardLayoutRules.NamesAUnit(settings));
        Assert.False(DashboardLayoutRules.NamesAUnit(null));
    }
}
