using System;
using System.Linq;
using JetBrains.Annotations;
using Model.RiskIndex;
using ServerServices.RiskIndex.Read;
using Xunit;
using static Model.RiskIndex.RiskIndexReferenceIndicatorKeys;

namespace ServerServices.Tests.RiskIndex;

/// <summary>
/// M71 (S61 §5.1–§5.2; T448, T449): the pure half of the reference indicators — the tolerant reading of each vendor
/// payload into parts (the Vision One CRI shape was never observed against a live tenant, so every accepted spelling is
/// pinned), the staleness rule, and the daily expansion of piecewise-constant readings whose gaps are never interpolated.
/// </summary>
[TestSubject(typeof(RiskIndexReferenceIndicatorReader))]
public class RiskIndexReferenceIndicatorReaderTest
{
    // --- Vision One CRI parts ---------------------------------------------------------------------------------------------

    [Fact]
    public void TestTheCriPartsReadTheRootStatusObjectsInTheVendorsOrder()
    {
        const string details = """
            { "riskCategoryLevel": "medium",
              "securityConfigurationStatus": { "level": "low", "score": 12 },
              "attackStatus": "high",
              "exposureStatus": { "riskLevel": "medium", "riskScore": 55.5 } }
            """;

        var parts = RiskIndexReferenceIndicatorReader.CriParts(details);

        Assert.Equal([PartExposure, PartAttack, PartSecurityConfiguration], parts.Select(p => p.Key));
        Assert.Equal((55.5, "medium"), (parts[0].Value!.Value, parts[0].Level));
        Assert.Equal(("high", (double?)null), (parts[1].Level, parts[1].Value));
        Assert.Equal((12d, "low"), (parts[2].Value!.Value, parts[2].Level));
    }

    [Fact]
    public void TestTheCriPartsFallBackToTheCategoryLevelObjectAndIgnoreCase()
    {
        const string details = """
            { "RiskCategoryLevel": { "ExposureLevel": "High", "attack": { "status": "low" }, "securityConfigurationRiskLevel": 7 } }
            """;

        var parts = RiskIndexReferenceIndicatorReader.CriParts(details);

        Assert.Equal([PartExposure, PartAttack, PartSecurityConfiguration], parts.Select(p => p.Key));
        Assert.Equal("High", parts[0].Level);
        Assert.Equal("low", parts[1].Level);
        Assert.Equal((7d, (string?)null), (parts[2].Value!.Value, parts[2].Level));
    }

    [Fact]
    public void TestTheCriPartsReadABareNumberAsAValueAndANumericString()
    {
        var parts = RiskIndexReferenceIndicatorReader.CriParts("""{ "exposure": 40, "attack": { "riskIndex": "33.5" } }""");

        Assert.Equal([(PartExposure, 40d), (PartAttack, 33.5)], parts.Select(p => (p.Key, p.Value!.Value)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1, 2]")]
    [InlineData("""{ "riskCategoryLevel": "medium", "createdDateTime": "2026-10-01T00:00:00Z" }""")]
    [InlineData("""{ "exposureStatus": { "unrelated": true }, "attackStatus": null }""")]
    public void TestAnUnrecognisedCriPayloadHasNoPartsAndNeverFails(string? details) =>
        Assert.Empty(RiskIndexReferenceIndicatorReader.CriParts(details));

    [Fact]
    public void TestVendorTextIsTrimmedAndBounded()
    {
        var level = new string('x', 300);

        var part = Assert.Single(RiskIndexReferenceIndicatorReader.CriParts($$"""{ "exposureStatus": "  {{level}}  " }"""));

        Assert.Equal(RiskIndexReferenceIndicatorReader.MaxText, part.Level!.Length);
    }

    // --- the other payloads -----------------------------------------------------------------------------------------------

    [Fact]
    public void TestTheSecurityConfigurationPartsAreOnePerFeature()
    {
        const string details = """
            [ { "feature": "Endpoint sensor", "adoptionRate": 0.75 }, { "featureName": "Vulnerability assessment", "rate": "0.5" },
              { "adoptionRate": 0.9 }, "noise" ]
            """;

        var parts = RiskIndexReferenceIndicatorReader.SecurityConfigParts(details);

        Assert.Equal([("Endpoint sensor", 0.75), ("Vulnerability assessment", 0.5)], parts.Select(p => (p.Key, p.Value!.Value)));
        Assert.Empty(RiskIndexReferenceIndicatorReader.SecurityConfigParts("""{ "feature": "x" }"""));
    }

    [Fact]
    public void TestTheAttackIntensityPartsAreTheSeveritiesMostSevereFirst()
    {
        const string details = """
            { "windowDays": 30, "total": 19, "bySeverity": { "low": 5, "zeta": 1, "Critical": 2, "medium": 3, "high": 8, "bad": "x" },
              "byDay": [ { "day": "2026-10-01", "count": 3 } ] }
            """;

        var parts = RiskIndexReferenceIndicatorReader.AttackIntensityParts(details);

        Assert.Equal([("Critical", 2d), ("high", 8d), ("medium", 3d), ("low", 5d), ("zeta", 1d)], parts.Select(p => (p.Key, p.Value!.Value)));
        Assert.Empty(RiskIndexReferenceIndicatorReader.AttackIntensityParts("""{ "total": 4 }"""));
    }

    [Fact]
    public void TestTheAssetGroupCarriesItsNameAsTheLevelOfANamePart()
    {
        var part = Assert.Single(RiskIndexReferenceIndicatorReader.AssetGroupParts("""{ "name": "Group A", "assetCount": 12, "mappingId": 3 }"""));

        Assert.Equal((PartName, (double?)null, "Group A"), (part.Key, part.Value, part.Level));
        Assert.Empty(RiskIndexReferenceIndicatorReader.AssetGroupParts("""{ "assetCount": 12 }"""));
    }

    // --- staleness --------------------------------------------------------------------------------------------------------

    [Fact]
    public void TestAReadingIsStaleOnlyAfterTwiceItsValidityWindow()
    {
        var asOf = new DateTime(2026, 10, 5, 12, 0, 0, DateTimeKind.Utc);

        Assert.False(RiskIndexReferenceIndicatorReader.IsStale(asOf.AddDays(-14), asOf, 7));
        Assert.True(RiskIndexReferenceIndicatorReader.IsStale(asOf.AddDays(-14).AddSeconds(-1), asOf, 7));
        Assert.False(RiskIndexReferenceIndicatorReader.IsStale(asOf.AddDays(-59), asOf, 30));
        Assert.True(RiskIndexReferenceIndicatorReader.IsStale(asOf.AddDays(-3), asOf, 0)); // W is at least one day
        Assert.False(RiskIndexReferenceIndicatorReader.IsStale(null, asOf, 7));
    }

    // --- the daily expansion ----------------------------------------------------------------------------------------------

    private static DateTime At(int day, int hour = 5) => new(2026, 10, day, hour, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void TestTheExpansionMarksEveryUncoveredDayAsAGapWithoutAValue()
    {
        RiskIndexReferenceIndicatorReader.Segment[] segments =
        [
            new(At(2), At(3), 40, "medium"),
            new(At(6), At(6), 70, "high")
        ];

        var points = RiskIndexReferenceIndicatorReader.Expand(segments, new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 7));

        Assert.Equal(7, points.Count);
        Assert.Equal([true, false, false, true, true, false, true], points.Select(p => p.IsGap));
        Assert.Equal([null, 40d, 40d, null, null, 70d, null], points.Select(p => p.Value));
        Assert.All(points.Where(p => p.IsGap), p => Assert.Null(p.Level));
        Assert.Equal(new DateOnly(2026, 10, 7), points[^1].Date);
    }

    [Fact]
    public void TestOnADayTwoReadingsShareTheOneThatStartedLastWins()
    {
        RiskIndexReferenceIndicatorReader.Segment[] segments =
        [
            new(At(1), At(3, 4), 40, "medium"),
            new(At(3, 6), At(4), 55, "high")
        ];

        var points = RiskIndexReferenceIndicatorReader.Expand(segments, new DateOnly(2026, 10, 3), new DateOnly(2026, 10, 4));

        Assert.Equal([55d, 55d], points.Select(p => p.Value));
    }

    [Fact]
    public void TestAReadingWithoutAValueIsAGap()
    {
        var points = RiskIndexReferenceIndicatorReader.Expand([new RiskIndexReferenceIndicatorReader.Segment(At(1), At(2), null, "n/a")],
            new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 2));

        Assert.All(points, p => Assert.Equal((true, (double?)null, (string?)null), (p.IsGap, p.Value, p.Level)));
    }

    [Fact]
    public void TestNoReadingAtAllIsAWindowOfGaps() =>
        Assert.All(RiskIndexReferenceIndicatorReader.Expand([], new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 30)),
            p => Assert.True(p.IsGap));
}
