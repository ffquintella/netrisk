using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Contracts.Connectors;
using JetBrains.Annotations;
using NSubstitute;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using ServerServices.Integrations.Connectors;
using Xunit;

namespace ServerServices.Tests.Track4.Connectors;

/// <summary>
/// T28, host half (connector spec S2 §2.5, O2.4): the host bounds a connector's string table — 500 keys per culture, a
/// 100-character key, a 1000-character text, 8 cultures, 256 KiB in UTF-8, <c>en-US</c> mandatory — and drops a table that
/// breaks any bound whole, with a logged reason, so messages fall back to their keys. Resolution is culture, its neutral
/// language, <c>en-US</c>, the detail, then the key; positional placeholders cannot throw or grow on a malformed template.
/// </summary>
[TestSubject(typeof(ConnectorStrings))]
public class ConnectorStringsTest
{
    private static Dictionary<string, string> Texts(int count, int textLength = 4, char fill = 'x', string prefix = "K") =>
        Enumerable.Range(0, count).ToDictionary(i => $"{prefix}{i}", _ => new string(fill, textLength));

    private static ConnectorStringTable Table(params (string Culture, Dictionary<string, string> Texts)[] cultures) => new()
    {
        ByCulture = cultures.ToDictionary(c => c.Culture, c => (IReadOnlyDictionary<string, string>)c.Texts, StringComparer.Ordinal)
    };

    private static ConnectorStringTable EnUs(Dictionary<string, string> texts) => Table(("en-US", texts));

    private static void Accepted(ConnectorStringTable table) => Assert.Null(ConnectorStrings.Bound(table).Problem);

    private static string Dropped(ConnectorStringTable? table)
    {
        var catalog = ConnectorStrings.Bound(table);
        Assert.Empty(catalog.ByCulture);
        return Assert.IsType<string>(catalog.Problem);
    }

    // --- each bound, at the limit and one past it --------------------------------------------------------------------------

    [Fact]
    public void TestAtMostEightCultures()
    {
        var cultures = new[] { "en-US", "pt-BR", "pt", "es-ES", "es", "fr-FR", "de-DE", "it-IT", "ja-JP" };
        Accepted(Table(cultures.Take(8).Select(c => (c, Texts(1))).ToArray()));
        Assert.Contains("8 cultures", Dropped(Table(cultures.Select(c => (c, Texts(1))).ToArray())));
    }

    [Fact]
    public void TestAtMostFiveHundredKeysPerCulture()
    {
        Accepted(EnUs(Texts(ConnectorStrings.MaxKeysPerCulture)));
        Assert.Contains("500 keys", Dropped(EnUs(Texts(ConnectorStrings.MaxKeysPerCulture + 1))));
    }

    [Fact]
    public void TestAKeyOfAtMostOneHundredCharacters()
    {
        Accepted(EnUs(new() { [new string('k', 100)] = "text" }));
        Assert.Contains("key", Dropped(EnUs(new() { [new string('k', 101)] = "text" })));
    }

    [Fact]
    public void TestATextOfAtMostOneThousandCharacters()
    {
        Accepted(EnUs(new() { ["K"] = new string('t', 1000) }));
        Assert.Contains("1000 characters", Dropped(EnUs(new() { ["K"] = new string('t', 1001) })));
    }

    /// <summary>300 texts of 1000 ASCII characters break only the total; 140 of 1000 'é' do too, counted in UTF-8 bytes.</summary>
    [Fact]
    public void TestAtMost256KibInAllCountedInUtf8Bytes()
    {
        Accepted(EnUs(Texts(250, 1000)));
        Assert.Contains("262144 bytes", Dropped(EnUs(Texts(300, 1000))));
        Assert.Contains("262144 bytes", Dropped(EnUs(Texts(140, 1000, 'é'))));
    }

    [Fact]
    public void TestTheEnUsTableIsMandatory()
    {
        Assert.Contains("en-US", Dropped(Table(("pt-BR", Texts(2)))));
        Assert.Contains("no string table", Dropped(null));
        Assert.Contains("no string table", Dropped(new ConnectorStringTable { ByCulture = null! }));
    }

    [Theory]
    [InlineData("en_US")]
    [InlineData("english (us)")]
    [InlineData("x")]
    [InlineData("en-US-with-far-too-many-subtags-x")]
    public void TestACultureThatIsNotACultureNameDropsTheTable(string culture) =>
        Assert.Contains("not a culture name", Dropped(Table(("en-US", Texts(1)), (culture, Texts(1)))));

    [Fact]
    public void TestACultureDeclaredTwiceUnderAnotherCaseDropsTheTable() =>
        Assert.Contains("twice", Dropped(Table(("en-US", Texts(1)), ("EN-us", Texts(1)))));

    [Theory]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("_leading")]
    [InlineData("quote\"d")]
    public void TestAKeyTheSinkCouldNeverStoreDropsTheTable(string key) =>
        Assert.Contains("key", Dropped(EnUs(new() { ["Ok"] = "fine", [key] = "text" })));

    [Fact]
    public void TestANullTextOrCultureTableDropsTheTable()
    {
        Assert.Contains("missing", Dropped(EnUs(new() { ["K"] = null! })));
        Assert.Contains("null", Dropped(new ConnectorStringTable
        {
            ByCulture = new Dictionary<string, IReadOnlyDictionary<string, string>> { ["en-US"] = null! }
        }));
    }

    // --- loading: a bad table never breaks the connector, and its reason is logged once -----------------------------------

    private static INetriskIntegrationConnectorPlugin Plugin(Func<ConnectorStringTable> strings)
    {
        var plugin = Substitute.For<INetriskIntegrationConnectorPlugin>();
        plugin.PluginName.Returns("StringsFixture-" + Guid.NewGuid().ToString("N"));
        plugin.PluginVersion.Returns("1.0.0");
        plugin.Strings.Returns(_ => strings());
        return plugin;
    }

    [Fact]
    public void TestADroppedTableIsLoggedOnceWithItsReasonAndMessagesFallBackToTheirKeys()
    {
        var sink = new CapturingSink();
        var logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(sink).CreateLogger();
        var plugin = Plugin(() => EnUs(new() { ["Fx_Refused"] = new string('t', 1001) }));

        var first = ConnectorStrings.Load(plugin, logger);
        var second = ConnectorStrings.Load(plugin, logger);

        Assert.Equal(first.Problem, second.Problem);
        var warning = Assert.Single(sink.Events);
        Assert.Equal(LogEventLevel.Warning, warning.Level);
        Assert.Contains("1000 characters", warning.Text);
        Assert.Equal("Fx_Refused", first.Resolve("Fx_Refused", ["eu"], CultureInfo.GetCultureInfo("en-US")));
    }

    [Fact]
    public void TestAStringTableGetterThatThrowsIsADroppedTableNotACrash()
    {
        var catalog = ConnectorStrings.Load(Plugin(() => throw new InvalidOperationException("boom")));

        Assert.Contains("InvalidOperationException", catalog.Problem);
        Assert.Equal("the detail", catalog.Resolve("Fx_Any", null, detail: "the detail"));
    }

    [Fact]
    public void TestAPluginValidationMessageFallsBackToItsKeyWhenTheTableIsDropped()
    {
        // The en-US text exists, but another text breaks a bound: the table goes whole, not key by key.
        var plugin = Plugin(() => EnUs(new() { ["Fx_Refused"] = "Refused {0}", ["Fx_Big"] = new string('t', 1001) }));
        var bounded = Plugin(() => EnUs(new() { ["Fx_Refused"] = "Refused {0}" }));
        var message = new ConnectorMessage { Key = "Fx_Refused", Values = ["eu"] };

        Assert.Equal("Fx_Refused", ConnectorDeclaration.Text(plugin, message));
        Assert.Equal("Refused eu", ConnectorDeclaration.Text(bounded, message));
    }

    // --- resolution order (S2 §2.5) ----------------------------------------------------------------------------------------

    private static readonly ConnectorStringCatalog Catalog = ConnectorStrings.Bound(Table(
        ("en-US", new() { ["A"] = "en A", ["B"] = "en B", ["C"] = "en C {0}" }),
        ("pt", new() { ["B"] = "pt B" }),
        ("pt-BR", new() { ["A"] = "ptBR A" })));

    [Theory]
    [InlineData("A", "pt-BR", "ptBR A")]
    [InlineData("B", "pt-BR", "pt B")]
    [InlineData("C", "pt-BR", "en C 1")]
    [InlineData("A", "pt", "en A")]
    [InlineData("B", "pt-PT", "pt B")]
    [InlineData("A", "fr-FR", "en A")]
    [InlineData("A", "", "en A")]
    public void TestResolutionIsTheCultureThenItsLanguageThenEnUs(string key, string culture, string expected) =>
        Assert.Equal(expected, Catalog.Resolve(key, ["1"], CultureInfo.GetCultureInfo(culture)));

    [Fact]
    public void TestAMissingKeyFallsBackToTheDetailThenTheKeyAndNeverRendersBlank()
    {
        var culture = CultureInfo.GetCultureInfo("pt-BR");

        Assert.Equal("detail text", Catalog.Resolve("Missing", null, culture, "detail\u0007 text"));
        Assert.Equal("Missing", Catalog.Resolve("Missing", null, culture, "   "));
        Assert.Equal(ConnectorStrings.MissingKey, Catalog.Resolve(null, null, culture));
        Assert.Equal(ConnectorStrings.MissingKey, ConnectorStringCatalog.Empty.Resolve("\u0001\u0002", null, culture));
    }

    // --- placeholders --------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("{0} of {1}", "a of b")]
    [InlineData("{1}{0}", "ba")]
    [InlineData("{{0}} is literal", "{0} is literal")]
    [InlineData("{2} has no value", "{2} has no value")]
    [InlineData("{0,1000000} is no alignment", "{0,1000000} is no alignment")]
    [InlineData("{0:X8} is no format", "{0:X8} is no format")]
    [InlineData("a lone { brace", "a lone { brace")]
    [InlineData("a lone } brace", "a lone } brace")]
    [InlineData("{-1} {} {x} {", "{-1} {} {x} {")]
    [InlineData("{99999999999}", "{99999999999}")]
    public void TestOnlyAnIndexWithAValueIsReplacedAndAMalformedTemplateNeverThrows(string template, string expected) =>
        Assert.Equal(expected, ConnectorStrings.Render(template, ["a", "b"]));

    [Fact]
    public void TestValuesAreBoundedAndTheRenderedTextIsClipped()
    {
        var values = Enumerable.Range(0, 20).Select(i => i == 0 ? new string('v', 600) + "\n" : i.ToString()).ToList();

        var rendered = ConnectorStrings.Render("{0}|{15}|{16}", values);
        Assert.Equal(new string('v', ConnectorStrings.MaxValueLength - 1) + "…|15|{16}", rendered);

        var clipped = ConnectorStrings.Render(string.Concat(Enumerable.Repeat("{0}", 10)), [new string('w', 500)]);
        Assert.Equal(ConnectorStrings.MaxRenderedLength, clipped.Length);
    }

    private sealed class CapturingSink : ILogEventSink
    {
        public List<(LogEventLevel Level, string Text)> Events { get; } = [];

        public void Emit(LogEvent logEvent)
        {
            lock (Events) Events.Add((logEvent.Level, logEvent.RenderMessage()));
        }
    }
}
