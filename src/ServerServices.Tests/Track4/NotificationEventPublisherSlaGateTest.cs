using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.Extensions.Configuration;
using Model.Notifications;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Serilog;
using ServerServices.Interfaces;
using ServerServices.Notifications;
using ServerServices.Services;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Track4;

/// <summary>
/// T666: the <c>sla.approaching</c> / <c>sla.breached</c> events obey the same alert threshold as the daily digest,
/// so neither path can bypass it. Other events, the Jira SLA one included, are not gated.
/// </summary>
[TestSubject(typeof(NotificationEventPublisher))]
public class NotificationEventPublisherSlaGateTest : InMemoryServiceTestBase
{
    private static readonly DateTime Due = new(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly INotificationDispatcher _dispatcher = Substitute.For<INotificationDispatcher>();

    private NotificationEventPublisher Publisher(IDalService? dal = null) =>
        new(GetService<ILogger>(), _dispatcher, Substitute.For<IConfiguration>(), dal ?? GetService<IDalService>());

    private void Store(SlaAlertThreshold threshold) => Seed(ctx => ctx.Settings.Add(new Setting
    {
        Name = SlaAlertSettingKeys.MinimumSeverity, Value = threshold.ToString().ToLowerInvariant()
    }));

    private Task RaiseBreach(int? severity) =>
        Publisher().SlaAsync(7, "A finding", null, severity, Due, thresholdDays: 0, daysOverdue: 3, entityId: null);

    private int Dispatched(NotificationEventType type) => _dispatcher.ReceivedCalls()
        .Count(c => c.GetArguments()[0] is NotificationMessage m && m.EventType == type);

    [Fact]
    public async Task TestWithNoSettingEveryEventIsRaisedAsBefore()
    {
        await RaiseBreach(null);
        await RaiseBreach(1);

        Assert.Equal(2, Dispatched(NotificationEventType.SlaBreached));
    }

    [Fact]
    public async Task TestOffRaisesNeitherSlaEvent()
    {
        Store(SlaAlertThreshold.Off);

        await RaiseBreach(4);
        await Publisher().SlaAsync(7, "A finding", "Critical", 4, Due, thresholdDays: 3, daysOverdue: 0, entityId: null);

        Assert.Equal(0, Dispatched(NotificationEventType.SlaBreached));
        Assert.Equal(0, Dispatched(NotificationEventType.SlaApproaching));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(2, false)]
    [InlineData(3, true)]
    [InlineData(4, true)]
    public async Task TestOnlyTheThresholdAndAboveAreRaised(int? severity, bool raised)
    {
        Store(SlaAlertThreshold.High);

        await RaiseBreach(severity);

        Assert.Equal(raised ? 1 : 0, Dispatched(NotificationEventType.SlaBreached));
    }

    [Fact]
    public async Task TestOffDoesNotSilenceOtherEvents()
    {
        Store(SlaAlertThreshold.Off);

        await Publisher().JsmSlaBreachedAsync("REQ-1", "A request", "Time to resolution", null, null, -60_000);

        Assert.Equal(1, Dispatched(NotificationEventType.JsmSlaBreached));
    }

    [Fact]
    public async Task TestAnUnreadableSettingRaisesTheEventRatherThanDroppingIt()
    {
        var broken = Substitute.For<IDalService>();
        broken.GetContext(Arg.Any<bool>(), Arg.Any<bool>()).Throws(new InvalidOperationException("database down"));

        await Publisher(broken).SlaAsync(7, "A finding", null, 1, Due, thresholdDays: 0, daysOverdue: 3, entityId: null);

        await _dispatcher.Received(1).DispatchAsync(
            Arg.Is<NotificationMessage>(m => m.EventType == NotificationEventType.SlaBreached),
            Arg.Any<CancellationToken>());
    }
}
