using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using GUIClient.Tools.Plugins;
using JetBrains.Annotations;
using Model.Plugins;
using Xunit;

namespace GUIClient.Tests.Tools.Plugins;

/// <summary>T618 (S79 D4.6, D4.7): the host has its own sentence for every failure, in every language it ships.</summary>
[TestSubject(typeof(PluginWindowText))]
public class PluginWindowTextTest
{
    [Theory]
    [InlineData("Localization.resx")]
    [InlineData("Localization.en-US.resx")]
    [InlineData("Localization.pt-BR.resx")]
    public void EveryComputedKeyResolvesIn(string file) => AssertDeclared(file);

    private static void AssertDeclared(string file, [CallerFilePath] string thisFile = "")
    {
        var path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", "..", "GUIClient", "Resources", file));
        var declared = XDocument.Load(path).Root!.Elements("data").Select(d => d.Attribute("name")?.Value)
            .ToHashSet(StringComparer.Ordinal);

        var missing = PluginWindowText.ComputedKeys.Concat(PluginCellFormatter.ComputedKeys).Append("PluginChartOther")
            .Append("PluginWindowTruncatedMSG").Append("PluginWindowFillFiltersMSG").Where(k => !declared.Contains(k)).ToList();

        Assert.True(missing.Count == 0, $"{file} does not declare: {string.Join(", ", missing)}");
    }

    [Fact]
    public void OnlyAnAnswerWithDataHasNoSentence()
    {
        Assert.Null(PluginWindowText.OutcomeKey(PluginQueryOutcome.Ok));
        Assert.All(Enum.GetValues<PluginQueryOutcome>().Where(o => o != PluginQueryOutcome.Ok),
            o => Assert.Contains(PluginWindowText.OutcomeKey(o)!, PluginWindowText.ComputedKeys));
        Assert.NotNull(PluginWindowText.OutcomeKey((PluginQueryOutcome)99));
    }

    [Theory]
    [InlineData(PluginQueryError.NotOffered, "PluginWindowNotOfferedMSG")]
    [InlineData(PluginQueryError.UnknownSource, "PluginWindowNotOfferedMSG")]
    [InlineData("403", "PluginWindowNotOfferedMSG")]
    [InlineData(PluginQueryError.InvalidInput, "PluginWindowInvalidInputMSG")]
    [InlineData(PluginQueryError.RateLimited, "PluginWindowRateLimitedMSG")]
    [InlineData("500", "PluginWindowUnreachableMSG")]
    [InlineData("", "PluginWindowUnreachableMSG")]
    public void ARefusalIsToldInTheHostsWords(string code, string key) => Assert.Equal(key, PluginWindowText.RefusalKey(code));
}
