using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using GUIClient.Tools.Plugins;
using JetBrains.Annotations;
using Model.Plugins;
using Xunit;

namespace GUIClient.Tests.Tools.Plugins;

/// <summary>
/// T618 (S79 D4.2): every tone and severity a plugin may send has a class, and the style sheet defines it. Avalonia ignores
/// a class nothing defines, so a missing one would draw a "danger" that looks like everything else.
/// </summary>
[TestSubject(typeof(PluginToneClassMap))]
public class PluginToneClassMapTest
{
    private static string Styles([CallerFilePath] string thisFile = "") => File.ReadAllText(Path.GetFullPath(
        Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", "..", "GUIClient", "Styles", "WindowStyles.axaml")));

    [Fact]
    public void EveryToneExceptNeutralHasADefinedIconClass()
    {
        var styles = Styles();

        Assert.All(Enum.GetValues<PluginUiTone>().Where(t => t != PluginUiTone.Neutral), tone =>
            Assert.Contains($"Selector=\"avalonia|MaterialIcon.{PluginToneClassMap.IconClass(tone)}\"", styles));
        Assert.Null(PluginToneClassMap.IconClass(PluginUiTone.Neutral));
    }

    [Fact]
    public void NoTwoTonesShareAClassOrAShape()
    {
        var tones = Enum.GetValues<PluginUiTone>();

        Assert.Equal(tones.Length, tones.Select(PluginToneClassMap.IconClass).Distinct().Count());
        Assert.Equal(tones.Length, tones.Select(PluginToneClassMap.Icon).Distinct().Count());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void EverySeverityHasADefinedPill(int severity) =>
        Assert.Contains($"Border.severity.{PluginToneClassMap.SeverityClass(severity)}\"", Styles());

    /// <summary>A value this client does not know draws as nothing special, never as a class name of the server's making.</summary>
    [Fact]
    public void AnUnknownToneOrSeverityIsNeutral()
    {
        Assert.Null(PluginToneClassMap.IconClass((PluginUiTone)99));
        Assert.Equal("s0", PluginToneClassMap.SeverityClass(99));
        Assert.Equal("s0", PluginToneClassMap.SeverityClass(-1));
    }
}
