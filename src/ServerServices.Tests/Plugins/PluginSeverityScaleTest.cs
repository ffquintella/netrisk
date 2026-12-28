using System;
using System.Linq;
using Contracts.Importers;
using JetBrains.Annotations;
using ServerServices.Findings;
using ServerServices.Importers;
using ServerServices.Plugins.Data;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// T611: the severity a plugin reads and the one it filters by come from one table, and that table says what the rest of the
/// product says (<c>SlaService.ParseSeverity</c>).
/// </summary>
[TestSubject(typeof(PluginSeverityScale))]
public class PluginSeverityScaleTest
{
    private static readonly double?[] Scores = [null, 0, 0.1, 3.9, 4, 6.9, 7, 8.9, 9, 10];

    private static readonly string?[] Raws =
        [null, "", "  ", "0", "1", "2", "3", "4", " High ", "CRITICAL", "moderate", "info", "informational", "unknown",
            "negligible", "none", "a word no scanner uses", "NormalizedSeverity"];

    [Fact]
    public void ItAgreesWithTheProductsOwnReadingOfASeverity()
    {
        foreach (var raw in Raws.Concat(SeverityMapper.CvssWords.Keys))
        foreach (var score in Scores)
            Assert.True(SlaService.ParseSeverity(raw, score) == PluginSeverityScale.Of(raw, score), $"'{raw}' at {score}");
    }

    /// <summary>
    /// A number off the scale says nothing, so the CVSS score decides. <c>SlaService.ParseSeverity</c> hands such a number back
    /// as an undefined member of the enum, which no plugin should receive.
    /// </summary>
    [Fact]
    public void ANumberOffTheScaleReadsByTheCvssScore()
    {
        Assert.Equal(NormalizedSeverity.High, PluginSeverityScale.Of("5", 7.5));
        Assert.Equal(NormalizedSeverity.None, PluginSeverityScale.Of("-1", null));
    }

    /// <summary>The filter's two halves — the spellings and the CVSS band — select exactly the values that read as that severe.</summary>
    [Fact]
    public void TheFilterSelectsWhatTheRecordSays()
    {
        foreach (var minimum in Enum.GetValues<NormalizedSeverity>().Where(s => s > NormalizedSeverity.None))
        foreach (var raw in Raws)
        foreach (var score in Scores)
        {
            var spelling = raw?.Trim().ToLowerInvariant();
            var floor = PluginSeverityScale.CvssFloor(minimum);
            var selected = spelling is not null && PluginSeverityScale.Known.Contains(spelling)
                ? PluginSeverityScale.AtLeast(minimum).Contains(spelling)
                : minimum == NormalizedSeverity.Low ? score > floor : score >= floor;

            Assert.True(selected == PluginSeverityScale.Of(raw, score) >= minimum, $"{minimum}: '{raw}' at {score}");
        }
    }
}
