using System;
using System.IO;
using System.Linq;
using Contracts;
using JetBrains.Annotations;
using McMaster.NETCore.Plugins;
using ServerServices.Plugins.Manifest;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// T604 (S79) — the extension fixture as built: its manifest is an embedded resource the reader accepts, and its assembly
/// loads in its own context as an <see cref="INetriskPlugin"/> whose name and version agree with the manifest, which is
/// what the load gate (T606) checks after instantiation. Every other test that drives approval stands on these two facts.
/// </summary>
[TestSubject(typeof(PluginManifestReader))]
public class FixtureExtensionPluginTest
{
    private static readonly string Staged =
        Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PluginFixtures.Extension", "FixtureExtensionPlugin.dll");

    private static void AssertStaged() =>
        Assert.True(File.Exists(Staged),
            "The extension plugin fixture was not staged. See the StageVaultPluginFixture target in ServerServices.Tests.csproj.");

    [Fact]
    public void TheFixturesManifestIsEmbeddedAndValid()
    {
        AssertStaged();

        var read = PluginManifestReader.ReadFromAssembly(Staged);

        Assert.Equal(PluginManifestStatus.Valid, read.Status);
        Assert.Null(read.Error);
        var manifest = read.Manifest!;
        Assert.Equal("netrisk.fixture.extension", manifest.Id);
        Assert.Equal("FixtureExtensionPlugin", manifest.Name);
        Assert.Equal("1.0.0", manifest.Version);
        Assert.Equal(["uiExtension"], manifest.Provides);
        Assert.Equal(["ui.navigation", "ui.windows", "data.risks.read", "net.outbound"],
            manifest.Capabilities.Select(c => c.Id));
        Assert.Matches("^[0-9A-F]{64}$", read.ManifestSha256);
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(Staged)!, PluginManifestReader.ResourceName)),
            "The manifest must be embedded, never a loose file beside the assembly.");
    }

    [Fact]
    public void TheFixtureLoadsAsAPluginNamedAsItsManifestSays()
    {
        AssertStaged();
        var manifest = PluginManifestReader.ReadFromAssembly(Staged).Manifest!;
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(Staged)!, "Contracts.dll")),
            "Contracts.dll must not be staged beside a plugin: its interfaces would be loaded twice.");

        using var loader = PluginLoader.CreateFromAssemblyFile(Staged, sharedTypes: [typeof(INetriskPlugin)]);
        var type = Assert.Single(loader.LoadDefaultAssembly().GetTypes(),
            t => typeof(INetriskPlugin).IsAssignableFrom(t) && !t.IsAbstract);
        var plugin = (INetriskPlugin)Activator.CreateInstance(type)!;

        Assert.Equal(manifest.Name, plugin.PluginName);
        Assert.Equal(manifest.Version, plugin.PluginVersion);
    }
}
