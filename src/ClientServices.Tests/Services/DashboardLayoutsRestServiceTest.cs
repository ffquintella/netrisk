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
using Model.Layouts;
using RestSharp;
using Xunit;

namespace ClientServices.Tests.Services;

/// <summary>
/// M71, T452 (S61 §8.3) — <see cref="DashboardLayoutsRestService"/> over the stub backend, with the error-reporting
/// client production uses: the routes and body sent, 204 as "no layout", 404 as an older server, each layout refusal as
/// its code, and a transport or server failure as itself. T460 adds the organisation default's routes.
/// </summary>
[TestSubject(typeof(DashboardLayoutsRestService))]
public class DashboardLayoutsRestServiceTest : BaseServiceTest
{
    private const string Route = "/DashboardLayouts/main";

    private readonly StubRestBackend _backend = new() { ThrowsOnErrorResponses = true };
    private readonly IDashboardLayoutsService _service;

    public DashboardLayoutsRestServiceTest()
    {
        _service = ResolveWith<IDashboardLayoutsService>(_backend);
    }

    private static DashboardLayoutDto Layout(int revision = 3) => new("main", 1, revision,
        new DateTime(2026, 12, 18, 10, 0, 0, DateTimeKind.Utc),
        [new DashboardPanelDto("p1", "icr.headline", 3, 1, new Dictionary<string, string> { ["node"] = "org" })]);

    private static DashboardLayoutSaveRequest Request(int? revision = 3) => new(1, revision,
        [new DashboardPanelDto("p1", "icr.trend", 6, 1, new Dictionary<string, string> { ["windowDays"] = "90" })]);

    // --- GET ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestASavedLayoutIsRead()
    {
        _backend.OnGet(Route, JsonSerializer.Serialize(Layout(), JsonSerializerOptions.Web));

        var lookup = await _service.GetAsync();

        Assert.Equal(DashboardLayoutAvailability.Saved, lookup.Availability);
        Assert.Equal(3, lookup.Layout!.Revision);
        var panel = Assert.Single(lookup.Layout.Panels);
        Assert.Equal(("p1", "icr.headline", 3, 1, "org"), (panel.Id, panel.Type, panel.ColSpan, panel.RowSpan, panel.Settings["node"]));
        Assert.True(_backend.Sent(Method.Get, Route));
    }

    [Fact]
    public async Task Test204IsNoLayoutOfTheirOwn()
    {
        _backend.OnStatus(Method.Get, Route, HttpStatusCode.NoContent);

        var lookup = await _service.GetAsync();

        Assert.Equal(DashboardLayoutAvailability.NotSaved, lookup.Availability);
        Assert.Null(lookup.Layout);
    }

    /// <summary>S61 §8.3 and criterion 14: a server without the route answers 404, and the client falls back to the default.</summary>
    [Fact]
    public async Task Test404IsAServerWithoutDashboardLayouts()
    {
        _backend.OnStatus(Method.Get, Route, HttpStatusCode.NotFound);

        var lookup = await _service.GetAsync();

        Assert.Equal(DashboardLayoutAvailability.ServerUnsupported, lookup.Availability);
        Assert.Null(lookup.Layout);
    }

    [Fact]
    public async Task TestAServerErrorOnReadIsACommunicationError()
    {
        _backend.OnStatus(Method.Get, Route, HttpStatusCode.InternalServerError);

        await Assert.ThrowsAsync<RestComunicationException>(() => _service.GetAsync());
    }

    [Fact]
    public async Task TestAnUnreadableLayoutIsReportedNotReturnedEmpty()
    {
        _backend.OnContent(Method.Get, Route, "<html>proxy</html>", "text/html");

        await Assert.ThrowsAsync<InvalidHttpRequestException>(() => _service.GetAsync());
    }

    // --- PUT ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestSavePutsTheRequestAndReadsTheSavedLayout()
    {
        _backend.OnPut(Route, JsonSerializer.Serialize(Layout(4), JsonSerializerOptions.Web));

        var saved = await _service.SaveAsync(Request());

        Assert.Equal(4, saved.Revision);
        var sent = JsonDocument.Parse(_backend.LastRequest.Body).RootElement;
        Assert.Equal("PUT", _backend.LastRequest.Method);
        Assert.Equal(1, sent.GetProperty("schema").GetInt32());
        Assert.Equal(3, sent.GetProperty("revision").GetInt32());
        var panel = sent.GetProperty("panels")[0];
        Assert.Equal("icr.trend", panel.GetProperty("type").GetString());
        Assert.Equal(6, panel.GetProperty("colSpan").GetInt32());
        Assert.Equal("90", panel.GetProperty("settings").GetProperty("windowDays").GetString());
    }

    /// <summary>The body is exactly the contract the server's strict validator reads: no extra property, a null revision kept.</summary>
    [Fact]
    public async Task TestACreateSendsANullRevisionAndOnlyTheContractsProperties()
    {
        _backend.OnPut(Route, JsonSerializer.Serialize(Layout(1), JsonSerializerOptions.Web));

        await _service.SaveAsync(Request(revision: null));

        var sent = JsonDocument.Parse(_backend.LastRequest.Body).RootElement;
        Assert.Equal(JsonValueKind.Null, sent.GetProperty("revision").ValueKind);
        Assert.Equal(["schema", "revision", "panels"], Names(sent));
        Assert.Equal(["id", "type", "colSpan", "rowSpan", "settings"], Names(sent.GetProperty("panels")[0]));
    }

    private static List<string> Names(JsonElement element)
    {
        var names = new List<string>();
        foreach (var property in element.EnumerateObject()) names.Add(property.Name);
        return names;
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, DashboardLayoutRules.LayoutStale, true)]
    [InlineData(HttpStatusCode.BadRequest, DashboardLayoutRules.LayoutTooManyPanels, false)]
    [InlineData(HttpStatusCode.BadRequest, DashboardLayoutRules.LayoutInvalid, false)]
    public async Task TestARefusedSaveCarriesTheServersCode(HttpStatusCode status, string code, bool stale)
    {
        _backend.OnPut(Route, new { error = code, message = "refused for a reason" }, status);

        var ex = await Assert.ThrowsAsync<DashboardLayoutRefusedException>(() => _service.SaveAsync(Request()));

        Assert.Equal(code, ex.Code);
        Assert.Equal(stale, ex.IsStale);
        Assert.Equal("refused for a reason", ex.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, DashboardLayoutRules.LayoutStale)]
    [InlineData(HttpStatusCode.BadRequest, DashboardLayoutRules.LayoutInvalid)]
    public async Task TestARefusalWithoutABodyIsCodedByItsStatus(HttpStatusCode status, string code)
    {
        _backend.OnStatus(Method.Put, Route, status);

        var ex = await Assert.ThrowsAsync<DashboardLayoutRefusedException>(() => _service.SaveAsync(Request()));

        Assert.Equal(code, ex.Code);
    }

    /// <summary>The third line is read-only (S50): its 403 must reach the screen as a refusal, not as a layout rule.</summary>
    [Fact]
    public async Task TestAForbiddenSaveKeepsItsStatus()
    {
        _backend.OnStatus(Method.Put, Route, HttpStatusCode.Forbidden);

        var ex = await Assert.ThrowsAsync<InvalidHttpRequestException>(() => _service.SaveAsync(Request()));

        Assert.Equal(HttpStatusCode.Forbidden, ex.StatusCode);
    }

    [Fact]
    public async Task TestASaveIsSentOnceEvenWhenTheServerFails()
    {
        var backend = new StubRestBackend { ThrowsOnErrorResponses = true, RetriesLikeProduction = true };
        backend.OnStatus(Method.Put, Route, HttpStatusCode.InternalServerError);
        var service = ResolveWith<IDashboardLayoutsService>(backend);

        await Assert.ThrowsAsync<RestComunicationException>(() => service.SaveAsync(Request()));

        Assert.Single(backend.Requests);
    }

    // --- DELETE ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestResetDeletesTheLayout()
    {
        _backend.OnStatus(Method.Delete, Route, HttpStatusCode.NoContent);

        await _service.ResetAsync();

        Assert.True(_backend.Sent(Method.Delete, Route));
    }

    [Fact]
    public async Task TestAFailedResetIsReported()
    {
        _backend.OnStatus(Method.Delete, Route, HttpStatusCode.InternalServerError);

        await Assert.ThrowsAsync<RestComunicationException>(() => _service.ResetAsync());
    }

    [Fact]
    public async Task TestTheKeyIsEscapedIntoTheRoute()
    {
        _backend.OnStatus(Method.Get, "/DashboardLayouts/a%2Fb", HttpStatusCode.NoContent);

        await _service.GetAsync("a/b");

        Assert.Equal("/DashboardLayouts/a%2Fb", _backend.LastRequest.Path);
    }

    // --- T460: the organisation default ---------------------------------------------------------------------------

    private const string DefaultRoute = Route + "/Default";

    [Fact]
    public async Task TestTheOrganisationDefaultIsRead()
    {
        _backend.OnGet(DefaultRoute, JsonSerializer.Serialize(Layout(5), JsonSerializerOptions.Web));

        var lookup = await _service.GetDefaultAsync();

        Assert.Equal(DashboardLayoutAvailability.Saved, lookup.Availability);
        Assert.Equal(5, lookup.Layout!.Revision);
        Assert.Equal("icr.headline", Assert.Single(lookup.Layout.Panels).Type);
        Assert.True(_backend.Sent(Method.Get, DefaultRoute));
        Assert.False(_backend.Sent(Method.Get, Route));
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent, DashboardLayoutAvailability.NotSaved)]
    [InlineData(HttpStatusCode.NotFound, DashboardLayoutAvailability.ServerUnsupported)]
    public async Task TestNoOrganisationDefaultAndAnOlderServerAreTold(HttpStatusCode status, DashboardLayoutAvailability expected)
    {
        _backend.OnStatus(Method.Get, DefaultRoute, status);

        var lookup = await _service.GetDefaultAsync();

        Assert.Equal(expected, lookup.Availability);
        Assert.Null(lookup.Layout);
    }

    [Fact]
    public async Task TestAServerErrorOnReadingTheDefaultIsACommunicationError()
    {
        _backend.OnStatus(Method.Get, DefaultRoute, HttpStatusCode.InternalServerError);

        await Assert.ThrowsAsync<RestComunicationException>(() => _service.GetDefaultAsync());
    }

    [Fact]
    public async Task TestSettingTheDefaultPutsTheContractToItsOwnRoute()
    {
        _backend.OnPut(DefaultRoute, JsonSerializer.Serialize(Layout(2), JsonSerializerOptions.Web));

        var saved = await _service.SaveDefaultAsync(Request(revision: 1));

        Assert.Equal(2, saved.Revision);
        Assert.Equal(("PUT", DefaultRoute), (_backend.LastRequest.Method, _backend.LastRequest.Path));
        var sent = JsonDocument.Parse(_backend.LastRequest.Body).RootElement;
        Assert.Equal(1, sent.GetProperty("revision").GetInt32());
        Assert.Equal(["schema", "revision", "panels"], Names(sent));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, DashboardLayoutRules.DefaultLayoutNodeNotAllowed, false)]
    [InlineData(HttpStatusCode.BadRequest, DashboardLayoutRules.LayoutInvalid, false)]
    [InlineData(HttpStatusCode.Conflict, DashboardLayoutRules.LayoutStale, true)]
    public async Task TestARefusedDefaultCarriesTheServersCode(HttpStatusCode status, string code, bool stale)
    {
        _backend.OnPut(DefaultRoute, new { error = code, message = "refused for a reason" }, status);

        var ex = await Assert.ThrowsAsync<DashboardLayoutRefusedException>(() => _service.SaveDefaultAsync(Request()));

        Assert.Equal((code, stale), (ex.Code, ex.IsStale));
    }

    /// <summary>Without <c>configuration</c> the server answers 403: it must reach the screen as itself, not as a layout rule.</summary>
    [Theory]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    [InlineData("REACH")]
    public async Task TestAForbiddenDefaultWriteKeepsItsStatus(string action)
    {
        var (method, route) = action switch
        {
            "PUT" => (Method.Put, DefaultRoute),
            "DELETE" => (Method.Delete, DefaultRoute),
            _ => (Method.Get, DefaultRoute + "/Reach")
        };
        _backend.OnStatus(method, route, HttpStatusCode.Forbidden);

        var ex = await Assert.ThrowsAsync<InvalidHttpRequestException>(() => action switch
        {
            "PUT" => _service.SaveDefaultAsync(Request()),
            "DELETE" => _service.ResetDefaultAsync(),
            _ => _service.GetDefaultReachAsync()
        });

        Assert.Equal(HttpStatusCode.Forbidden, ex.StatusCode);
    }

    [Fact]
    public async Task TestRemovingTheDefaultDeletesItsRouteOnly()
    {
        _backend.OnStatus(Method.Delete, DefaultRoute, HttpStatusCode.NoContent);

        await _service.ResetDefaultAsync();

        Assert.True(_backend.Sent(Method.Delete, DefaultRoute));
        Assert.False(_backend.Sent(Method.Delete, Route));
    }

    [Fact]
    public async Task TestTheReachIsRead()
    {
        _backend.OnGet(DefaultRoute + "/Reach", new DashboardDefaultLayoutReach(7));

        var reach = await _service.GetDefaultReachAsync();

        Assert.Equal(7, reach.UsersWithoutOwnLayout);
    }

    [Fact]
    public async Task TestTheKeyIsEscapedIntoTheDefaultRoute()
    {
        _backend.OnStatus(Method.Get, "/DashboardLayouts/a%2Fb/Default", HttpStatusCode.NoContent);

        await _service.GetDefaultAsync("a/b");

        Assert.Equal("/DashboardLayouts/a%2Fb/Default", _backend.LastRequest.Path);
    }
}
