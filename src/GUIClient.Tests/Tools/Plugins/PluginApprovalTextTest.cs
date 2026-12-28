using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using DAL.Enums;
using GUIClient.Tools.Plugins;
using JetBrains.Annotations;
using Model.Plugins;
using Xunit;

namespace GUIClient.Tests.Tools.Plugins;

/// <summary>
/// T608 (S79 D2.3): every key the approval dialog computes resolves in all three resource files — the host explains
/// each capability in its own words, and an unknown capability gets the host's "not supported" text.
/// <c>LocalizationCoverageTest</c> only sees literal keys.
/// </summary>
[TestSubject(typeof(PluginApprovalText))]
public class PluginApprovalTextTest
{
    private static string ResourcePath(string file, [CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", "..", "GUIClient", "Resources", file));

    [Theory]
    [InlineData("Localization.resx")]
    [InlineData("Localization.en-US.resx")]
    [InlineData("Localization.pt-BR.resx")]
    public void EveryComputedKeyResolvesIn(string file)
    {
        var declared = XDocument.Load(ResourcePath(file)).Root!.Elements("data")
            .Select(d => d.Attribute("name")?.Value).ToHashSet(StringComparer.Ordinal);

        var missing = PluginApprovalText.ComputedKeys.Where(k => !declared.Contains(k)).ToList();

        Assert.True(missing.Count == 0, $"{file} does not declare: {string.Join(", ", missing)}");
    }

    [Fact]
    public void EveryCapabilityOfTheVocabularyHasItsOwnTitle()
    {
        var titles = PluginCapabilityIds.All.Select(PluginApprovalText.CapabilityTitleKey).ToList();

        Assert.Equal(titles.Count, titles.Distinct(StringComparer.Ordinal).Count());
        Assert.DoesNotContain(PluginApprovalText.CapabilityTitleKey("data.payroll.read"), titles);
    }

    [Theory]
    [InlineData(true, true, "PluginSignerTrusted")]
    [InlineData(true, false, "PluginSignerUntrusted")]
    [InlineData(false, false, "PluginSignerUnsigned")]
    [InlineData(false, true, "PluginSignerUnsigned")]
    public void TheSignerLineSaysWhatTheHostVerified(bool signed, bool trusted, string key)
    {
        Assert.Equal(key, PluginApprovalText.SignerKey(new PluginSignerView { Signed = signed, Trusted = trusted }));
    }

    [Fact]
    public void AWindowsReadsAreNamedInTheHostsWords()
    {
        var window = new PluginWindowReadsView { WindowId = "overview", Reads = ["data.risks.read", "data.hosts.read"] };

        Assert.Equal("[PluginCapRisksReadTitle], [PluginCapHostsReadTitle]", PluginApprovalText.WindowReads(window, k => $"[{k}]"));
    }

    [Fact]
    public void AWindowThatReadsNoDataSaysSo()
    {
        var window = new PluginWindowReadsView { WindowId = "about" };

        Assert.Equal("[PluginWindowReadsNothing]", PluginApprovalText.WindowReads(window, k => $"[{k}]"));
    }

    [Fact]
    public void AHistoryRowNamesTheEventAndTheCapabilityInTheHostsWords()
    {
        var at = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var events = new[]
        {
            new PluginGrantEventView
            {
                Event = DAL.Enums.PluginGrantEventKind.Granted, Capability = "data.risks.read",
                Parameters = "{\"fieldSet\":\"summary\"}", Actor = "admin.a", PluginVersion = "1.2.0", CreatedAt = at
            }
        };

        var row = Assert.Single(PluginApprovalText.HistoryRows(events, k => $"[{k}]", t => t.ToString("yyyy-MM-dd HH:mm")));

        Assert.Equal(new PluginHistoryRow("2026-01-02 03:04", "[PluginEventGranted]", "[PluginCapRisksReadTitle]",
            "{\"fieldSet\":\"summary\"}", "admin.a", "1.2.0"), row);
    }

    [Fact]
    public void AnEventAboutTheWholePluginLeavesTheCapabilityBlank()
    {
        var events = new[] { new PluginGrantEventView { Event = DAL.Enums.PluginGrantEventKind.Registered, Actor = "system" } };

        var row = Assert.Single(PluginApprovalText.HistoryRows(events, k => $"[{k}]", _ => "t"));

        Assert.Equal(new PluginHistoryRow("t", "[PluginEventRegistered]", "", "", "system", ""), row);
    }

    [Fact]
    public void AnAccessRowSaysWhoReadWhatAndHowItEnded()
    {
        var at = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var events = new[]
        {
            new PluginDataAccessEventView
            {
                UserId = 7, UserName = "analyst", Capability = "data.risks.read", Operation = PluginDataAccessOperation.List,
                Outcome = PluginDataAccessOutcome.Allowed, RowCount = 12, SourceId = "risks", PluginVersion = "1.2.0", CreatedAt = at
            },
            new PluginDataAccessEventView
            {
                UserId = 7, UserName = "analyst", Capability = "net.outbound", Operation = PluginDataAccessOperation.OutboundHttp,
                Outcome = PluginDataAccessOutcome.DeniedGrant, TargetHost = "api.example.com", CreatedAt = at
            }
        };

        var rows = PluginApprovalText.AccessRows(events, k => $"[{k}]", t => t.ToString("yyyy-MM-dd HH:mm:ss"));

        Assert.Equal(
        [
            new PluginAccessRow("2026-01-02 03:04:05", "analyst", "[PluginCapRisksReadTitle]", "[PluginAccessOperationList]",
                "[PluginAccessOutcomeAllowed]", 12, "", "risks", "1.2.0"),
            new PluginAccessRow("2026-01-02 03:04:05", "analyst", "[PluginCapNetOutboundTitle]", "[PluginAccessOperationOutboundHttp]",
                "[PluginAccessOutcomeDeniedGrant]", 0, "api.example.com", "", "")
        ], rows);
    }

    /// <summary>The log outlives the user: a row is never left without an answer to "who".</summary>
    [Theory]
    [InlineData(7, "#7")]
    [InlineData(null, "[PluginAccessDeletedUser]")]
    public void AnAccessRowWithoutANameStillSaysWho(int? userId, string shown)
    {
        var events = new[] { new PluginDataAccessEventView { UserId = userId, Capability = "data.hosts.read" } };

        Assert.Equal(shown, Assert.Single(PluginApprovalText.AccessRows(events, k => $"[{k}]", _ => "t")).User);
    }

    [Theory]
    [InlineData("0123456789ABCDEF0123", "0123456789AB")]
    [InlineData("ABC", "ABC")]
    [InlineData("", "")]
    public void ADigestIsShortenedToTwelveCharacters(string digest, string shown)
    {
        Assert.Equal(shown, PluginApprovalText.ShortDigest(digest));
    }
}
