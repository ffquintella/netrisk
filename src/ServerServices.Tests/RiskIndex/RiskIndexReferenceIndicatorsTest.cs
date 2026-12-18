using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Model.RiskIndex;
using ServerServices.Integrations.Connectors;
using ServerServices.RiskIndex.Read;
using ServerServices.Tests.ServiceTests;
using Xunit;
using static Model.RiskIndex.RiskIndexReferenceIndicatorKeys;

namespace ServerServices.Tests.RiskIndex;

/// <summary>
/// M71 (S61 §5.1, §5.2, §10; T448, T449): <c>GetIndicatorsAsync</c> and <c>GetIndicatorHistoryAsync</c> over stored vendor
/// readings — the latest reading up to the day, staleness, the "configured, no reading" row, the node rule under the
/// caller's scope (an empty answer, never a 403), the shadow exemption for a viewer, nothing secret in the response, and the
/// daily history with its gaps, refusals and ambiguity. Readings are placed relative to today: the history ends today.
/// </summary>
[TestSubject(typeof(RiskIndexReadService))]
public class RiskIndexReferenceIndicatorsTest : InMemoryServiceTestBase
{
    private const int Unit = 10, Other = 12;
    private const string Secret = "SECRET-MARKER", RawDetail = "DETAILS-MARKER", Host = "api.example.test";

    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);
    private static readonly DateTime T0 = Today.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

    /// <summary>A viewer holding risk_index_view alone: the shadow pilot refuses it every value of the index.</summary>
    private static readonly RiskIndexCaller Viewer = new(2, false, new HashSet<string> { RiskIndexPermissions.View });

    private IRiskIndexReadService Service => GetService<IRiskIndexReadService>();

    public RiskIndexReferenceIndicatorsTest()
    {
        SeedUnscoped(ctx =>
        {
            ctx.TrendMicroConnections.AddRange(
                V1(1, "Tenant A", Unit, workbench: true),
                V1(2, "Tenant B", null, workbench: false),
                V1(3, "Tenant C", Unit, workbench: true, enabled: false));
            // Tenable connection 1 (the plugin store, the default engine) shares Vision One connection 1's id and has no CES
            // reading: it must not borrow V1's rows.
            ctx.IntegrationConnections.Add(new IntegrationConnection
            {
                Id = 1, Kind = ConnectorIntegrationKinds.TenableVm, PluginName = "tenable", Name = "Scanner A", EntityId = Unit,
                Enabled = true, SettingsJson = $$"""{ "baseUrl": "https://{{Host}}" }""", CreatedAt = T0.AddYears(-1)
            });
            ctx.SecurityScorecardConnections.Add(new SecurityScorecardConnection
            {
                Id = 1, Name = "Domain A", Domain = "app.example.com", EncryptedApiToken = Secret, EntityId = Unit, Enabled = true,
                CreatedAt = T0.AddYears(-1)
            });

            ctx.VendorScores.AddRange(
                // CRI of Tenant A: 60 until 13 days ago, a two-day gap, then 41 since 10 days ago.
                Score(1, VendorScoreSource.V1Cri, Unit, 60, 100, "high", T0.AddDays(-40), T0.AddDays(-13), Cri("high")),
                Score(2, VendorScoreSource.V1Cri, Unit, 41, 100, "medium", T0.AddDays(-10), T0, Cri("medium")),
                Score(3, VendorScoreSource.V1AttackIntensity, Unit, 12, 0, null, T0.AddDays(-20), T0.AddDays(-20),
                    """{ "windowDays": 30, "total": 12, "bySeverity": { "low": 5, "critical": 1, "high": 6 } }"""),
                Group(4, "g-1", Unit, 30, "Group One", T0.AddDays(-5), T0),
                Group(5, "g-2", Other, 50, "Group Two", T0.AddDays(-5), T0),
                Score(6, VendorScoreSource.V1Cri, null, 70, 100, "high", T0.AddDays(-3), T0, Cri("high"), connection: 2));

            ctx.SecurityScorecardFactors.AddRange(
                new SecurityScorecardFactor { Id = 1, ConnectionId = 1, FactorName = "overall", Score = 90, Grade = "A", IsOverall = true, CapturedAt = T0.AddDays(-60) },
                new SecurityScorecardFactor { Id = 2, ConnectionId = 1, FactorName = "overall", Score = 72, Grade = "C", IsOverall = true, CapturedAt = T0.AddDays(-1) },
                new SecurityScorecardFactor { Id = 3, ConnectionId = 1, FactorName = "patching_cadence", Score = 60, Grade = "D", CapturedAt = T0.AddDays(-1) },
                new SecurityScorecardFactor { Id = 4, ConnectionId = 1, FactorName = "dns_health", Score = 95, Grade = "A", CapturedAt = T0.AddDays(-1) },
                new SecurityScorecardFactor { Id = 5, ConnectionId = 1, FactorName = "dns_health", Score = 10, Grade = "F", CapturedAt = T0.AddDays(-60) });
        });
    }

    private static TrendMicroConnection V1(int id, string name, int? entity, bool workbench, bool enabled = true) => new()
    {
        Id = id, Name = name, Region = "us", BaseUrl = $"https://{Host}", EncryptedApiKey = Secret, EntityId = entity, Enabled = enabled,
        SyncPosture = true, SyncWorkbenchAlerts = workbench, CreatedAt = T0.AddYears(-1)
    };

    private static string Cri(string exposure) =>
        $$"""{ "riskCategoryLevel": "{{exposure}}", "exposureStatus": { "riskLevel": "{{exposure}}", "riskScore": 55 }, "attackStatus": "low", "note": "{{RawDetail}}" }""";

    private static VendorScore Score(long id, VendorScoreSource source, int? entity, double value, double scale, string? level,
        DateTime first, DateTime last, string? details, int connection = 1) => new()
    {
        Id = id, Source = source, ConnectionId = connection, ObjectKind = VendorScoreObjectKind.Tenant, ExternalRef = "tenant",
        EntityId = entity, Value = value, ScaleMax = scale, Level = level, Details = details, FirstCapturedAt = first,
        LastCapturedAt = last, CreatedAt = first
    };

    private static VendorScore Group(long id, string reference, int entity, double value, string name, DateTime first, DateTime last)
    {
        var group = Score(id, VendorScoreSource.V1AssetGroup, entity, value, 100, null, first, last,
            $$"""{ "name": "{{name}}", "assetCount": 4, "mappingId": 9 }""");
        group.ObjectKind = VendorScoreObjectKind.AssetGroup;
        group.ExternalRef = reference;
        return group;
    }

    private void Publish() =>
        SeedUnscoped(ctx => ctx.Settings.Add(new Setting { Name = RiskIndexSettingKeys.Publication, Value = "published" }));

    private static string Key(int entity) => RiskIndexNodeKey.ForEntity(entity).ToString();

    // --- GET /RiskIndex/Indicators -------------------------------------------------------------------------------------

    [Fact]
    public async Task TestAnEntityNodeListsItsConnectionsLatestReadingsInOrder()
    {
        var read = await Service.GetIndicatorsAsync(Key(Unit), null, Viewer);

        Assert.Equal(RiskIndexPublicationState.Shadow, read.Publication);
        Assert.Equal([V1Cri, V1AssetGroup, V1SecurityConfig, V1AttackIntensity, SscRating], read.Indicators.Select(i => i.Key));

        var cri = read.Indicators[0];
        Assert.Equal((41d, 100d, "medium", false, 1, "Tenant A", (int?)Unit),
            (cri.Value!.Value, cri.ScaleMax!.Value, cri.Level, cri.IsStale, cri.ConnectionId!.Value, cri.ConnectionName, cri.EntityId));
        Assert.Equal([PartExposure, PartAttack], cri.Parts.Select(p => p.Key));
        Assert.True(cri.ReadAtUtc <= DateTime.UtcNow);

        var group = read.Indicators[1];
        Assert.Equal((30d, "Group One"), (group.Value!.Value, Assert.Single(group.Parts).Level));
    }

    [Fact]
    public async Task TestAConfiguredSourceWithoutAReadingHasNoValueAndAnOldOneIsStale()
    {
        var read = await Service.GetIndicatorsAsync(Key(Unit), null, Viewer);

        var adoption = read.Indicators.Single(i => i.Key == V1SecurityConfig);
        Assert.Equal(((double?)null, 1d, (DateTime?)null, false), (adoption.Value, adoption.ScaleMax!.Value, adoption.ReadAtUtc, adoption.IsStale));
        Assert.Empty(adoption.Parts);

        var attacks = read.Indicators.Single(i => i.Key == V1AttackIntensity);
        Assert.Equal((12d, (double?)null, true), (attacks.Value!.Value, attacks.ScaleMax, attacks.IsStale));
        Assert.Equal(["critical", "high", "low"], attacks.Parts.Select(p => p.Key));
    }

    [Fact]
    public async Task TestTheSecurityScorecardRatingCarriesTheFactorsOfItsOwnCapture()
    {
        var ssc = (await Service.GetIndicatorsAsync(Key(Unit), null, Viewer)).Indicators.Single(i => i.Key == SscRating);

        Assert.Equal((72d, "C", T0.AddDays(-1), "Domain A"), (ssc.Value!.Value, ssc.Level, ssc.ReadAtUtc!.Value, ssc.ConnectionName));
        Assert.Equal([("dns_health", 95d), ("patching_cadence", 60d)], ssc.Parts.Select(p => (p.Key, p.Value!.Value)));
    }

    [Fact]
    public async Task TestAPastDayReadsTheReadingCurrentThen()
    {
        var day = Today.AddDays(-15);

        var read = await Service.GetIndicatorsAsync(Key(Unit), day, Viewer);

        var cri = read.Indicators.Single(i => i.Key == V1Cri);
        Assert.Equal((60d, "high"), (cri.Value!.Value, cri.Level));
        Assert.Equal(day.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddSeconds(-1), cri.ReadAtUtc);
        Assert.Equal(90d, read.Indicators.Single(i => i.Key == SscRating).Value);
        // Five days old on that day: inside twice its window, so not stale then (it is stale today).
        var attacks = read.Indicators.Single(i => i.Key == V1AttackIntensity);
        Assert.Equal((12d, false), (attacks.Value!.Value, attacks.IsStale));
        Assert.DoesNotContain(read.Indicators, i => i.Key == V1AssetGroup); // the group's readings began later
    }

    [Fact]
    public async Task TestADisabledConnectionAndATenableConnectionWithoutACesReadingAreAbsent()
    {
        var read = await Service.GetIndicatorsAsync(Key(Unit), null, Viewer);

        Assert.DoesNotContain(read.Indicators, i => i.ConnectionName == "Tenant C");
        Assert.DoesNotContain(read.Indicators, i => i.Key == TenableCes);
    }

    [Fact]
    public async Task TestATenableCesReadingIsListedOnceItExists()
    {
        SeedUnscoped(ctx => ctx.VendorScores.Add(Score(20, VendorScoreSource.TenableCes, Unit, 650, 1000, "medium",
            T0.AddDays(-2), T0, null)));

        var ces = (await Service.GetIndicatorsAsync(Key(Unit), null, Viewer)).Indicators.Single(i => i.Key == TenableCes);

        Assert.Equal((650d, 1000d, "Scanner A"), (ces.Value!.Value, ces.ScaleMax!.Value, ces.ConnectionName));
    }

    [Fact]
    public async Task TestTheOrganizationHoldsEveryTenantButOnlyTheGroupsMappedToNoEntity()
    {
        var read = await Service.GetIndicatorsAsync(RiskIndexNodeKey.Organization, null, Viewer);

        Assert.Equal([("Tenant A", 41d), ("Tenant B", 70d)],
            read.Indicators.Where(i => i.Key == V1Cri).Select(i => (i.ConnectionName!, i.Value!.Value)));
        Assert.DoesNotContain(read.Indicators, i => i.Key == V1AssetGroup);
    }

    [Fact]
    public async Task TestAGroupBelongsToTheNodeOfItsOwnEntityNotItsConnections()
    {
        ScopeTo(Other);

        var read = await Service.GetIndicatorsAsync(Key(Other), null, Viewer);

        var group = Assert.Single(read.Indicators);
        Assert.Equal((V1AssetGroup, 50d, (int?)Other), (group.Key, group.Value!.Value, group.EntityId));
    }

    [Fact]
    public async Task TestAScopedCallerReadsItsEntityByDefaultAndNothingOutsideItsScope()
    {
        ScopeTo(Unit);

        var byDefault = await Service.GetIndicatorsAsync(null, null, Viewer);
        var organization = await Service.GetIndicatorsAsync(RiskIndexNodeKey.Organization, null, Viewer);
        var elsewhere = await Service.GetIndicatorsAsync(Key(Other), null, Viewer);

        Assert.Equal([V1Cri, V1AssetGroup, V1SecurityConfig, V1AttackIntensity, SscRating], byDefault.Indicators.Select(i => i.Key));
        Assert.Equal("Group One", byDefault.Indicators[1].Parts[0].Level);
        Assert.Empty(organization.Indicators);
        Assert.Empty(elsewhere.Indicators);
        Assert.Equal(RiskIndexPublicationState.Shadow, organization.Publication);
    }

    [Theory]
    [InlineData("scope")]
    [InlineData("u")]
    [InlineData("e:10;c:devices")]
    [InlineData("s:V1-DEV")]
    public async Task TestAnIntersectionOrAPseudoNodeHasNoIndicators(string node) =>
        Assert.Empty((await Service.GetIndicatorsAsync(node, null, Viewer)).Indicators);

    [Fact]
    public async Task TestAMalformedNodeIsRefused()
    {
        var refusal = await Assert.ThrowsAsync<RiskIndexException>(() => Service.GetIndicatorsAsync("e:not-a-number", null, Viewer));

        Assert.Equal((400, RiskIndexErrors.InvalidNode), (refusal.Status, refusal.Code));
    }

    [Fact]
    public async Task TestOncePublishedTheIndicatorsSaySo()
    {
        Publish();

        Assert.Equal(RiskIndexPublicationState.Published, (await Service.GetIndicatorsAsync(Key(Unit), null, Viewer)).Publication);
    }

    [Fact]
    public async Task TestTheResponseCarriesNoCredentialUrlOrRawDetails()
    {
        var indicators = JsonSerializer.Serialize(await Service.GetIndicatorsAsync(RiskIndexNodeKey.Organization, null, Viewer));
        var history = JsonSerializer.Serialize(await Service.GetIndicatorHistoryAsync(V1Cri, Key(Unit), 30, null, Viewer));

        foreach (var json in new[] { indicators, history })
        {
            Assert.DoesNotContain(Secret, json);
            Assert.DoesNotContain(RawDetail, json);
            Assert.DoesNotContain(Host, json);
        }
    }

    // --- GET /RiskIndex/Indicators/History -----------------------------------------------------------------------------

    [Fact]
    public async Task TestTheHistoryExpandsTheReadingsDailyAndNeverFillsAGap()
    {
        var history = await Service.GetIndicatorHistoryAsync(V1Cri, Key(Unit), 30, null, Viewer);

        Assert.Equal((V1Cri, 30, 100d, RiskIndexPublicationState.Shadow), (history.Key, history.WindowDays, history.ScaleMax!.Value,
            history.Publication));
        Assert.Equal(30, history.Points.Count);
        Assert.Equal((Today.AddDays(-29), Today), (history.Points[0].Date, history.Points[^1].Date));
        foreach (var point in history.Points)
        {
            var age = Today.DayNumber - point.Date.DayNumber;
            var expected = age <= 10 ? 41d : age >= 13 ? 60d : (double?)null;
            Assert.Equal((expected, expected is null), (point.Value, point.IsGap));
        }
    }

    [Fact]
    public async Task TestAYearOfHistoryOpensWithGapsBeforeTheFirstReading()
    {
        var history = await Service.GetIndicatorHistoryAsync(V1Cri, Key(Unit), 365, null, Viewer);

        Assert.Equal(365, history.Points.Count);
        Assert.All(history.Points.Where(p => p.Date < Today.AddDays(-40)), p => Assert.True(p.IsGap));
        Assert.Equal(60d, history.Points.Single(p => p.Date == Today.AddDays(-40)).Value);
    }

    [Fact]
    public async Task TestTheRatingHistoryHasAPointPerCaptureAndGapsBetween()
    {
        var history = await Service.GetIndicatorHistoryAsync(SscRating, Key(Unit), 90, null, Viewer);

        Assert.Equal([(Today.AddDays(-60), 90d, "A"), (Today.AddDays(-1), 72d, "C")],
            history.Points.Where(p => !p.IsGap).Select(p => (p.Date, p.Value!.Value, p.Level!)));
        Assert.Equal(88, history.Points.Count(p => p.IsGap));
    }

    [Fact]
    public async Task TestAnAssetGroupsHistoryIsReadAtItsEntitysNode()
    {
        var history = await Service.GetIndicatorHistoryAsync(V1AssetGroup, Key(Unit), 30, null, Viewer);

        Assert.Equal([30d], history.Points.Where(p => !p.IsGap).Select(p => p.Value!.Value).Distinct());
        Assert.Equal(6, history.Points.Count(p => !p.IsGap));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("V1_CRI")]
    [InlineData("icr")]
    public async Task TestAnUnknownIndicatorIsRefused(string? key)
    {
        var refusal = await Assert.ThrowsAsync<RiskIndexException>(() => Service.GetIndicatorHistoryAsync(key, Key(Unit), 30, null, Viewer));

        Assert.Equal((400, RiskIndexErrors.InvalidIndicator), (refusal.Status, refusal.Code));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(180)]
    [InlineData(366)]
    public async Task TestAWindowOtherThan30Or90Or365DaysIsRefused(int days)
    {
        var refusal = await Assert.ThrowsAsync<RiskIndexException>(() => Service.GetIndicatorHistoryAsync(V1Cri, Key(Unit), days, null, Viewer));

        Assert.Equal((400, RiskIndexErrors.UnsupportedWindow), (refusal.Status, refusal.Code));
    }

    [Fact]
    public async Task TestOutsideTheScopeTheHistoryIsEmptyNotRefused()
    {
        ScopeTo(Other);

        var history = await Service.GetIndicatorHistoryAsync(V1Cri, Key(Unit), 30, null, Viewer);
        var organization = await Service.GetIndicatorHistoryAsync(V1Cri, RiskIndexNodeKey.Organization, 30, null, Viewer);

        Assert.Empty(history.Points);
        Assert.Empty(organization.Points);
    }

    [Fact]
    public async Task TestAnIndicatorWithoutASeriesAtTheNodeHasNoPoints()
    {
        Assert.Empty((await Service.GetIndicatorHistoryAsync(TenableCes, Key(Unit), 30, null, Viewer)).Points);
        Assert.Empty((await Service.GetIndicatorHistoryAsync(V1Cri, Key(Other), 30, null, Viewer)).Points);
    }

    [Fact]
    public async Task TestTwoConnectionsAtOneNodeAreAmbiguousUntilOneIsNamed()
    {
        SeedUnscoped(ctx =>
        {
            ctx.TrendMicroConnections.Add(V1(4, "Tenant D", Unit, workbench: false));
            ctx.VendorScores.Add(Score(30, VendorScoreSource.V1Cri, Unit, 20, 100, "low", T0.AddDays(-2), T0, null, connection: 4));
        });

        var refusal = await Assert.ThrowsAsync<RiskIndexException>(() => Service.GetIndicatorHistoryAsync(V1Cri, Key(Unit), 30, null, Viewer));
        var first = await Service.GetIndicatorHistoryAsync(V1Cri, Key(Unit), 30, 1, Viewer);
        var fourth = await Service.GetIndicatorHistoryAsync(V1Cri, Key(Unit), 30, 4, Viewer);

        Assert.Equal((409, RiskIndexErrors.IndicatorAmbiguous), (refusal.Status, refusal.Code));
        Assert.Equal(41d, first.Points[^1].Value);
        Assert.Equal(20d, fourth.Points[^1].Value);
    }

    [Fact]
    public async Task TestTheOrganizationsTwoTenantsAreAmbiguousToo()
    {
        var refusal = await Assert.ThrowsAsync<RiskIndexException>(() =>
            Service.GetIndicatorHistoryAsync(V1Cri, RiskIndexNodeKey.Organization, 30, null, Viewer));

        Assert.Equal(RiskIndexErrors.IndicatorAmbiguous, refusal.Code);
        Assert.Equal(70d, (await Service.GetIndicatorHistoryAsync(V1Cri, RiskIndexNodeKey.Organization, 30, 2, Viewer)).Points[^1].Value);
    }
}
