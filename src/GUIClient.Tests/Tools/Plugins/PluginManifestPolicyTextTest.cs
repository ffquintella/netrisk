using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using GUIClient.Tools.Plugins;
using JetBrains.Annotations;
using Model.Plugins;
using Xunit;
using static GUIClient.Tools.Plugins.PluginManifestPolicyText;

namespace GUIClient.Tests.Tools.Plugins;

/// <summary>
/// T619 (S79 D2.9): Admin → Plugins says what <c>plugins_require_manifest</c> would refuse before it is on, and never says
/// a plugin is refused while it is still running.
/// </summary>
[TestSubject(typeof(PluginManifestPolicyText))]
public class PluginManifestPolicyTextTest
{
    private static XElement Resources(string file, [CallerFilePath] string thisFile = "") => XDocument.Load(Path.GetFullPath(
        Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", "..", "GUIClient", "Resources", file))).Root!;

    [Theory]
    [InlineData(false, true, PolicyEffect.WouldBeRefused)]
    [InlineData(true, true, PolicyEffect.RefusedAtReload)]
    [InlineData(true, false, PolicyEffect.Refused)]
    [InlineData(false, false, PolicyEffect.NotLoaded)]
    public void TheStatusFollowsTheSettingAndWhatIsRunning(bool requireManifest, bool isLoaded, PolicyEffect effect)
    {
        Assert.Equal(effect, Effect(requireManifest, isLoaded));
    }

    [Theory]
    [InlineData("Localization.resx")]
    [InlineData("Localization.en-US.resx")]
    [InlineData("Localization.pt-BR.resx")]
    public void EveryComputedKeyResolvesAndTheHintsNameTheSetting(string file)
    {
        var declared = Resources(file).Elements("data").ToDictionary(d => d.Attribute("name")!.Value,
            d => d.Element("value")!.Value, StringComparer.Ordinal);

        Assert.Empty(ComputedKeys.Where(k => !declared.ContainsKey(k)));
        Assert.Equal(ComputedKeys.Count, ComputedKeys.Select(k => declared[k]).Distinct(StringComparer.Ordinal).Count());
        Assert.Contains("plugins_require_manifest", declared[HintKey(true)]);
        Assert.Contains("plugins_require_manifest", declared[HintKey(false)]);
    }

    [Fact]
    public void ARowCarriesTheNameVersionPackageAndWordedStatus()
    {
        var rows = Rows(new PluginsWithoutManifestView
        {
            RequireManifest = true,
            Plugins =
            [
                new PluginWithoutManifestView { Name = "ExampleVaultPlugin", Version = "1.2.0", PackageName = "Vault", IsLoaded = true },
                new PluginWithoutManifestView { Name = "ExampleFeedPlugin", PackageName = "Feed" }
            ]
        }, key => $"[{key}]");

        Assert.Equal(new PluginWithoutManifestRow("ExampleVaultPlugin", "1.2.0", "Vault", "[PluginManifestPolicyRefusedAtReload]"), rows[0]);
        Assert.Equal(new PluginWithoutManifestRow("ExampleFeedPlugin", "", "Feed", "[PluginManifestPolicyRefused]"), rows[1]);
    }
}
