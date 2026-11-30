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
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Model.Entities;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.Security;
using Xunit;

namespace API.Tests.Security;

/// <summary>
/// T410 (S58): <c>global_scope</c> is entity scope, not administration. The principal the handlers build for a
/// non-administrator holding it — <c>scope=global</c>, no <c>Admin</c> role — is refused by every action behind
/// <c>RequireAdminOnly</c> (user, role and permission administration among them, so nobody can grant it to themselves)
/// and gets no Admin bypass of <c>[PermissionAuthorize]</c>. Every action's real policy, evaluated as the middleware does.
/// </summary>
[TestSubject(typeof(EntityScopeClaims))]
public class GlobalScopeAdminOnlyTest
{
    private const string Login = "gina", UserId = "41";

    private static IEnumerable<(Type Controller, MethodInfo Action)> Actions() =>
        typeof(ApiBaseController).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: false, IsClass: true } && typeof(ControllerBase).IsAssignableFrom(t))
            .SelectMany(c => c.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => !m.IsSpecialName && m.GetCustomAttributes<HttpMethodAttribute>(inherit: true).Any())
                .Select(m => (c, m)));

    private static List<IAuthorizeData> AuthorizeData(Type controller, MethodInfo action) =>
        controller.GetCustomAttributes<AuthorizeAttribute>(inherit: true)
            .Concat(action.GetCustomAttributes<AuthorizeAttribute>(inherit: true))
            .Cast<IAuthorizeData>()
            .ToList();

    private static bool IsAdminOnly(Type controller, MethodInfo action) =>
        AuthorizeData(controller, action).Any(a => a.Policy == "RequireAdminOnly");

    /// <summary>What the JWT handler builds for a non-administrator whose role holds <c>global_scope</c>.</summary>
    private static ClaimsPrincipal GlobalScopeHolder(params Claim[] extra)
    {
        string[] permissions = ["riskmanagement", GlobalScopePermission.PermissionKey];
        var claims = new List<Claim> { new(ClaimTypes.Name, Login), new(ClaimTypes.Role, "analyst") };
        claims.AddRange(permissions.Select(p => new Claim("Permission", p)));
        claims.Add(new Claim(ClaimTypes.Sid, UserId));
        claims.AddRange(EntityScopeClaims.ForUser(isAdmin: false, permissions, []));
        claims.AddRange(extra);
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));
    }

    private static IAuthorizationPolicyProvider Provider()
    {
        var faceId = Substitute.For<IFaceIDService>();
        faceId.IsFaceIDPluginEnabled().Returns(false);

        var type = typeof(ApiBaseController).Assembly.GetType("API.Security.PermissionPolicyProvider")!;
        return (IAuthorizationPolicyProvider)Activator.CreateInstance(type,
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build(),
            faceId, Substitute.For<IPluginsService>())!;
    }

    private static IAuthorizationService AuthorizationService()
    {
        var dal = new InMemoryDalService(Guid.NewGuid().ToString());
        using (var db = dal.GetContext())
        {
            db.Users.Add(new User
            {
                Value = int.Parse(UserId), Enabled = true, Name = Login, Login = Login, Email = "gina@x.test",
                Type = "local", Password = "secret"u8.ToArray()
            });
            db.SaveChanges();
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization();
        services.AddSingleton<IAuthorizationHandler>(new ValidUserRequirementHandler(dal));
        services.AddSingleton<IAuthorizationHandler>(
            new PermissionAuthorizationHandler(NullLogger<PermissionAuthorizationHandler>.Instance));
        return services.BuildServiceProvider().GetRequiredService<IAuthorizationService>();
    }

    private static async Task<bool> AllowedAsync(IAuthorizationService authorization, IAuthorizationPolicyProvider provider,
        ClaimsPrincipal user, IEnumerable<IAuthorizeData> data, string verb)
    {
        var policy = await AuthorizationPolicy.CombineAsync(provider, data);
        Assert.NotNull(policy);
        var http = new DefaultHttpContext();
        http.Request.Method = verb;
        return (await authorization.AuthorizeAsync(user, http, policy!)).Succeeded;
    }

    [Fact]
    public void TestThePrincipalCarriesGlobalScopeAndNoAdministratorRole()
    {
        var user = GlobalScopeHolder();

        Assert.True(EntityScopeClaims.IsUnrestricted(user));
        Assert.False(user.IsInRole("Admin"));
        Assert.False(user.IsInRole("Administrator"));
    }

    /// <summary>Every RequireAdminOnly action — granting permissions and roles included — refuses it.</summary>
    [Fact]
    public async Task TestEveryAdminOnlyActionRefusesAHolderOfGlobalScope()
    {
        var provider = Provider();
        var authorization = AuthorizationService();
        var adminOnly = Actions().Where(a => IsAdminOnly(a.Controller, a.Action)).ToList();

        Assert.Contains(adminOnly, a => a.Controller == typeof(UsersController) && a.Action.Name == "SaveUserWithPermissions");
        Assert.Contains(adminOnly, a => a.Controller == typeof(RolesController) && a.Action.Name == "UpdateRolePermissions");

        var admitted = new List<string>();
        foreach (var (controller, action) in adminOnly)
            if (await AllowedAsync(authorization, provider, GlobalScopeHolder(), AuthorizeData(controller, action), "GET"))
                admitted.Add($"{controller.Name}.{action.Name}");

        Assert.Empty(admitted);
    }

    /// <summary>The refusal is the policy, not the harness: the same principal with the Admin role claim is admitted.</summary>
    [Fact]
    public async Task TestTheSamePrincipalWithTheAdminRoleIsAdmitted()
    {
        var action = typeof(UsersController).GetMethod("SaveUserWithPermissions")!;

        Assert.True(await AllowedAsync(AuthorizationService(), Provider(),
            GlobalScopeHolder(new Claim(ClaimTypes.Role, "Admin")), AuthorizeData(typeof(UsersController), action), "GET"));
    }

    /// <summary>No Admin bypass: a permission it does not hold is still refused; one it holds is admitted.</summary>
    [Fact]
    public async Task TestGlobalScopeIsNoBypassOfAPermissionCheck()
    {
        var provider = Provider();
        var authorization = AuthorizationService();

        Assert.False(await AllowedAsync(authorization, provider, GlobalScopeHolder(),
            [new PermissionAuthorizeAttribute(EntityPermissions.Manage)], "GET"));
        Assert.True(await AllowedAsync(authorization, provider, GlobalScopeHolder(),
            [new PermissionAuthorizeAttribute("riskmanagement")], "GET"));
    }
}
