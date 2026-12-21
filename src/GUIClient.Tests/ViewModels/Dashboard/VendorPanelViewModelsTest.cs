using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Models.Dashboard;
using GUIClient.Tests.Tools.Dashboard;
using GUIClient.Tests.Tools.RiskIndex;
using GUIClient.Tools.Dashboard;
using GUIClient.Tools.RiskIndex;
using GUIClient.ViewModels.Dashboard.RiskIndex;
using JetBrains.Annotations;
using Model.Exceptions;
using Model.RiskIndex;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;
using static GUIClient.Tests.Tools.Dashboard.DashboardTestSupport;
using C = GUIClient.Tools.Dashboard.DashboardPanelCatalog;
using K = Model.RiskIndex.RiskIndexReferenceIndicatorKeys;

namespace GUIClient.Tests.ViewModels.Dashboard;

/// <summary>
/// T459 (S61 §5.1, §5.2, §5.6, §6.3, §6.6): the <c>vendor.v1cri</c> and <c>vendor.indicators</c> panels — what each shows
/// from a reading, the CRI's own series or the note that the vendor keeps no history, nothing of a previous reading after
/// an empty answer, and every state of §6.6 once hosted, the "not yet official" alert in shadow included.
/// </summary>
[TestSubject(typeof(VisionOneCriPanelViewModel))]
public class VendorPanelViewModelsTest : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTime ReadAt = new(2026, 11, 30, 3, 0, 0, DateTimeKind.Utc);
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    private readonly List<DashboardReadCache> _caches = [];
    private readonly IRiskIndexService _index = Substitute.For<IRiskIndexService>();

    public void Dispose() => _caches.ForEach(c => c.Dispose());

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string E(string key) => RiskIndexTestText.English(key) ?? throw new InvalidOperationException(key);

    private DashboardPanelLoad Load(string type, params (string Key, string Value)[] settings)
    {
        // A cache per load: two loads at the same tick must both reach the service, as two ticks would.
        var descriptor = C.Find(type)!;
        var cache = new DashboardReadCache();
        _caches.Add(cache);
        return new DashboardPanelLoad(Panel("p1", type, descriptor.DefaultSize.ColSpan, descriptor.DefaultSize.RowSpan, settings),
            descriptor, Now, cache);
    }

    private static RiskIndexReferenceIndicatorDto Reading(double? value = 57.9, int connection = 7, string? name = "Connection A",
        bool stale = false) =>
        new(K.V1Cri, value, 100, value is null ? null : "medium", value is null ? null : ReadAt, stale, connection, name, null,
        [
            new RiskIndexReferenceIndicatorPartDto(K.PartAttack, null, "high"),
            new RiskIndexReferenceIndicatorPartDto(K.PartExposure, 61, "medium"),
            new RiskIndexReferenceIndicatorPartDto(K.PartSecurityConfiguration, null, "low")
        ]);

    private static RiskIndexReferenceIndicatorDto Other(string key, double? value, string? level = null, string? name = "Connection B") =>
        new(key, value, key == K.TenableCes ? 1000 : null, level, value is null ? null : ReadAt, false, 9, name, null, []);

    private void IndicatorsAre(RiskIndexPublicationState publication, params RiskIndexReferenceIndicatorDto[] indicators) =>
        _index.GetIndicatorsAsync(Arg.Any<string?>(), Arg.Any<DateOnly?>(), Arg.Any<CancellationToken>())
            .Returns(new RiskIndexReferenceIndicatorsDto(publication, indicators));

    private void HistoryIs(params (int Day, double? Value)[] points) =>
        _index.GetIndicatorHistoryAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<int>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(new RiskIndexReferenceIndicatorHistoryDto(K.V1Cri, 100, 30, RiskIndexPublicationState.Published,
                points.Select(p => new RiskIndexReferenceIndicatorPointDto(new DateOnly(2026, 11, p.Day), p.Value, null, p.Value is null))
                    .ToList()));

    private RecordingCriPanel NewCriPanel() => new(_index);

    /// <summary>The Vision One panel with its chart hook recorded, as the desktop's chart subclass overrides it.</summary>
    private sealed class RecordingCriPanel(IRiskIndexService service)
        : VisionOneCriPanelViewModel(service, RiskIndexTestText.English, Culture)
    {
        public List<ReferenceSeries?> Drawn { get; } = [];

        protected override void OnSeriesChanged(ReferenceSeries? series) => Drawn.Add(series);
    }

    // --- vendor.v1cri ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestWithoutAConnectionThePanelIsEmptyAndAsksToChooseOne()
    {
        using var panel = NewCriPanel();

        var data = await panel.LoadAsync(Load(C.VendorV1Cri), Token);

        Assert.False(data.HasData);
        Assert.Equal(DashboardVendorReads.ChooseConnectionKey, data.EmptyReasonKey);
        Assert.False(panel.HasCard);
        Assert.Null(panel.Series);
        Assert.Empty(panel.Parts);
        Assert.Equal([null], panel.Drawn);
        await _index.DidNotReceiveWithAnyArgs().GetIndicatorsAsync(default, default, default);
    }

    [Fact]
    public async Task TestAReadingShowsTheVendorsValueLevelCategoriesAndConnection()
    {
        IndicatorsAre(RiskIndexPublicationState.Published, Reading(), Reading(30, connection: 8, name: "Connection Z"));
        HistoryIs((29, 55), (30, 57.9));
        using var panel = NewCriPanel();

        var data = await panel.LoadAsync(Load(C.VendorV1Cri, ("connection", "7")), Token);

        Assert.True(data.HasData);
        Assert.False(data.IsUnofficial);
        Assert.Equal(new DateTimeOffset(ReadAt), data.AsOf);
        Assert.True(panel.HasCard);
        Assert.Equal("57.9", panel.Card!.ValueText);
        Assert.Equal("/100", panel.Card.ScaleText);
        Assert.Equal(E("RiskReference_Level_medium"), panel.Card.Level!.Text);
        Assert.True(panel.Card.Level.HasGlyph);
        Assert.Equal([E("RiskReferencePart_exposure"), E("RiskReferencePart_attack"), E("RiskReferencePart_security_configuration")],
            panel.Parts.Select(p => p.Name));
        Assert.Equal("61", panel.Parts[0].ValueText);
        Assert.True(panel.HasConnectionName);
        Assert.Equal("Connection A", panel.Card.ConnectionName);
    }

    [Fact]
    public async Task TestTwoReadingsDrawTheCrisOwnSeriesWithItsGapsOpen()
    {
        IndicatorsAre(RiskIndexPublicationState.Published, Reading());
        HistoryIs((28, 50), (29, null), (30, 57.9));
        using var panel = NewCriPanel();

        await panel.LoadAsync(Load(C.VendorV1Cri, ("connection", "7"), ("windowDays", "30")), Token);

        Assert.True(panel.HasChart);
        Assert.False(panel.HasSeriesNote);
        var drawn = Assert.Single(panel.Drawn);
        Assert.Same(panel.Series, drawn);
        Assert.Equal([50, null, 57.9], drawn!.Points.Select(p => p.Value));
        Assert.Equal(100, drawn.ScaleMax);
        await _index.Received(1).GetIndicatorHistoryAsync(K.V1Cri, null, 30, 7, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TestBeforeTwoReadingsThePanelSaysWhenTheSeriesStartedAndThatTheVendorKeepsNoHistory()
    {
        IndicatorsAre(RiskIndexPublicationState.Published, Reading());
        HistoryIs((29, null), (30, 57.9));
        using var panel = NewCriPanel();

        var data = await panel.LoadAsync(Load(C.VendorV1Cri, ("connection", "7")), Token);

        Assert.True(data.HasData);
        Assert.False(panel.HasChart);
        Assert.True(panel.HasSeriesNote);
        Assert.Equal(string.Format(Culture, E(ReferenceIndicatorFormatter.SeriesStartedFormat),
            new DateOnly(2026, 11, 30).ToString("d", Culture)), panel.SeriesNote);
    }

    [Theory]
    [InlineData(RiskIndexPublicationState.Shadow, true)]
    [InlineData(RiskIndexPublicationState.Published, false)]
    public async Task TestTheReadingIsMarkedUnofficialOnlyWhileTheIndexIsInShadow(RiskIndexPublicationState publication,
        bool unofficial)
    {
        IndicatorsAre(publication, Reading());
        HistoryIs((30, 57.9));
        using var panel = NewCriPanel();

        var data = await panel.LoadAsync(Load(C.VendorV1Cri, ("connection", "7")), Token);

        Assert.True(data.HasData);
        Assert.Equal(unofficial, data.IsUnofficial);
    }

    [Fact]
    public async Task TestAnEmptyAnswerLeavesNothingOfThePreviousReading()
    {
        IndicatorsAre(RiskIndexPublicationState.Published, Reading());
        HistoryIs((29, 55), (30, 57.9));
        using var panel = NewCriPanel();
        await panel.LoadAsync(Load(C.VendorV1Cri, ("connection", "7")), Token);
        var raised = new List<string?>();
        panel.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        IndicatorsAre(RiskIndexPublicationState.Published); // the connection was removed or left the user's scope
        var data = await panel.LoadAsync(Load(C.VendorV1Cri, ("connection", "7")), Token);

        Assert.False(data.HasData);
        Assert.Equal(DashboardVendorReads.ConnectionUnavailableKey, data.EmptyReasonKey);
        Assert.False(panel.HasCard);
        Assert.False(panel.HasChart);
        Assert.Empty(panel.Parts);
        Assert.Null(panel.Drawn[^1]);
        Assert.Contains(nameof(VisionOneCriPanelViewModel.HasCard), raised);
        Assert.Contains(nameof(VisionOneCriPanelViewModel.HasChart), raised);
    }

    [Fact]
    public async Task TestAFailedReadIsThrownForTheHostToShowAndKeepsNoHalfReading()
    {
        _index.GetIndicatorsAsync(Arg.Any<string?>(), Arg.Any<DateOnly?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new RestComunicationException("down", new HttpRequestException("down", null, HttpStatusCode.BadGateway)));
        using var panel = NewCriPanel();

        await Assert.ThrowsAsync<RestComunicationException>(() => panel.LoadAsync(Load(C.VendorV1Cri, ("connection", "7")), Token));

        Assert.False(panel.HasCard);
        Assert.Empty(panel.Drawn);
    }

    // --- vendor.indicators -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestTheOtherIndicatorsAreRowsWithoutTheVisionOneCri()
    {
        IndicatorsAre(RiskIndexPublicationState.Published, Reading(), Other(K.TenableCes, 640, name: "Connection T"),
            Other(K.SscRating, 81, "B", "Connection S"));
        var panel = new ReferenceIndicatorsPanelViewModel(_index, RiskIndexTestText.English, Culture, TimeZoneInfo.Utc);

        var data = await panel.LoadAsync(Load(C.VendorIndicators, ("node", "org")), Token);

        Assert.True(data.HasData);
        Assert.Equal([K.TenableCes, K.SscRating], panel.Rows.Select(r => r.Key));
        Assert.Equal("640 /1000", panel.Rows[0].ValueText);
        Assert.Equal("Connection T", panel.Rows[0].Source);
        Assert.Equal("B", panel.Rows[1].Level!.Text);
        Assert.False(panel.Rows[1].Level!.HasGlyph);
        await _index.Received(1).GetIndicatorsAsync("org", null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TestOnlyTheVisionOneCriMeansNoOtherReadingAndClearsTheRows()
    {
        IndicatorsAre(RiskIndexPublicationState.Shadow, Other(K.TenableCes, 640));
        var panel = new ReferenceIndicatorsPanelViewModel(_index, RiskIndexTestText.English, Culture, TimeZoneInfo.Utc);
        await panel.LoadAsync(Load(C.VendorIndicators, ("node", "org")), Token);
        Assert.Single(panel.Rows);

        IndicatorsAre(RiskIndexPublicationState.Shadow, Reading());
        var data = await panel.LoadAsync(Load(C.VendorIndicators, ("node", "org")), Token);

        Assert.False(data.HasData);
        Assert.True(data.IsUnofficial);
        Assert.Equal(DashboardVendorReads.NoIndicatorsKey, data.EmptyReasonKey);
        Assert.Empty(panel.Rows);
    }

    // --- hosted: the states of §6.6 ---------------------------------------------------------------------------------------

    public static TheoryData<string, string> HostedStates() => new()
    {
        { "shadow", "ready+unofficial" },
        { "published", "ready" },
        { "choose", "empty:" + DashboardVendorReads.ChooseConnectionKey },
        { "forbidden", "noaccess" },
        { "down", "error" },
        { "old server", "empty:" + DashboardHostTexts.ServerUnsupported }
    };

    [Theory]
    [MemberData(nameof(HostedStates))]
    public async Task TestEachVendorPanelShowsTheHostsStateForWhatItsReadGot(string answer, string expected)
    {
        var refusal = answer switch
        {
            "forbidden" => new InvalidHttpRequestException("refused", "/RiskIndex/Indicators", "GET") { StatusCode = HttpStatusCode.Forbidden },
            "down" => new RestComunicationException("down", new HttpRequestException("down", null, HttpStatusCode.InternalServerError)),
            "old server" => (Exception)new InvalidHttpRequestException("gone", "/RiskIndex/Indicators", "GET") { StatusCode = HttpStatusCode.NotFound },
            _ => null
        };
        if (refusal is null)
            IndicatorsAre(answer == "shadow" ? RiskIndexPublicationState.Shadow : RiskIndexPublicationState.Published,
                Reading(), Other(K.TenableCes, 640));
        else
            _index.GetIndicatorsAsync(Arg.Any<string?>(), Arg.Any<DateOnly?>(), Arg.Any<CancellationToken>()).ThrowsAsync(refusal);
        HistoryIs((30, 57.9));

        using var host = new DashboardHost(new DashboardHostOptions
        {
            Text = RiskIndexTestText.English, Culture = Culture, Clock = new DashboardClock(),
            CreateContent = (panel, _) => panel.Type == C.VendorV1Cri
                ? NewCriPanel()
                : new ReferenceIndicatorsPanelViewModel(_index, RiskIndexTestText.English, Culture, TimeZoneInfo.Utc)
        });
        var connection = answer == "choose" ? Array.Empty<(string, string)>() : [("connection", "7")];
        host.Start(User(IndexView), Layout(Panel("v1", C.VendorV1Cri, 4, 1, connection),
            Panel("v2", C.VendorIndicators, 6, 1, ("node", "org"))));

        await host.RefreshAsync();

        var slot = host.Slots.Single(s => s.Id == "v1");
        Assert.Equal(expected, Describe(slot));
        if (answer == "shadow")
        {
            Assert.Equal(E(DashboardHostTexts.Unofficial), slot.StrUnofficial);
            Assert.True(host.Slots.Single(s => s.Id == "v2").IsUnofficial);
        }

        if (answer != "choose") Assert.Equal(expected, Describe(host.Slots.Single(s => s.Id == "v2")));
    }

    private static string Describe(DashboardPanelSlot slot) => slot.Status.State switch
    {
        DashboardPanelState.Ready => slot.IsUnofficial ? "ready+unofficial" : "ready",
        DashboardPanelState.Empty => "empty:" + slot.Status.MessageKey,
        DashboardPanelState.NoAccess => "noaccess",
        DashboardPanelState.Error => "error",
        var other => other.ToString()
    };
}
