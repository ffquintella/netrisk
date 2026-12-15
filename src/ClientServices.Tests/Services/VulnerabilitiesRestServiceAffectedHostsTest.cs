using System;
using System.Net;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using ClientServices.Services;
using ClientServices.Tests.Mock;
using DAL.Enums;
using JetBrains.Annotations;
using Model.Exceptions;
using Model.Findings;
using RestSharp;
using Xunit;

namespace ClientServices.Tests.Services;

/// <summary>
/// M82, T530 (S70) — <see cref="VulnerabilitiesRestService.GetAffectedHostsAsync"/> over the stub backend: the query it
/// sends, the page it reads back, and each refusal as the dialog gets it.
/// </summary>
[TestSubject(typeof(VulnerabilitiesRestService))]
public class VulnerabilitiesRestServiceAffectedHostsTest : BaseServiceTest
{
    private const string Route = "/Vulnerabilities/AffectedHosts";

    private readonly StubRestBackend _backend = new() { ThrowsOnErrorResponses = true };
    private readonly IVulnerabilitiesService _service;

    public VulnerabilitiesRestServiceAffectedHostsTest()
    {
        _service = ResolveWith<IVulnerabilitiesService>(_backend);
    }

    private static AffectedHostsPage Page() => new()
    {
        Kind = "plugin", Value = "12345", Source = "nessus", TotalHosts = 2, TotalFindings = 3, Page = 1, PageSize = 50,
        Sort = "-severity",
        Items =
        [
            new AffectedHostDto
            {
                HostId = 7, HostName = "web01", Ip = "10.0.0.7", Findings = 2, OpenFindings = 1, Severity = "4",
                Lifecycle = FindingStatus.Verified, FirstDetection = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                LastDetection = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc), Assignees = ["Ana", "Bruno"]
            }
        ]
    };

    [Fact]
    public async Task TestTheQueryIsSentAndThePageRead()
    {
        _backend.OnGet(Route, Page());

        var page = await _service.GetAffectedHostsAsync(new AffectedHostsQuery
        {
            Kind = "plugin", Value = "12345", Source = "nessus", IncludeClosed = true, Page = 2, PageSize = 25,
            Sort = "hostname"
        });

        Assert.Equal(2, page.TotalHosts);
        Assert.Equal(3, page.TotalFindings);
        var host = Assert.Single(page.Items);
        Assert.Equal(7, host.HostId);
        Assert.Equal("web01", host.HostName);
        Assert.Equal(FindingStatus.Verified, host.Lifecycle);
        Assert.Equal(["Ana", "Bruno"], host.Assignees);

        var query = Uri.UnescapeDataString(_backend.LastRequest.Query);
        Assert.Contains("kind=plugin", query);
        Assert.Contains("value=12345", query);
        Assert.Contains("source=nessus", query);
        Assert.Contains("includeClosed=true", query);
        Assert.Contains("page=2", query);
        Assert.Contains("pageSize=25", query);
        Assert.Contains("sort=hostname", query);
    }

    [Fact]
    public async Task TestNoSourceAndNoSortSendNeither()
    {
        _backend.OnGet(Route, Page());

        await _service.GetAffectedHostsAsync(new AffectedHostsQuery { Kind = "cve", Value = "CVE-2024-1234", Source = " " });

        var query = Uri.UnescapeDataString(_backend.LastRequest.Query);
        Assert.DoesNotContain("source=", query);
        Assert.DoesNotContain("sort=", query);
        Assert.Contains("includeClosed=false", query);
    }

    [Fact]
    public async Task TestABadRequestKeepsItsStatus()
    {
        _backend.OnGet(Route, "The value is not a CVE id (CVE-YYYY-NNNN).", HttpStatusCode.BadRequest);

        var ex = await Assert.ThrowsAsync<InvalidHttpRequestException>(() =>
            _service.GetAffectedHostsAsync(new AffectedHostsQuery { Kind = "cve", Value = "log4j" }));

        Assert.Equal(HttpStatusCode.BadRequest, ex.StatusCode);
    }

    [Fact]
    public async Task TestAServerFailureIsACommunicationError()
    {
        _backend.OnStatus(Method.Get, Route, HttpStatusCode.InternalServerError);

        await Assert.ThrowsAsync<RestComunicationException>(() =>
            _service.GetAffectedHostsAsync(new AffectedHostsQuery { Kind = "plugin", Value = "1" }));
    }

    [Fact]
    public async Task TestAnUnreadableBodyIsRefused()
    {
        _backend.OnContent(Method.Get, Route, "not json", "application/json");

        await Assert.ThrowsAsync<InvalidHttpRequestException>(() =>
            _service.GetAffectedHostsAsync(new AffectedHostsQuery { Kind = "plugin", Value = "1" }));
    }
}
