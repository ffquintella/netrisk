using System;
using System.Globalization;
using System.Linq;
using DAL.Enums;
using GUIClient.Tools.Hosts;
using JetBrains.Annotations;
using Model.Findings;
using Xunit;

namespace GUIClient.Tests.Tools.Hosts;

/// <summary>
/// M82, T530 (S70): what the affected-servers dialog proposes from the selected finding, when it lets a search go, and how a
/// host row reads and exports.
/// </summary>
[TestSubject(typeof(AffectedHostsPresentation))]
public class AffectedHostsPresentationTest
{
    [Fact]
    public void TestAFindingWithARuleProposesItsPluginAndScanner()
    {
        var seed = AffectedHostsSeed.FromFinding(" 12345 ", "OpenSSL < 3.0.7", "nessus", "CVE-2022-3602,cve-2022-3786,");

        Assert.Equal(AffectedHostsRules.Plugin, seed.Kind);
        Assert.Equal("12345", seed.ValueFor(AffectedHostsRules.Plugin));
        Assert.Equal("OpenSSL < 3.0.7", seed.ValueFor(AffectedHostsRules.Title));
        Assert.Equal("CVE-2022-3602", seed.ValueFor(AffectedHostsRules.Cve));
        Assert.Equal(["CVE-2022-3602", "CVE-2022-3786"], seed.Cves);
        Assert.Equal("nessus", seed.SourceFor(AffectedHostsRules.Plugin));
        Assert.Equal("nessus", seed.SourceFor(AffectedHostsRules.Title));
    }

    /// <summary>A CVE is the key that crosses scanners, so it never carries the finding's own.</summary>
    [Fact]
    public void TestACveIsProposedWithoutAScanner()
    {
        var seed = AffectedHostsSeed.FromFinding("1", "t", "nessus", "CVE-2022-3602");

        Assert.Null(seed.SourceFor(AffectedHostsRules.Cve));
    }

    [Theory]
    [InlineData(null, "Legacy title", AffectedHostsRules.Title)]
    [InlineData("  ", "Legacy title", AffectedHostsRules.Title)]
    [InlineData(null, null, AffectedHostsRules.Cve)]
    public void TestWithoutARuleTheTitleThenTheCveIsProposed(string? rule, string? title, string kind)
    {
        Assert.Equal(kind, AffectedHostsSeed.FromFinding(rule, title, null, null).Kind);
    }

    [Fact]
    public void TestNoFindingProposesAnEmptyCveSearch()
    {
        Assert.Equal(AffectedHostsRules.Cve, AffectedHostsSeed.None.Kind);
        Assert.Equal(string.Empty, AffectedHostsSeed.None.ValueFor(AffectedHostsRules.Cve));
        Assert.Equal(string.Empty, AffectedHostsSeed.None.ValueFor(AffectedHostsRules.Plugin));
    }

    [Theory]
    [InlineData(AffectedHostsRules.Cve, "", "AffectedHostsValueRequiredMSG")]
    [InlineData(AffectedHostsRules.Plugin, "  ", "AffectedHostsValueRequiredMSG")]
    [InlineData(AffectedHostsRules.Cve, "log4shell", "AffectedHostsInvalidCveMSG")]
    [InlineData(AffectedHostsRules.Cve, "CVE-2021-44228", null)]
    [InlineData(AffectedHostsRules.Cve, " cve-2021-44228 ", null)]
    [InlineData(AffectedHostsRules.Plugin, "log4shell", null)]
    public void TestASearchIsHeldBackWithTheReason(string kind, string value, string? key)
    {
        Assert.Equal(key, AffectedHostsPresentation.ProblemKey(kind, value));
    }

    [Fact]
    public void TestAnOverLongValueIsHeldBack()
    {
        Assert.Equal("AffectedHostsValueTooLongMSG",
            AffectedHostsPresentation.ProblemKey(AffectedHostsRules.Title, new string('a', AffectedHostsRules.MaxValueLength + 1)));
    }

    [Fact]
    public void TestEveryKindAndSortIsOfferedOnceAndTheServersDefaultSortFirst()
    {
        Assert.Equal(AffectedHostsRules.Kinds.OrderBy(k => k), AffectedHostsPresentation.Kinds.Select(k => k.Kind).OrderBy(k => k));
        Assert.Equal(AffectedHostsRules.DefaultSort, AffectedHostsPresentation.Sorts[0].Sort);
        Assert.All(AffectedHostsPresentation.Sorts, s =>
            Assert.Contains(s.Sort.TrimStart('-'), AffectedHostsRules.SortFields));
        Assert.Equal(AffectedHostsPresentation.Sorts.Count, AffectedHostsPresentation.Sorts.Select(s => s.Sort.TrimStart('-')).Distinct().Count());
    }

    [Theory]
    [InlineData(0, 50, 1)]
    [InlineData(50, 50, 1)]
    [InlineData(51, 50, 2)]
    [InlineData(250, 100, 3)]
    public void TestThePagesCoverTheTotal(int total, int size, int pages)
    {
        Assert.Equal(pages, AffectedHostsPresentation.PageCount(total, size));
    }

    [Fact]
    public void TestARowReadsAsShown()
    {
        var host = new AffectedHostDto
        {
            HostId = 9, HostName = null, Ip = "10.0.0.9", Findings = 3, OpenFindings = 2, Severity = "3",
            Lifecycle = FindingStatus.Verified, FirstDetection = new DateTime(2026, 1, 2), LastDetection = new DateTime(2026, 3, 4),
            Assignees = ["Ana", " ", "Bruno"]
        };

        var row = AffectedHostsPresentation.Present(host, key => $"[{key}]",
            at => at.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

        Assert.Equal(9, row.HostId);
        Assert.Equal(string.Empty, row.HostName);
        Assert.Equal("10.0.0.9", row.Ip);
        Assert.Equal("[High]", row.Severity);
        Assert.Equal("Verified", row.Lifecycle);
        Assert.Equal("2/3", row.Findings);
        Assert.Equal(("2026-01-02", "2026-03-04"), (row.FirstDetection, row.LastDetection));
        Assert.Equal("Ana, Bruno", row.AssignedTo);
    }

    [Theory]
    [InlineData("4", "Critical")]
    [InlineData("0", "Insignificant")]
    [InlineData("High", "Insignificant")]
    [InlineData(null, "Insignificant")]
    public void TestASeverityReadsAsItsImpactName(string? severity, string key)
    {
        Assert.Equal(key, AffectedHostsPresentation.SeverityKey(severity));
    }
}
