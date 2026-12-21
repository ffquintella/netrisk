using System;
using System.Globalization;
using System.Linq;
using GUIClient.Tools.RiskIndex;
using JetBrains.Annotations;
using Model.RiskIndex;
using Xunit;
using static Model.RiskIndex.RiskIndexReferenceIndicatorKeys;

namespace GUIClient.Tests.Tools.RiskIndex;

/// <summary>
/// T459 (S61 §5.1, §5.2, §6.3): the main dashboard's vendor panels format their readings with the strip's formatter, in
/// the strip's words — the Vision One CRI card, the vendor series and the rows of the other indicators. Display only.
/// </summary>
[TestSubject(typeof(ReferenceIndicatorFormatter))]
public class ReferenceIndicatorVendorPanelsTest
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly CultureInfo EnUs = CultureInfo.GetCultureInfo("en-US");
    private static readonly TextLookup Pt = RiskIndexTestText.Portuguese;
    private static readonly TextLookup En = RiskIndexTestText.English;
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;
    private static readonly DateTime ReadAt = new(2026, 10, 5, 3, 0, 0, DateTimeKind.Utc);

    private static RiskIndexReferenceIndicatorDto Indicator(string key, double? value, double? scale = null, string? level = null,
        bool stale = false, string? connection = "Connection A", params RiskIndexReferenceIndicatorPartDto[] parts) =>
        new(key, value, scale, level, value is null ? null : ReadAt, stale, 1, connection, null, parts);

    private static RiskIndexReferenceIndicatorPartDto Part(string key, double? value, string? level = null) => new(key, value, level);

    private static RiskIndexReferenceIndicatorHistoryDto History(params RiskIndexReferenceIndicatorPointDto[] points) =>
        new(V1Cri, 100, 30, RiskIndexPublicationState.Shadow, points);

    private static RiskIndexReferenceIndicatorPointDto Day(int day, double? value) =>
        new(new DateOnly(2026, 10, day), value, null, value is null);

    // --- shared rules -----------------------------------------------------------------------------------------------------

    [Fact]
    public void TestAReadingIsUnofficialOnlyWhileTheIndexIsInShadow()
    {
        Assert.True(ReferenceIndicatorFormatter.IsUnofficial(RiskIndexPublicationState.Shadow));
        Assert.False(ReferenceIndicatorFormatter.IsUnofficial(RiskIndexPublicationState.Published));
    }

    /// <summary>S61 §2.1: the vendor's level in the strip's own words, its shape the only cue; an unknown one reads as sent.</summary>
    [Fact]
    public void TestAKnownLevelReadsAsTheStripsWordWithItsGlyph()
    {
        var medium = ReferenceIndicatorFormatter.VendorLevel(" MEDIUM ", Pt);
        var critical = ReferenceIndicatorFormatter.VendorLevel("critical", En);
        var grade = ReferenceIndicatorFormatter.VendorLevel(" C ", Pt);

        Assert.Equal(new ReferenceLevel("Médio", BandGlyph.ForBand(1, 4)), medium);
        Assert.Equal(ReferenceIndicatorFormatter.LevelWord("medium", Pt), medium!.Text);
        Assert.Equal(new ReferenceLevel("Critical", BandGlyph.ForBand(3, 4)), critical);
        Assert.Equal(new ReferenceLevel("C", null), grade);
        Assert.False(grade!.HasGlyph);
        Assert.Null(ReferenceIndicatorFormatter.VendorLevel(null, Pt));
        Assert.Null(ReferenceIndicatorFormatter.VendorLevel("  ", Pt));
        Assert.Throws<ArgumentNullException>(() => ReferenceIndicatorFormatter.VendorLevel("low", null!));

        var glyphs = ReferenceIndicatorFormatter.KnownLevels.Select(l => ReferenceIndicatorFormatter.VendorLevel(l, En)!.Glyph).ToList();
        Assert.DoesNotContain(null, glyphs);
        Assert.Equal(ReferenceIndicatorFormatter.KnownLevels.Count, glyphs.Distinct().Count());
    }

    [Fact]
    public void TestAValueFollowsItsScale()
    {
        Assert.Equal("46,1", ReferenceIndicatorFormatter.VendorValue(46.14, 100, PtBr));
        Assert.Equal("46", ReferenceIndicatorFormatter.VendorValue(46, 100, PtBr));
        Assert.Equal("73%", ReferenceIndicatorFormatter.VendorValue(0.734, 1, EnUs));
        Assert.Equal("1,235", ReferenceIndicatorFormatter.VendorValue(1234.5, null, EnUs));
        Assert.Equal("—", ReferenceIndicatorFormatter.VendorValue(null, 100, EnUs));
        Assert.Throws<ArgumentNullException>(() => ReferenceIndicatorFormatter.VendorValue(1, 100, null!));

        Assert.Equal("/100", ReferenceIndicatorFormatter.ScaleText(100, EnUs));
        Assert.Null(ReferenceIndicatorFormatter.ScaleText(1, EnUs));
        Assert.Null(ReferenceIndicatorFormatter.ScaleText(null, EnUs));
    }

    // --- vendor.v1cri -----------------------------------------------------------------------------------------------------

    [Fact]
    public void TestTheVisionOneCriCardKeepsTheVendorsScaleLevelAndPartOrder()
    {
        var card = ReferenceIndicatorFormatter.VisionOneCri(Indicator(V1Cri, 46.14, 100, "Medium", parts:
        [
            Part("lateral_movement", 12, "high"), Part(PartSecurityConfiguration, null, "LOW"), Part(PartAttack, 31.24, "medium"),
            Part(PartExposure, null, "high")
        ]), Pt, PtBr);

        Assert.Equal(("46,1", "/100", "Médio"), (card.ValueText, card.ScaleText, card.Level!.Text));
        Assert.Equal("Connection A", card.ConnectionName);
        Assert.False(card.IsStale);
        Assert.Null(card.StaleText);
        Assert.Equal(new[] { "Exposição", "Ataque", "Configuração de segurança", "lateral_movement" }, card.Parts.Select(p => p.Name));
        Assert.Equal(new string?[] { null, "31,2", null, "12" }, card.Parts.Select(p => p.ValueText));
        Assert.Equal(new[] { "Alto", "Médio", "Baixo", "Alto" }, card.Parts.Select(p => p.Level!.Text));
    }

    [Fact]
    public void TestACardWithoutAValueIsADashAndAStaleOneSaysSo()
    {
        var card = ReferenceIndicatorFormatter.VisionOneCri(Indicator(V1Cri, null, 100, stale: true), En, EnUs);

        Assert.Equal("—", card.ValueText);
        Assert.Null(card.ScaleText);
        Assert.False(card.HasLevel);
        Assert.True(card.IsStale);
        Assert.Equal("stale", card.StaleText);
        Assert.Empty(card.Parts);
    }

    /// <summary>S61 §5.2: a day no reading covers is a gap, never interpolated, even when the server carried a value.</summary>
    [Fact]
    public void TestTheSeriesIsDrawnOnceTwoDaysCarryAReadingWithGapsLeftOpen()
    {
        var gap = new RiskIndexReferenceIndicatorPointDto(new DateOnly(2026, 10, 6), 47, null, true);
        var series = ReferenceIndicatorFormatter.Series(History(Day(7, 48), Day(5, 46.1), gap), ReadAt, Pt, PtBr);

        Assert.True(series.HasChart);
        Assert.Null(series.StartedNote);
        Assert.Equal(100, series.ScaleMax);
        Assert.Equal(new ReferenceSeriesPoint[]
        {
            new(new DateOnly(2026, 10, 5), 46.1), new(new DateOnly(2026, 10, 6), null), new(new DateOnly(2026, 10, 7), 48)
        }, series.Points);
    }

    [Fact]
    public void TestBeforeTwoReadingsTheNoteSaysWhenTheSeriesStarted()
    {
        var one = ReferenceIndicatorFormatter.Series(History(Day(4, null), Day(3, 44)), ReadAt, Pt, PtBr);
        var none = ReferenceIndicatorFormatter.Series(null, ReadAt, Pt, PtBr);
        var nothing = ReferenceIndicatorFormatter.Series(null, null, En, EnUs);

        Assert.False(one.HasChart);
        Assert.Equal("Série registrada desde 03/10/2026: o fornecedor não guarda histórico", one.StartedNote);
        Assert.Equal(2, one.Points.Count);
        Assert.Equal("Série registrada desde 05/10/2026: o fornecedor não guarda histórico", none.StartedNote);
        Assert.Empty(none.Points);
        Assert.Null(none.ScaleMax);
        Assert.Equal("The vendor keeps no history: the series starts with the first reading", nothing.StartedNote);
    }

    // --- vendor.indicators ------------------------------------------------------------------------------------------------

    [Fact]
    public void TestTheOtherIndicatorsAreRowsInTheStripsOrderNamedByTheirSource()
    {
        var rows = ReferenceIndicatorFormatter.Rows(
        [
            Indicator("acme_score", 5, 10, connection: "Connection D"),
            Indicator(SscRating, 72, 100, "C", connection: "Connection C", parts: [Part("patching_cadence", 64, "D")]),
            Indicator(V1Cri, 46.1, 100, "Medium"),
            Indicator(TenableCes, null, 1000, connection: "Connection B"),
            Indicator(V1AssetGroup, 61, 100, "high", parts: [Part(PartName, null, "Servers")]),
            Indicator(V1AssetGroup, 38, 100, "low", parts: [Part(PartName, null, " Laptops ")]),
            Indicator(V1AttackIntensity, 15, null, parts: [Part("critical", 3), Part("high", 12)])
        ], Pt, PtBr, Utc);

        Assert.Equal(new[] { V1AssetGroup, V1AssetGroup, V1AttackIntensity, TenableCes, SscRating, "acme_score" },
            rows.Select(r => r.Key));
        Assert.Equal(new[] { "Laptops", "Servers", "Connection A", "Connection B", "Connection C", "Connection D" },
            rows.Select(r => r.Source));

        Assert.Equal(("Subíndice do grupo de ativos", "38 /100", "Baixo", "Leitura de 05/10/2026"),
            (rows[0].Name, rows[0].ValueText, rows[0].Level!.Text, rows[0].ReadText));
        Assert.False(rows[0].HasParts);
        Assert.Equal(("Intensidade de ataque (Workbench)", "15", "crítica 3 · alta 12"),
            (rows[2].Name, rows[2].ValueText, rows[2].PartsText));
        Assert.False(rows[2].HasLevel);
        Assert.Equal(("—", "Sem leitura ainda"), (rows[3].ValueText, rows[3].ReadText));
        Assert.Equal(("72 /100", new ReferenceLevel("C", null), "patching_cadence 64 (D)"),
            (rows[4].ValueText, rows[4].Level, rows[4].PartsText));
        Assert.Equal(("acme_score", "5 /10"), (rows[5].Name, rows[5].ValueText));
    }

    [Fact]
    public void TestARowIsDatedInTheUsersZoneAndMarkedWhenStale()
    {
        var minusFive = TimeZoneInfo.CreateCustomTimeZone("test-minus-5", TimeSpan.FromHours(-5), "test", "test");
        var stale = ReferenceIndicatorFormatter.Rows([Indicator(TenableCes, 512, 1000, stale: true, connection: "  ")], En, EnUs,
            minusFive).Single();
        var undated = ReferenceIndicatorFormatter.Rows(
            [new RiskIndexReferenceIndicatorDto(TenableCes, 512, 1000, null, null, false, 1, "Connection B", null, [])], En, EnUs, Utc)
            .Single();

        Assert.Equal("Read on 10/4/2026", stale.ReadText);
        Assert.Equal(("512 /1000", true, "stale"), (stale.ValueText, stale.IsStale, stale.StaleText));
        Assert.False(stale.HasSource);
        Assert.Null(undated.ReadText);
        Assert.False(undated.HasReadText);
        Assert.Null(undated.StaleText);
        Assert.Throws<ArgumentNullException>(() => ReferenceIndicatorFormatter.Rows(null!, En, EnUs, Utc));
    }

    [Fact]
    public void TestEveryKeyTheFormatterReadsIsInTheThreeResourceFiles()
    {
        var keys = ReferenceIndicatorFormatter.AllKeys;
        Assert.Superset(ReferenceIndicatorFormatter.ComputedKeys().ToHashSet(StringComparer.Ordinal),
            keys.ToHashSet(StringComparer.Ordinal));
        Assert.Contains(ReferenceIndicatorFormatter.Stale, keys);
        Assert.Contains(ReferenceIndicatorFormatter.SeriesStartedFormat, keys);
        Assert.Contains(ReferenceIndicatorFormatter.NoHistory, keys);
        Assert.Equal(keys.Count, keys.Distinct(StringComparer.Ordinal).Count());

        foreach (var file in RiskIndexTestText.ResourceFiles)
        {
            var texts = RiskIndexTestText.Load(file);
            var missing = keys.Where(k => !texts.TryGetValue(k, out var t) || string.IsNullOrWhiteSpace(t)).ToList();
            Assert.True(missing.Count == 0, $"{file} lacks: {string.Join(", ", missing)}");
            Assert.Contains("{0}", texts[ReferenceIndicatorFormatter.SeriesStartedFormat]);
        }
    }
}
