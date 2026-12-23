using System;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using API.Controllers;
using API.Tests.Mock;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Model.Entities;
using Model.Exceptions;
using Model.Findings;
using NSubstitute;
using ServerServices.Findings;
using ServerServices.Interfaces;
using ServerServices.Services;
using Xunit;

namespace API.Tests.APITests;

/// <summary>
/// T596 (S77 D8, S82 N8): both issue routes accept <c>allowedNetworks</c>, both token views show it, and it changes only
/// through <c>PUT /ApiTokens/{id}/allowed-networks</c> (a <c>configuration</c> holder, any list) or
/// <c>PUT /ApiTokens/mine/{id}/allowed-networks</c> (the owner, narrowing only), each with a strict body. Over the real
/// token service and an in-memory store; addresses from the documentation ranges.
/// </summary>
[TestSubject(typeof(ApiTokensController))]
public class ApiTokenAllowedNetworksControllerTest : BaseControllerTest
{
    private const int MeId = 1;
    private const int AdminId = 2;
    private const int OtherId = 3;

    private readonly InMemoryDalService _dal = new($"{nameof(ApiTokenAllowedNetworksControllerTest)}-{Guid.NewGuid()}");

    public ApiTokenAllowedNetworksControllerTest()
    {
        using var db = _dal.GetContext();
        var hosts = Permission(1, "hosts");
        var own = Permission(2, ApiTokenPolicy.OwnTokensPermission);
        var configuration = Permission(3, "configuration");
        var globalScope = Permission(4, GlobalScopePermission.PermissionKey);
        db.Permissions.AddRange(hosts, own, configuration, globalScope);
        db.Users.AddRange(
            NewUser(MeId, "me", hosts, own),
            NewUser(AdminId, "admin", configuration, hosts).With(u => u.Admin = true),
            NewUser(OtherId, "other", hosts, own));
        db.SaveChanges();
    }

    private static Permission Permission(int id, string key) =>
        new() { Id = id, Key = key, Name = key, Description = key, Order = id };

    private static User NewUser(int id, string login, params Permission[] permissions)
    {
        var user = new User
        {
            Value = id, Enabled = true, Lockout = 0, Login = login, Name = login, Email = $"{login}@example.invalid",
            Type = "local", Password = "secret"u8.ToArray()
        };
        foreach (var permission in permissions) user.Permissions.Add(permission);
        return user;
    }

    private (HttpContextAccessor Accessor, UsersService Users) Caller(string login) => (
        new HttpContextAccessor
        {
            HttpContext = new DefaultHttpContext
                { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, login)], "Bearer")) }
        },
        new UsersService(_dal, NullLoggerFactory.Instance, Substitute.For<IRolesService>(),
            Substitute.For<IPermissionsService>()));

    private ApiTokensController Admin()
    {
        var (accessor, users) = Caller("admin");
        return ResolveController<ApiTokensController>(services =>
        {
            services.AddSingleton<IHttpContextAccessor>(accessor);
            services.AddSingleton<IUsersService>(users);
            services.AddSingleton<IApiTokensService>(new ApiTokensService(Serilog.Core.Logger.None, _dal));
            services.AddSingleton(Substitute.For<IPluginSyncCredentialService>());
        });
    }

    private MyApiTokensController Mine(string login = "me")
    {
        var (accessor, users) = Caller(login);
        return ResolveController<MyApiTokensController>(services =>
        {
            services.AddSingleton<IHttpContextAccessor>(accessor);
            services.AddSingleton<IUsersService>(users);
            services.AddSingleton<IApiTokensService>(new ApiTokensService(Serilog.Core.Logger.None, _dal));
        });
    }

    private static JsonElement Body(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static JsonElement Json(object? value) => JsonSerializer.SerializeToElement(value,
        new JsonSerializerOptions(JsonSerializerDefaults.Web));

    private string? Stored(int id)
    {
        using var db = _dal.GetContext();
        return db.ApiTokens.Single(t => t.Id == id).AllowedNetworks;
    }

    private int TokenCount()
    {
        using var db = _dal.GetContext();
        return db.ApiTokens.Count();
    }

    private async Task<IssuedApiToken> IssueMine(string networksJson = "null")
    {
        var result = await Mine().Issue(Body(
            $$"""{"name":"inventory","scopes":"hosts:read","permissions":["hosts"],"allowedNetworks":{{networksJson}}}"""));
        return Assert.IsType<IssuedApiToken>(Assert.IsType<CreatedResult>(result.Result).Value);
    }

    private static T Ok<T>(ActionResult<T> result) => Assert.IsType<T>(Assert.IsType<OkObjectResult>(result.Result).Value);

    private static void AssertError(IActionResult? result, int status, string error)
    {
        var refused = Assert.IsAssignableFrom<ObjectResult>(result);
        Assert.Equal(status, refused.StatusCode);
        Assert.Equal(error, Json(refused.Value).GetProperty("error").GetString());
    }

    // --- issue -------------------------------------------------------------------------------------------------------

    /// <summary>[R] The self-service body accepts <c>allowedNetworks</c> (still refusing an owner or a rate limit).</summary>
    [Fact]
    public async Task TestOwnIssueAcceptsAllowedNetworks()
    {
        var issued = await IssueMine("""["192.0.2.10","2001:db8::/32"]""");

        Assert.Equal(["192.0.2.10/32", "2001:db8::/32"], issued.AllowedNetworks);
        Assert.Equal("192.0.2.10/32,2001:db8::/32", Stored(issued.Id));
    }

    /// <summary>[R] The administration body accepts it too, for a token acting as somebody else.</summary>
    [Fact]
    public async Task TestAdministeredIssueAcceptsAllowedNetworks()
    {
        var result = await Admin().Issue(new ApiTokenIssueRequest
        {
            Name = "ci", Scopes = ApiTokenScopes.HostsRead, ActsAsUserId = MeId, AllowedNetworks = ["198.51.100.0/24"]
        });

        var issued = Assert.IsType<IssuedApiToken>(Assert.IsType<CreatedResult>(result.Result).Value);
        Assert.Equal("198.51.100.0/24", Stored(issued.Id));
    }

    /// <summary>[R] A bad entry at issue is 400 <c>invalid_parameter</c> on <c>allowedNetworks</c>; nothing is written.</summary>
    [Theory]
    [InlineData("""["app.example.com"]""")]
    [InlineData("""["192.0.2.0/33"]""")]
    [InlineData("""[""]""")]
    [InlineData("""["192.0.2.1","192.0.2.2","192.0.2.3","192.0.2.4","192.0.2.5","192.0.2.6","192.0.2.7","192.0.2.8","192.0.2.9","192.0.2.10","192.0.2.11","192.0.2.12","192.0.2.13","192.0.2.14","192.0.2.15","192.0.2.16","192.0.2.17","192.0.2.18","192.0.2.19","192.0.2.20","192.0.2.21"]""")]
    public async Task TestABadListRefusesTheIssue(string networksJson)
    {
        var result = await Mine().Issue(Body(
            $$"""{"name":"inventory","scopes":"hosts:read","allowedNetworks":{{networksJson}}}"""));

        var refused = Assert.IsType<BadRequestObjectResult>(result.Result);
        var body = Json(refused.Value);
        Assert.Equal("invalid_parameter", body.GetProperty("error").GetString());
        Assert.Equal("allowedNetworks", body.GetProperty("parameterName").GetString());

        var administered = await Admin().Issue(new ApiTokenIssueRequest
        {
            Name = "ci", Scopes = ApiTokenScopes.HostsRead,
            AllowedNetworks = JsonSerializer.Deserialize<string[]>(networksJson)
        });
        Assert.IsType<BadRequestObjectResult>(administered.Result);
        Assert.Equal(0, TokenCount());
    }

    // --- the views ---------------------------------------------------------------------------------------------------

    /// <summary>[R] Both views show the list, additively; a token without one shows none.</summary>
    [Fact]
    public async Task TestTheViewsShowTheList()
    {
        var restricted = await IssueMine("""["192.0.2.0/24"]""");
        var open = await Mine().Issue(Body("""{"name":"open","scopes":"hosts:read","permissions":["hosts"]}"""));
        var openId = Assert.IsType<IssuedApiToken>(Assert.IsType<CreatedResult>(open.Result).Value).Id;

        Assert.Equal(["192.0.2.0/24"], Ok(await Mine().GetOne(restricted.Id)).AllowedNetworks);
        Assert.Equal(["192.0.2.0/24"], Ok(await Admin().GetOne(restricted.Id)).AllowedNetworks);
        Assert.Empty(Ok(await Admin().GetOne(openId)).AllowedNetworks);
        Assert.Equal(["192.0.2.0/24"],
            Ok(await Admin().GetAll()).Single(v => v.Id == restricted.Id).AllowedNetworks);
    }

    // --- the administrator's change ----------------------------------------------------------------------------------

    /// <summary>[R] A <c>configuration</c> holder replaces the list and clears it with <c>[]</c>; the answer is the view.</summary>
    [Fact]
    public async Task TestTheAdministratorReplacesAndClearsTheList()
    {
        var issued = await IssueMine("""["192.0.2.10"]""");

        var widened = Ok(await Admin().SetAllowedNetworks(issued.Id,
            Body("""{"allowedNetworks":["192.0.2.0/24","198.51.100.0/24"]}""")));
        Assert.Equal(["192.0.2.0/24", "198.51.100.0/24"], widened.AllowedNetworks);

        var cleared = Ok(await Admin().SetAllowedNetworks(issued.Id, Body("""{"allowedNetworks":[]}""")));
        Assert.Empty(cleared.AllowedNetworks);
        Assert.Null(Stored(issued.Id));
    }

    /// <summary>
    /// [R] The body is strict: only <c>allowedNetworks</c>, an array of strings, present and not null (a null would read
    /// as a clear); anything else is 400 and nothing changes.
    /// </summary>
    [Theory]
    [InlineData("""{"allowedNetworks":null}""", "invalid_body")]
    [InlineData("""{}""", "invalid_body")]
    [InlineData("""{"allowedNetworks":"192.0.2.0/24"}""", "invalid_body")]
    [InlineData("""{"allowedNetworks":[24]}""", "invalid_body")]
    [InlineData("""{"allowedNetworks":["192.0.2.0/24"],"rateLimitPerMinute":5}""", "unknown_field")]
    [InlineData("""["192.0.2.0/24"]""", "invalid_body")]
    [InlineData("""{"allowedNetworks":["app.example.com"]}""", "invalid_parameter")]
    public async Task TestTheChangeBodyIsStrict(string json, string error)
    {
        var issued = await IssueMine("""["192.0.2.10"]""");

        var result = await Admin().SetAllowedNetworks(issued.Id, Body(json));

        AssertError(result.Result, StatusCodes.Status400BadRequest, error);
        Assert.Equal("192.0.2.10/32", Stored(issued.Id));
    }

    [Fact]
    public async Task TestAMissingTokenIsNotFound()
    {
        var result = await Admin().SetAllowedNetworks(404, Body("""{"allowedNetworks":[]}"""));

        Assert.IsType<NotFoundResult>(result.Result);
    }

    // --- the owner's change ------------------------------------------------------------------------------------------

    /// <summary>[R] The owner narrows their own token's list; the answer is their view of it.</summary>
    [Fact]
    public async Task TestTheOwnerNarrowsTheList()
    {
        var issued = await IssueMine("""["192.0.2.0/24"]""");

        var narrowed = Ok(await Mine().SetAllowedNetworks(issued.Id, Body("""{"allowedNetworks":["192.0.2.0/26"]}""")));

        Assert.Equal(["192.0.2.0/26"], narrowed.AllowedNetworks);
    }

    /// <summary>
    /// [R] The owner cannot widen or clear a list — one an administrator set included: 403
    /// <c>allowed_networks_widened</c>, and nothing changes.
    /// </summary>
    [Theory]
    [InlineData("""{"allowedNetworks":["192.0.2.0/23"]}""")]
    [InlineData("""{"allowedNetworks":[]}""")]
    public async Task TestTheOwnerCannotWidenTheList(string json)
    {
        var issued = await IssueMine();
        Ok(await Admin().SetAllowedNetworks(issued.Id, Body("""{"allowedNetworks":["192.0.2.0/24"]}""")));

        var result = await Mine().SetAllowedNetworks(issued.Id, Body(json));

        AssertError(result.Result, StatusCodes.Status403Forbidden, ApiTokenIssuanceRefusedException.AllowedNetworksWidenedError);
        Assert.Equal("192.0.2.0/24", Stored(issued.Id));
    }

    /// <summary>[R] Another user's token answers 404 through the owner's route, as a missing one does.</summary>
    [Fact]
    public async Task TestAnotherUsersTokenIsNotFound()
    {
        var issued = await IssueMine("""["192.0.2.0/24"]""");

        var result = await Mine("other").SetAllowedNetworks(issued.Id, Body("""{"allowedNetworks":["192.0.2.0/26"]}"""));

        Assert.IsType<NotFoundResult>(result.Result);
        Assert.Equal("192.0.2.0/24", Stored(issued.Id));
    }
}
