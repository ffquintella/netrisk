using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using GUIClient.Tools.RiskIndex;
using JetBrains.Annotations;
using Model.Exceptions;
using Model.RiskIndex;
using Xunit;
using static Model.RiskIndex.RiskIndexReferenceIndicatorKeys;

namespace GUIClient.Tests.Tools.RiskIndex;

/// <summary>
/// T448 (S40 §5.2.4, S61 §5.1, §5.3, §6.6): the reference-indicator strip of the Cyber Risk Overview — each vendor reading
/// with its source and the date it was read, the vendor's level as sent, "—" for a configured source with no reading, the
/// stale mark, the "not yet official" alert in shadow, and the empty, no-access, my-scope and error states.
/// </summary>
[TestSubject(typeof(ReferenceIndicatorFormatter))]
public class ReferenceIndicatorFormatterTest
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

    private static RiskIndexReferenceIndicatorDto Cri() => Indicator(V1Cri, 46.1, 100, "Medium", parts:
    [
        Part(PartExposure, null, "high"), Part(PartAttack, 31.24, "medium"), Part(PartSecurityConfiguration, null, "LOW")
    ]);

    // --- one indicator ----------------------------------------------------------------------------------------------------

    [Fact]
    public void TestTheVisionOneCriReadsWithItsSourceCategoriesAndDate()
    {
        var item = ReferenceIndicatorFormatter.Item(Cri(), Pt, PtBr, Utc);

        Assert.Equal("Vision One · Cyber Risk Index (CRI)", item.Title);
        Assert.Equal("46,1 /100", item.ValueText);
        Assert.Equal("Médio", item.LevelText);
        Assert.Equal("Exposição: Alto · Ataque: Médio (31,2) · Configuração de segurança: Baixo", item.PartsText);
        Assert.Equal("Leitura de 05/10/2026", item.ReadAtText);
        Assert.True(item.HasReading);
        Assert.False(item.IsStale);
        Assert.Contains("Conexão: Connection A", item.Hint);
        Assert.StartsWith("Leitura do próprio fornecedor", item.Hint);
    }

    [Fact]
    public void TestTheSameReadingInEnglish()
    {
        var item = ReferenceIndicatorFormatter.Item(Cri(), En, EnUs, Utc);

        Assert.Equal(("46.1 /100", "Medium", "Read on 10/5/2026"), (item.ValueText, item.LevelText, item.ReadAtText));
        Assert.Equal("Exposure: High · Attack: Medium (31.2) · Security configuration: Low", item.PartsText);
    }

    /// <summary>S61 §2.1: the level is the vendor's, never one recomputed from the value or from the index's bands.</summary>
    [Fact]
    public void TestTheLevelIsTheVendorsAndAnUnknownSpellingReadsAsSent()
    {
        var low = ReferenceIndicatorFormatter.Item(Indicator(V1Cri, 85, 100, "low"), Pt, PtBr, Utc);
        var unknown = ReferenceIndicatorFormatter.Item(Indicator(V1Cri, 85, 100, " Elevated "), Pt, PtBr, Utc);
        var none = ReferenceIndicatorFormatter.Item(Indicator(V1Cri, 85, 100), Pt, PtBr, Utc);

        Assert.Equal("Baixo", low.LevelText);
        Assert.Equal("Elevated", unknown.LevelText);
        Assert.Null(none.LevelText);
        Assert.False(none.HasLevel);
        Assert.False(none.HasParts);
    }

    [Fact]
    public void TestAConfiguredSourceWithoutAReadingIsADashNotAZero()
    {
        var item = ReferenceIndicatorFormatter.Item(Indicator(V1Cri, null, 100), Pt, PtBr, Utc);

        Assert.Equal("—", item.ValueText);
        Assert.Equal("Sem leitura ainda", item.ReadAtText);
        Assert.False(item.HasReading);
        Assert.False(item.IsStale);
    }

    [Fact]
    public void TestAStaleReadingIsMarkedAndSaysWhy()
    {
        var item = ReferenceIndicatorFormatter.Item(Indicator(SscRating, 72, 100, "C", stale: true), Pt, PtBr, Utc);

        Assert.True(item.IsStale);
        Assert.Contains("Obsoleto: a leitura é mais antiga que duas vezes a janela de validade da fonte (2W).", item.Hint);
    }

    [Fact]
    public void TestTheAssetGroupIsNamedByItsGroup()
    {
        var named = ReferenceIndicatorFormatter.Item(Indicator(V1AssetGroup, 62, 100, "high", parts: Part(PartName, null, "Servers")),
            Pt, PtBr, Utc);
        var unnamed = ReferenceIndicatorFormatter.Item(Indicator(V1AssetGroup, 62, 100), Pt, PtBr, Utc);

        Assert.Equal("Vision One · Subíndice do grupo de ativos Servers", named.Title);
        Assert.Equal("62,0 /100", named.ValueText);
        Assert.Null(named.PartsText);
        Assert.DoesNotContain("name", named.Hint);
        Assert.Equal("Vision One · Subíndice do grupo de ativos", unnamed.Title);
    }

    [Fact]
    public void TestTheAttackIntensityIsACountBySeverity()
    {
        var item = ReferenceIndicatorFormatter.Item(Indicator(V1AttackIntensity, 1234, null, parts:
            [Part("critical", 2), Part("High", 5), Part("other", 1)]), Pt, PtBr, Utc);

        Assert.Equal("Vision One · Intensidade de ataque (Workbench)", item.Title);
        Assert.Equal("1.234 alertas em 30 dias", item.ValueText);
        Assert.Equal("crítica 2 · alta 5 · other 1", item.PartsText);
    }

    [Fact]
    public void TestTheSecurityScorecardRatingCarriesItsGradeAndFactorsInTheHint()
    {
        var item = ReferenceIndicatorFormatter.Item(Indicator(SscRating, 72, 100, "C", parts:
            [Part("Application Security", 85, "B"), Part("Network Security", null)]), Pt, PtBr, Utc);

        Assert.Equal("SecurityScorecard · Rating de segurança", item.Title);
        Assert.Equal(("72 /100", "Nota C"), (item.ValueText, item.LevelText));
        Assert.Null(item.PartsText);
        Assert.Contains("Application Security: 85 (B)", item.Hint);
        Assert.Contains("Network Security: —", item.Hint);
    }

    [Fact]
    public void TestTheAdoptionIsAPercentWithOneLinePerFeatureInTheHint()
    {
        var item = ReferenceIndicatorFormatter.Item(Indicator(V1SecurityConfig, 0.724, 1, parts: Part("Behavior Monitoring", 0.5)),
            Pt, PtBr, Utc);

        Assert.Equal("Vision One · Adoção de recursos do agente", item.Title);
        Assert.Equal("72%", item.ValueText);
        Assert.Contains("Behavior Monitoring: 50%", item.Hint);
    }

    [Fact]
    public void TestTheTenableCesUsesTheScaleTheServerSent()
    {
        Assert.Equal("Tenable · Cyber Exposure Score (CES)",
            ReferenceIndicatorFormatter.Item(Indicator(TenableCes, 512, 1000), Pt, PtBr, Utc).Title);
        Assert.Equal("512 /1000", ReferenceIndicatorFormatter.Item(Indicator(TenableCes, 512, 1000), Pt, PtBr, Utc).ValueText);
        Assert.Equal("512", ReferenceIndicatorFormatter.Item(Indicator(TenableCes, 512), Pt, PtBr, Utc).ValueText);
    }

    /// <summary>The keys are only ever appended (S61 §5.1): a key this client does not know still shows, by its key.</summary>
    [Fact]
    public void TestAKeyFromANewerServerStillShows()
    {
        var item = ReferenceIndicatorFormatter.Item(Indicator("vendor_x", 3.5, 10, parts: Part("p", 1, "ok")), Pt, PtBr, Utc);

        Assert.Equal(("vendor_x", "3,5 /10"), (item.Title, item.ValueText));
        Assert.Contains("p: 1 (ok)", item.Hint);
    }

    [Fact]
    public void TestTheReadingDayIsTheUsersDayAndAnUnzonedTimeIsUtc()
    {
        var saoPaulo = TimeZoneInfo.CreateCustomTimeZone("UTC-3", TimeSpan.FromHours(-3), "UTC-3", "UTC-3");
        var late = new DateTime(2026, 10, 5, 1, 0, 0, DateTimeKind.Unspecified);

        Assert.Equal(new DateOnly(2026, 10, 4), ReferenceIndicatorFormatter.LocalDate(late, saoPaulo));
        Assert.Equal(new DateOnly(2026, 10, 5), ReferenceIndicatorFormatter.LocalDate(late, Utc));
    }

    // --- the strip's states -----------------------------------------------------------------------------------------------

    [Fact]
    public void TestInShadowTheValuesShowUnderTheNotOfficialAlert()
    {
        var shadow = ReferenceIndicatorFormatter.FromResponse(
            new RiskIndexReferenceIndicatorsDto(RiskIndexPublicationState.Shadow, [Cri(), Indicator(SscRating, 72, 100, "C")]),
            Pt, PtBr, Utc);
        var published = ReferenceIndicatorFormatter.FromResponse(
            new RiskIndexReferenceIndicatorsDto(RiskIndexPublicationState.Published, [Cri()]), Pt, PtBr, Utc);

        Assert.Equal(ReferenceStripState.Ready, shadow.State);
        Assert.Equal([V1Cri, SscRating], shadow.Items.Select(i => i.Key));
        Assert.True(shadow.ShowsItems);
        Assert.True(shadow.ShowsUnofficialAlert);
        Assert.False(shadow.HasMessage);
        // Published, the alert is gone with nothing for the user to do (S61 §13, item 16).
        Assert.True(published.ShowsItems);
        Assert.False(published.ShowsUnofficialAlert);
    }

    [Fact]
    public void TestNoIndicatorAtTheNodeSaysWhatIsMissing()
    {
        var view = ReferenceIndicatorFormatter.FromResponse(
            new RiskIndexReferenceIndicatorsDto(RiskIndexPublicationState.Shadow, []), Pt, PtBr, Utc);

        Assert.Equal(ReferenceStripState.Empty, view.State);
        Assert.False(view.ShowsItems);
        Assert.False(view.ShowsUnofficialAlert);
        Assert.True(view.HasMessage);
        Assert.StartsWith("Nenhum indicador de referência neste nó", view.Message);
    }

    [Fact]
    public void TestMyScopeAsksToOpenAnEntity()
    {
        var view = ReferenceIndicatorFormatter.MyScope(Pt);

        Assert.Equal(ReferenceStripState.MyScope, view.State);
        Assert.True(view.IsVisible);
        Assert.Equal("Os indicadores de referência são lidos por nó: abra uma das entidades do seu escopo.", view.Message);
    }

    [Fact]
    public void TestHiddenAndLoadingShowNoReading()
    {
        Assert.False(ReferenceStripView.Hidden.IsVisible);
        Assert.True(ReferenceStripView.Loading.IsVisible);
        Assert.True(ReferenceStripView.Loading.IsLoading);
        Assert.Empty(ReferenceStripView.Loading.Items);
        Assert.False(ReferenceStripView.Loading.ShowsUnofficialAlert);
    }

    public static TheoryData<string, ReferenceStripFailure> Failures() => new()
    {
        { "forbidden", ReferenceStripFailure.NoAccess },
        { "permission", ReferenceStripFailure.NoAccess },
        { "node_not_found", ReferenceStripFailure.NoAccess },
        { "old_server", ReferenceStripFailure.Unsupported },
        { "old_server_status", ReferenceStripFailure.Unsupported },
        { "server_error", ReferenceStripFailure.Error },
        { "transport", ReferenceStripFailure.Error },
        { "wrapped_forbidden", ReferenceStripFailure.NoAccess }
    };

    private static Exception Failure(string name) => name switch
    {
        "forbidden" => new InvalidHttpRequestException("Error calling RiskIndex/Indicators", "r", "GET") { StatusCode = HttpStatusCode.Forbidden },
        "permission" => new PermissionInvalidException("risk_index_view", 1, "GetIndicators"),
        "node_not_found" => new InvalidHttpRequestException("gone", "r", "GET") { StatusCode = HttpStatusCode.NotFound, ErrorCode = RiskApiCodes.NodeNotFound },
        "old_server" => new DataNotFoundException("r", "r", new Exception("Not found")),
        "old_server_status" => new InvalidHttpRequestException("x", "r", "GET") { StatusCode = HttpStatusCode.NotFound },
        "server_error" => new InvalidHttpRequestException("boom", "r", "GET") { StatusCode = HttpStatusCode.InternalServerError },
        "transport" => new RestComunicationException("Error calling r", new HttpRequestException("refused")),
        "wrapped_forbidden" => new RestComunicationException("x",
            new InvalidHttpRequestException("x", "r", "GET") { StatusCode = HttpStatusCode.Forbidden }),
        _ => throw new ArgumentOutOfRangeException(nameof(name))
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public void TestAFailedReadIsClassifiedAlongTheExceptionChain(string failure, ReferenceStripFailure expected) =>
        Assert.Equal(expected, ReferenceIndicatorFormatter.Classify(Failure(failure)));

    [Fact]
    public void TestEachFailureShowsItsReasonAndNoReading()
    {
        var noAccess = ReferenceIndicatorFormatter.FromFailure(Failure("forbidden"), Pt);
        var oldServer = ReferenceIndicatorFormatter.FromFailure(Failure("old_server"), Pt);
        var error = ReferenceIndicatorFormatter.FromFailure(Failure("transport"), Pt);

        Assert.Equal((ReferenceStripState.NoAccess, "Você não tem acesso aos indicadores de referência deste nó."),
            (noAccess.State, noAccess.Message));
        Assert.Equal((ReferenceStripState.Empty, "O servidor não fornece indicadores de referência: ele é de uma versão anterior."),
            (oldServer.State, oldServer.Message));
        Assert.Equal((ReferenceStripState.Error, "Não foi possível carregar os indicadores de referência."), (error.State, error.Message));
        Assert.True(error.HasError);
        Assert.False(error.HasMessage);
        // The server's own transport text ("Error calling …") is never what the user reads.
        Assert.All(new[] { noAccess, oldServer, error }, v =>
        {
            Assert.Empty(v.Items);
            Assert.False(v.ShowsUnofficialAlert);
            Assert.DoesNotContain("Error calling", v.Message);
        });
    }

    [Fact]
    public void TestARefusalCodeReadsAsItsTranslation()
    {
        var refusal = new InvalidHttpRequestException("in shadow", "r", "GET")
            { StatusCode = HttpStatusCode.Forbidden, ErrorCode = RiskApiCodes.InShadow };

        var view = ReferenceIndicatorFormatter.FromFailure(refusal, Pt);

        Assert.Equal(ReferenceStripState.NoAccess, view.State);
        Assert.Equal(Pt(RiskApiErrorText.ResourceKey(RiskApiCodes.InShadow)), view.Message);
    }

    [Fact]
    public void TestEveryComputedKeyIsInTheThreeResourceFiles()
    {
        var keys = ReferenceIndicatorFormatter.ComputedKeys()
            .Concat(["RiskReferenceTitle", "RiskReferenceOutsideNote", "RiskReferenceUnofficialMSG", "RiskReferenceStale",
                "RiskOverviewRetry"])
            .ToList();
        Assert.Equal(All.Count + 3 + 4 + 6 + 13, keys.Count - 5);

        foreach (var file in RiskIndexTestText.ResourceFiles)
        {
            var texts = RiskIndexTestText.Load(file);
            var missing = keys.Where(k => !texts.TryGetValue(k, out var t) || string.IsNullOrWhiteSpace(t)).ToList();
            Assert.True(missing.Count == 0, $"{file} lacks: {string.Join(", ", missing)}");
        }
    }

    /// <summary>The strip's alert is the fixed sentence of S61 §5.1, word for word, in both languages.</summary>
    [Fact]
    public void TestTheNotOfficialAlertIsTheSpecsSentence()
    {
        Assert.Equal("Leitura do fornecedor — o índice de risco do NetRisk ainda não foi publicado; este valor não é oficial",
            Pt("RiskReferenceUnofficialMSG"));
        Assert.Equal("Vendor reading — the NetRisk risk index has not been published yet; this value is not official",
            En("RiskReferenceUnofficialMSG"));
    }
}
