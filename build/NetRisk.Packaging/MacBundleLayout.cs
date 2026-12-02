using System;
using System.Collections.Generic;
using System.Linq;

namespace NetRisk.Packaging;

/// <summary>The macOS target found something it must not package; the message says what and how to fix it.</summary>
public sealed class PackagingLayoutException : Exception
{
    public PackagingLayoutException(string message) : base(message)
    {
    }
}

/// <summary>
/// Where things go inside <c>NetRisk.app</c>, and the checks the macOS target runs on what it puts there. Pure: the
/// build hands in file listings and <c>otool</c> output, so every rule is testable without a Mac toolchain.
/// </summary>
public static class MacBundleLayout
{
    /// <summary>Where the GUI's publish output and <c>CFBundleExecutable</c> live, relative to the .app.</summary>
    public const string ExecutableDirectory = "Contents/MacOS";

    /// <summary>
    /// The stdio MCP bridge (T345): the McpBridge project's <c>AssemblyName</c>, and the name the GUI's
    /// <c>AgentBridgeLocator</c> looks for beside its own executable — which is why it goes in
    /// <see cref="ExecutableDirectory"/> and not under <c>Contents/Resources</c>, where Apple also says code must not go.
    /// </summary>
    public const string McpBridgeExecutableName = "netrisk-mcp-bridge";

    /// <summary>The bridge's own hardened-runtime entitlements, under <c>build/installers/macos</c>.</summary>
    public const string McpBridgeEntitlementsFileName = "mcp-bridge.entitlements.plist";

    public static string McpBridgeBundleRelativePath => ExecutableDirectory + "/" + McpBridgeExecutableName;

    /// <summary>Where the .pkg installs the app (<c>pkgbuild --install-location /</c> over an <c>Applications</c> root).</summary>
    public static string InstalledAppPath => "/Applications/" + PackageIdentity.ProductName + ".app";

    public static string InstalledMcpBridgePath => InstalledAppPath + "/" + McpBridgeBundleRelativePath;

    /// <summary>
    /// Picks the bridge out of the McpBridge publish output (paths relative to it). Fails when the bridge is missing —
    /// the .pkg would otherwise install NetRisk without it — and when anything but debug symbols sits beside it: only
    /// the one file is copied into the bundle, so a framework-dependent or multi-file publish would ship a bridge that
    /// cannot start.
    /// </summary>
    public static string SelectMcpBridgeExecutable(IEnumerable<string> publishedFiles)
    {
        if (publishedFiles is null)
            throw new ArgumentNullException(nameof(publishedFiles));

        var files = publishedFiles.Select(f => f.Replace('\\', '/')).ToList();

        if (!files.Contains(McpBridgeExecutableName, StringComparer.Ordinal))
            throw new PackagingLayoutException(
                $"The McpBridge publish output has no '{McpBridgeExecutableName}'" +
                (files.Count == 0 ? " (it is empty)" : " (found: " + string.Join(", ", files.OrderBy(f => f, StringComparer.Ordinal)) + ")") +
                "; refusing to build a NetRisk.app without its MCP bridge.");

        var strays = files
            .Where(f => f != McpBridgeExecutableName && !f.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.Ordinal)
            .ToList();

        if (strays.Count > 0)
            throw new PackagingLayoutException(
                $"The McpBridge publish output is not a single self-contained file (also found: {string.Join(", ", strays)}). " +
                $"Only '{McpBridgeExecutableName}' is copied into the bundle, so it would not start; publish it with " +
                "SelfContained and PublishSingleFile.");

        return McpBridgeExecutableName;
    }

    /// <summary>
    /// Entitlements for a nested Mach-O, signed before the bundle; null means the hardened runtime alone. Dylibs and
    /// helpers such as <c>createdump</c> need nothing, and the main executable takes <c>entitlements.plist</c> when the
    /// bundle is signed. The bridge is a second CoreCLR host: under the hardened runtime without
    /// <c>com.apple.security.cs.allow-jit</c> it dies at start with "Failed to create CoreCLR, HRESULT: 0x80070008".
    /// </summary>
    public static string? NestedEntitlementsFileName(string bundleRelativePath)
    {
        if (string.IsNullOrWhiteSpace(bundleRelativePath))
            throw new ArgumentException("The path must not be empty.", nameof(bundleRelativePath));

        return string.Equals(bundleRelativePath.Replace('\\', '/').TrimStart('/'), McpBridgeBundleRelativePath,
            StringComparison.Ordinal)
            ? McpBridgeEntitlementsFileName
            : null;
    }

    /// <summary>
    /// The libraries an <c>otool -L</c> listing of an executable links that a plain Mac lacks: anything outside
    /// <c>/usr/lib</c> and <c>/System/Library</c> not relative to the binary (<c>@rpath</c>, <c>@loader_path</c>,
    /// <c>@executable_path</c>). Homebrew's source-built SDK links its runtime packs to Homebrew's brotli and zstd, so a
    /// bridge published from them starts only where Homebrew is — and nowhere once signed (library validation).
    /// </summary>
    /// <exception cref="PackagingLayoutException">The listing names no library: not a Mach-O executable.</exception>
    public static IReadOnlyList<string> NonPortableDependencies(string otoolListing)
    {
        var libraries = (otoolListing ?? string.Empty)
            .Split('\n')
            .Where(line => line.Length > 0 && char.IsWhiteSpace(line[0]) && line.Trim().Length > 0)
            .Select(line =>
            {
                var entry = line.Trim();
                var details = entry.IndexOf(" (compatibility version", StringComparison.Ordinal);
                return details >= 0 ? entry[..details] : entry;
            })
            .ToList();

        // Every Mach-O executable links libSystem, so an empty list means otool was not looking at one.
        if (libraries.Count == 0)
            throw new PackagingLayoutException(
                "otool listed no linked libraries, so the file is not a Mach-O executable: " +
                (string.IsNullOrWhiteSpace(otoolListing) ? "(no output)" : otoolListing.Trim()));

        return libraries
            .Where(library => !IsSystemOrBundleRelative(library))
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Fails the build when <paramref name="otoolListing"/> links anything <see cref="NonPortableDependencies"/> reports.</summary>
    public static void RequirePortable(string binaryDescription, string otoolListing)
    {
        var nonPortable = NonPortableDependencies(otoolListing);
        if (nonPortable.Count == 0)
            return;

        throw new PackagingLayoutException(
            $"{binaryDescription} links libraries a Mac without this build host's extras does not have: " +
            string.Join(", ", nonPortable) + ". It was published from runtime packs that are not Microsoft's " +
            "(a source-built SDK such as Homebrew's); publish against the NuGet runtime packs instead.");
    }

    private static bool IsSystemOrBundleRelative(string library) =>
        library.StartsWith("/usr/lib/", StringComparison.Ordinal)
        || library.StartsWith("/System/Library/", StringComparison.Ordinal)
        || library.StartsWith("@rpath/", StringComparison.Ordinal)
        || library.StartsWith("@loader_path/", StringComparison.Ordinal)
        || library.StartsWith("@executable_path/", StringComparison.Ordinal);
}
