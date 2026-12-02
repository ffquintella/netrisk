using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using NetRisk.Packaging;
using Xunit;

namespace Packaging.Tests;

/// <summary>
/// The MCP bridge inside NetRisk.app (T345): where it goes, what makes the macOS target refuse it, how it is signed,
/// and that the path the docs give and the GUI looks for is the path the build uses.
/// </summary>
public class MacBundleLayoutTest
{
    private const string Bridge = MacBundleLayout.McpBridgeExecutableName;

    // `otool -L` of the bridge published against the NuGet runtime packs (abridged, verbatim lines).
    private const string PortableListing =
        "/tmp/pub/netrisk-mcp-bridge:\n" +
        "\t/usr/lib/libz.1.dylib (compatibility version 1.0.0, current version 1.2.12)\n" +
        "\t/System/Library/Frameworks/GSS.framework/Versions/A/GSS (compatibility version 1.0.0, current version 1.0.0)\n" +
        "\t/System/Library/Frameworks/Security.framework/Versions/A/Security (compatibility version 1.0.0, current version 61439.120.27)\n" +
        "\t/usr/lib/swift/libswiftCore.dylib (compatibility version 0.0.0, current version 0.0.0)\n" +
        "\t/usr/lib/libSystem.B.dylib (compatibility version 1.0.0, current version 1359.40.3)\n";

    // The same bridge published from Homebrew's source-built SDK packs (abridged, verbatim lines).
    private const string HomebrewListing =
        "/tmp/pub/netrisk-mcp-bridge:\n" +
        "\t/usr/lib/libz.1.dylib (compatibility version 1.0.0, current version 1.2.12)\n" +
        "\t/opt/homebrew/opt/brotli/lib/libbrotlidec.1.dylib (compatibility version 1.0.0, current version 1.2.1)\n" +
        "\t/opt/homebrew/opt/brotli/lib/libbrotlienc.1.dylib (compatibility version 1.0.0, current version 1.2.1)\n" +
        "\t/opt/homebrew/opt/zstd/lib/libzstd.1.dylib (compatibility version 1.0.0, current version 1.5.7)\n" +
        "\t/usr/lib/libSystem.B.dylib (compatibility version 1.0.0, current version 1359.40.3)\n";

    private static string ReadRepositoryFile(params string[] relative) =>
        File.ReadAllText(Path.Combine(new[] { RepositoryPaths.RepositoryRoot }.Concat(relative).ToArray()));

    // ---- where it goes --------------------------------------------------------------------------------------------

    [Fact]
    public void TheBridgeIsInstalledBesideTheGuiExecutableInApplications()
    {
        Assert.Equal("Contents/MacOS/netrisk-mcp-bridge", MacBundleLayout.McpBridgeBundleRelativePath);
        Assert.Equal("/Applications/NetRisk.app/Contents/MacOS/netrisk-mcp-bridge", MacBundleLayout.InstalledMcpBridgePath);
    }

    [Fact]
    public void TheBridgeNameIsTheMcpBridgeAssemblyName()
    {
        // The build copies the file the publish names after AssemblyName; a rename there must fail here, not ship.
        var project = XDocument.Parse(ReadRepositoryFile("src", "McpBridge", "McpBridge.csproj"));
        var assemblyName = project.Descendants("AssemblyName").Single().Value;

        Assert.Equal(Bridge, assemblyName);
    }

    [Fact]
    public void TheBridgeNameIsTheOneTheGuiLocatorLooksForBesideItsExecutable()
    {
        // One-click registration finds the packaged bridge only through AgentBridgeLocator.BaseName.
        var source = ReadRepositoryFile("src", "GUIClient", "Agents", "Core", "AgentClients.cs");
        var match = Regex.Match(source, @"class AgentBridgeLocator[\s\S]*?const string BaseName = ""([^""]+)""");

        Assert.True(match.Success, "AgentBridgeLocator.BaseName was not found in AgentClients.cs.");
        Assert.Equal(Bridge, match.Groups[1].Value);
    }

    [Fact]
    public void TheFeatureDocGivesTheExactClaudeCodeCommandForTheInstalledBridge() =>
        Assert.Contains(
            $"claude mcp add netrisk -- {MacBundleLayout.InstalledMcpBridgePath} --environment production",
            ReadRepositoryFile("docs", "features", "agent-mcp-server.md"));

    [Fact]
    public void TheUserGuideNamesTheInstalledBridgePath() =>
        Assert.Contains(MacBundleLayout.InstalledMcpBridgePath,
            ReadRepositoryFile("docs", "product-guides", "agent-co-work.md"));

    // ---- what the target refuses ----------------------------------------------------------------------------------

    [Fact]
    public void ASingleFilePublishYieldsTheBridge()
    {
        Assert.Equal(Bridge, MacBundleLayout.SelectMcpBridgeExecutable(new[] { Bridge }));
        Assert.Equal(Bridge, MacBundleLayout.SelectMcpBridgeExecutable(new[] { Bridge, Bridge + ".pdb" }));
    }

    [Fact]
    public void AnEmptyPublishFailsInsteadOfPackagingWithoutTheBridge()
    {
        var error = Assert.Throws<PackagingLayoutException>(() =>
            MacBundleLayout.SelectMcpBridgeExecutable(Array.Empty<string>()));

        Assert.Contains("it is empty", error.Message);
        Assert.Contains("without its MCP bridge", error.Message);
    }

    [Fact]
    public void APublishWithoutTheBridgeFailsAndNamesWhatItFound()
    {
        var error = Assert.Throws<PackagingLayoutException>(() =>
            MacBundleLayout.SelectMcpBridgeExecutable(new[] { "netrisk-mcp-bridge.dll", "netrisk-mcp-bridge.pdb" }));

        Assert.Contains("has no 'netrisk-mcp-bridge'", error.Message);
        Assert.Contains("netrisk-mcp-bridge.dll", error.Message);
    }

    [Fact]
    public void AFrameworkDependentPublishFailsBecauseTheApphostAloneCannotStart()
    {
        var error = Assert.Throws<PackagingLayoutException>(() => MacBundleLayout.SelectMcpBridgeExecutable(new[]
        {
            Bridge, Bridge + ".dll", Bridge + ".deps.json", Bridge + ".runtimeconfig.json"
        }));

        Assert.Contains("not a single self-contained file", error.Message);
        Assert.Contains(Bridge + ".runtimeconfig.json", error.Message);
    }

    [Theory]
    [InlineData("runtimes/osx/native/libe_sqlite3.dylib")]
    [InlineData("runtimes\\osx\\native\\libe_sqlite3.dylib")]
    [InlineData("libclrjit.dylib")]
    public void ANativeLibraryBesideTheBridgeFailsBecauseOnlyTheBridgeIsCopied(string stray)
    {
        var error = Assert.Throws<PackagingLayoutException>(() =>
            MacBundleLayout.SelectMcpBridgeExecutable(new[] { Bridge, stray }));

        Assert.Contains(stray.Replace('\\', '/'), error.Message);
    }

    [Fact]
    public void ANullListingIsAProgrammingError() =>
        Assert.Throws<ArgumentNullException>(() => MacBundleLayout.SelectMcpBridgeExecutable(null!));

    // ---- portability ----------------------------------------------------------------------------------------------

    [Fact]
    public void ABridgeLinkingOnlySystemLibrariesIsPortable()
    {
        Assert.Empty(MacBundleLayout.NonPortableDependencies(PortableListing));
        MacBundleLayout.RequirePortable("bridge", PortableListing);
    }

    [Fact]
    public void LibrariesRelativeToTheBinaryArePortable()
    {
        const string listing =
            "/tmp/x (architecture arm64):\n" +
            "\t@rpath/libSkiaSharp.dylib (compatibility version 1.0.0, current version 1.0.0)\n" +
            "\t@loader_path/libfoo.dylib (compatibility version 1.0.0, current version 1.0.0)\n" +
            "\t@executable_path/../Frameworks/libbar.dylib (compatibility version 1.0.0, current version 1.0.0)\n" +
            "\t/usr/lib/libSystem.B.dylib (compatibility version 1.0.0, current version 1359.40.3)\n";

        Assert.Empty(MacBundleLayout.NonPortableDependencies(listing));
    }

    [Fact]
    public void HomebrewLibrariesAreReportedOnceEach()
    {
        Assert.Equal(
            new[]
            {
                "/opt/homebrew/opt/brotli/lib/libbrotlidec.1.dylib",
                "/opt/homebrew/opt/brotli/lib/libbrotlienc.1.dylib",
                "/opt/homebrew/opt/zstd/lib/libzstd.1.dylib"
            },
            MacBundleLayout.NonPortableDependencies(HomebrewListing + HomebrewListing.Replace("/tmp/pub", "/tmp/again")));
    }

    [Fact]
    public void ABridgeLinkingHomebrewLibrariesFailsThePackage()
    {
        var error = Assert.Throws<PackagingLayoutException>(() =>
            MacBundleLayout.RequirePortable("Contents/MacOS/netrisk-mcp-bridge", HomebrewListing));

        Assert.Contains("Contents/MacOS/netrisk-mcp-bridge", error.Message);
        Assert.Contains("/opt/homebrew/opt/zstd/lib/libzstd.1.dylib", error.Message);
        Assert.Contains("NuGet runtime packs", error.Message);
    }

    [Theory]
    [InlineData("/tmp/notes.txt: is not an object file\n")]
    [InlineData("")]
    [InlineData(null)]
    public void AListingWithNoLibrariesIsNotAMachOAndFails(string? listing) =>
        Assert.Throws<PackagingLayoutException>(() => MacBundleLayout.NonPortableDependencies(listing!));

    // ---- signing --------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Contents/MacOS/netrisk-mcp-bridge")]
    [InlineData("/Contents/MacOS/netrisk-mcp-bridge")]
    [InlineData("Contents\\MacOS\\netrisk-mcp-bridge")]
    public void TheBridgeIsSignedWithItsOwnEntitlements(string path) =>
        Assert.Equal(MacBundleLayout.McpBridgeEntitlementsFileName, MacBundleLayout.NestedEntitlementsFileName(path));

    [Theory]
    [InlineData("Contents/MacOS/GUIClient")]
    [InlineData("Contents/MacOS/createdump")]
    [InlineData("Contents/MacOS/libcoreclr.dylib")]
    [InlineData("Contents/Resources/netrisk-mcp-bridge")]
    [InlineData("Contents/MacOS/netrisk-mcp-bridge.pdb")]
    public void EveryOtherNestedBinaryGetsTheHardenedRuntimeAlone(string path) =>
        Assert.Null(MacBundleLayout.NestedEntitlementsFileName(path));

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void AnEmptyNestedPathIsRejected(string path) =>
        Assert.Throws<ArgumentException>(() => MacBundleLayout.NestedEntitlementsFileName(path));
}

public class McpBridgeEntitlementsTest
{
    private static string[] Keys() =>
        XDocument.Parse(RepositoryPaths.Read("macos", MacBundleLayout.McpBridgeEntitlementsFileName))
            .Root!.Element("dict")!.Elements("key").Select(k => k.Value).OrderBy(k => k, StringComparer.Ordinal).ToArray();

    [Fact]
    public void TheEntitlementsFileTheSigningStepPassesExists() =>
        Assert.True(RepositoryPaths.Exists("macos", MacBundleLayout.McpBridgeEntitlementsFileName));

    [Fact]
    public void TheBridgeGetsAllowJitAndNothingElse() =>
        // Without allow-jit a hardened-runtime CoreCLR host dies at start; the camera and unsigned executable memory
        // the GUI needs are not the bridge's to have.
        Assert.Equal(new[] { "com.apple.security.cs.allow-jit" }, Keys());

    [Fact]
    public void TheBridgeEntitlementsAreAStrictSubsetOfTheGuiOnes()
    {
        var gui = XDocument.Parse(RepositoryPaths.Read("macos", "entitlements.plist"))
            .Root!.Element("dict")!.Elements("key").Select(k => k.Value).ToHashSet(StringComparer.Ordinal);

        Assert.All(Keys(), key => Assert.Contains(key, gui));
        Assert.True(Keys().Length < gui.Count);
    }
}
