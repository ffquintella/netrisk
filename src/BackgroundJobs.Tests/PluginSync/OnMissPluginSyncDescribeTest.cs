using System;
using System.Collections.Generic;
using System.Globalization;
using BackgroundJobs.PluginSync;
using JetBrains.Annotations;
using Microsoft.Extensions.Configuration;
using Model.Plugins;
using Serilog;
using Xunit;

namespace BackgroundJobs.Tests.PluginSync;

/// <summary>
/// T462: every way the job host can explain a missing plugin, from the state each one is drawn from. The end-to-end
/// paths that reach most of them are in <see cref="MissingPluginRecoveryTest"/>; this covers the rest exactly.
/// </summary>
[TestSubject(typeof(OnMissPluginSync))]
public class OnMissPluginSyncDescribeTest
{
    private const string Plugin = "BastionVaultPlugin";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private static readonly DateTimeOffset PassAt = new(2026, 12, 3, 3, 0, 4, TimeSpan.Zero);

    private static readonly PluginSyncSettings On = Settings("https://netrisk-api.test:5443");
    private static readonly string Retries = $"Plugin sync retries every {PluginSyncSettings.DefaultIntervalMinutes} minute(s).";

    [Fact]
    public void SyncOffNamesTheSettingThatTurnsItOn()
    {
        var text = OnMissPluginSync.Describe(Plugin, Settings(null), Status(PluginSyncOutcomes.Synced), PassAt, null, Timeout);

        Assert.Equal("Plugin sync is off (PluginSync:ApiUrl is not set), so the job host loads plugins only from its own " +
                     "Plugins folder. Set PluginSync:ApiUrl to the API's https:// address so the job host receives the " +
                     "plugins installed on the API, or copy the plugin into that folder and restart the job host.", text);
    }

    [Fact]
    public void ATimedOutOnMissPassNewerThanTheLastPassIsReportedAsSuch()
    {
        var text = OnMissPluginSync.Describe(Plugin, On, Status(PluginSyncOutcomes.Synced), PassAt, PassAt.AddMinutes(1),
            Timeout);

        Assert.Equal("A plugin sync from the API, started when the plugin was looked up, did not finish within 30 seconds; " +
                     "check that the job host can reach the API. " + Retries, text);
    }

    [Fact]
    public void ATimeoutAPassHasSinceOvertakenIsNoLongerTheReason()
    {
        var text = OnMissPluginSync.Describe(Plugin, On, Status(PluginSyncOutcomes.Synced), PassAt, PassAt.AddMinutes(-1),
            Timeout);

        Assert.StartsWith("The API does not offer it", text);
    }

    [Fact]
    public void NoFinishedPassSaysSo()
    {
        Assert.Equal("No plugin sync from the API has finished since the job host started. " + Retries,
            OnMissPluginSync.Describe(Plugin, On, null, null, null, Timeout));
    }

    [Theory]
    [InlineData(PluginSyncOutcomes.Failed, "credential refused (401)", "credential refused (401)")]
    [InlineData(PluginSyncOutcomes.Unsupported, "the API does not offer plugin sync (404)",
        "the API does not offer plugin sync (404)")]
    [InlineData(PluginSyncOutcomes.Deferred, null, "no reason was recorded")]
    public void AnUnsuccessfulLastPassGivesItsError(string outcome, string? error, string expected)
    {
        var last = Status(outcome);
        last.LastError = error;

        Assert.Equal($"The last plugin sync from the API (2026-12-03 03:00 UTC) did not succeed: {expected}. {Retries}",
            OnMissPluginSync.Describe(Plugin, On, last, PassAt, null, Timeout));
    }

    [Theory]
    [InlineData(PluginSyncOutcomes.Synced)]
    [InlineData(PluginSyncOutcomes.NotModified)]
    public void APluginTheApiDoesNotListIsNotOffered(string outcome)
    {
        var last = Status(outcome, ("SecurityScorecardPlugin, TrendVisionOnePlugin", PluginSyncPackageStates.Synced, null),
            ("BastionVaultPluginLegacy", PluginSyncPackageStates.Synced, null));

        Assert.Equal("The API does not offer it: it is not among the plugins the API has loaded (last sync 2026-12-03 03:00 " +
                     "UTC). Install it on the API under Admin, Plugins; the job host receives it at its next sync.",
            OnMissPluginSync.Describe(Plugin, On, last, PassAt, null, Timeout));
    }

    [Theory]
    [InlineData(PluginSyncPackageStates.Refused, "signature: unsigned", "refused: signature: unsigned")]
    [InlineData(PluginSyncPackageStates.Pending, null, "pending")]
    public void APluginOfferedButNotInstalledSaysWhy(string state, string? detail, string why)
    {
        var last = Status(PluginSyncOutcomes.Synced, ("SecurityScorecardPlugin, " + Plugin, state, detail));

        Assert.Equal($"The API offers it, but the job host did not install it ({why}). The job host log and the plugin " +
                     "sync status under Admin, Plugins say more.",
            OnMissPluginSync.Describe(Plugin, On, last, PassAt, null, Timeout));
    }

    [Theory]
    [InlineData(PluginSyncPackageStates.Synced, null, "synced")]
    [InlineData(PluginSyncPackageStates.LoadFailed, "no plugin type found", "load-failed: no plugin type found")]
    [InlineData(PluginSyncPackageStates.Local, null, "local")]
    public void APluginOnDiskThatDoesNotLoadPointsAtTheLoadError(string state, string? detail, string why)
    {
        var last = Status(PluginSyncOutcomes.Synced, (Plugin, state, detail));

        Assert.Equal($"The job host has a copy ({why}), but it does not load here as a plugin of that kind; the job host " +
                     "log has the load error.",
            OnMissPluginSync.Describe(Plugin, On, last, PassAt, null, Timeout));
    }

    /// <summary>[R] The text is read by operators in English; a comma-decimal culture must not turn 0.5 into 0,5.</summary>
    [Fact]
    public void NumbersAndDatesAreFormattedTheSameInEveryCulture()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("pt-BR");
        try
        {
            Assert.Contains("within 0.5 seconds",
                OnMissPluginSync.Describe(Plugin, On, null, null, PassAt, TimeSpan.FromMilliseconds(500)));
            Assert.Contains("(2026-12-03 03:00 UTC)",
                OnMissPluginSync.Describe(Plugin, On, Status(PluginSyncOutcomes.Failed), PassAt, null, Timeout));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    private static PluginSyncStatus Status(string outcome,
        params (string Name, string State, string? Detail)[] packages)
    {
        var status = new PluginSyncStatus { Outcome = outcome, LastAttemptUtc = PassAt.UtcDateTime };
        foreach (var (name, state, detail) in packages)
            status.Packages.Add(new PluginSyncPackageStatus { Name = name, State = state, Detail = detail });
        return status;
    }

    private static PluginSyncSettings Settings(string? apiUrl) => PluginSyncSettings.From(
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [PluginSyncSettings.ApiUrlKey] = apiUrl
        }).Build(), new LoggerConfiguration().CreateLogger(), "/nonexistent/plugins");
}
