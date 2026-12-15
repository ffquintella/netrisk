using System;
using System.Linq;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Model.Exceptions;
using Model.Findings;
using ServerServices.Findings;
using ServerServices.Interfaces;
using Xunit;

namespace ServerServices.Tests.ServiceTests;

/// <summary>
/// M82, T530 (S70): the hosts showing one vulnerability — the three keys, the open-only default, the source, the
/// aggregation per host, paging and sorting, the parameter bounds, and the caller's entity scope on findings and hosts.
/// </summary>
[TestSubject(typeof(FindingAffectedHostsService))]
public class FindingAffectedHostsServiceInMemoryTest : InMemoryServiceTestBase
{
    private readonly IFindingAffectedHostsService _svc;

    public FindingAffectedHostsServiceInMemoryTest()
    {
        _svc = ActivatorUtilities.CreateInstance<FindingAffectedHostsService>(ServiceProvider);

        Seed(ctx =>
        {
            ctx.Users.Add(User(7, "Bruno"));
            ctx.Users.Add(User(8, "Ana"));
            ctx.Entities.Add(new Entity { Id = 1, DefinitionName = "application", DefinitionVersion = "1", Status = "active" });
            ctx.Entities.Add(new Entity { Id = 2, DefinitionName = "application", DefinitionVersion = "1", Status = "active" });

            ctx.Hosts.Add(Host(1, "alpha", 1));
            ctx.Hosts.Add(Host(2, "bravo", 1));
            ctx.Hosts.Add(Host(3, "charlie", 2));
            ctx.Hosts.Add(Host(4, "delta", 1));

            // Plugin 100 from nessus: alpha twice (one closed), bravo, charlie (another entity), delta through zap.
            ctx.Vulnerabilities.Add(Finding(1, 1, 1, "4", FindingStatus.Active, rule: "100", analyst: 7,
                first: new DateTime(2026, 3, 1), last: new DateTime(2026, 3, 9)));
            ctx.Vulnerabilities.Add(Finding(2, 1, 1, "2", FindingStatus.Mitigated, rule: "100", analyst: 8,
                first: new DateTime(2026, 1, 1), last: new DateTime(2026, 4, 1)));
            ctx.Vulnerabilities.Add(Finding(3, 2, 1, "3", FindingStatus.Verified, rule: "100", analyst: 8));
            ctx.Vulnerabilities.Add(Finding(4, 3, 2, "4", FindingStatus.Active, rule: "100"));
            ctx.Vulnerabilities.Add(Finding(5, 4, 1, "1", FindingStatus.Active, rule: "100", source: "zap"));
            // A finding with no host is never a host to list.
            ctx.Vulnerabilities.Add(Finding(6, null, 1, "4", FindingStatus.Active, rule: "100"));
            // Another plugin on alpha.
            ctx.Vulnerabilities.Add(Finding(7, 1, 1, "4", FindingStatus.Active, rule: "200"));

            // CVEs: the legacy trailing comma, a lower-case list with a longer id, and a list with spaces.
            ctx.Vulnerabilities.Add(Finding(8, 1, 1, "3", FindingStatus.Active, rule: "300", cves: "CVE-2024-1234,CVE-2024-5678,"));
            ctx.Vulnerabilities.Add(Finding(9, 2, 1, "3", FindingStatus.Active, rule: "301", cves: "cve-2024-12345"));
            ctx.Vulnerabilities.Add(Finding(10, 4, 1, "2", FindingStatus.Active, rule: "302", cves: "CVE-2023-0001, CVE-2024-1234"));

            // Scope traps: a finding of entity 1 on charlie (entity 2), and one of entity 2 on alpha (entity 1).
            ctx.Vulnerabilities.Add(Finding(11, 3, 1, "4", FindingStatus.Active, rule: "400"));
            ctx.Vulnerabilities.Add(Finding(12, 1, 2, "4", FindingStatus.Active, rule: "400"));
        });
    }

    private static User User(int id, string name) => new()
    {
        Value = id, Name = name, Type = "local", Email = $"u{id}@example.invalid", Password = [1], Enabled = true
    };

    private static Host Host(int id, string name, int entity) => new()
    {
        Id = id, HostName = name, Ip = $"10.0.0.{id}", Status = 1, Source = "manual", RegistrationDate = new DateTime(2026, 1, 1),
        EntityId = entity
    };

    private static Vulnerability Finding(int id, int? host, int entity, string severity, FindingStatus lifecycle,
        string? rule = null, string? cves = null, int? analyst = null, string source = "nessus", DateTime? first = null,
        DateTime? last = null) => new()
    {
        Id = id, Title = $"Finding {rule}", Status = 1, DetectionCount = 1, FirstDetection = first ?? new DateTime(2026, 2, 1),
        LastDetection = last ?? new DateTime(2026, 2, 2), Severity = severity, LifecycleStatus = lifecycle, HostId = host,
        EntityId = entity, RuleId = rule, Cves = cves, AnalystId = analyst, ImportSource = source
    };

    private Task<AffectedHostsPage> Query(string kind, string value, string? source = null, bool includeClosed = false,
        int page = 1, int pageSize = 50, string? sort = null) =>
        _svc.GetAffectedHostsAsync(new AffectedHostsQuery
        {
            Kind = kind, Value = value, Source = source, IncludeClosed = includeClosed, Page = page, PageSize = pageSize, Sort = sort
        });

    [Fact]
    public async Task TestAPluginListsEachHostOnceWithItsOpenFindings()
    {
        var result = await Query("plugin", "100", source: "nessus");

        // Open only: alpha's mitigated finding does not count; delta is zap's; the hostless finding is no host.
        Assert.Equal(["alpha", "charlie", "bravo"], result.Items.Select(h => h.HostName));
        Assert.Equal(3, result.TotalHosts);
        Assert.Equal(3, result.TotalFindings);
        var alpha = result.Items[0];
        Assert.Equal((1, "10.0.0.1", 1, 1, "4"), (alpha.HostId, alpha.Ip, alpha.Findings, alpha.OpenFindings, alpha.Severity));
        Assert.Equal(FindingStatus.Active, alpha.Lifecycle);
        Assert.Equal(["Bruno"], alpha.Assignees);
        Assert.Equal(("plugin", "100", "nessus", "-severity"), (result.Kind, result.Value, result.Source, result.Sort));
    }

    [Fact]
    public async Task TestClosedFindingsCountWhenAskedAndAggregatePerHost()
    {
        var result = await Query("plugin", "100", source: "nessus", includeClosed: true, sort: "hostname");

        var alpha = result.Items[0];
        Assert.Equal("alpha", alpha.HostName);
        Assert.Equal((2, 1), (alpha.Findings, alpha.OpenFindings));
        Assert.Equal("4", alpha.Severity);
        Assert.Equal(FindingStatus.Active, alpha.Lifecycle);
        Assert.Equal((new DateTime(2026, 1, 1), new DateTime(2026, 4, 1)), (alpha.FirstDetection, alpha.LastDetection));
        Assert.Equal(["Ana", "Bruno"], alpha.Assignees);
        Assert.Equal(4, result.TotalFindings);
    }

    [Fact]
    public async Task TestWithoutASourceEveryScannerCounts()
    {
        var result = await Query("plugin", "100", sort: "hostname");

        Assert.Equal(["alpha", "bravo", "charlie", "delta"], result.Items.Select(h => h.HostName));
    }

    /// <summary>An exact token: a longer id never matches, and the stored list's spacing and case do not matter.</summary>
    [Fact]
    public async Task TestACveMatchesItsExactIdInAnyListShape()
    {
        var result = await Query("cve", " cve-2024-1234 ", sort: "hostname");

        Assert.Equal(["alpha", "delta"], result.Items.Select(h => h.HostName));
        Assert.Equal("CVE-2024-1234", result.Value);
        Assert.Equal(["bravo"], (await Query("cve", "CVE-2024-12345")).Items.Select(h => h.HostName));
    }

    [Fact]
    public async Task TestATitleMatchesExactly()
    {
        Assert.Equal(["alpha"], (await Query("title", "Finding 200")).Items.Select(h => h.HostName));
        Assert.Empty((await Query("title", "Finding 20")).Items);
    }

    [Fact]
    public async Task TestAnUnknownVulnerabilityIsAnEmptyPage()
    {
        var result = await Query("plugin", "nope");

        Assert.Empty(result.Items);
        Assert.Equal((0, 0), (result.TotalHosts, result.TotalFindings));
    }

    [Fact]
    public async Task TestPagesSplitTheHostsAndKeepTheTotals()
    {
        var first = await Query("plugin", "100", page: 1, pageSize: 3, sort: "-hostname");
        var second = await Query("plugin", "100", page: 2, pageSize: 3, sort: "-hostname");

        Assert.Equal(["delta", "charlie", "bravo"], first.Items.Select(h => h.HostName));
        Assert.Equal(["alpha"], second.Items.Select(h => h.HostName));
        Assert.Equal((4, 4), (first.TotalHosts, second.TotalHosts));
    }

    /// <summary>Each sort field orders the whole set; ties fall back to the host name.</summary>
    [Theory]
    [InlineData("severity", false, "delta,bravo,alpha,charlie")]
    [InlineData("lifecycle", false, "alpha,charlie,delta,bravo")]
    [InlineData("lastDetection", false, "bravo,charlie,delta,alpha")]
    [InlineData("-firstDetection", false, "alpha,bravo,charlie,delta")]
    [InlineData("findings", true, "bravo,charlie,delta,alpha")]
    [InlineData("-FINDINGS", true, "alpha,bravo,charlie,delta")]
    public async Task TestEachSortFieldOrdersTheHosts(string sort, bool includeClosed, string expected)
    {
        var result = await Query("plugin", "100", includeClosed: includeClosed, sort: sort);

        Assert.Equal(expected.Split(','), result.Items.Select(h => h.HostName));
    }

    /// <summary>
    /// The host's scope, not only the finding's: a visible finding on a host of another entity is neither listed nor
    /// counted, and another entity's finding on a visible host is not either.
    /// </summary>
    [Fact]
    public async Task TestOnlyHostsAndFindingsInTheCallersScopeAreListedOrCounted()
    {
        ScopeTo(1);

        var plugin = await Query("plugin", "100", source: "nessus");
        Assert.Equal(["alpha", "bravo"], plugin.Items.Select(h => h.HostName));
        Assert.Equal((2, 2), (plugin.TotalHosts, plugin.TotalFindings));

        var traps = await Query("plugin", "400");
        Assert.Empty(traps.Items);
        Assert.Equal((0, 0), (traps.TotalHosts, traps.TotalFindings));
    }

    [Fact]
    public async Task TestNoScopeListsNothing()
    {
        ScopeToNothing();

        var result = await Query("plugin", "100");

        Assert.Empty(result.Items);
        Assert.Equal(0, result.TotalHosts);
    }

    [Theory]
    [InlineData(null, "1", null, 1, 50, null, "kind")]
    [InlineData("rule", "1", null, 1, 50, null, "kind")]
    [InlineData("plugin", " ", null, 1, 50, null, "value")]
    [InlineData("cve", "log4j", null, 1, 50, null, "value")]
    [InlineData("plugin", "1", null, 0, 50, null, "page")]
    [InlineData("plugin", "1", null, int.MaxValue, 50, null, "page")]
    [InlineData("plugin", "1", null, 1, 0, null, "pageSize")]
    [InlineData("plugin", "1", null, 1, 101, null, "pageSize")]
    [InlineData("plugin", "1", null, 1, 50, "title", "sort")]
    [InlineData("plugin", "1", null, 1, 50, "--severity", "sort")]
    public async Task TestAParameterOutsideTheRulesIsRefused(string? kind, string value, string? source, int page,
        int pageSize, string? sort, string parameter)
    {
        var ex = await Assert.ThrowsAsync<InvalidParameterException>(() => _svc.GetAffectedHostsAsync(new AffectedHostsQuery
        {
            Kind = kind, Value = value, Source = source, Page = page, PageSize = pageSize, Sort = sort
        }));

        Assert.Equal(parameter, ex.ParameterName);
    }

    [Fact]
    public async Task TestOverLongValuesAreRefused()
    {
        var value = await Assert.ThrowsAsync<InvalidParameterException>(() =>
            Query("title", new string('a', AffectedHostsRules.MaxValueLength + 1)));
        var source = await Assert.ThrowsAsync<InvalidParameterException>(() =>
            Query("plugin", "100", source: new string('a', AffectedHostsRules.MaxSourceLength + 1)));

        Assert.Equal(("value", "source"), (value.ParameterName, source.ParameterName));
    }
}
