using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using JetBrains.Annotations;
using Material.Icons;
using Model.Plugins;
using Xunit;

namespace GUIClient.Tests.Tools.Plugins;

/// <summary>
/// T617 (S79 D4.3): the icons a plugin may pick exist, and none of them is one the host's own screens draw, so a plugin's
/// item cannot dress up as a host module or action. Read from the client's source as text, as
/// <c>LocalizationCoverageTest</c> does, so a new host icon that collides fails here.
/// </summary>
[TestSubject(typeof(PluginUiIcons))]
public class PluginIconAllowlistTest
{
    /// <summary>Compared by value: two names may be one icon.</summary>
    private static MaterialIconKind Kind(string name) => Enum.Parse<MaterialIconKind>(name);

    private static string ClientDirectory([CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", "..", "GUIClient"));

    /// <summary>Every icon the client names, outside the plugin files themselves.</summary>
    private static Dictionary<MaterialIconKind, string> HostIcons()
    {
        var root = ClientDirectory();
        var used = new Dictionary<MaterialIconKind, string>();
        var patterns = new Dictionary<string, Regex>
        {
            ["*.axaml"] = new(@"\bKind=""(?<icon>[A-Za-z0-9]+)"""), ["*.cs"] = new(@"\bMaterialIconKind\.(?<icon>[A-Za-z0-9]+)")
        };

        foreach (var (files, pattern) in patterns)
        foreach (var file in Directory.EnumerateFiles(root, files, SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file);
            if (relative.Split(Path.DirectorySeparatorChar) is ["bin" or "obj", ..] ||
                relative.StartsWith(Path.Combine("Tools", "Plugins"), StringComparison.Ordinal)) continue;

            foreach (Match match in pattern.Matches(File.ReadAllText(file)))
                if (Enum.TryParse<MaterialIconKind>(match.Groups["icon"].Value, out var kind))
                    used.TryAdd(kind, relative);
        }

        return used;
    }

    [Fact]
    public void EveryAllowedIconExists()
    {
        Assert.InRange(PluginUiIcons.Allowed.Count, 30, 50);
        Assert.All(PluginUiIcons.Allowed.Append(PluginUiIcons.Fallback),
            name => Assert.True(Enum.IsDefined(typeof(MaterialIconKind), name), $"{name} is not a MaterialIconKind"));
    }

    [Fact]
    public void NoAllowedIconIsOneTheHostUses()
    {
        var host = HostIcons();
        Assert.Contains(Kind("Home"), host.Keys);
        Assert.True(host.Count > 50, "The scan found too few icons to prove anything.");

        var shared = PluginUiIcons.Allowed.Where(name => host.ContainsKey(Kind(name)))
            .Select(name => $"{name} (used in {host[Kind(name)]})").ToList();

        Assert.True(shared.Count == 0, "A plugin could dress up as the host with: " + string.Join(", ", shared));
    }

    [Theory]
    [InlineData("Radar", "Radar")]
    [InlineData("Home", PluginUiIcons.Fallback)]
    [InlineData(null, PluginUiIcons.Fallback)]
    public void AnythingElseFallsBack(string? asked, string drawn) => Assert.Equal(drawn, PluginUiIcons.Resolve(asked));
}
