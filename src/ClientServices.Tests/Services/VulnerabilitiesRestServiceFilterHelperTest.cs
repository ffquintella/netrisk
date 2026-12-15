using System;
using System.Collections.Generic;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using ClientServices.Services;
using ClientServices.Tests.Mock;
using JetBrains.Annotations;
using Model.Exceptions;
using Model.Findings;
using RestSharp;
using Xunit;

namespace ClientServices.Tests.Services;

/// <summary>
/// M81 (S69) — the findings filter helper's calls on <see cref="VulnerabilitiesRestService"/> over the stub backend: the
/// routes, query and bodies sent for the facets (T524) and the saved views (T528), and each refusal as the screen gets it.
/// The backend throws on errors like production's client, so the error-reporting path is the one under test.
/// </summary>
[TestSubject(typeof(VulnerabilitiesRestService))]
public class VulnerabilitiesRestServiceFilterHelperTest : BaseServiceTest
{
    private readonly StubRestBackend _backend = new() { ThrowsOnErrorResponses = true };
    private readonly IVulnerabilitiesService _service;

    public VulnerabilitiesRestServiceFilterHelperTest()
    {
        _service = ResolveWith<IVulnerabilitiesService>(_backend);
    }

    private static FindingFilterViewDto View(int id = 4) => new()
    {
        Id = id, Name = "Critical open", Filter = "impact==Critical", IsOwner = true, OwnerId = 1,
        CreatedAt = new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc)
    };

    private static FindingFilterViewRequest Request() =>
        new() { Name = "Critical open", Filter = "impact==Critical", SearchText = "log4j", IsShared = true, IsDefault = true };

    // --- facets ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestFacetsSendTheFilterAndFieldsAndReadTheCounts()
    {
        _backend.OnGet("/Vulnerabilities/Facets", new List<FindingFacet>
        {
            new() { Field = "impact", Values = [new FindingFacetValue { Value = "High", Count = 3 }, new FindingFacetValue { Count = 1 }] }
        });

        var facets = await _service.GetFacetsAsync("lifecycle==Active,epss>=0.5", ["impact", "lifecycle"]);

        var impact = Assert.Single(facets);
        Assert.Equal("impact", impact.Field);
        Assert.Equal(["High", null], impact.Values.ConvertAll(v => v.Value));
        Assert.Equal([3, 1], impact.Values.ConvertAll(v => v.Count));
        var query = Uri.UnescapeDataString(_backend.LastRequest.Query);
        Assert.Contains("fields=impact,lifecycle", query);
        Assert.Contains("filters=lifecycle==Active,epss>=0.5", query);
    }

    [Fact]
    public async Task TestFacetsWithoutAFilterSendNone()
    {
        _backend.OnGet("/Vulnerabilities/Facets", new List<FindingFacet>());

        await _service.GetFacetsAsync("  ", ["impact"]);

        Assert.DoesNotContain("filters", _backend.LastRequest.Query);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Conflict)]
    public async Task TestARefusedFilterIsABadFilterWithTheServersReason(HttpStatusCode status)
    {
        _backend.OnGet("/Vulnerabilities/Facets", "'Actve' is not a lifecycle value", status);

        var ex = await Assert.ThrowsAsync<BadFilterException>(() => _service.GetFacetsAsync("lifecycle==Actve", ["lifecycle"]));

        Assert.Equal("lifecycle==Actve", ex.Filter);
        Assert.Contains("not a lifecycle value", ex.Message);
    }

    [Fact]
    public async Task TestAServerErrorOnFacetsIsACommunicationError()
    {
        _backend.OnStatus(Method.Get, "/Vulnerabilities/Facets", HttpStatusCode.InternalServerError);

        await Assert.ThrowsAsync<RestComunicationException>(() => _service.GetFacetsAsync(null, ["impact"]));
    }

    // --- saved views ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestTheViewsAreListed()
    {
        _backend.OnGet("/Vulnerabilities/FilterViews", new List<FindingFilterViewDto> { View(4), View(5) });

        var views = await _service.GetFilterViewsAsync();

        Assert.Equal([4, 5], views.ConvertAll(v => v.Id));
    }

    [Fact]
    public async Task TestCreatePostsTheViewAndReadsTheSavedOne()
    {
        _backend.OnPost("/Vulnerabilities/FilterViews", View(9), HttpStatusCode.Created);

        var saved = await _service.CreateFilterViewAsync(Request());

        Assert.Equal(9, saved.Id);
        var sent = JsonSerializer.Deserialize<FindingFilterViewRequest>(_backend.LastRequest.Body,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        Assert.Equal("Critical open", sent.Name);
        Assert.True(sent.IsShared);
        Assert.True(sent.IsDefault);
        Assert.Equal("log4j", sent.SearchText);
    }

    [Fact]
    public async Task TestUpdatePutsToTheViewsRoute()
    {
        _backend.OnPut("/Vulnerabilities/FilterViews/4", View(4));

        var saved = await _service.UpdateFilterViewAsync(4, Request());

        Assert.Equal(4, saved.Id);
        Assert.True(_backend.Sent(Method.Put, "/Vulnerabilities/FilterViews/4"));
    }

    [Fact]
    public async Task TestDeleteSendsADelete()
    {
        _backend.OnStatus(Method.Delete, "/Vulnerabilities/FilterViews/4", HttpStatusCode.NoContent);

        await _service.DeleteFilterViewAsync(4);

        Assert.True(_backend.Sent(Method.Delete, "/Vulnerabilities/FilterViews/4"));
    }

    /// <summary>403 — not the owner, or sharing without the permission — keeps its status for the screen to explain.</summary>
    [Fact]
    public async Task TestAForbiddenWriteKeepsItsStatus()
    {
        _backend.OnStatus(Method.Post, "/Vulnerabilities/FilterViews", HttpStatusCode.Forbidden);
        _backend.OnStatus(Method.Put, "/Vulnerabilities/FilterViews/4", HttpStatusCode.Forbidden);
        _backend.OnStatus(Method.Delete, "/Vulnerabilities/FilterViews/4", HttpStatusCode.Forbidden);

        Assert.Equal(HttpStatusCode.Forbidden,
            (await Assert.ThrowsAsync<InvalidHttpRequestException>(() => _service.CreateFilterViewAsync(Request()))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await Assert.ThrowsAsync<InvalidHttpRequestException>(() => _service.UpdateFilterViewAsync(4, Request()))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await Assert.ThrowsAsync<InvalidHttpRequestException>(() => _service.DeleteFilterViewAsync(4))).StatusCode);
    }

    [Fact]
    public async Task TestAnInvalidViewKeepsItsStatus()
    {
        _backend.OnPost("/Vulnerabilities/FilterViews", "A view needs a name.", HttpStatusCode.BadRequest);

        var ex = await Assert.ThrowsAsync<InvalidHttpRequestException>(() => _service.CreateFilterViewAsync(Request()));

        Assert.Equal(HttpStatusCode.BadRequest, ex.StatusCode);
    }

    [Fact]
    public async Task TestAViewTheCallerCannotSeeIsNotFound()
    {
        _backend.OnStatus(Method.Put, "/Vulnerabilities/FilterViews/4", HttpStatusCode.NotFound);
        _backend.OnStatus(Method.Delete, "/Vulnerabilities/FilterViews/4", HttpStatusCode.NotFound);

        await Assert.ThrowsAsync<DataNotFoundException>(() => _service.UpdateFilterViewAsync(4, Request()));
        await Assert.ThrowsAsync<DataNotFoundException>(() => _service.DeleteFilterViewAsync(4));
    }

    [Fact]
    public async Task TestAnUnreadableAnswerIsReported()
    {
        _backend.OnContent(Method.Get, "/Vulnerabilities/FilterViews", "<html>sign in</html>", "text/html");

        await Assert.ThrowsAsync<InvalidHttpRequestException>(() => _service.GetFilterViewsAsync());
    }

    [Fact]
    public async Task TestNullArgumentsAreRefusedBeforeSending()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => _service.CreateFilterViewAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => _service.UpdateFilterViewAsync(1, null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => _service.GetFacetsAsync(null, null!));
        Assert.Empty(_backend.Requests);
    }
}
