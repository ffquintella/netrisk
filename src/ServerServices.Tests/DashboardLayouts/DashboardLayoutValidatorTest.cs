using System;
using System.Linq;
using System.Text;
using System.Text.Json;
using JetBrains.Annotations;
using Model.Layouts;
using ServerServices.DashboardLayouts;
using Xunit;

namespace ServerServices.Tests.DashboardLayouts;

/// <summary>
/// M71, T452 (S61 §7.3, §10) — the server's layout gate: one case per row of the S61 §7.3 table, each refused with its
/// code, plus what is accepted on purpose (an unknown panel type, an empty layout) and that what is stored is the
/// server's re-serialization, never the text received.
/// </summary>
[TestSubject(typeof(DashboardLayoutValidator))]
public class DashboardLayoutValidatorTest
{
    private const string Panel = """{"id":"p1","type":"icr.headline","colSpan":3,"rowSpan":1,"settings":{"node":"org"}}""";

    private static ReadOnlyMemory<byte> Bytes(string json) => Encoding.UTF8.GetBytes(json);

    private static string Layout(string panels = Panel, string extra = "") =>
        $$"""{"schema":1,"revision":null,"panels":[{{panels}}]{{extra}}}""";

    /// <summary>The sample panel with <paramref name="property"/> given the raw JSON <paramref name="json"/>.</summary>
    private static string PanelWith(string property, string json)
    {
        (string Name, string Json)[] fields =
            [("id", "\"p1\""), ("type", "\"icr.headline\""), ("colSpan", "3"), ("rowSpan", "1"), ("settings", "{}")];
        Assert.Contains(fields, f => f.Name == property);

        return "{" + string.Join(",", fields.Select(f => $"\"{f.Name}\":{(f.Name == property ? json : f.Json)}")) + "}";
    }

    private static string Refused(string json) =>
        Assert.Throws<DashboardLayoutRefusedException>(() => DashboardLayoutValidator.Validate(Bytes(json))).Code;

    // --- accepted -------------------------------------------------------------------------------------------------

    [Fact]
    public void TestTheSpecExampleIsAccepted()
    {
        var layout = DashboardLayoutValidator.Validate(Bytes("""
            {
              "schema": 1,
              "revision": 4,
              "panels": [
                { "id": "p1", "type": "icr.headline", "colSpan": 3, "rowSpan": 1, "settings": { "node": "org" } },
                { "id": "p2", "type": "icr.trend",    "colSpan": 6, "rowSpan": 1, "settings": { "node": "org", "windowDays": "90" } }
              ]
            }
            """));

        Assert.Equal(4, layout.Revision);
        Assert.Equal(["p1", "p2"], layout.Panels.Select(p => p.Id));
        Assert.Equal("icr.trend", layout.Panels[1].Type);
        Assert.Equal((6, 1), (layout.Panels[1].ColSpan, layout.Panels[1].RowSpan));
        Assert.Equal("90", layout.Panels[1].Settings["windowDays"]);
    }

    [Fact]
    public void TestAnEmptyLayoutAndAMissingRevisionAreAccepted()
    {
        var layout = DashboardLayoutValidator.Validate(Bytes("""{"schema":1,"panels":[]}"""));

        Assert.Null(layout.Revision);
        Assert.Empty(layout.Panels);
    }

    /// <summary>S61 §7.3: a type the server does not know is kept, so a newer client's panel survives an older one.</summary>
    [Theory]
    [InlineData("future.panel")]
    [InlineData("a.b.c.d")]
    [InlineData("vendor.v1cri")]
    [InlineData("risks.over_time")]
    public void TestAnUnknownButWellFormedTypeIsAccepted(string type)
    {
        var layout = DashboardLayoutValidator.Validate(Bytes(Layout(PanelWith("type", $"\"{type}\""))));

        Assert.Equal(type, Assert.Single(layout.Panels).Type);
    }

    [Fact]
    public void TestMissingOrNullSettingsAreEmpty()
    {
        var missing = DashboardLayoutValidator.Validate(Bytes(Layout("""{"id":"p1","type":"risks.panel","colSpan":6,"rowSpan":2}""")));
        var nulled = DashboardLayoutValidator.Validate(Bytes(Layout(PanelWith("settings", "null"))));

        Assert.Empty(Assert.Single(missing.Panels).Settings);
        Assert.Empty(Assert.Single(nulled.Panels).Settings);
    }

    /// <summary>The API's model binding is case-insensitive; the layout's property names are too, and only those.</summary>
    [Fact]
    public void TestPropertyNamesMatchCaseInsensitively()
    {
        var layout = DashboardLayoutValidator.Validate(Bytes(
            """{"Schema":1,"Revision":2,"Panels":[{"ID":"p1","Type":"risks.panel","ColSpan":6,"ROWSPAN":2,"Settings":{}}]}"""));

        Assert.Equal(2, layout.Revision);
        Assert.Equal("p1", Assert.Single(layout.Panels).Id);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(8)]
    [InlineData(12)]
    public void TestEveryGridWidthIsAccepted(int span) =>
        Assert.Equal(span, DashboardLayoutValidator.Validate(Bytes(Layout(PanelWith("colSpan", $"{span}")))).Panels[0].ColSpan);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void TestEveryRowHeightIsAccepted(int span) =>
        Assert.Equal(span, DashboardLayoutValidator.Validate(Bytes(Layout(PanelWith("rowSpan", $"{span}")))).Panels[0].RowSpan);

    [Fact]
    public void TestTheLimitsThemselvesAreAccepted()
    {
        var panels = string.Join(",", Enumerable.Range(1, DashboardLayoutRules.MaxPanels)
            .Select(i => $$"""{"id":"p{{i}}","type":"icr.headline","colSpan":3,"rowSpan":1}"""));
        var settings = "{" + string.Join(",", Enumerable.Range(1, DashboardLayoutRules.MaxSettings)
            .Select(i => $"\"k{i}\":\"{new string('v', DashboardLayoutRules.MaxSettingValueLength)}\"")) + "}";

        Assert.Equal(DashboardLayoutRules.MaxPanels, DashboardLayoutValidator.Validate(Bytes(Layout(panels))).Panels.Count);
        Assert.Equal(DashboardLayoutRules.MaxSettings,
            DashboardLayoutValidator.Validate(Bytes(Layout(PanelWith("settings", settings)))).Panels[0].Settings.Count);
        Assert.Single(DashboardLayoutValidator.Validate(Bytes(Layout(PanelWith("id", "\"abcdefgh12345678\"")))).Panels);
        Assert.Single(DashboardLayoutValidator.Validate(Bytes(Layout(PanelWith("type",
            $"\"a.{new string('b', DashboardLayoutRules.MaxPanelTypeLength - 2)}\"")))).Panels);
    }

    // --- one row of S61 §7.3 per test -----------------------------------------------------------------------------

    [Fact]
    public void TestABodyOver32KiBIsTooLarge()
    {
        var padded = Layout() + new string(' ', DashboardLayoutRules.MaxBodyBytes);

        Assert.Equal(DashboardLayoutRules.LayoutTooLarge, Refused(padded));
    }

    [Fact]
    public void TestABodyOfExactly32KiBIsNotRefusedForItsSize()
    {
        var json = Layout();
        var exact = json + new string(' ', DashboardLayoutRules.MaxBodyBytes - Encoding.UTF8.GetByteCount(json));

        Assert.Single(DashboardLayoutValidator.Validate(Bytes(exact)).Panels);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{"schema":1,"panels":[}""")]
    [InlineData("""{"schema":1,"panels":[],}""")]
    [InlineData("""{"schema":1,/* comment */"panels":[]}""")]
    [InlineData("[]")]
    [InlineData("null")]
    public void TestABodyThatIsNotAJsonObjectIsInvalid(string json) =>
        Assert.Equal(DashboardLayoutRules.LayoutInvalid, Refused(json));

    [Fact]
    public void TestInvalidUtf8IsInvalid()
    {
        var bytes = Encoding.UTF8.GetBytes("""{"schema":1,"panels":[{"id":"p1","type":"x.y","colSpan":3,"rowSpan":1,"settings":{"node":"__"}}]}""");
        var at = Array.IndexOf(bytes, (byte)'_');
        bytes[at] = 0xC3; // a lead byte with no continuation
        bytes[at + 1] = 0x28;

        Assert.Equal(DashboardLayoutRules.LayoutInvalid,
            Assert.Throws<DashboardLayoutRefusedException>(() => DashboardLayoutValidator.Validate(bytes)).Code);
    }

    [Theory]
    [InlineData("""{"schema":2,"panels":[]}""")]
    [InlineData("""{"schema":0,"panels":[]}""")]
    public void TestASchemaOtherThan1IsUnsupported(string json) =>
        Assert.Equal(DashboardLayoutRules.LayoutSchemaUnsupported, Refused(json));

    [Theory]
    [InlineData("""{"panels":[]}""")]
    [InlineData("""{"schema":"1","panels":[]}""")]
    [InlineData("""{"schema":1.5,"panels":[]}""")]
    [InlineData("""{"schema":null,"panels":[]}""")]
    public void TestAMissingOrNonIntegerSchemaIsInvalid(string json) =>
        Assert.Equal(DashboardLayoutRules.LayoutInvalid, Refused(json));

    [Theory]
    [InlineData("""{"schema":1}""")]
    [InlineData("""{"schema":1,"panels":null}""")]
    [InlineData("""{"schema":1,"panels":{}}""")]
    [InlineData("""{"schema":1,"panels":[1]}""")]
    public void TestPanelsThatAreNotAnArrayOfObjectsAreInvalid(string json) =>
        Assert.Equal(DashboardLayoutRules.LayoutInvalid, Refused(json));

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("\"3\"")]
    [InlineData("1.0")]
    public void TestARevisionThatIsNotAPositiveIntegerIsInvalid(string revision) =>
        Assert.Equal(DashboardLayoutRules.LayoutInvalid, Refused($$"""{"schema":1,"revision":{{revision}},"panels":[]}"""));

    [Fact]
    public void TestMoreThan24PanelsAreTooMany()
    {
        var panels = string.Join(",", Enumerable.Range(1, DashboardLayoutRules.MaxPanels + 1)
            .Select(i => $$"""{"id":"p{{i}}","type":"icr.headline","colSpan":3,"rowSpan":1}"""));

        Assert.Equal(DashboardLayoutRules.LayoutTooManyPanels, Refused(Layout(panels)));
    }

    [Fact]
    public void TestARepeatedPanelIdIsInvalid() =>
        Assert.Equal(DashboardLayoutRules.LayoutInvalid, Refused(Layout(Panel + "," + Panel)));

    [Theory]
    [InlineData("\"\"")]
    [InlineData("\"P1\"")]
    [InlineData("\"p-1\"")]
    [InlineData("\"p 1\"")]
    [InlineData("\"abcdefgh123456789\"")]
    [InlineData("\"p1\\n\"")]
    [InlineData("1")]
    [InlineData("null")]
    public void TestAnIdOutsideTheFormatIsInvalid(string id) =>
        Assert.Equal(DashboardLayoutRules.LayoutInvalid, Refused(Layout(PanelWith("id", id))));

    [Theory]
    [InlineData("\"icr\"")]
    [InlineData("\"ICR.headline\"")]
    [InlineData("\"icr.\"")]
    [InlineData("\".icr\"")]
    [InlineData("\"a.b.c.d.e\"")]
    [InlineData("\"icr.head-line\"")]
    [InlineData("\"icr_x.headline\"")]
    [InlineData("\"icr.headline\\n\"")]
    [InlineData("null")]
    public void TestATypeOutsideTheFormatIsInvalid(string type) =>
        Assert.Equal(DashboardLayoutRules.LayoutInvalid, Refused(Layout(PanelWith("type", type))));

    [Fact]
    public void TestATypeOver64CharactersIsInvalid() =>
        Assert.Equal(DashboardLayoutRules.LayoutInvalid,
            Refused(Layout(PanelWith("type", $"\"a.{new string('b', DashboardLayoutRules.MaxPanelTypeLength - 1)}\""))));

    [Theory]
    [InlineData("0")]
    [InlineData("5")]
    [InlineData("13")]
    [InlineData("6.0")]
    [InlineData("\"6\"")]
    [InlineData("null")]
    public void TestAColSpanOutsideTheGridIsInvalid(string span) =>
        Assert.Equal(DashboardLayoutRules.LayoutInvalid, Refused(Layout(PanelWith("colSpan", span))));

    [Theory]
    [InlineData("0")]
    [InlineData("4")]
    [InlineData("\"1\"")]
    public void TestARowSpanOutsideTheGridIsInvalid(string span) =>
        Assert.Equal(DashboardLayoutRules.LayoutInvalid, Refused(Layout(PanelWith("rowSpan", span))));

    [Theory]
    [InlineData("""{"id":"p1","type":"icr.headline","colSpan":3}""")]
    [InlineData("""{"type":"icr.headline","colSpan":3,"rowSpan":1}""")]
    [InlineData("""{"id":"p1","colSpan":3,"rowSpan":1}""")]
    [InlineData("""{"id":"p1","type":"icr.headline","rowSpan":1}""")]
    public void TestAPanelMissingARequiredPropertyIsInvalid(string panel) =>
        Assert.Equal(DashboardLayoutRules.LayoutInvalid, Refused(Layout(panel)));

    [Fact]
    public void TestMoreThan8SettingsAreInvalid()
    {
        var settings = "{" + string.Join(",", Enumerable.Range(1, DashboardLayoutRules.MaxSettings + 1)
            .Select(i => $"\"k{i}\":\"v\"")) + "}";

        Assert.Equal(DashboardLayoutRules.LayoutInvalid, Refused(Layout(PanelWith("settings", settings))));
    }

    [Theory]
    [InlineData("""{"1node":"org"}""")]
    [InlineData("""{"":"org"}""")]
    [InlineData("""{"no-de":"org"}""")]
    [InlineData("""{"no_de":"org"}""")]
    [InlineData("""{"abcdefghijklmnopqrstuvwxyz1234567":"org"}""")]
    public void TestASettingKeyOutsideTheFormatIsInvalid(string settings) =>
        Assert.Equal(DashboardLayoutRules.LayoutInvalid, Refused(Layout(PanelWith("settings", settings))));

    [Theory]
    [InlineData("""{"node":1}""")]
    [InlineData("""{"node":null}""")]
    [InlineData("""{"node":{"x":"y"}}""")]
    [InlineData("""{"node":["org"]}""")]
    [InlineData("""{"node":"o\u0000rg"}""")]
    [InlineData("""{"node":"line\nbreak"}""")]
    [InlineData("""{"node":"\ud800"}""")]
    [InlineData("""{"node":"org","node":"other"}""")]
    [InlineData("\"org\"")]
    public void TestASettingValueThatIsNotPlainTextIsInvalid(string settings) =>
        Assert.Equal(DashboardLayoutRules.LayoutInvalid, Refused(Layout(PanelWith("settings", settings))));

    [Fact]
    public void TestASettingValueOver128CharactersIsInvalid() =>
        Assert.Equal(DashboardLayoutRules.LayoutInvalid, Refused(Layout(PanelWith("settings",
            $"{{\"node\":\"{new string('v', DashboardLayoutRules.MaxSettingValueLength + 1)}\"}}"))));

    /// <summary>S61 §7.3: an unknown property at any level is refused — at the root, in a panel and as a duplicate.</summary>
    [Theory]
    [InlineData("""{"schema":1,"panels":[],"owner":7}""")]
    [InlineData("""{"schema":1,"panels":[],"userId":7}""")]
    [InlineData("""{"schema":1,"panels":[{"id":"p1","type":"icr.headline","colSpan":3,"rowSpan":1,"x":0}]}""")]
    [InlineData("""{"schema":1,"panels":[{"id":"p1","type":"icr.headline","colSpan":3,"rowSpan":1,"title":"<b>x</b>"}]}""")]
    [InlineData("""{"schema":1,"schema":1,"panels":[]}""")]
    [InlineData("""{"schema":1,"Schema":1,"panels":[]}""")]
    [InlineData("""{"schema":1,"panels":[{"id":"p1","id":"p2","type":"icr.headline","colSpan":3,"rowSpan":1}]}""")]
    public void TestAnUnknownOrRepeatedPropertyIsInvalid(string json) =>
        Assert.Equal(DashboardLayoutRules.LayoutInvalid, Refused(json));

    [Fact]
    public void TestNestingDeeperThanTheFormatIsInvalid()
    {
        var deep = new string('[', 64) + new string(']', 64);

        Assert.Equal(DashboardLayoutRules.LayoutInvalid, Refused($$"""{"schema":1,"panels":{{deep}}}"""));
    }

    /// <summary>A refusal names the rule and the path, never the submitted text (S61 §10: never the content).</summary>
    [Fact]
    public void TestARefusalMessageDoesNotQuoteTheSubmittedValue()
    {
        const string marker = "SubmittedSecretMarker";

        var ex = Assert.Throws<DashboardLayoutRefusedException>(() => DashboardLayoutValidator.Validate(Bytes(
            Layout(PanelWith("settings", $"{{\"{marker}x\":\"{marker}\\u0001\"}}")))));

        Assert.DoesNotContain(marker, ex.Message);
    }

    // --- normalization --------------------------------------------------------------------------------------------

    /// <summary>What is stored is the server's own serialization: canonical names, no whitespace, nothing received verbatim.</summary>
    [Fact]
    public void TestTheStoredJsonIsTheNormalizedLayoutNotTheReceivedText()
    {
        var received = """
            {  "SCHEMA" : 1 , "revision" : 3,
               "panels" : [ { "type":"icr.trend","ID":"p2","rowSpan":1,"colSpan":6,"settings":{"windowDays":"90"} } ] }
            """;

        var stored = DashboardLayoutValidator.ToStoredJson(DashboardLayoutValidator.Validate(Bytes(received)).Panels);

        Assert.Equal("""{"schema":1,"panels":[{"id":"p2","type":"icr.trend","colSpan":6,"rowSpan":1,"settings":{"windowDays":"90"}}]}""",
            stored);
        Assert.DoesNotContain("revision", stored);
    }

    [Fact]
    public void TestAStoredLayoutReadsBackAsTheSamePanels()
    {
        var panels = DashboardLayoutValidator.Validate(Bytes(Layout(Panel + ","
            + """{"id":"p2","type":"vendor.v1cri","colSpan":4,"rowSpan":1,"settings":{"connection":"Supplier A <one> & \"two\" é"}}"""))).Panels;

        var read = DashboardLayoutValidator.FromStoredJson(DashboardLayoutValidator.ToStoredJson(panels));

        Assert.Equal(JsonSerializer.Serialize(panels), JsonSerializer.Serialize(read));
        Assert.Equal("Supplier A <one> & \"two\" é", read[1].Settings["connection"]);
    }

    /// <summary>
    /// The stored text escapes non-ASCII, so it can outgrow a body that was within the limit; reading it back must not
    /// apply the request-size limit, or a layout the server accepted would become unreadable.
    /// </summary>
    [Fact]
    public void TestAStoredLayoutLargerThanTheBodyLimitStillReadsBack()
    {
        var value = new string('é', DashboardLayoutRules.MaxSettingValueLength);
        var settings = "{" + string.Join(",", Enumerable.Range(1, DashboardLayoutRules.MaxSettings)
            .Select(i => $"\"k{i}\":\"{value}\"")) + "}";
        var panels = string.Join(",", Enumerable.Range(1, 6)
            .Select(i => $$"""{"id":"p{{i}}","type":"icr.headline","colSpan":3,"rowSpan":1,"settings":{{settings}}}"""));
        var body = Layout(panels);
        Assert.True(Encoding.UTF8.GetByteCount(body) <= DashboardLayoutRules.MaxBodyBytes);

        var stored = DashboardLayoutValidator.ToStoredJson(DashboardLayoutValidator.Validate(Bytes(body)).Panels);

        Assert.True(Encoding.UTF8.GetByteCount(stored) > DashboardLayoutRules.MaxBodyBytes);
        Assert.Equal(6, DashboardLayoutValidator.FromStoredJson(stored).Count);
    }
}
