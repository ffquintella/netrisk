using System.Collections.Generic;
using System.Text;
using Contracts;
using Contracts.Extensions;
using Contracts.Importers;
using Contracts.Secrets;
using JetBrains.Annotations;
using NSubstitute;
using ServerServices.Plugins.Manifest;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// S79 D2.8 step 3 (T606): after instantiation, a manifest plugin must be what its manifest says — its name, its version,
/// and no capability interface the manifest's <c>provides</c> does not list.
/// </summary>
[TestSubject(typeof(PluginIdentityCheck))]
public class PluginIdentityCheckTest
{
    private static PluginManifest Manifest(params string[] provides)
    {
        var json = $$"""
            { "schema": 1, "id": "example.board", "name": "ExampleBoardPlugin", "version": "1.2.0",
              "provides": [ {{string.Join(", ", System.Linq.Enumerable.Select(provides, p => $"\"{p}\""))}} ] }
            """;
        var read = PluginManifestReader.Parse(Encoding.UTF8.GetBytes(json));
        Assert.True(read.Status == PluginManifestStatus.Valid, read.Error);
        return read.Manifest!;
    }

    private static T Plugin<T>(string name = "ExampleBoardPlugin", string version = "1.2.0") where T : class, INetriskPlugin
    {
        var plugin = Substitute.For<T>();
        plugin.PluginName.Returns(name);
        plugin.PluginVersion.Returns(version);
        return plugin;
    }

    [Fact]
    public void APluginThatIsWhatItsManifestSaysPasses()
    {
        Assert.Null(PluginIdentityCheck.Refusal(Manifest("uiExtension"), [Plugin<INetriskPlugin>()]));
        Assert.Null(PluginIdentityCheck.Refusal(Manifest("secretVault"), [Plugin<INetriskSecretVaultPlugin>()]));
    }

    [Fact]
    public void AnotherNameIsRefused()
    {
        var refusal = PluginIdentityCheck.Refusal(Manifest("uiExtension"), [Plugin<INetriskPlugin>(name: "OtherPlugin")]);

        Assert.Contains("OtherPlugin", refusal);
    }

    [Fact]
    public void AnotherVersionIsRefused()
    {
        var refusal = PluginIdentityCheck.Refusal(Manifest("uiExtension"), [Plugin<INetriskPlugin>(version: "9.9.9")]);

        Assert.Contains("9.9.9", refusal);
    }

    [Theory]
    [InlineData("uiExtension")]
    [InlineData("vulnerabilityImporter")]
    public void ACapabilityInterfaceTheManifestDoesNotProvideIsRefused(string provides)
    {
        var refusal = PluginIdentityCheck.Refusal(Manifest(provides), [Plugin<INetriskSecretVaultPlugin>()]);

        Assert.Contains("secretVault", refusal);
    }

    /// <summary>T614: a plugin that draws windows says so in the manifest the administrator read.</summary>
    [Fact]
    public void AnUndeclaredUiExtensionIsRefused()
    {
        Assert.Contains("uiExtension",
            PluginIdentityCheck.Refusal(Manifest("secretVault"), [Plugin<INetriskUiExtensionPlugin>()]));
        Assert.Null(PluginIdentityCheck.Refusal(Manifest("uiExtension"), [Plugin<INetriskUiExtensionPlugin>()]));
    }

    [Fact]
    public void EveryPluginTypeInTheAssemblyIsChecked()
    {
        var refusal = PluginIdentityCheck.Refusal(Manifest("secretVault"),
            [Plugin<INetriskSecretVaultPlugin>(), Plugin<IDeduplicationStrategyPlugin>()]);

        Assert.Contains("deduplicationStrategy", refusal);
    }

    [Fact]
    public void AnAssemblyWithNoPluginTypeIsRefused()
    {
        Assert.NotNull(PluginIdentityCheck.Refusal(Manifest("uiExtension"), new List<INetriskPlugin>()));
    }
}
