using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Models.Dashboard;
using GUIClient.Tests.Tools.RiskIndex;
using GUIClient.Tools.Dashboard;
using GUIClient.Tools.RiskIndex;
using GUIClient.ViewModels.Dashboard.RiskIndex;
using JetBrains.Annotations;
using Model.RiskIndex;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;
using C = GUIClient.Tools.Dashboard.DashboardPanelCatalog;

namespace GUIClient.Tests.ViewModels.Dashboard;

/// <summary>
/// T459 (S61 §5.1, §5.2, §6.3): the vendor panels' reads — the connection and window a panel is configured with, the one
/// <c>/RiskIndex/Indicators</c> read both panels share, the empty states with their reasons, the "not yet official"
/// qualifier and the Vision One connection the default layout starts on.
/// </summary>
[TestSubject(typeof(DashboardVendorReads))]
public class DashboardVendorReadsTest : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTime ReadAt = new(2026, 11, 30, 3, 0, 0, DateTimeKind.Utc);

    private readonly DashboardReadCache _cache = new();
    private readonly IRiskIndexService _index = Substitute.For<IRiskIndexService>();

    public void Dispose() => _cache.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private DashboardPanelLoad Load(string type, params (string Key, string Value)[] settings)
    {
        var descriptor = C.Find(type)!;
        var values = settings.ToDictionary(s => s.Key, s => s.Value);
        return new DashboardPanelLoad(new DashboardPanel("p-" + type, type, descriptor.DefaultSize, values), descriptor, Now, _cache);
    }

    private static RiskIndexReferenceIndicatorDto Indicator(string key = RiskIndexReferenceIndicatorKeys.V1Cri, double? value = 42,
        int? connection = 7, string? name = "Connection A", DateTime? readAt = null) =>
        new(key, value, 100, "medium", value is null ? null : readAt ?? ReadAt, false, connection, name, null, []);

    private static RiskIndexReferenceIndicatorsDto Indicators(RiskIndexPublicationState publication,
        params RiskIndexReferenceIndicatorDto[] indicators) => new(publication, indicators);

    private static RiskIndexReferenceIndicatorHistoryDto History(
        RiskIndexPublicationState publication = RiskIndexPublicationState.Shadow) =>
        new(RiskIndexReferenceIndicatorKeys.V1Cri, 100, 90, publication,
            [new RiskIndexReferenceIndicatorPointDto(new DateOnly(2026, 11, 30), 42, "medium", false)]);

    private void IndicatorsAre(RiskIndexReferenceIndicatorsDto answer) =>
        _index.GetIndicatorsAsync(Arg.Any<string?>(), Arg.Any<DateOnly?>(), Arg.Any<CancellationToken>()).Returns(answer);

    private void HistoryIs(RiskIndexReferenceIndicatorHistoryDto answer) =>
        _index.GetIndicatorHistoryAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<int>(), Arg.Any<int?>(),
            Arg.Any<CancellationToken>()).Returns(answer);

    // --- the panel's own settings -------------------------------------------------------------------------------------

    [Fact]
    public void TestTheConnectionIsTheOneThePanelIsConfiguredWith()
    {
        Assert.Equal(7, DashboardVendorReads.Connection(Load(C.VendorV1Cri, ("connection", "7"))));
    }

    [Fact]
    public void TestAPanelWithoutAConnectionNamesNone()
    {
        Assert.Null(DashboardVendorReads.Connection(Load(C.VendorV1Cri)));
        Assert.Null(DashboardVendorReads.Connection(Load(C.VendorIndicators)));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-3")]
    [InlineData("07")]
    [InlineData("conn")]
    [InlineData("")]
    public void TestAConnectionThatIsNotAnIdNamesNone(string stored)
    {
        Assert.Null(DashboardVendorReads.Connection(Load(C.VendorV1Cri, ("connection", stored))));
    }

    [Theory]
    [InlineData("30", 30)]
    [InlineData("90", 90)]
    [InlineData("365", 365)]
    public void TestTheWindowIsOneOfTheThreeTheRouteAccepts(string stored, int expected)
    {
        Assert.Equal(expected, DashboardVendorReads.Window(Load(C.VendorV1Cri, ("windowDays", stored))));
    }

    [Theory]
    [InlineData("7")]
    [InlineData("abc")]
    [InlineData("")]
    public void TestAWindowTheRouteDoesNotAcceptIsTheDefault(string stored)
    {
        Assert.Equal(DashboardVendorReads.DefaultWindow, DashboardVendorReads.Window(Load(C.VendorV1Cri, ("windowDays", stored))));
    }

    [Fact]
    public void TestAPanelWithoutAWindowSettingHasTheDefault()
    {
        Assert.Equal(90, DashboardVendorReads.Window(Load(C.VendorIndicators)));
    }

    // --- the Vision One CRI ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestWithoutAConnectionThePanelAsksToChooseOneAndReadsNothing()
    {
        var read = await DashboardVendorReads.VisionOneCriAsync(Load(C.VendorV1Cri), _index, Token);

        Assert.Null(read.Indicator);
        Assert.Null(read.History);
        Assert.False(read.Data.HasData);
        Assert.Equal(DashboardVendorReads.ChooseConnectionKey, read.Data.EmptyReasonKey);
        await _index.DidNotReceiveWithAnyArgs().GetIndicatorsAsync(default, default, default);
        await _index.DidNotReceiveWithAnyArgs().GetIndicatorHistoryAsync(default!, default, default, default, default);
    }

    [Fact]
    public async Task TestAReadingAndItsSeriesAreDatedByTheReadingNotByTheTick()
    {
        IndicatorsAre(Indicators(RiskIndexPublicationState.Published, Indicator()));
        HistoryIs(History(RiskIndexPublicationState.Published));

        var read = await DashboardVendorReads.VisionOneCriAsync(Load(C.VendorV1Cri, ("connection", "7"), ("windowDays", "365")),
            _index, Token);

        Assert.Equal(42, read.Indicator!.Value);
        Assert.NotNull(read.History);
        Assert.True(read.Data.HasData);
        Assert.False(read.Data.IsUnofficial);
        Assert.Equal(new DateTimeOffset(ReadAt, TimeSpan.Zero), read.Data.AsOf);
        await _index.Received(1).GetIndicatorHistoryAsync(RiskIndexReferenceIndicatorKeys.V1Cri, null, 365, 7, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TestAReadingWithoutADateIsDatedByTheTick()
    {
        var noDate = Indicator() with { ReadAtUtc = null };
        IndicatorsAre(Indicators(RiskIndexPublicationState.Published, noDate));
        HistoryIs(History(RiskIndexPublicationState.Published));

        var read = await DashboardVendorReads.VisionOneCriAsync(Load(C.VendorV1Cri, ("connection", "7")), _index, Token);

        Assert.True(read.Data.HasData);
        Assert.Equal(Now, read.Data.AsOf);
    }

    [Theory]
    [InlineData(RiskIndexPublicationState.Shadow, RiskIndexPublicationState.Published, true)]
    [InlineData(RiskIndexPublicationState.Published, RiskIndexPublicationState.Shadow, true)]
    [InlineData(RiskIndexPublicationState.Published, RiskIndexPublicationState.Published, false)]
    public async Task TestEitherAnswerStillInShadowKeepsTheNotYetOfficialAlert(RiskIndexPublicationState indicators,
        RiskIndexPublicationState history, bool unofficial)
    {
        IndicatorsAre(Indicators(indicators, Indicator()));
        HistoryIs(History(history));

        var read = await DashboardVendorReads.VisionOneCriAsync(Load(C.VendorV1Cri, ("connection", "7")), _index, Token);

        Assert.Equal(unofficial, read.Data.IsUnofficial);
    }

    [Fact]
    public async Task TestAConnectionTheServerNoLongerListsSaysSoAndKeepsTheAlert()
    {
        IndicatorsAre(Indicators(RiskIndexPublicationState.Shadow, Indicator(connection: 8)));

        var read = await DashboardVendorReads.VisionOneCriAsync(Load(C.VendorV1Cri, ("connection", "7")), _index, Token);

        Assert.Null(read.Indicator);
        Assert.False(read.Data.HasData);
        Assert.True(read.Data.IsUnofficial);
        Assert.Equal(DashboardVendorReads.ConnectionUnavailableKey, read.Data.EmptyReasonKey);
        await _index.DidNotReceiveWithAnyArgs().GetIndicatorHistoryAsync(default!, default, default, default, default);
    }

    [Fact]
    public async Task TestAnotherVendorsReadingOfTheSameConnectionIdIsNotTheVisionOneCri()
    {
        IndicatorsAre(Indicators(RiskIndexPublicationState.Published, Indicator(RiskIndexReferenceIndicatorKeys.TenableCes)));

        var read = await DashboardVendorReads.VisionOneCriAsync(Load(C.VendorV1Cri, ("connection", "7")), _index, Token);

        Assert.Equal(DashboardVendorReads.ConnectionUnavailableKey, read.Data.EmptyReasonKey);
        Assert.False(read.Data.IsUnofficial);
    }

    [Fact]
    public async Task TestAConnectionWithoutAReadingYetSaysSoAndDoesNotReadTheSeries()
    {
        IndicatorsAre(Indicators(RiskIndexPublicationState.Shadow, Indicator(value: null)));

        var read = await DashboardVendorReads.VisionOneCriAsync(Load(C.VendorV1Cri, ("connection", "7")), _index, Token);

        Assert.Null(read.Indicator);
        Assert.False(read.Data.HasData);
        Assert.True(read.Data.IsUnofficial);
        Assert.Equal(DashboardVendorReads.NoReadingKey, read.Data.EmptyReasonKey);
        await _index.DidNotReceiveWithAnyArgs().GetIndicatorHistoryAsync(default!, default, default, default, default);
    }

    [Fact]
    public async Task TestAFailedReadIsNotHidden()
    {
        _index.GetIndicatorsAsync(Arg.Any<string?>(), Arg.Any<DateOnly?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("boom"));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            DashboardVendorReads.VisionOneCriAsync(Load(C.VendorV1Cri, ("connection", "7")), _index, Token));
    }

    [Fact]
    public async Task TestAFailedSeriesReadIsNotHidden()
    {
        IndicatorsAre(Indicators(RiskIndexPublicationState.Shadow, Indicator()));
        _index.GetIndicatorHistoryAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<int>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("boom"));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            DashboardVendorReads.VisionOneCriAsync(Load(C.VendorV1Cri, ("connection", "7")), _index, Token));
    }

    // --- the other indicators --------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestTheOtherIndicatorsLeaveOutTheVisionOneCriWhichHasAPanelOfItsOwn()
    {
        IndicatorsAre(Indicators(RiskIndexPublicationState.Shadow, Indicator(), Indicator(RiskIndexReferenceIndicatorKeys.TenableCes, 700)));

        var read = await DashboardVendorReads.OtherIndicatorsAsync(Load(C.VendorIndicators), _index, Token);

        Assert.Equal([RiskIndexReferenceIndicatorKeys.TenableCes], read.Indicators.Select(i => i.Key));
        Assert.True(read.Data.HasData);
        Assert.True(read.Data.IsUnofficial);
        Assert.Equal(Now, read.Data.AsOf);
    }

    [Fact]
    public async Task TestThePublishedIndexDropsTheAlertOfTheOtherIndicators()
    {
        IndicatorsAre(Indicators(RiskIndexPublicationState.Published, Indicator(RiskIndexReferenceIndicatorKeys.TenableCes, 700)));

        var read = await DashboardVendorReads.OtherIndicatorsAsync(Load(C.VendorIndicators), _index, Token);

        Assert.False(read.Data.IsUnofficial);
    }

    [Theory]
    [InlineData(RiskIndexPublicationState.Shadow, true)]
    [InlineData(RiskIndexPublicationState.Published, false)]
    public async Task TestWithNothingButTheVisionOneCriThePanelIsEmpty(RiskIndexPublicationState publication, bool unofficial)
    {
        IndicatorsAre(Indicators(publication, Indicator()));

        var read = await DashboardVendorReads.OtherIndicatorsAsync(Load(C.VendorIndicators), _index, Token);

        Assert.Empty(read.Indicators);
        Assert.False(read.Data.HasData);
        Assert.Equal(unofficial, read.Data.IsUnofficial);
        Assert.Equal(DashboardVendorReads.NoIndicatorsKey, read.Data.EmptyReasonKey);
    }

    [Fact]
    public async Task TestTheOtherIndicatorsReadTheNodeThePanelIsConfiguredWith()
    {
        IndicatorsAre(Indicators(RiskIndexPublicationState.Published));

        await DashboardVendorReads.OtherIndicatorsAsync(Load(C.VendorIndicators, ("node", "e:3")), _index, Token);

        await _index.Received(1).GetIndicatorsAsync("e:3", null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TestBothPanelsOfATickShareOneIndicatorsRead()
    {
        IndicatorsAre(Indicators(RiskIndexPublicationState.Published, Indicator(), Indicator(RiskIndexReferenceIndicatorKeys.TenableCes, 700)));
        HistoryIs(History(RiskIndexPublicationState.Published));

        await DashboardVendorReads.VisionOneCriAsync(Load(C.VendorV1Cri, ("connection", "7")), _index, Token);
        await DashboardVendorReads.OtherIndicatorsAsync(Load(C.VendorIndicators), _index, Token);

        await _index.Received(1).GetIndicatorsAsync(null, null, Arg.Any<CancellationToken>());
    }

    // --- the Vision One connection the default starts on -----------------------------------------------------------------

    [Fact]
    public async Task TestTheConnectionTheDefaultStartsOnIsTheFirstVisionOneOneWithAReading()
    {
        IndicatorsAre(Indicators(RiskIndexPublicationState.Shadow,
            Indicator(RiskIndexReferenceIndicatorKeys.TenableCes, 700, connection: 2),
            Indicator(value: null, connection: 3),
            Indicator(connection: null),
            Indicator(connection: 0),
            Indicator(connection: 9),
            Indicator(connection: 11)));

        Assert.Equal("9", await DashboardVendorReads.VisionOneConnectionAsync(_index, Token));
    }

    [Fact]
    public async Task TestWithoutAVisionOneReadingTheUserHasNoConnection()
    {
        IndicatorsAre(Indicators(RiskIndexPublicationState.Shadow, Indicator(value: null)));

        Assert.Null(await DashboardVendorReads.VisionOneConnectionAsync(_index, Token));
    }

    [Fact]
    public async Task TestTheResolverAsksTheIndexServiceOfTheContainer()
    {
        IndicatorsAre(Indicators(RiskIndexPublicationState.Shadow, Indicator(connection: 5)));
        var services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(IRiskIndexService)).Returns(_index);

        var resolve = DashboardVendorReads.VisionOneConnection(services);

        Assert.Equal("5", await resolve(null, Token));
    }

    [Fact]
    public async Task TestAContainerWithoutTheIndexServiceFailsWhenTheResolverRuns()
    {
        var resolve = DashboardVendorReads.VisionOneConnection(Substitute.For<IServiceProvider>());

        await Assert.ThrowsAsync<InvalidOperationException>(() => resolve(null, Token));
    }

    // --- the connections the edit bar offers -----------------------------------------------------------------------------

    [Fact]
    public async Task TestTheChoicesAreTheVisionOneConnectionsByNameInTheOrderOfTheirLabels()
    {
        IndicatorsAre(Indicators(RiskIndexPublicationState.Shadow,
            Indicator(connection: 3, name: "beta"),
            Indicator(connection: 1, name: "Alpha"),
            Indicator(connection: 3, name: "beta again"),
            Indicator(RiskIndexReferenceIndicatorKeys.TenableCes, 700, connection: 4, name: "Other vendor"),
            Indicator(connection: null, name: "No id"),
            Indicator(connection: 0, name: "Zero id")));

        var choices = await DashboardVendorReads.ConnectionChoicesAsync(_index, id => "Connection " + id, Token);

        Assert.Equal([("1", "Alpha"), ("3", "beta")], choices.Select(c => (c.Value, c.Label)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task TestAConnectionWithoutANameIsLabelledByItsId(string? name)
    {
        IndicatorsAre(Indicators(RiskIndexPublicationState.Shadow, Indicator(connection: 12, name: name)));

        var choices = await DashboardVendorReads.ConnectionChoicesAsync(_index, id => "Connection " + id, Token);

        Assert.Equal([("12", "Connection 12")], choices.Select(c => (c.Value, c.Label)));
    }

    [Fact]
    public async Task TestWithoutVisionOneConnectionsThereIsNothingToChoose()
    {
        IndicatorsAre(Indicators(RiskIndexPublicationState.Shadow));

        Assert.Empty(await DashboardVendorReads.ConnectionChoicesAsync(_index, id => id, Token));
    }

    // --- guards and text -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestEveryReadRefusesANullArgument()
    {
        var load = Load(C.VendorV1Cri);
        Assert.Throws<ArgumentNullException>(() => DashboardVendorReads.Connection(null!));
        Assert.Throws<ArgumentNullException>(() => DashboardVendorReads.Window(null!));
        Assert.Throws<ArgumentNullException>(() => { _ = DashboardVendorReads.IndicatorsAsync(null!, _index, null, Token); });
        Assert.Throws<ArgumentNullException>(() => { _ = DashboardVendorReads.IndicatorsAsync(load, null!, null, Token); });
        await Assert.ThrowsAsync<ArgumentNullException>(() => DashboardVendorReads.VisionOneCriAsync(null!, _index, Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => DashboardVendorReads.VisionOneCriAsync(load, null!, Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => DashboardVendorReads.OtherIndicatorsAsync(null!, _index, Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => DashboardVendorReads.OtherIndicatorsAsync(load, null!, Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => DashboardVendorReads.VisionOneConnectionAsync(null!, Token));
        Assert.Throws<ArgumentNullException>(() => DashboardVendorReads.VisionOneConnection(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => DashboardVendorReads.ConnectionChoicesAsync(null!, id => id, Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => DashboardVendorReads.ConnectionChoicesAsync(_index, null!, Token));
    }

    [Fact]
    public void TestEveryKeyTheReadsCanReturnIsInTheThreeResourceFiles()
    {
        Assert.Equal(
            [DashboardVendorReads.ChooseConnectionKey, DashboardVendorReads.ConnectionUnavailableKey, DashboardVendorReads.NoReadingKey,
                DashboardVendorReads.NoIndicatorsKey], DashboardVendorReads.AllKeys);
        foreach (var file in RiskIndexTestText.ResourceFiles)
        {
            var texts = RiskIndexTestText.Load(file);
            Assert.All(DashboardVendorReads.AllKeys, k => Assert.False(string.IsNullOrWhiteSpace(texts.GetValueOrDefault(k)), $"{file}: {k}"));
        }
    }

    [Fact]
    public void TestTheEmptyStateSentencesAreTranslated()
    {
        foreach (var key in DashboardVendorReads.AllKeys)
            Assert.NotEqual(RiskIndexTestText.English(key), RiskIndexTestText.Portuguese(key));
    }
}
