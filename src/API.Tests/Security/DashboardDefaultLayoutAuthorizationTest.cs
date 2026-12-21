using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Threading.Tasks;
using API.Controllers;
using API.Security;
using API.Tests.Mock;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Model.DecisionCycle;
using NSubstitute;
using ServerServices.Interfaces;
using Xunit;

namespace API.Tests.Security;

/// <summary>
/// T460 (S61 §8.1, §10, criterion 19): the organisation default is read by every valid user and written, removed or
/// counted only with <c>configuration</c>. Each action's real endpoint metadata goes through the real
/// <see cref="AuthorizationMiddleware"/> with the API's policy provider and handlers and an existing user, as
/// <c>StatisticsControllerAuthorizationTest</c> does; only authentication is stubbed.
/// </summary>
[TestSubject(typeof(DashboardLayoutsController))]
public class DashboardDefaultLayoutAuthorizationTest : APITests.BaseControllerTest
{
    private const string Login = "analyst";
    private const string Configuration = "configuration";

    private static readonly Dictionary<string, string> Verbs = new()
    {
        [nameof(DashboardLayoutsController.GetDefaultLayout)] = HttpMethods.Get,
        [nameof(DashboardLayoutsController.SaveDefaultLayout)] = HttpMethods.Put,
        [nameof(DashboardLayoutsController.ResetDefaultLayout)] = HttpMethods.Delete,
        [nameof(DashboardLayoutsController.GetDefaultLayoutReach)] = HttpMethods.Get
    };

    private readonly InMemoryDalService _dal = new(Guid.NewGuid().ToString());

    public DashboardDefaultLayoutAuthorizationTest()
    {
        using var db = _dal.GetContext();
        db.Users.Add(new User
        {
            Value = 1, Enabled = true, Name = "Analyst", Login = Login, Email = "analyst@example.test", Type = "local",
            Password = "unused"u8.ToArray(), RoleId = 1
        });
        db.SaveChanges();
    }

    public static TheoryData<string> Writes() =>
    [
        nameof(DashboardLayoutsController.SaveDefaultLayout),
        nameof(DashboardLayoutsController.ResetDefaultLayout),
        nameof(DashboardLayoutsController.GetDefaultLayoutReach)
    ];

    private static Claim Permission(string key) => new("Permission", key);

    // --- the read: every valid user ---------------------------------------------------------------------------------

    [Fact]
    public async Task TestAValidUserWithNoPermissionReadsTheDefault()
    {
        Assert.Equal(StatusCodes.Status200OK, await StatusAsync(nameof(DashboardLayoutsController.GetDefaultLayout)));
    }

    [Fact]
    public async Task TestAnUnknownUserCannotReadTheDefault()
    {
        Assert.Equal(StatusCodes.Status403Forbidden,
            await StatusAsync(nameof(DashboardLayoutsController.GetDefaultLayout), "someone-else"));
    }

    // --- the writes and the reach: `configuration` ------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task TestAValidUserWithoutConfigurationGets403(string action)
    {
        Assert.Equal(StatusCodes.Status403Forbidden, await StatusAsync(action));
    }

    /// <summary>Every other permission an ordinary user might hold is not enough.</summary>
    [Theory]
    [MemberData(nameof(Writes))]
    public async Task TestOtherPermissionsDoNotReplaceConfiguration(string action)
    {
        Assert.Equal(StatusCodes.Status403Forbidden, await StatusAsync(action,
            Permission("riskmanagement"), Permission("vulnerabilities"), Permission("risk_index_view"),
            Permission("risk_index_configure")));
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task TestConfigurationReachesTheAction(string action)
    {
        Assert.Equal(StatusCodes.Status200OK, await StatusAsync(action, Permission(Configuration)));
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task TestTheAdminRoleReachesTheAction(string action)
    {
        Assert.Equal(StatusCodes.Status200OK, await StatusAsync(action, new Claim(ClaimTypes.Role, "Admin")));
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task TestConfigurationWithoutAnExistingUserIsRefused(string action)
    {
        Assert.Equal(StatusCodes.Status403Forbidden, await StatusAsync(action, "someone-else", Permission(Configuration)));
    }

    /// <summary>The third line reads and never writes (S50), even holding <c>configuration</c>; the reach is a read.</summary>
    [Fact]
    public async Task TestTheThirdLineWithConfigurationCannotWriteTheDefault()
    {
        Claim[] auditor = [Permission(Configuration), Permission(ThirdLineAssurance.PermissionKey)];

        Assert.Equal(StatusCodes.Status403Forbidden, await StatusAsync(nameof(DashboardLayoutsController.SaveDefaultLayout), auditor));
        Assert.Equal(StatusCodes.Status403Forbidden, await StatusAsync(nameof(DashboardLayoutsController.ResetDefaultLayout), auditor));
        Assert.Equal(StatusCodes.Status200OK, await StatusAsync(nameof(DashboardLayoutsController.GetDefaultLayoutReach), auditor));
        Assert.Equal(StatusCodes.Status200OK, await StatusAsync(nameof(DashboardLayoutsController.GetDefaultLayout), auditor));
    }

    /// <summary>Every default route is in this test: a new one cannot be born outside it.</summary>
    [Fact]
    public void TestEveryDefaultRouteIsCovered()
    {
        var routes = typeof(DashboardLayoutsController)
            .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttribute<Microsoft.AspNetCore.Mvc.RouteAttribute>()?.Template?.Contains("Default") ?? false)
            .Select(m => m.Name);

        Assert.Equal(Verbs.Keys.Order(StringComparer.Ordinal), routes.Order(StringComparer.Ordinal));
        foreach (var (action, verb) in Verbs)
            Assert.Equal(verb, Assert.Single(typeof(DashboardLayoutsController).GetMethod(action)!
                .GetCustomAttribute<HttpMethodAttribute>()!.HttpMethods));
    }

    // --- the middleware harness ------------------------------------------------------------------------------------

    private Task<int> StatusAsync(string action, params Claim[] claims) => StatusAsync(action, Login, claims);

    /// <summary>
    /// Runs <paramref name="action"/>'s endpoint through the real authorization middleware as <paramref name="userName"/>
    /// holding <paramref name="claims"/>, with the action's own HTTP method, and returns the status it leaves: 200 when it
    /// reaches the action.
    /// </summary>
    private async Task<int> StatusAsync(string action, string userName, params Claim[] claims)
    {
        var method = typeof(DashboardLayoutsController).GetMethod(action)!;

        var metadata = typeof(DashboardLayoutsController).GetCustomAttributes(inherit: true)
            .Concat(method.GetCustomAttributes(inherit: true));
        var endpoint = new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(metadata), action);

        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims.Prepend(new Claim(ClaimTypes.Name, userName)), "Bearer"));

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization();
        services.AddSingleton(ApiPolicyProvider());
        services.AddSingleton<IAuthorizationHandler>(new ValidUserRequirementHandler(_dal));
        services.AddSingleton<IAuthorizationHandler, PermissionAuthorizationHandler>();
        services.AddSingleton<IAuthenticationService>(new SignedInAs(principal));
        await using var provider = services.BuildServiceProvider();

        var context = new DefaultHttpContext { RequestServices = provider };
        context.Request.Method = Verbs[action];
        context.Request.Path = "/DashboardLayouts/main/Default";
        context.SetEndpoint(endpoint);

        var reached = false;
        RequestDelegate next = ctx =>
        {
            reached = true;
            ctx.Response.StatusCode = StatusCodes.Status200OK;
            return Task.CompletedTask;
        };

        var middleware = ActivatorUtilities.CreateInstance<AuthorizationMiddleware>(provider, next,
            provider.GetRequiredService<IAuthorizationPolicyProvider>());
        await middleware.Invoke(context);

        Assert.Equal(reached, context.Response.StatusCode == StatusCodes.Status200OK);
        return context.Response.StatusCode;
    }

    /// <summary>The API's <c>PermissionPolicyProvider</c> (internal), built as the composition root builds it.</summary>
    private static IAuthorizationPolicyProvider ApiPolicyProvider()
    {
        var type = typeof(ApiBaseController).Assembly.GetType("API.Security.PermissionPolicyProvider")!;
        return (IAuthorizationPolicyProvider)Activator.CreateInstance(type,
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build(),
            Substitute.For<IFaceIDService>(), Substitute.For<IPluginsService>())!;
    }

    private sealed class SignedInAs(ClaimsPrincipal principal) : IAuthenticationService
    {
        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) =>
            Task.FromResult(scheme == "Bearer"
                ? AuthenticateResult.Success(new AuthenticationTicket(principal, "Bearer"))
                : AuthenticateResult.NoResult());

        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        }

        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        }

        public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal,
            AuthenticationProperties? properties) => throw new NotSupportedException();

        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) =>
            throw new NotSupportedException();
    }
}
