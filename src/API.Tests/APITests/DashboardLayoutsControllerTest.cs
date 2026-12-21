using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using API.Controllers;
using API.Security;
using API.Tests.Mock;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Model.Layouts;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using ServerServices.DashboardLayouts;
using ServerServices.Interfaces;
using Xunit;

namespace API.Tests.APITests;

/// <summary>
/// M71, T452 (S61 §8.1, §10) — <see cref="DashboardLayoutsController"/> over the real <see cref="DashboardLayoutsService"/>
/// and an in-memory database: each route's 200/204/400/404/409, the caller only ever reading and writing their own layout
/// (two users, no user id anywhere in the surface), the bounded body read, and the authorization metadata.
/// </summary>
[TestSubject(typeof(DashboardLayoutsController))]
public class DashboardLayoutsControllerTest : BaseControllerTest
{
    private const string Main = DashboardLayoutRules.MainKey;

    private static readonly User Alice = new()
    {
        Value = 71, Name = "Alice", Login = "alice", Lang = "en", Email = "alice@example.invalid", Password = [1],
        Type = "local", Enabled = true
    };

    private static readonly User Bob = new()
    {
        Value = 72, Name = "Bob", Login = "bob", Lang = "en", Email = "bob@example.invalid", Password = [1],
        Type = "local", Enabled = true
    };

    private readonly InMemoryDalService _dal = new($"dashboard-layouts-{Guid.NewGuid()}");
    private readonly IUsersService _users = Substitute.For<IUsersService>();

    public DashboardLayoutsControllerTest()
    {
        _users.GetUserAsync("alice").Returns(Alice);
        _users.GetUserAsync("bob").Returns(Bob);

        using var db = _dal.GetContext();
        db.Users.AddRange(new User
        {
            Value = Alice.Value, Name = Alice.Name, Login = Alice.Login, Email = Alice.Email, Password = [1],
            Type = "local", Enabled = true
        }, new User
        {
            Value = Bob.Value, Name = Bob.Name, Login = Bob.Login, Email = Bob.Email, Password = [1], Type = "local",
            Enabled = true
        });
        db.SaveChanges();
    }

    /// <summary>The controller as <paramref name="login"/> sees it, with <paramref name="body"/> as the request body.</summary>
    /// <remarks><paramref name="contentLength"/>: the declared length, the body's own by default; <c>-1</c> declares none (chunked).</remarks>
    private DashboardLayoutsController Controller(string login, string? body = null, long? contentLength = null,
        IDashboardLayoutsService? service = null)
    {
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, login)], "Bearer"))
        };
        var bytes = Encoding.UTF8.GetBytes(body ?? string.Empty);
        http.Request.Body = new MemoryStream(bytes);
        http.Request.ContentLength = contentLength == -1 ? null : contentLength ?? bytes.Length;
        http.Request.ContentType = "application/json";

        var accessor = Substitute.For<IHttpContextAccessor>();
        accessor.HttpContext.Returns(http);

        var controller = ResolveController<DashboardLayoutsController>(s =>
        {
            s.AddSingleton(_users);
            s.AddSingleton(accessor);
            s.AddSingleton(service ?? new DashboardLayoutsService(Serilog.Core.Logger.None, _dal));
        });
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        return controller;
    }

    private static string Body(int? revision, params string[] types) =>
        JsonSerializer.Serialize(new DashboardLayoutSaveRequest(1, revision,
            types.Select((t, i) => new DashboardPanelDto($"p{i + 1}", t, 6, 2,
                new Dictionary<string, string> { ["node"] = "org" })).ToList()), JsonSerializerOptions.Web);

    private static int Status(IActionResult? result) => result switch
    {
        ObjectResult o => o.StatusCode ?? 200,
        StatusCodeResult s => s.StatusCode,
        _ => throw new InvalidOperationException($"Unexpected result {result?.GetType().Name}")
    };

    /// <summary>The <c>error</c> of a refusal's <c>{ error, message }</c> body.</summary>
    private static string ErrorOf(IActionResult? result) =>
        JsonSerializer.SerializeToElement(Assert.IsAssignableFrom<ObjectResult>(result).Value).GetProperty("error").GetString()!;

    private int StoredRows()
    {
        using var db = _dal.GetContext();
        return db.UserDashboardLayouts.AsNoTracking().Count();
    }

    // --- authorization surface ------------------------------------------------------------------------------------

    /// <summary>Each action: its verb, its route and the permission it needs beyond a valid user (null: none).</summary>
    private static readonly Dictionary<string, (string Verb, string Route, string? Permission)> Surface = new()
    {
        [nameof(DashboardLayoutsController.GetLayout)] = ("GET", "{key}", null),
        [nameof(DashboardLayoutsController.SaveLayout)] = ("PUT", "{key}", null),
        [nameof(DashboardLayoutsController.ResetLayout)] = ("DELETE", "{key}", null),
        // T460 (S61 §8.1): every user reads the organisation default; only `configuration` writes it or counts its reach.
        [nameof(DashboardLayoutsController.GetDefaultLayout)] = ("GET", "{key}/Default", null),
        [nameof(DashboardLayoutsController.SaveDefaultLayout)] = ("PUT", "{key}/Default", "configuration"),
        [nameof(DashboardLayoutsController.ResetDefaultLayout)] = ("DELETE", "{key}/Default", "configuration"),
        [nameof(DashboardLayoutsController.GetDefaultLayoutReach)] = ("GET", "{key}/Default/Reach", "configuration")
    };

    /// <summary>
    /// S61 §8.1, §10: a valid user on the class and on every action, none anonymous, and no parameter that could name a
    /// user — each action takes only the dashboard key from the route (and the cancellation token). The organisation
    /// default's writes and reach carry exactly <c>configuration</c>; every other action only the valid-user policy.
    /// </summary>
    [Fact]
    public void TestEveryActionNeedsAValidUserAndTakesNoUserIdentifier()
    {
        var type = typeof(DashboardLayoutsController);
        Assert.Equal("[controller]", type.GetCustomAttribute<RouteAttribute>()!.Template);
        Assert.Equal("RequireValidUser", Assert.Single(type.GetCustomAttributes<AuthorizeAttribute>(false)).Policy);
        Assert.Empty(type.GetCustomAttributes<AllowAnonymousAttribute>(true));

        var actions = type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any()).ToList();
        Assert.Equal(Surface.Keys.OrderBy(k => k), actions.Select(a => a.Name).OrderBy(k => k));

        foreach (var action in actions)
        {
            var (verb, route, permission) = Surface[action.Name];
            Assert.Empty(action.GetCustomAttributes<AllowAnonymousAttribute>());
            var authorize = Assert.Single(action.GetCustomAttributes<AuthorizeAttribute>(false));
            if (permission is null)
            {
                Assert.Equal("RequireValidUser", authorize.Policy);
                Assert.IsNotType<PermissionAuthorizeAttribute>(authorize);
            }
            else
            {
                Assert.Equal(permission, Assert.IsType<PermissionAuthorizeAttribute>(authorize).Permission);
            }

            Assert.Equal(verb, Assert.Single(action.GetCustomAttribute<HttpMethodAttribute>()!.HttpMethods));
            Assert.Equal(route, action.GetCustomAttribute<RouteAttribute>()!.Template);
            Assert.Equal(["key", "ct"], action.GetParameters().Select(p => p.Name));
            Assert.Empty(action.GetParameters().Where(p => p.GetCustomAttributes<FromBodyAttribute>().Any()
                                                           || p.GetCustomAttributes<FromQueryAttribute>().Any()));
        }
    }

    // --- GET ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestGetWithoutALayoutIs204()
    {
        var result = await Controller("alice").GetLayout(Main);

        Assert.IsType<NoContentResult>(result.Result);
    }

    [Fact]
    public async Task TestGetReturnsTheCallersLayout()
    {
        await Controller("alice", Body(null, "icr.headline")).SaveLayout(Main);

        var result = await Controller("alice").GetLayout(Main);

        var layout = Assert.IsType<DashboardLayoutDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal((Main, 1, 1), (layout.Key, layout.Schema, layout.Revision));
        Assert.Equal("icr.headline", Assert.Single(layout.Panels).Type);
    }

    [Theory]
    [InlineData("other")]
    [InlineData("Main")]
    public async Task TestAnUnknownKeyIs404OnEveryRoute(string key)
    {
        Assert.IsType<NotFoundResult>((await Controller("alice").GetLayout(key)).Result);
        Assert.IsType<NotFoundResult>((await Controller("alice", Body(null, "icr.headline")).SaveLayout(key)).Result);
        Assert.IsType<NotFoundResult>(await Controller("alice").ResetLayout(key));
        Assert.Equal(0, StoredRows());
    }

    // --- PUT ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestPutCreatesThenReplacesWithTheCurrentRevision()
    {
        var created = await Controller("alice", Body(null, "icr.headline")).SaveLayout(Main);
        var replaced = await Controller("alice", Body(1, "risks.panel", "vulnerabilities.sla")).SaveLayout(Main);

        Assert.Equal(1, Assert.IsType<DashboardLayoutDto>(Assert.IsType<OkObjectResult>(created.Result).Value).Revision);
        var layout = Assert.IsType<DashboardLayoutDto>(Assert.IsType<OkObjectResult>(replaced.Result).Value);
        Assert.Equal(2, layout.Revision);
        Assert.Equal(["risks.panel", "vulnerabilities.sla"], layout.Panels.Select(p => p.Type));
        Assert.Equal(1, StoredRows());
    }

    /// <summary>S61 criterion 10: the second of two saves from the same revision is told it is stale, and writes nothing.</summary>
    [Fact]
    public async Task TestTwoSavesFromTheSameRevisionTheSecondIs409Stale()
    {
        await Controller("alice", Body(null, "icr.headline")).SaveLayout(Main);

        var first = await Controller("alice", Body(1, "risks.panel")).SaveLayout(Main);
        var second = await Controller("alice", Body(1, "vulnerabilities.stats")).SaveLayout(Main);
        var recreate = await Controller("alice", Body(null, "icr.trend")).SaveLayout(Main);

        Assert.IsType<OkObjectResult>(first.Result);
        Assert.Equal(StatusCodes.Status409Conflict, Status(second.Result));
        Assert.Equal(DashboardLayoutRules.LayoutStale, ErrorOf(second.Result));
        Assert.Equal(StatusCodes.Status409Conflict, Status(recreate.Result));
        Assert.Equal(DashboardLayoutRules.LayoutStale, ErrorOf(recreate.Result));

        var current = Assert.IsType<DashboardLayoutDto>(
            Assert.IsType<OkObjectResult>((await Controller("alice").GetLayout(Main)).Result).Value);
        Assert.Equal(2, current.Revision);
        Assert.Equal("risks.panel", Assert.Single(current.Panels).Type);
    }

    public static TheoryData<string, string> ShapeRefusals => new()
    {
        { "not json", DashboardLayoutRules.LayoutInvalid },
        { "", DashboardLayoutRules.LayoutInvalid },
        { """{"schema":2,"panels":[]}""", DashboardLayoutRules.LayoutSchemaUnsupported },
        { """{"schema":1,"panels":[],"userId":72}""", DashboardLayoutRules.LayoutInvalid },
        { """{"schema":1,"panels":[{"id":"p1","type":"icr.headline","colSpan":5,"rowSpan":1}]}""", DashboardLayoutRules.LayoutInvalid },
        {
            "{\"schema\":1,\"panels\":[" + string.Join(",", Enumerable.Range(1, DashboardLayoutRules.MaxPanels + 1)
                .Select(i => "{\"id\":\"p" + i + "\",\"type\":\"icr.headline\",\"colSpan\":3,\"rowSpan\":1}")) + "]}",
            DashboardLayoutRules.LayoutTooManyPanels
        }
    };

    /// <summary>S61 criterion 11: a layout S61 §7.3 refuses is a 400 naming the rule, and nothing is written.</summary>
    [Theory]
    [MemberData(nameof(ShapeRefusals))]
    public async Task TestARefusedLayoutIs400WithTheRuleAndWritesNothing(string body, string code)
    {
        var result = await Controller("alice", body).SaveLayout(Main);

        Assert.Equal(StatusCodes.Status400BadRequest, Status(result.Result));
        Assert.Equal(code, ErrorOf(result.Result));
        Assert.Equal(0, StoredRows());
    }

    [Fact]
    public async Task TestABodyOver32KiBIs400TooLargeWhenStreamed()
    {
        var body = Body(null, "icr.headline") + new string(' ', DashboardLayoutRules.MaxBodyBytes);

        // No length declared (chunked): the controller stops reading one byte past the limit.
        var result = await Controller("alice", body, contentLength: -1).SaveLayout(Main);

        Assert.Equal(StatusCodes.Status400BadRequest, Status(result.Result));
        Assert.Equal(DashboardLayoutRules.LayoutTooLarge, ErrorOf(result.Result));
        Assert.Equal(0, StoredRows());
    }

    [Fact]
    public async Task TestADeclaredLengthOver32KiBIsRefusedWithoutReadingTheBody()
    {
        var service = Substitute.For<IDashboardLayoutsService>();
        var controller = Controller("alice", Body(null, "icr.headline"),
            contentLength: DashboardLayoutRules.MaxBodyBytes + 1, service: service);

        var result = await controller.SaveLayout(Main);

        Assert.Equal(DashboardLayoutRules.LayoutTooLarge, ErrorOf(result.Result));
        Assert.Equal(0, controller.HttpContext.Request.Body.Position);
        await service.DidNotReceiveWithAnyArgs().SaveAsync(default, default!, default, default);
    }

    [Fact]
    public async Task TestAnUnexpectedFailureIs500()
    {
        var service = Substitute.For<IDashboardLayoutsService>();
        service.SaveAsync(Arg.Any<int>(), Arg.Any<string>(), Arg.Any<ReadOnlyMemory<byte>>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("boom"));
        service.GetAsync(Arg.Any<int>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("boom"));
        service.ResetAsync(Arg.Any<int>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("boom"));

        Assert.Equal(500, Status((await Controller("alice", Body(null, "icr.headline"), service: service).SaveLayout(Main)).Result));
        Assert.Equal(500, Status((await Controller("alice", service: service).GetLayout(Main)).Result));
        Assert.Equal(500, Status(await Controller("alice", service: service).ResetLayout(Main)));
    }

    // --- DELETE ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestDeleteIs204AndIdempotent()
    {
        await Controller("alice", Body(null, "icr.headline")).SaveLayout(Main);

        Assert.IsType<NoContentResult>(await Controller("alice").ResetLayout(Main));
        Assert.IsType<NoContentResult>(await Controller("alice").ResetLayout(Main));
        Assert.IsType<NoContentResult>((await Controller("alice").GetLayout(Main)).Result);
        Assert.Equal(0, StoredRows());
    }

    // --- two users (S61 §10, criterion 7) -------------------------------------------------------------------------

    /// <summary>
    /// Alice and Bob each read and write only their own layout through every route: Bob never sees Alice's, his first
    /// save creates his own row (it is not stale against hers), and his reset leaves hers in place.
    /// </summary>
    [Fact]
    public async Task TestTwoUsersEachReadAndWriteOnlyTheirOwnLayout()
    {
        await Controller("alice", Body(null, "icr.headline")).SaveLayout(Main);

        Assert.IsType<NoContentResult>((await Controller("bob").GetLayout(Main)).Result);

        var bobs = await Controller("bob", Body(null, "risks.panel")).SaveLayout(Main);
        Assert.Equal(1, Assert.IsType<DashboardLayoutDto>(Assert.IsType<OkObjectResult>(bobs.Result).Value).Revision);

        // Bob naming Alice's revision changes nothing of hers: his own layout is the one compared, and it moves on.
        await Controller("bob", Body(1, "vulnerabilities.stats")).SaveLayout(Main);
        Assert.IsType<NoContentResult>(await Controller("bob").ResetLayout(Main));

        var alices = Assert.IsType<DashboardLayoutDto>(
            Assert.IsType<OkObjectResult>((await Controller("alice").GetLayout(Main)).Result).Value);
        Assert.Equal(1, alices.Revision);
        Assert.Equal("icr.headline", Assert.Single(alices.Panels).Type);
        Assert.IsType<NoContentResult>((await Controller("bob").GetLayout(Main)).Result);

        using var db = _dal.GetContext();
        Assert.Equal(Alice.Value, Assert.Single(db.UserDashboardLayouts.AsNoTracking()).UserId);
    }

    /// <summary>The service is always handed the token's user — whatever the body says.</summary>
    [Fact]
    public async Task TestTheServiceIsGivenTheTokensUser()
    {
        var service = Substitute.For<IDashboardLayoutsService>();

        await Controller("bob", service: service).GetLayout(Main);
        await Controller("bob", """{"schema":1,"panels":[],"userId":71}""", service: service).SaveLayout(Main);
        await Controller("bob", service: service).ResetLayout(Main);

        await service.Received(1).GetAsync(Bob.Value, Main, Arg.Any<CancellationToken>());
        await service.Received(1).SaveAsync(Bob.Value, Main, Arg.Any<ReadOnlyMemory<byte>>(), Arg.Any<CancellationToken>());
        await service.Received(1).ResetAsync(Bob.Value, Main, Arg.Any<CancellationToken>());
        await service.DidNotReceive().GetAsync(Alice.Value, Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    // --- T460: the organisation default (S61 §6.5, §8.1) ----------------------------------------------------------
    // The permission on the writes is the attribute's (pinned above) and is exercised through the real authorization
    // middleware in Security/DashboardDefaultLayoutAuthorizationTest; these are each route's own answers.

    private static string DefaultBody(int? revision, string node, params string[] types) =>
        JsonSerializer.Serialize(new DashboardLayoutSaveRequest(1, revision,
            types.Select((t, i) => new DashboardPanelDto($"p{i + 1}", t, 6, 2,
                new Dictionary<string, string> { ["node"] = node })).ToList()), JsonSerializerOptions.Web);

    private int StoredDefaults()
    {
        using var db = _dal.GetContext();
        return db.DashboardDefaultLayouts.AsNoTracking().Count();
    }

    [Fact]
    public async Task TestGetDefaultWithoutOneIs204()
    {
        Assert.IsType<NoContentResult>((await Controller("bob").GetDefaultLayout(Main)).Result);
    }

    /// <summary>Set by one user, read by another who has no layout of their own and no permission beyond a valid user.</summary>
    [Fact]
    public async Task TestADefaultSetByOneUserIsReadByAnother()
    {
        var set = await Controller("alice", DefaultBody(null, "org", "icr.headline", "risks.panel")).SaveDefaultLayout(Main);

        var read = await Controller("bob").GetDefaultLayout(Main);

        Assert.Equal(1, Assert.IsType<DashboardLayoutDto>(Assert.IsType<OkObjectResult>(set.Result).Value).Revision);
        var layout = Assert.IsType<DashboardLayoutDto>(Assert.IsType<OkObjectResult>(read.Result).Value);
        Assert.Equal(["icr.headline", "risks.panel"], layout.Panels.Select(p => p.Type));
        Assert.All(layout.Panels, p => Assert.Equal("org", p.Settings["node"]));
        Assert.IsType<NoContentResult>((await Controller("bob").GetLayout(Main)).Result);
        Assert.Equal(0, StoredRows());
    }

    /// <summary>S61 §6.5, §10: a default naming a unit is a 400 with the rule's code, and nothing is written.</summary>
    [Theory]
    [InlineData("e:12")]
    [InlineData("e:12;c:server")]
    [InlineData("scope")]
    public async Task TestADefaultNamingAUnitIs400AndWritesNothing(string node)
    {
        var result = await Controller("alice", DefaultBody(null, node, "icr.headline")).SaveDefaultLayout(Main);

        Assert.Equal(StatusCodes.Status400BadRequest, Status(result.Result));
        Assert.Equal(DashboardLayoutRules.DefaultLayoutNodeNotAllowed, ErrorOf(result.Result));
        var message = JsonSerializer.SerializeToElement(Assert.IsAssignableFrom<ObjectResult>(result.Result).Value)
            .GetProperty("message").GetString()!;
        Assert.DoesNotContain(node, message);
        Assert.Equal(0, StoredDefaults());
    }

    [Theory]
    [MemberData(nameof(ShapeRefusals))]
    public async Task TestADefaultTheShapeRulesRefuseIs400WithTheRule(string body, string code)
    {
        var result = await Controller("alice", body).SaveDefaultLayout(Main);

        Assert.Equal(StatusCodes.Status400BadRequest, Status(result.Result));
        Assert.Equal(code, ErrorOf(result.Result));
        Assert.Equal(0, StoredDefaults());
    }

    [Fact]
    public async Task TestADefaultBodyOver32KiBIsRefusedWithoutReadingIt()
    {
        var service = Substitute.For<IDashboardLayoutsService>();
        var controller = Controller("alice", DefaultBody(null, "org", "icr.headline"),
            contentLength: DashboardLayoutRules.MaxBodyBytes + 1, service: service);

        var result = await controller.SaveDefaultLayout(Main);

        Assert.Equal(DashboardLayoutRules.LayoutTooLarge, ErrorOf(result.Result));
        Assert.Equal(0, controller.HttpContext.Request.Body.Position);
        await service.DidNotReceiveWithAnyArgs().SaveDefaultAsync(default, default!, default, default);
    }

    [Fact]
    public async Task TestTwoSetsFromTheSameRevisionTheSecondIs409Stale()
    {
        await Controller("alice", DefaultBody(null, "org", "icr.headline")).SaveDefaultLayout(Main);

        var first = await Controller("alice", DefaultBody(1, "org", "risks.panel")).SaveDefaultLayout(Main);
        var second = await Controller("bob", DefaultBody(1, "org", "vulnerabilities.stats")).SaveDefaultLayout(Main);
        var recreate = await Controller("bob", DefaultBody(null, "org", "icr.trend")).SaveDefaultLayout(Main);

        Assert.IsType<OkObjectResult>(first.Result);
        Assert.Equal(StatusCodes.Status409Conflict, Status(second.Result));
        Assert.Equal(DashboardLayoutRules.LayoutStale, ErrorOf(second.Result));
        Assert.Equal(StatusCodes.Status409Conflict, Status(recreate.Result));
        var current = Assert.IsType<DashboardLayoutDto>(
            Assert.IsType<OkObjectResult>((await Controller("bob").GetDefaultLayout(Main)).Result).Value);
        Assert.Equal((2, "risks.panel"), (current.Revision, Assert.Single(current.Panels).Type));
    }

    [Fact]
    public async Task TestDeleteDefaultIs204AndIdempotentAndLeavesUserLayouts()
    {
        await Controller("bob", Body(null, "risks.panel")).SaveLayout(Main);
        await Controller("alice", DefaultBody(null, "org", "icr.headline")).SaveDefaultLayout(Main);

        Assert.IsType<NoContentResult>(await Controller("alice").ResetDefaultLayout(Main));
        Assert.IsType<NoContentResult>(await Controller("alice").ResetDefaultLayout(Main));

        Assert.IsType<NoContentResult>((await Controller("bob").GetDefaultLayout(Main)).Result);
        Assert.Equal(0, StoredDefaults());
        Assert.Equal(1, StoredRows());
    }

    [Fact]
    public async Task TestReachCountsTheUsersWithoutALayoutOfTheirOwn()
    {
        var before = await Controller("alice").GetDefaultLayoutReach(Main);
        await Controller("bob", Body(null, "risks.panel")).SaveLayout(Main);
        var after = await Controller("alice").GetDefaultLayoutReach(Main);

        Assert.Equal(2, Assert.IsType<DashboardDefaultLayoutReach>(Assert.IsType<OkObjectResult>(before.Result).Value).UsersWithoutOwnLayout);
        Assert.Equal(1, Assert.IsType<DashboardDefaultLayoutReach>(Assert.IsType<OkObjectResult>(after.Result).Value).UsersWithoutOwnLayout);
    }

    [Theory]
    [InlineData("other")]
    [InlineData("Main")]
    public async Task TestAnUnknownKeyIs404OnEveryDefaultRoute(string key)
    {
        Assert.IsType<NotFoundResult>((await Controller("alice").GetDefaultLayout(key)).Result);
        Assert.IsType<NotFoundResult>((await Controller("alice", DefaultBody(null, "org", "icr.headline")).SaveDefaultLayout(key)).Result);
        Assert.IsType<NotFoundResult>(await Controller("alice").ResetDefaultLayout(key));
        Assert.IsType<NotFoundResult>((await Controller("alice").GetDefaultLayoutReach(key)).Result);
        Assert.Equal(0, StoredDefaults());
    }

    [Fact]
    public async Task TestAnUnexpectedFailureOnADefaultRouteIs500()
    {
        var service = Substitute.For<IDashboardLayoutsService>();
        service.GetDefaultAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("boom"));
        service.SaveDefaultAsync(Arg.Any<int>(), Arg.Any<string>(), Arg.Any<ReadOnlyMemory<byte>>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("boom"));
        service.ResetDefaultAsync(Arg.Any<int>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("boom"));
        service.GetDefaultReachAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("boom"));

        Assert.Equal(500, Status((await Controller("alice", service: service).GetDefaultLayout(Main)).Result));
        Assert.Equal(500, Status((await Controller("alice", DefaultBody(null, "org", "icr.headline"), service: service)
            .SaveDefaultLayout(Main)).Result));
        Assert.Equal(500, Status(await Controller("alice", service: service).ResetDefaultLayout(Main)));
        Assert.Equal(500, Status((await Controller("alice", service: service).GetDefaultLayoutReach(Main)).Result));
    }

    /// <summary>The writer recorded is always the token's user.</summary>
    [Fact]
    public async Task TestTheDefaultWritesAreGivenTheTokensUser()
    {
        var service = Substitute.For<IDashboardLayoutsService>();

        await Controller("bob", DefaultBody(null, "org", "icr.headline"), service: service).SaveDefaultLayout(Main);
        await Controller("bob", service: service).ResetDefaultLayout(Main);

        await service.Received(1).SaveDefaultAsync(Bob.Value, Main, Arg.Any<ReadOnlyMemory<byte>>(), Arg.Any<CancellationToken>());
        await service.Received(1).ResetDefaultAsync(Bob.Value, Main, Arg.Any<CancellationToken>());
    }
}
