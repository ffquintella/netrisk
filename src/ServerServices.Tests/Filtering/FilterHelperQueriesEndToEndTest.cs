using System;
using System.Globalization;
using System.Linq;
using API;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using ServerServices.Filtering;
using ServerServices.Interfaces;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Filtering;

/// <summary>
/// M81 (T525, T526, S69): the exact filter strings the desktop findings filter helper sends — its quick filters, its
/// search box and a date term — through the list's real path (Sieve syntax, translator, localized mapper,
/// VulnerabilitiesService). The client side asserts it emits these same strings
/// (<c>GUIClient.Tests/Tools/Filtering/FindingQuickFiltersTest</c>); this side proves the server reads them as meant
/// rather than dropping a clause, which would answer with the unfiltered list.
/// </summary>
[TestSubject(typeof(SieveSyntaxTranslator))]
public class FilterHelperQueriesEndToEndTest : InMemoryServiceTestBase
{
    private readonly IVulnerabilitiesService _svc;

    public FilterHelperQueriesEndToEndTest()
    {
        _svc = GetService<IVulnerabilitiesService>();

        Seed(ctx =>
        {
            ctx.Users.Add(new User { Value = 7, Name = "Ana Analyst", Type = "local", Email = "ana@example.invalid", Password = [1], Enabled = true });
            ctx.Hosts.Add(new Host { Id = 1, HostName = "web-log4j-01", Ip = "10.0.0.1", Status = 1, Source = "manual", RegistrationDate = new DateTime(2026, 1, 1) });
            ctx.Hosts.Add(new Host { Id = 2, HostName = "db-02", Ip = "10.0.0.2", Status = 1, Source = "manual", RegistrationDate = new DateTime(2026, 1, 1) });

            ctx.Vulnerabilities.Add(Finding(1, "4", FindingStatus.Active, 0.9, 7, new DateTime(2026, 12, 10), 2, "OpenSSL", null));
            ctx.Vulnerabilities.Add(Finding(2, "4", FindingStatus.Mitigated, 0.7, null, new DateTime(2026, 11, 1), 2, "Kernel", "CVE-2021-44228"));
            ctx.Vulnerabilities.Add(Finding(3, "3", FindingStatus.Verified, 0.1, null, new DateTime(2026, 12, 12), 1, "TLS", null));
            ctx.Vulnerabilities.Add(Finding(4, "4", FindingStatus.Verified, null, 7, new DateTime(2026, 1, 1), 2, "Log4j RCE", null));
        });
    }

    private static Vulnerability Finding(int id, string severity, FindingStatus lifecycle, double? epss, int? analyst,
        DateTime firstDetection, int hostId, string title, string? cves) => new()
    {
        Id = id, Title = title, Severity = severity, Status = 1, DetectionCount = 1, FirstDetection = firstDetection,
        LastDetection = firstDetection, LifecycleStatus = lifecycle, EpssScore = epss, AnalystId = analyst,
        HostId = hostId, Cves = cves
    };

    private int[] Ids(string filters) =>
        _svc.GetFiltred(new ListQuery { Filters = filters, Sorts = "id" }, out _).Select(v => v.Id).ToArray();

    [Theory]
    // Critical and open
    [InlineData("impact==4,lifecycle==Active|Verified", new[] { 1, 4 })]
    // Likely exploited (EPSS stored 0-1)
    [InlineData("epss>=0.5,lifecycle==Active", new[] { 1 })]
    // Unassigned
    [InlineData("analyst==null", new[] { 2, 3 })]
    // New in 7 days, from 2026-12-15
    [InlineData("first_detection>=2026-12-08", new[] { 1, 3 })]
    public void TestTheQuickFiltersSelectWhatTheyName(string filters, int[] expected) =>
        Assert.Equal(expected, Ids(filters));

    /// <summary>The search box: title, CVE or host name contains the text, case-insensitively.</summary>
    [Theory]
    [InlineData("(title|cve|hostname)@=*log4j", new[] { 3, 4 })] // host of 3, title of 4
    [InlineData("(title|cve|hostname)@=*CVE-2021-44228", new[] { 2 })]
    [InlineData("(title|cve|hostname)@=*openssl,impact==4", new[] { 1 })]
    public void TestTheSearchClauseMatchesTitleCveOrHost(string filters, int[] expected) =>
        Assert.Equal(expected, Ids(filters));

    /// <summary>
    /// M81 review: a negated choice chip ("Lifecycle is not Active, Verified") is one term, <c>lifecycle!=Active|Verified</c>,
    /// and means none of them. Before the fix the server ORed the negations and every finding matched.
    /// </summary>
    [Theory]
    [InlineData("lifecycle!=Active|Verified", new[] { 2 })]
    [InlineData("impact!=4|3", new int[0])]
    [InlineData("impact!=3", new[] { 1, 2, 4 })]
    [InlineData("lifecycle!=Mitigated|Verified,impact==4", new[] { 1 })]
    public void TestANegatedChoiceExcludesEveryValue(string filters, int[] expected) =>
        Assert.Equal(expected, Ids(filters));

    /// <summary>
    /// M81 review: the list refuses a filter longer than the facets and saved views take, and one expanding beyond
    /// <see cref="SieveSyntaxTranslator.MaxConditions"/> — Gridify's 400 exception, which the list endpoint answers with
    /// 400 — while a full page of ids, what the findings screen sends to name its hosts, still fits.
    /// </summary>
    [Fact]
    public void TestAnOversizedFilterIsRefusedAndAFullPageOfIdsIsNot()
    {
        Assert.Empty(Ids("title@=" + new string('f', Model.Findings.FindingFilterViewRules.MaxFilterLength - 7)));
        Assert.Throws<Gridify.GridifyQueryException>(() =>
            Ids("title@=" + new string('f', Model.Findings.FindingFilterViewRules.MaxFilterLength - 6)));

        Assert.Throws<Gridify.GridifyQueryException>(() =>
            Ids("id==" + string.Join("|", Enumerable.Range(1, SieveSyntaxTranslator.MaxConditions + 1))));
        Assert.Equal([1, 2, 3, 4], Ids("id==" + string.Join("|", Enumerable.Range(1, SieveSyntaxTranslator.MaxConditions))));
    }

    /// <summary>A date term is written yyyy-MM-dd whatever the user's culture, and read the same way under pt-BR.</summary>
    [Fact]
    public void TestADateTermIsReadInvariantlyUnderAPortugueseCulture()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("pt-BR");
            Assert.Equal([1, 3], Ids("first_detection>=2026-12-08"));
            Assert.Equal([2, 4], Ids("first_detection<2026-12-08"));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    /// <summary>
    /// Regression: "Provável exploração" answered 409 ("Filtro inválido") for a pt-BR user, because the localized
    /// mapper registered the translated field name for epss/lifecycle in a way that dropped the invariant one. The
    /// quick filters must read the same under the UI culture the request resolves the mapper in.
    /// </summary>
    [Theory]
    [InlineData("pt-BR")]
    [InlineData("en-US")]
    public void TestTheQuickFiltersReadTheSameUnderEveryUiCulture(string culture)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo(culture);
            Assert.Equal([1], Ids("epss>=0.5,lifecycle==Active"));
            Assert.Equal([1, 4], Ids("impact==4,lifecycle==Active|Verified"));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
