using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Contracts.Importers;
using DAL.Auditing;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Model.Exceptions;
using ServerServices.Findings;
using ServerServices.Interfaces;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Track3;

/// <summary>
/// T666: the minimum severity the remediation-deadline digest fires for, or Off. The default must alert exactly as
/// before, and a finding left out by the threshold must never be recorded as notified.
/// </summary>
[TestSubject(typeof(SlaService))]
public class SlaAlertThresholdInMemoryTest : InMemoryServiceTestBase
{
    private readonly ISlaService _svc;

    private static readonly DateTime Now = new(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc);

    public SlaAlertThresholdInMemoryTest()
    {
        _svc = GetService<ISlaService>();
        Seed(ctx => ctx.Users.Add(new User
        {
            Value = 1, Name = "owner", Login = "owner", Enabled = true, Type = "local", Salt = "s",
            Password = Encoding.UTF8.GetBytes("p"), Email = "owner@example.com"
        }));
    }

    /// <summary>A breached finding of each severity, its id equal to its severity plus one (1 = informational).</summary>
    private void SeedOneBreachedFindingPerSeverity(int? analystId = 1) => Seed(ctx =>
    {
        foreach (var severity in Enum.GetValues<NormalizedSeverity>())
            ctx.Vulnerabilities.Add(Finding((int)severity + 1, severity, analystId));
    });

    private static Vulnerability Finding(int id, NormalizedSeverity severity, int? analystId = 1) => new()
    {
        Id = id,
        Title = $"Finding {id}",
        Severity = ((int)severity).ToString(),
        FirstDetection = Now.AddDays(-30),
        LastDetection = Now.AddDays(-30),
        DetectionCount = 1,
        Status = 1,
        LifecycleStatus = FindingStatus.Active,
        AnalystId = analystId,
        SlaDueDate = Now.AddDays(-3)
    };

    private void Store(string value) => Seed(ctx =>
        ctx.Settings.Add(new Setting { Name = SlaAlertSettingKeys.MinimumSeverity, Value = value }));

    private async Task<int[]> DigestedFindingIdsAsync() =>
        (await _svc.BuildNotificationDigestsAsync(Now))
        .SelectMany(d => d.Items).Select(i => i.FindingId).OrderBy(i => i).ToArray();

    // --- default ----------------------------------------------------------------------------------

    [Fact]
    public async Task TestWithNoSettingEverySeverityIsAlertedAsBefore()
    {
        SeedOneBreachedFindingPerSeverity();

        Assert.Equal(SlaAlertThreshold.All, await _svc.GetAlertThresholdAsync());

        // Informational included: an upgraded install must not lose an alert it used to send.
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, await DigestedFindingIdsAsync());
    }

    [Theory]
    [InlineData("sometimes")]
    [InlineData("7")]
    [InlineData("-1")]
    public async Task TestAnUnreadableSettingOverAlertsRatherThanGoingSilent(string stored)
    {
        Store(stored);
        SeedOneBreachedFindingPerSeverity();

        Assert.Equal(SlaAlertThreshold.All, await _svc.GetAlertThresholdAsync());
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, await DigestedFindingIdsAsync());
    }

    // --- off --------------------------------------------------------------------------------------

    [Fact]
    public async Task TestOffBuildsNoDigestNotEvenTheUnownedOne()
    {
        SeedOneBreachedFindingPerSeverity();
        Seed(ctx => ctx.Vulnerabilities.Add(Finding(10, NormalizedSeverity.Critical, analystId: null)));

        await _svc.SetAlertThresholdAsync(SlaAlertThreshold.Off, userId: 1);

        Assert.Empty(await _svc.BuildNotificationDigestsAsync(Now));
    }

    [Fact]
    public async Task TestSwitchingBackOnAlertsOnWhatIsDueThen()
    {
        SeedOneBreachedFindingPerSeverity();
        await _svc.SetAlertThresholdAsync(SlaAlertThreshold.Off, userId: 1);

        // The job records only what it delivered; with the alert off it delivered nothing.
        await _svc.RecordNotificationsAsync(await _svc.BuildNotificationDigestsAsync(Now), Now);

        await using (var db = OpenContext()) Assert.Empty(db.SlaNotifications.ToList());

        await _svc.SetAlertThresholdAsync(SlaAlertThreshold.Critical, userId: 1);

        Assert.Equal(new[] { 5 }, await DigestedFindingIdsAsync());
    }

    // --- minimum severity -------------------------------------------------------------------------

    [Theory]
    [InlineData(SlaAlertThreshold.Low, new[] { 2, 3, 4, 5 })]
    [InlineData(SlaAlertThreshold.Medium, new[] { 3, 4, 5 })]
    [InlineData(SlaAlertThreshold.High, new[] { 4, 5 })]
    [InlineData(SlaAlertThreshold.Critical, new[] { 5 })]
    [InlineData(SlaAlertThreshold.All, new[] { 1, 2, 3, 4, 5 })]
    public async Task TestTheThresholdAndEverythingAboveItIsAlerted(SlaAlertThreshold threshold, int[] expected)
    {
        SeedOneBreachedFindingPerSeverity();

        await _svc.SetAlertThresholdAsync(threshold, userId: 1);

        Assert.Equal(expected, await DigestedFindingIdsAsync());
    }

    [Fact]
    public async Task TestAnUnownedFindingBelowTheThresholdProducesNoFallbackDigest()
    {
        Seed(ctx =>
        {
            ctx.Vulnerabilities.Add(Finding(1, NormalizedSeverity.Medium, analystId: null));
            ctx.Vulnerabilities.Add(Finding(2, NormalizedSeverity.Critical, analystId: 1));
        });

        await _svc.SetAlertThresholdAsync(SlaAlertThreshold.High, userId: 1);

        var digest = Assert.Single(await _svc.BuildNotificationDigestsAsync(Now));
        Assert.Equal(1, digest.RecipientUserId);
    }

    [Fact]
    public async Task TestAFindingLeftOutIsNotRecordedSoLoweringTheThresholdStillAlerts()
    {
        SeedOneBreachedFindingPerSeverity();
        await _svc.SetAlertThresholdAsync(SlaAlertThreshold.High, userId: 1);

        await _svc.RecordNotificationsAsync(await _svc.BuildNotificationDigestsAsync(Now), Now);

        await using (var db = OpenContext())
            Assert.Equal([4, 5], db.SlaNotifications.Select(n => n.VulnerabilityId).OrderBy(i => i).ToArray());

        await _svc.SetAlertThresholdAsync(SlaAlertThreshold.Low, userId: 1);

        // High and critical were already notified for this deadline; low and medium never were.
        Assert.Equal(new[] { 2, 3 }, await DigestedFindingIdsAsync());
    }

    // --- the write --------------------------------------------------------------------------------

    [Fact]
    public async Task TestTheSettingIsStoredByNameAndUpdatedInPlace()
    {
        await _svc.SetAlertThresholdAsync(SlaAlertThreshold.Medium, userId: 1);
        await _svc.SetAlertThresholdAsync(SlaAlertThreshold.Off, userId: 1);

        await using var db = OpenContext();
        var row = Assert.Single(db.Settings.Where(s => s.Name == SlaAlertSettingKeys.MinimumSeverity).ToList());
        Assert.Equal("off", row.Value);
        Assert.Equal(SlaAlertThreshold.Off, await _svc.GetAlertThresholdAsync());
    }

    [Fact]
    public async Task TestAnUndefinedThresholdIsRefusedAndNothingIsWritten()
    {
        await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.SetAlertThresholdAsync((SlaAlertThreshold)7, userId: 1));

        await using var db = OpenContext();
        Assert.Empty(db.Settings.Where(s => s.Name == SlaAlertSettingKeys.MinimumSeverity).ToList());
    }

    [Fact]
    public async Task TestChangingTheThresholdLeavesAnAuditRow()
    {
        await _svc.SetAlertThresholdAsync(SlaAlertThreshold.High, userId: 1);
        await _svc.SetAlertThresholdAsync(SlaAlertThreshold.Off, userId: 1);

        await using var db = OpenContext();
        var rows = db.AuditLogs
            .Where(a => a.EntityType == nameof(Setting) && a.Field == SlaAlertSettingKeys.MinimumSeverity)
            .OrderBy(a => a.Id).ToList();

        Assert.Equal(2, rows.Count);
        Assert.Equal((AuditLogAction.Create, (string?)null, (string?)"high"),
            (rows[0].Action, rows[0].OldValue, rows[0].NewValue));
        Assert.Equal((AuditLogAction.Update, (string?)"high", (string?)"off"),
            (rows[1].Action, rows[1].OldValue, rows[1].NewValue));
    }

    [Fact]
    public void TestTheServiceReadsTheAuditedKey()
    {
        Assert.Equal(SlaAlertSettingKeys.MinimumSeverity, SlaAlertPolicy.SettingKey);
        Assert.Contains(SlaAlertSettingKeys.MinimumSeverity, GovernanceAuditInterceptor.AuditedSettingNames);
    }

    // --- the rule -------------------------------------------------------------------------------

    public static TheoryData<SlaAlertThreshold, int?, bool> AdmitsCases() => new()
    {
        { SlaAlertThreshold.Off, 4, false },
        { SlaAlertThreshold.Off, null, false },
        { SlaAlertThreshold.All, null, true },
        { SlaAlertThreshold.All, 0, true },
        { SlaAlertThreshold.Low, 0, false },
        { SlaAlertThreshold.Low, 1, true },
        { SlaAlertThreshold.High, 2, false },
        { SlaAlertThreshold.High, 3, true },
        { SlaAlertThreshold.High, 4, true },
        { SlaAlertThreshold.High, null, false },
        { SlaAlertThreshold.Critical, 3, false },
        { SlaAlertThreshold.Critical, 4, true }
    };

    [Theory]
    [MemberData(nameof(AdmitsCases))]
    public void TestAdmits(SlaAlertThreshold threshold, int? severity, bool expected)
    {
        Assert.Equal(expected, SlaAlertPolicy.Admits(threshold, severity));
    }

    [Theory]
    [InlineData(null, SlaAlertThreshold.All, true)]
    [InlineData("  ", SlaAlertThreshold.All, true)]
    [InlineData("off", SlaAlertThreshold.Off, true)]
    [InlineData(" HIGH ", SlaAlertThreshold.High, true)]
    [InlineData("critical", SlaAlertThreshold.Critical, true)]
    [InlineData("3", SlaAlertThreshold.All, false)]
    [InlineData("urgent", SlaAlertThreshold.All, false)]
    public void TestParse(string? raw, SlaAlertThreshold expected, bool expectedValid)
    {
        Assert.Equal(expected, SlaAlertPolicy.Parse(raw, out var valid));
        Assert.Equal(expectedValid, valid);
    }

    [Fact]
    public void TestEveryDefinedThresholdRoundTripsThroughItsStoredText()
    {
        foreach (var threshold in Enum.GetValues<SlaAlertThreshold>())
            Assert.Equal(threshold, SlaAlertPolicy.Parse(SlaAlertPolicy.Format(threshold), out _));
    }
}
