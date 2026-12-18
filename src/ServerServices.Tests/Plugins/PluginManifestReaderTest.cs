using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using JetBrains.Annotations;
using Model.Plugins;
using ServerServices.Plugins.Manifest;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// T602 (S79 D1): the manifest is read from the assembly's metadata without loading it, parsed strictly against schema 1,
/// bounded by the host caps whatever schema it declares, and digested over its exact bytes. A package without the
/// resource is a legacy plugin. The broken-rule fixtures (T604) are under <c>Plugins/ManifestFixtures/refused</c>.
/// </summary>
[TestSubject(typeof(PluginManifestReader))]
public class PluginManifestReaderTest : IDisposable
{
    private static readonly Version Host = new(2, 90, 0);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "nr-manifest-" + Guid.NewGuid().ToString("N"));

    private static string Fixture(string relative) =>
        Path.Combine(AppContext.BaseDirectory, "ManifestFixtures", relative);

    private static byte[] Utf8(string json) => Encoding.UTF8.GetBytes(json);

    private const string Base = "\"schema\": 1, \"id\": \"org.example.fixture\", \"name\": \"FixturePlugin\", \"version\": \"1.0.0\"";

    private static PluginManifestReadResult ParseWith(string members) => PluginManifestReader.Parse(Utf8("{ " + Base + members + " }"), Host);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
        }
        catch (IOException)
        {
            // Nothing loads these assemblies, but a scanner may hold one briefly; a leaked temp file is not a failure.
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public void TestTheExampleManifestIsReadWhole()
    {
        var result = PluginManifestReader.Parse(File.ReadAllBytes(Fixture("valid-exposure-board.json")), Host);

        Assert.True(result.Status == PluginManifestStatus.Valid, result.Error);
        var manifest = result.Manifest!;
        Assert.Equal(1, manifest.Schema);
        Assert.Equal("com.example.exposure-board", manifest.Id);
        Assert.Equal("ExposureBoardPlugin", manifest.Name);
        Assert.Equal("1.0.0", manifest.Version);
        Assert.Equal("Example Software", manifest.Publisher);
        Assert.Equal(["uiExtension"], manifest.Provides);
        Assert.Equal(6, manifest.Capabilities.Count);

        var hosts = manifest.Capability(PluginCapabilityIds.HostsRead)!;
        Assert.True(hosts.Known);
        Assert.True(hosts.Required);
        Assert.Equal("detail", hosts.Parameters!.FieldSet);
        Assert.Equal(200, hosts.Parameters.MaxRows);
        Assert.Equal("Lists the hosts with the most open high-severity findings.", hosts.Why!.Text);

        Assert.Equal(["api.example.com"], manifest.Capability(PluginCapabilityIds.NetOutbound)!.Parameters!.Hosts);
        Assert.Equal(["board", "host-detail"], manifest.Capability(PluginCapabilityIds.UiWindows)!.Parameters!.Windows);

        var nav = Assert.Single(manifest.Navigation);
        Assert.Equal("Painel de exposição", nav.Label.Translations["pt-BR"]);
        Assert.Equal(2, manifest.Windows.Count);
        var board = manifest.Windows[0];
        Assert.Equal(["hosts", "vulnerabilities", "risks"], board.Sources[1].Reads);
        Assert.Equal(new PluginManifestRowAction("host-detail", "hostId"), board.Components[2].RowAction);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void TestAnAssemblyWithoutTheResourceIsALegacyPlugin()
    {
        var path = ManifestTestAssembly.Write(_directory, "NoManifestPlugin");

        var result = PluginManifestReader.ReadFromAssembly(path, Host);

        Assert.Equal(PluginManifestStatus.Legacy, result.Status);
        Assert.Null(result.Manifest);
    }

    [Fact]
    public void TestAnAssemblyWithAnotherResourceOnlyIsALegacyPlugin()
    {
        var path = ManifestTestAssembly.Write(_directory, "OtherResourcePlugin", ("strings.json", Utf8("{}")));

        Assert.Equal(PluginManifestStatus.Legacy, PluginManifestReader.ReadFromAssembly(path, Host).Status);
    }

    [Fact]
    public void TestAFileThatIsNotAnAssemblyIsLeftToTheLegacyPath()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "GarbagePlugin.dll");
        File.WriteAllBytes(path, Utf8("this is not a portable executable"));

        Assert.Equal(PluginManifestStatus.Legacy, PluginManifestReader.ReadFromAssembly(path, Host).Status);
    }

    [Fact]
    public void TestAnEmbeddedManifestIsReadWithoutLoadingTheAssembly()
    {
        var bytes = Utf8("{ " + Base + ", \"capabilities\": [] }");
        var assemblyName = "EmbeddedManifest" + Guid.NewGuid().ToString("N") + "Plugin";
        var path = ManifestTestAssembly.WriteWithManifest(_directory, assemblyName, bytes);

        var result = PluginManifestReader.ReadFromAssembly(path, Host);

        Assert.True(result.Status == PluginManifestStatus.Valid, result.Error);
        Assert.Equal("org.example.fixture", result.Manifest!.Id);
        Assert.DoesNotContain(AppDomain.CurrentDomain.GetAssemblies(), a => a.GetName().Name == assemblyName);
    }

    [Fact]
    public void TestTheDigestIsOverTheResourcesExactBytes()
    {
        var compact = Utf8("{ " + Base + " }");
        var spaced = Utf8("{   " + Base + "   }");

        var first = PluginManifestReader.Parse(compact, Host);
        var second = PluginManifestReader.Parse(spaced, Host);

        Assert.Equal(Convert.ToHexString(SHA256.HashData(compact)), first.ManifestSha256);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(spaced)), second.ManifestSha256);
        Assert.NotEqual(first.ManifestSha256, second.ManifestSha256);
        Assert.Equal(Encoding.UTF8.GetString(compact), first.ManifestJson);
    }

    [Fact]
    public void TestAResourceOver64KiBIsRefused()
    {
        var padding = new string(' ', PluginManifestReader.MaxResourceBytes);
        var path = ManifestTestAssembly.WriteWithManifest(_directory, "HugePlugin", Utf8("{ " + Base + padding + " }"));

        var result = PluginManifestReader.ReadFromAssembly(path, Host);

        Assert.Equal(PluginManifestStatus.Refused, result.Status);
        Assert.Contains("64 KiB", result.Error);
    }

    [Fact]
    public void TestALinkedManifestResourceIsRefused()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "LinkedPlugin.dll");
        File.WriteAllBytes(path, ManifestTestAssembly.BuildWithLinkedManifest("LinkedPlugin"));

        var result = PluginManifestReader.ReadFromAssembly(path, Host);

        Assert.Equal(PluginManifestStatus.Refused, result.Status);
        Assert.Contains("embedded", result.Error);
    }

    [Fact]
    public void TestTwoManifestResourcesAreRefused()
    {
        var bytes = Utf8("{ " + Base + " }");
        var path = ManifestTestAssembly.Write(_directory, "TwicePlugin",
            (ManifestTestAssembly.ResourceName, bytes), (ManifestTestAssembly.ResourceName, bytes));

        Assert.Equal(PluginManifestStatus.Refused, PluginManifestReader.ReadFromAssembly(path, Host).Status);
    }

    [Fact]
    public void TestJsonDeeperThanSixteenIsRefused()
    {
        var deep = string.Concat(Enumerable.Repeat("{\"a\":", 17)) + "1" + new string('}', 17);
        var result = ParseWith(", \"capabilities\": [ { \"id\": \"vendor.future\", \"parameters\": " + deep + " } ]");

        Assert.Equal(PluginManifestStatus.Refused, result.Status);
        Assert.Contains("JSON", result.Error);
    }

    /// <summary>T604: each fixture breaks exactly one rule, and the refusal names it.</summary>
    [Theory]
    [InlineData("unknown-top-level-member.json", "homepage")]
    [InlineData("unknown-capability-parameter.json", "columns")]
    [InlineData("unknown-capability-member.json", "colour")]
    [InlineData("duplicate-capability.json", "twice")]
    [InlineData("duplicate-json-member.json", "twice")]
    [InlineData("duplicate-window-id.json", "twice")]
    [InlineData("schema-too-new.json", "newer NetRisk")]
    [InlineData("schema-not-integer.json", "schema")]
    [InlineData("min-host-version-too-new.json", "99.0.0")]
    [InlineData("entity-ids-requested.json", "entityIds")]
    [InlineData("outbound-host-wildcard.json", "*.example.com")]
    [InlineData("outbound-host-ip-literal.json", "192.0.2.10")]
    [InlineData("outbound-host-port.json", "8443")]
    [InlineData("outbound-host-localhost.json", "localhost")]
    [InlineData("outbound-host-single-label.json", "intranet")]
    [InlineData("outbound-host-with-scheme.json", "https://api.example.com")]
    [InlineData("outbound-too-many-hosts.json", "at most 5")]
    [InlineData("max-rows-zero.json", "maxRows")]
    [InlineData("field-set-unknown.json", "fieldSet")]
    [InlineData("permissions-subject-not-self.json", "self")]
    [InlineData("plugin-id-invalid.json", "id")]
    [InlineData("provides-unknown.json", "telepathy")]
    [InlineData("nav-item-unknown-window.json", "missing")]
    [InlineData("navigation-item-not-declared.json", "missing")]
    [InlineData("component-kind-unknown.json", "iframe")]
    [InlineData("component-source-undeclared.json", "missing")]
    [InlineData("source-reads-unknown-family.json", "payroll")]
    [InlineData("link-not-https.json", "https")]
    [InlineData("link-host-not-requested.json", "docs.example.com")]
    [InlineData("label-empty.json", "label")]
    [InlineData("required-not-boolean.json", "required")]
    [InlineData("malformed-json.json", "JSON")]
    [InlineData("version-not-numeric.json", "1.10.0-hotfix")]
    public void TestABrokenRuleRefusesTheManifestAndNamesTheRule(string fixture, string named)
    {
        var result = PluginManifestReader.Parse(File.ReadAllBytes(Fixture(Path.Combine("refused", fixture))), Host);

        Assert.Equal(PluginManifestStatus.Refused, result.Status);
        Assert.Null(result.Manifest);
        Assert.Contains(named, result.Error);
    }

    /// <summary>D2.5 orders versions to tell an upgrade from a downgrade, so only plain dotted numbers are accepted.</summary>
    [Theory]
    [InlineData("1.10.0-hotfix", false)]
    [InlineData("v1.2.0", false)]
    [InlineData("1", false)]
    [InlineData("1.2.3.4.5", false)]
    [InlineData(" 1.2.0", false)]
    [InlineData("1.2", true)]
    [InlineData("1.2.0", true)]
    [InlineData("2026.12.18.1", true)]
    public void TestTheVersionMustBeDottedNumbers(string version, bool accepted)
    {
        var json = "{ \"schema\": 1, \"id\": \"org.example.fixture\", \"name\": \"FixturePlugin\", \"version\": \"" + version + "\" }";

        var result = PluginManifestReader.Parse(Utf8(json), Host);

        Assert.True(accepted == (result.Status == PluginManifestStatus.Valid), result.Error);
        if (!accepted) Assert.Contains("version", result.Error);
    }

    /// <summary>An assembly that cannot be opened is refused on its own; it never ends the load pass.</summary>
    [Fact]
    public void TestAnAssemblyThatCannotBeOpenedIsRefusedWithoutThrowing()
    {
        var result = PluginManifestReader.ReadFromAssembly(Path.Combine(_directory, "Missing", "GonePlugin.dll"), Host);

        Assert.Equal(PluginManifestStatus.Refused, result.Status);
        Assert.Contains("cannot be read", result.Error);
    }

    [Fact]
    public void TestEveryRefusedFixtureIsCoveredByTheTheory()
    {
        var covered = typeof(PluginManifestReaderTest)
            .GetMethod(nameof(TestABrokenRuleRefusesTheManifestAndNamesTheRule))!
            .GetCustomAttributes(typeof(InlineDataAttribute), false)
            .Cast<InlineDataAttribute>()
            .Select(a => (string)a.Data[0]!)
            .ToHashSet();
        var onDisk = Directory.GetFiles(Fixture("refused"), "*.json").Select(Path.GetFileName).ToHashSet();

        Assert.Equal(onDisk.OrderBy(f => f), covered.OrderBy(f => f));
    }

    [Fact]
    public void TestAnUnknownOptionalCapabilityIsReadAsUnknown()
    {
        var result = ParseWith(", \"capabilities\": [ { \"id\": \"data.payroll.read\", \"required\": false, \"parameters\": { \"anything\": 1 } } ]");

        Assert.True(result.Status == PluginManifestStatus.Valid, result.Error);
        var capability = Assert.Single(result.Manifest!.Capabilities);
        Assert.False(capability.Known);
        Assert.False(capability.Required);
        Assert.Null(capability.Parameters);
    }

    [Fact]
    public void TestAnUnknownRequiredCapabilityIsReadAsUnknownAndRequired()
    {
        var result = ParseWith(", \"capabilities\": [ { \"id\": \"data.payroll.read\", \"required\": true } ]");

        Assert.True(result.Status == PluginManifestStatus.Valid, result.Error);
        var capability = Assert.Single(result.Manifest!.Capabilities);
        Assert.False(capability.Known);
        Assert.True(capability.Required);
    }

    [Fact]
    public void TestAMaxRowsAboveTheHostCapIsClamped()
    {
        var result = ParseWith(", \"capabilities\": [ { \"id\": \"data.hosts.read\", \"parameters\": { \"maxRows\": 5000 } } ]");

        Assert.True(result.Status == PluginManifestStatus.Valid, result.Error);
        Assert.Equal(500, result.Manifest!.Capabilities[0].Parameters!.MaxRows);
        Assert.Contains(result.Warnings, w => w.Contains("maxRows"));
    }

    [Fact]
    public void TestADataReadDefaultsToTheSummaryFieldSet()
    {
        var result = ParseWith(", \"capabilities\": [ { \"id\": \"data.risks.read\" } ]");

        var parameters = result.Manifest!.Capabilities[0].Parameters!;
        Assert.Equal("summary", parameters.FieldSet);
        Assert.Equal(100, parameters.MaxRows);
        Assert.Null(parameters.EntityIds);
    }

    [Fact]
    public void TestAnExplicitHttpsPortIsNormalisedAway()
    {
        var result = ParseWith(", \"capabilities\": [ { \"id\": \"net.outbound\", \"parameters\": { \"hosts\": [\"API.Example.com:443\"] } } ]");

        Assert.True(result.Status == PluginManifestStatus.Valid, result.Error);
        Assert.Equal(["api.example.com"], result.Manifest!.Capabilities[0].Parameters!.Hosts);
    }

    /// <summary>Host caps are host rules: a manifest declaring schema 1 gets this host's limits (S79 D1.5).</summary>
    [Fact]
    public void TestAnOlderSchemaGetsTheCurrentCaps()
    {
        var longLabel = new string('a', 200);
        var result = ParseWith(", \"capabilities\": [ { \"id\": \"data.hosts.read\", \"parameters\": { \"maxRows\": 501 }," +
                               " \"why\": { \"text\": \"" + new string('w', 900) + "\" } } ]," +
                               " \"ui\": { \"navigation\": [ { \"id\": \"n\", \"label\": { \"text\": \"" + longLabel + "\" }, \"window\": \"w\" } ]," +
                               " \"windows\": [ { \"id\": \"w\", \"title\": { \"text\": \"W\" }, \"sources\": [], \"components\": [ { \"id\": \"t\", \"kind\": \"text\", \"text\": { \"text\": \"x\" } } ] } ] }");

        Assert.True(result.Status == PluginManifestStatus.Valid, result.Error);
        var manifest = result.Manifest!;
        Assert.Equal(500, manifest.Capabilities[0].Parameters!.MaxRows);
        Assert.Equal(500, manifest.Capabilities[0].Why!.Text.Length);
        Assert.Equal(60, manifest.Navigation[0].Label.Text.Length);
        Assert.EndsWith("…", manifest.Navigation[0].Label.Text);
    }

    [Fact]
    public void TestPluginTextIsSanitisedWhenRead()
    {
        var result = ParseWith(", \"description\": { \"text\": \"Safe\\u202Etxt.exe\\nline\" }");

        Assert.Equal("Safetxt.exe line", result.Manifest!.Description!.Text);
    }

    [Fact]
    public void TestTranslationsBeyondTwelveAreDropped()
    {
        var cultures = new[] { "pt-BR", "en-US", "es-ES", "fr-FR", "de-DE", "it-IT", "nl-NL", "pl-PL", "ru-RU", "ja-JP", "ko-KR", "zh-CN", "sv-SE", "da-DK" };
        var translations = string.Join(", ", cultures.Select(c => $"\"{c}\": \"x\""));
        var result = ParseWith(", \"description\": { \"text\": \"d\", \"translations\": { " + translations + " } }");

        Assert.Equal(12, result.Manifest!.Description!.Translations.Count);
    }

    [Fact]
    public void TestNavigationItemsBeyondThreeAreDropped()
    {
        var items = string.Join(", ", Enumerable.Range(1, 5).Select(i => $"{{ \"id\": \"n{i}\", \"label\": {{ \"text\": \"N{i}\" }}, \"window\": \"w\" }}"));
        var result = ParseWith(", \"ui\": { \"navigation\": [ " + items + " ], \"windows\": [ { \"id\": \"w\", \"title\": { \"text\": \"W\" }, \"sources\": [], \"components\": [ { \"id\": \"t\", \"kind\": \"text\", \"text\": { \"text\": \"x\" } } ] } ] }");

        Assert.True(result.Status == PluginManifestStatus.Valid, result.Error);
        Assert.Equal(["n1", "n2", "n3"], result.Manifest!.Navigation.Select(n => n.Id));
        Assert.Contains(result.Warnings, w => w.Contains("navigation"));
    }

    [Fact]
    public void TestAWindowOverAStructuralCapIsDroppedWithWhatPointsAtIt()
    {
        var columns = string.Join(", ", Enumerable.Range(1, 13).Select(i => $"{{ \"key\": \"c{i}\", \"label\": {{ \"text\": \"C\" }}, \"format\": \"text\" }}"));
        var result = ParseWith(", \"capabilities\": [ { \"id\": \"ui.windows\", \"parameters\": { \"windows\": [\"wide\", \"ok\"] } }," +
                               " { \"id\": \"ui.navigation\", \"parameters\": { \"items\": [\"n\"] } } ]," +
                               " \"ui\": { \"navigation\": [ { \"id\": \"n\", \"label\": { \"text\": \"N\" }, \"window\": \"wide\" } ], \"windows\": [" +
                               " { \"id\": \"wide\", \"title\": { \"text\": \"W\" }, \"sources\": [ { \"id\": \"s\", \"reads\": [\"hosts\"] } ], \"components\": [ { \"id\": \"t\", \"kind\": \"table\", \"source\": \"s\", \"columns\": [ " + columns + " ] } ] }," +
                               " { \"id\": \"ok\", \"title\": { \"text\": \"OK\" }, \"sources\": [], \"components\": [ { \"id\": \"t\", \"kind\": \"text\", \"text\": { \"text\": \"x\" } } ] } ] }");

        Assert.True(result.Status == PluginManifestStatus.Valid, result.Error);
        var manifest = result.Manifest!;
        Assert.Equal(["ok"], manifest.Windows.Select(w => w.Id));
        Assert.Empty(manifest.Navigation);
        Assert.Equal(["ok"], manifest.Capability(PluginCapabilityIds.UiWindows)!.Parameters!.Windows);
        Assert.Empty(manifest.Capability(PluginCapabilityIds.UiNavigation)!.Parameters!.Items!);
        Assert.Contains(result.Warnings, w => w.Contains("wide"));
    }
}
