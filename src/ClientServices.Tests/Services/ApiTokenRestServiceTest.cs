using System;
using System.Collections.Generic;
using System.Linq;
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
/// Drives <see cref="ApiTokenRestService"/> (T592, S77 D8) over <see cref="StubRestBackend"/>: the route of every call in
/// both modes, the body each mode may send, the fields T590 added to a listed token, and how a refusal reaches a screen
/// (the server's sentence, its code and status, on the client the application really uses).
/// </summary>
[TestSubject(typeof(ApiTokenRestService))]
public class ApiTokenRestServiceTest : BaseServiceTest
{
    private readonly StubRestBackend _backend = new();
    private readonly IApiTokenService _service;

    public ApiTokenRestServiceTest()
    {
        _service = ResolveWith<IApiTokenService>(_backend);
    }

    private static JsonElement Body(RecordedRequest request) => JsonDocument.Parse(request.Body).RootElement;

    private static object Token(int id, int state = 0) => new
    {
        id, name = "cmdb-sync", keyId = "3f9c1a2b", scopes = new[] { "hosts:read" }, userId = 7, userLogin = "svc-cmdb",
        createdById = 1, createdByLogin = "admin", inheritsUserPermissions = false,
        delegatedPermissions = new[] { "hosts", "hosts_create" }, effectivePermissions = new[] { "hosts" },
        dormantPermissions = new[] { "hosts_create" }, entityId = 12, entityName = "Application A", isEntityBound = true,
        state, replacesTokenId = 3, replacedByTokenId = (int?)null, revocationReason = (int?)null,
        lastUsedIp = "192.0.2.25", rateLimitPerMinute = 120, isUsable = true,
        allowedNetworks = new[] { "192.0.2.0/24", "2001:db8::/32" }
    };

    private static object Issued(int id) => new
    {
        id, name = "cmdb-sync", keyId = "3f9c1a2b", secret = "nrk_3f9c1a2b_example", scopes = new[] { "hosts:read" },
        expiresAt = "2027-03-18T10:00:00Z", replacesTokenId = 3, replacedTokenExpiresAt = "2026-12-23T10:00:00Z"
    };

    // ---------------------------------------------------------------- reads

    [Fact]
    public async Task TestOwnListReadsMineWithoutRevokedByDefault()
    {
        _backend.OnGet("/ApiTokens/mine", new[] { Token(1) });

        var tokens = await _service.ListAsync(ApiTokenListMode.Own);

        Assert.Single(tokens);
        Assert.Equal("GET /ApiTokens/mine?includeRevoked=false", _backend.LastRequest.ToString());
    }

    [Fact]
    public async Task TestAllListSendsTheOwnerAndStateFilters()
    {
        _backend.OnGet("/ApiTokens", new[] { Token(1) });

        await _service.ListAsync(ApiTokenListMode.All,
            new ApiTokenListQuery { OwnerId = 7, State = ApiTokenState.ExpiringSoon, IncludeRevoked = true });

        var query = _backend.LastRequest.Query;
        Assert.Equal("/ApiTokens", _backend.LastRequest.Path);
        Assert.Contains("includeRevoked=true", query);
        Assert.Contains("userId=7", query);
        Assert.Contains("state=ExpiringSoon", query);
    }

    [Fact]
    public async Task TestOwnListNeverSendsAnOwner()
    {
        _backend.OnGet("/ApiTokens/mine", Array.Empty<object>());

        await _service.ListAsync(ApiTokenListMode.Own, new ApiTokenListQuery { OwnerId = 9 });

        Assert.DoesNotContain("userId", _backend.LastRequest.Query);
    }

    [Fact]
    public async Task TestAListedTokenCarriesWhatT590Added()
    {
        _backend.OnGet("/ApiTokens", new[] { Token(1, state: (int)ApiTokenState.EntityDeleted) });

        var token = (await _service.ListAsync(ApiTokenListMode.All)).Single();

        Assert.Equal(ApiTokenState.EntityDeleted, token.State);
        Assert.Equal("svc-cmdb", token.UserLogin);
        Assert.Equal("admin", token.CreatedByLogin);
        Assert.Equal(["hosts", "hosts_create"], token.DelegatedPermissions);
        Assert.Equal(["hosts_create"], token.DormantPermissions!);
        Assert.Equal("Application A", token.EntityName);
        Assert.True(token.IsEntityBound);
        Assert.Equal(3, token.ReplacesTokenId);
        Assert.Equal(120, token.RateLimitPerMinute);
        Assert.Equal("192.0.2.25", token.LastUsedIp);
        Assert.Equal(["192.0.2.0/24", "2001:db8::/32"], token.AllowedNetworks);
    }

    [Theory]
    [InlineData(ApiTokenListMode.Own, "/ApiTokens/mine/scope-catalog")]
    [InlineData(ApiTokenListMode.All, "/ApiTokens/scope-catalog")]
    public async Task TestTheScopeCatalogIsReadFromTheModesRoute(ApiTokenListMode mode, string route)
    {
        _backend.OnGet(route, new[]
        {
            new
            {
                name = "hosts:write", descriptionKey = "ApiTokenScopeHostsWriteDesc", description = "Create hosts.",
                required = new[] { "hosts", "hosts_create" }, optional = new[] { "global_scope" },
                offeredAtIssuance = true, declaredByNoAction = false
            }
        });

        var scope = (await _service.GetScopeCatalogAsync(mode)).Single();

        Assert.Equal("hosts:write", scope.Name);
        Assert.Equal("ApiTokenScopeHostsWriteDesc", scope.DescriptionKey);
        Assert.Equal(["hosts", "hosts_create"], scope.Required);
        Assert.Equal(["global_scope"], scope.Optional);
        Assert.True(scope.OfferedAtIssuance);
    }

    [Fact]
    public async Task TestOwnDelegableIsTheCallersAndCarriesThePolicy()
    {
        _backend.OnGet("/ApiTokens/mine/delegable", new
        {
            userId = 7, globalScopeOfferable = false, defaultLifetimeDays = 90, maxLifetimeDays = 180,
            rotationOverlapHours = 24, permissions = new[] { new { key = "hosts", name = "Hosts" } }
        });

        var delegable = await _service.GetDelegableAsync(ApiTokenListMode.Own, ownerId: 9);

        Assert.Equal("GET /ApiTokens/mine/delegable", _backend.LastRequest.ToString());
        Assert.Equal(180, delegable.MaxLifetimeDays);
        Assert.Equal(24, delegable.RotationOverlapHours);
        Assert.Equal("hosts", delegable.Permissions.Single().Key);
    }

    [Fact]
    public async Task TestAllDelegableNamesTheOwner()
    {
        _backend.OnGet("/ApiTokens/delegable", new { userId = 9, permissions = Array.Empty<object>() });

        await _service.GetDelegableAsync(ApiTokenListMode.All, ownerId: 9);

        Assert.Equal("GET /ApiTokens/delegable?userId=9", _backend.LastRequest.ToString());
    }

    // ---------------------------------------------------------------- writes

    [Fact]
    public async Task TestOwnIssueSendsOnlyTheSelfServiceFields()
    {
        _backend.OnPost("/ApiTokens/mine", Issued(5), HttpStatusCode.Created);

        var issued = await _service.IssueAsync(ApiTokenListMode.Own, new ApiTokenIssueRequest
        {
            Name = "cmdb-sync", Scopes = ["hosts:read", "hosts:write"],
            ExpiresAt = new DateTime(2027, 3, 18, 10, 0, 0, DateTimeKind.Utc), EntityId = 12,
            Permissions = ["hosts", "hosts_create"], ActsAsUserId = 9
        });

        Assert.Equal("nrk_3f9c1a2b_example", issued.Secret);
        var body = Body(_backend.LastRequest);
        Assert.Equal(["name", "scopes", "expiresAt", "entityId", "permissions"],
            body.EnumerateObject().Select(p => p.Name));
        Assert.Equal("hosts:read,hosts:write", body.GetProperty("scopes").GetString());
        Assert.Equal(12, body.GetProperty("entityId").GetInt32());
    }

    [Fact]
    public async Task TestAllIssueNamesTheOwner()
    {
        _backend.OnPost("/ApiTokens", Issued(5), HttpStatusCode.Created);

        await _service.IssueAsync(ApiTokenListMode.All,
            new ApiTokenIssueRequest { Name = "cmdb-sync", Scopes = ["hosts:read"], ActsAsUserId = 9 });

        Assert.Equal(9, Body(_backend.LastRequest).GetProperty("actsAsUserId").GetInt32());
    }

    /// <summary>T596: the list goes out in either mode when the dialog has one.</summary>
    [Theory]
    [InlineData(ApiTokenListMode.Own, "/ApiTokens/mine")]
    [InlineData(ApiTokenListMode.All, "/ApiTokens")]
    public async Task TestIssueSendsTheAllowedNetworks(ApiTokenListMode mode, string route)
    {
        _backend.OnPost(route, Issued(5), HttpStatusCode.Created);

        await _service.IssueAsync(mode, new ApiTokenIssueRequest
        {
            Name = "cmdb-sync", Scopes = ["hosts:read"], AllowedNetworks = ["192.0.2.0/24", "198.51.100.7"]
        });

        Assert.Equal(["192.0.2.0/24", "198.51.100.7"], Body(_backend.LastRequest).GetProperty("allowedNetworks")
            .EnumerateArray().Select(e => e.GetString()));
    }

    /// <summary>
    /// No list, no field: an API that predates T596 refuses a self-service body naming it, even as null, and an
    /// administration body without it issues an unrestricted token exactly as before.
    /// </summary>
    [Theory]
    [InlineData(ApiTokenListMode.Own, "/ApiTokens/mine")]
    [InlineData(ApiTokenListMode.All, "/ApiTokens")]
    public async Task TestIssueWithoutAllowedNetworksOmitsTheField(ApiTokenListMode mode, string route)
    {
        _backend.OnPost(route, Issued(5), HttpStatusCode.Created);

        await _service.IssueAsync(mode, new ApiTokenIssueRequest { Name = "cmdb-sync", Scopes = ["hosts:read"] });

        Assert.False(Body(_backend.LastRequest).TryGetProperty("allowedNetworks", out _));
    }

    [Theory]
    [InlineData(ApiTokenListMode.Own, "/ApiTokens/mine/5/allowed-networks")]
    [InlineData(ApiTokenListMode.All, "/ApiTokens/5/allowed-networks")]
    public async Task TestSetAllowedNetworksPutsTheWholeListToTheModesRoute(ApiTokenListMode mode, string route)
    {
        _backend.OnPut(route, Token(5));

        var token = await _service.SetAllowedNetworksAsync(mode, 5, ["192.0.2.0/24"]);

        Assert.Equal(["192.0.2.0/24", "2001:db8::/32"], token.AllowedNetworks);
        Assert.Equal($"PUT {route}", _backend.LastRequest.ToString());
        var body = Body(_backend.LastRequest);
        Assert.Equal(["allowedNetworks"], body.EnumerateObject().Select(p => p.Name));
        Assert.Equal(["192.0.2.0/24"], body.GetProperty("allowedNetworks").EnumerateArray().Select(e => e.GetString()));
    }

    /// <summary>An empty list is sent as one, which is how an administrator lifts the restriction.</summary>
    [Fact]
    public async Task TestSetAllowedNetworksSendsAnEmptyListAsAnEmptyArray()
    {
        _backend.OnPut("/ApiTokens/5/allowed-networks", Token(5));

        await _service.SetAllowedNetworksAsync(ApiTokenListMode.All, 5, []);

        Assert.Equal(JsonValueKind.Array, Body(_backend.LastRequest).GetProperty("allowedNetworks").ValueKind);
        Assert.Equal(0, Body(_backend.LastRequest).GetProperty("allowedNetworks").GetArrayLength());
    }

    [Theory]
    [InlineData(ApiTokenListMode.Own, "/ApiTokens/mine/5/rotate")]
    [InlineData(ApiTokenListMode.All, "/ApiTokens/5/rotate")]
    public async Task TestRotateAnswersTheNewSecretAndTheOverlapEnd(ApiTokenListMode mode, string route)
    {
        _backend.OnPost(route, Issued(6));

        var rotated = await _service.RotateAsync(mode, 5);

        Assert.Equal("nrk_3f9c1a2b_example", rotated.Secret);
        Assert.Equal(3, rotated.ReplacesTokenId);
        Assert.NotNull(rotated.ReplacedTokenExpiresAt);
        Assert.Equal($"POST {route}", _backend.LastRequest.ToString());
    }

    [Theory]
    [InlineData(ApiTokenListMode.Own, "/ApiTokens/mine/5/revoke")]
    [InlineData(ApiTokenListMode.All, "/ApiTokens/5/revoke")]
    public async Task TestRevokeGoesToTheModesRoute(ApiTokenListMode mode, string route)
    {
        _backend.OnPost(route, Token(5, state: (int)ApiTokenState.Revoked));

        var revoked = await _service.RevokeAsync(mode, 5);

        Assert.Equal(ApiTokenState.Revoked, revoked.State);
        Assert.Equal($"POST {route}", _backend.LastRequest.ToString());
    }

    [Fact]
    public async Task TestTheLegacyScopeListIsStillRead()
    {
        _backend.OnGet("/ApiTokens/scopes", new[] { "vulnerabilities:import" });

        Assert.Equal(["vulnerabilities:import"], await _service.GetScopesAsync());
    }

    // ---------------------------------------------------------------- refusals

    /// <summary>
    /// The dialog keeps its input and shows the server's sentence: the message is the sentence, not the JSON body, on
    /// the client the application hands this service (<c>ThrowOnAnyError</c> on).
    /// </summary>
    [Fact]
    public async Task TestARefusalCarriesTheServersSentenceCodeAndStatus()
    {
        using var production = new StubRestBackend { ThrowsOnErrorResponses = true };
        var service = ResolveWith<IApiTokenService>(production);
        production.OnPost("/ApiTokens/mine",
            new { error = "too_many_tokens", message = "You already hold the most active tokens allowed." },
            HttpStatusCode.Conflict);

        var ex = await Assert.ThrowsAsync<InvalidHttpRequestException>(() => service.IssueAsync(ApiTokenListMode.Own,
            new ApiTokenIssueRequest { Name = "x", Scopes = ["hosts:read"] }));

        Assert.Equal("You already hold the most active tokens allowed.", ex.Message);
        Assert.Equal("too_many_tokens", ex.ErrorCode);
        Assert.Equal(HttpStatusCode.Conflict, ex.StatusCode);
    }

    /// <summary>A refused read with no body names the route and the status, which is what the list shows.</summary>
    [Fact]
    public async Task TestARefusedReadWithoutABodyNamesTheRouteAndStatus()
    {
        using var production = new StubRestBackend { ThrowsOnErrorResponses = true };
        var service = ResolveWith<IApiTokenService>(production);
        production.OnStatus(Method.Get, "/ApiTokens/mine", HttpStatusCode.Forbidden);

        var ex = await Assert.ThrowsAsync<InvalidHttpRequestException>(() => service.ListAsync(ApiTokenListMode.Own));

        Assert.Contains("GET /ApiTokens/mine", ex.Message);
        Assert.Contains("403", ex.Message);
        Assert.Equal(HttpStatusCode.Forbidden, ex.StatusCode);
    }

    [Fact]
    public async Task TestAMissingTokenIsNotFound()
    {
        _backend.OnStatus(Method.Post, "/ApiTokens/mine/5/rotate", HttpStatusCode.NotFound);

        await Assert.ThrowsAsync<DataNotFoundException>(() => _service.RotateAsync(ApiTokenListMode.Own, 5));
    }

    [Fact]
    public async Task TestAnHtmlAnswerNamesWhatAnsweredRatherThanTheJsonParser()
    {
        _backend.OnContent(Method.Get, "/ApiTokens", "<!DOCTYPE html><html><body>gateway</body></html>", "text/html");

        var ex = await Assert.ThrowsAsync<InvalidHttpRequestException>(() => _service.ListAsync(ApiTokenListMode.All));

        Assert.Contains("GET /ApiTokens", ex.Message);
        Assert.Contains("text/html", ex.Message);
        Assert.Contains("not the NetRisk API", ex.Message);
    }

    [Fact]
    public async Task TestATransportFailureIsATransportFailure()
    {
        _backend.OnTransportFailure(Method.Post, "/ApiTokens/5/revoke");

        await Assert.ThrowsAsync<RestComunicationException>(() => _service.RevokeAsync(ApiTokenListMode.All, 5));
    }

    /// <summary>The old administration methods delegate for one release (S77): same route, same body shape.</summary>
    [Fact]
    public async Task TestTheOldAdministrationIssueDelegatesToTheTokenService()
    {
        var admin = ResolveWith<IFindingsAdminService>(_backend);
        _backend.OnPost("/ApiTokens", Issued(5), HttpStatusCode.Created);

        var issued = await admin.IssueApiTokenAsync("cmdb-sync", "hosts:read, hosts:write", null, null);

        Assert.Equal(5, issued.Id);
        Assert.Equal("hosts:read,hosts:write", Body(_backend.LastRequest).GetProperty("scopes").GetString());
    }
}
