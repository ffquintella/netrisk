using System.Collections.Generic;
using System.Linq;
using BackgroundJobs.PluginSync;
using JetBrains.Annotations;
using Microsoft.Extensions.Configuration;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace BackgroundJobs.Tests.PluginSync;

/// <summary>
/// T400 (S57 Q1, Q5): the job host's <c>PluginSync:*</c> configuration is validated once, at start-up. Anything invalid
/// turns sync off with one Error naming the setting; nothing invalid ever falls back to a weaker trust rule.
/// </summary>
[TestSubject(typeof(PluginSyncSettings))]
public class PluginSyncConfigurationTest
{
    private const string Url = "https://netrisk-api:5443";
    private static readonly string Pin = new('a', 64);
    private static readonly string NextPin = string.Join(":", Enumerable.Repeat("BC", 32));

    private readonly List<LogEvent> _events = [];

    private PluginSyncSettings Parse(params (string Key, string? Value)[] values)
    {
        var logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(new Sink(_events)).CreateLogger();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(values.ToDictionary(v => v.Key, v => v.Value))
            .Build();
        return PluginSyncSettings.From(configuration, logger, "/tmp/nr-plugins-test");
    }

    private LogEvent SingleError() => Assert.Single(_events, e => e.Level == LogEventLevel.Error);

    [Fact]
    public void NoApiUrlMeansSyncIsOff()
    {
        var settings = Parse();

        Assert.False(settings.Enabled);
        Assert.Null(settings.Options);
        Assert.DoesNotContain(_events, e => e.Level >= LogEventLevel.Warning);
        Assert.Contains(PluginSyncSettings.ApiUrlKey, Assert.Single(_events).RenderMessage());
    }

    [Theory]
    [InlineData("http://netrisk-api:5443")]
    [InlineData("netrisk-api:5443")]
    [InlineData("https://user:password@netrisk-api:5443")]
    [InlineData("https://netrisk-api:5443/?insecure=1")]
    public void HttpApiUrlIsRefused(string url)
    {
        var settings = Parse((PluginSyncSettings.ApiUrlKey, url));

        Assert.False(settings.Enabled);
        Assert.Contains(PluginSyncSettings.ApiUrlKey, SingleError().RenderMessage());
        Assert.DoesNotContain("password", string.Join("\n", _events.Select(e => e.RenderMessage())));
    }

    /// <summary>[R] Sync off with one Error naming the setting, never trust-store validation in its place.</summary>
    [Theory]
    [InlineData("abcd")]
    [InlineData("gggggggggggggggggggggggggggggggggggggggggggggggggggggggggggggggg")]
    [InlineData("three")]
    [InlineData("trailing-empty")]
    public void AnInvalidPinStringIsRejectedAtStartUp(string kind)
    {
        var pin = kind switch
        {
            "three" => string.Join(",", Pin, Pin.Replace('a', 'b'), Pin.Replace('a', 'c')),
            "trailing-empty" => Pin + ",",
            _ => kind
        };

        var settings = Parse((PluginSyncSettings.ApiUrlKey, Url), (PluginSyncSettings.PinKey, pin));

        Assert.False(settings.Enabled);
        Assert.Null(settings.Options);
        Assert.Contains(PluginSyncSettings.PinKey, SingleError().RenderMessage());
    }

    [Fact]
    public void OneOrTwoPinsTurnSyncOnPinned()
    {
        var one = Parse((PluginSyncSettings.ApiUrlKey, Url + "/"), (PluginSyncSettings.PinKey, Pin));
        var two = Parse((PluginSyncSettings.ApiUrlKey, Url), (PluginSyncSettings.PinKey, Pin + ", " + NextPin));

        Assert.True(one.Enabled);
        Assert.Equal(Url, one.Options!.ApiUrl);
        Assert.Single(one.Options.CertificatePins!.Fingerprints);
        Assert.Equal(2, two.Options!.CertificatePins!.Fingerprints.Count);
        Assert.Equal("/tmp/nr-plugins-test", one.Options.PluginsRoot);
        Assert.DoesNotContain(_events, e => e.Level >= LogEventLevel.Warning);
    }

    [Fact]
    public void WithoutAPinTheTrustStoreDecidesAndTheDefaultsApply()
    {
        var settings = Parse((PluginSyncSettings.ApiUrlKey, Url));

        Assert.True(settings.Enabled);
        Assert.Null(settings.Options!.CertificatePins);
        Assert.Equal(PluginSyncSettings.DefaultHostId, settings.Options.HostId);
        Assert.Equal(5, settings.IntervalMinutes);
        Assert.Equal(System.TimeSpan.FromMinutes(5), settings.Options.PollInterval);
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData("60", 60)]
    [InlineData("0", 5)]
    [InlineData("61", 5)]
    [InlineData("often", 5)]
    public void TheIntervalIsOneToSixtyMinutesDefaultFive(string configured, int expected)
    {
        var settings = Parse((PluginSyncSettings.ApiUrlKey, Url), (PluginSyncSettings.IntervalKey, configured));

        Assert.True(settings.Enabled);
        Assert.Equal(expected, settings.IntervalMinutes);
        Assert.Equal(expected == int.Parse(configured is "often" ? "0" : configured) ? 0 : 1,
            _events.Count(e => e.Level == LogEventLevel.Warning));
    }

    [Theory]
    [InlineData("../jobs")]
    [InlineData("jobs host")]
    [InlineData("jobs/1")]
    public void AnUnsafeHostIdTurnsSyncOff(string hostId)
    {
        var settings = Parse((PluginSyncSettings.ApiUrlKey, Url), (PluginSyncSettings.HostIdKey, hostId));

        Assert.False(settings.Enabled);
        Assert.Contains(PluginSyncSettings.HostIdKey, SingleError().RenderMessage());
    }

    private sealed class Sink(List<LogEvent> events) : ILogEventSink
    {
        public void Emit(LogEvent logEvent)
        {
            lock (events) events.Add(logEvent);
        }
    }
}
