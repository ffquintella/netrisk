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
using Xunit;

namespace API.Tests.Security;

/// <summary>
/// T496 (S66): <c>risk_administrator</c> lifts governance rules on a close, nothing else. Its holder is refused by every
/// <c>RequireAdminOnly</c> action — every route that writes a user's or a role's permissions among them, so only an
/// administrator can grant it — gets no Admin bypass, and still needs <c>close_risks</c> to close at all. Every action's
/// real policy, evaluated as the middleware does (the <c>GlobalScopeAdminOnlyTest</c> pattern).
/// </summary>
[TestSubject(typeof(RiskAdministratorPermission))]
public class RiskAdministratorAdminOnlyTest
{
    private const string Login = "rita", UserId = "42";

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

    /// <summary>A non-administrator whose permissions hold <c>risk_administrator</c> and <paramref name="others"/>.</summary>
    private static ClaimsPrincipal Holder(params string[] others)
    {
        var claims = new List<Claim> { new(ClaimTypes.Name, Login), new(ClaimTypes.Role, "analyst"), new(ClaimTypes.Sid, UserId) };
        claims.AddRange(others.Append(RiskAdministratorPermission.PermissionKey).Select(p => new Claim("Permission", p)));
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
                Value = int.Parse(UserId), Enabled = true, Name = Login, Login = Login, Email = "rita@x.test",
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

    /// <summary>Every RequireAdminOnly action refuses a holder — the three routes that grant permissions included.</summary>
    [Fact]
    public async Task TestEveryAdminOnlyActionRefusesAHolderSoOnlyAnAdministratorGrantsIt()
    {
        var provider = Provider();
        var authorization = AuthorizationService();
        var adminOnly = Actions().Where(a => AuthorizeData(a.Controller, a.Action).Any(d => d.Policy == "RequireAdminOnly")).ToList();

        Assert.Contains(adminOnly, a => a.Controller == typeof(UsersController) && a.Action.Name == "SaveUserPermissions");
        Assert.Contains(adminOnly, a => a.Controller == typeof(UsersController) && a.Action.Name == "SaveUserWithPermissions");
        Assert.Contains(adminOnly, a => a.Controller == typeof(RolesController) && a.Action.Name == "UpdateRolePermissions");

        var admitted = new List<string>();
        foreach (var (controller, action) in adminOnly)
            if (await AllowedAsync(authorization, provider, Holder("riskmanagement", "close_risks"), AuthorizeData(controller, action), "PUT"))
                admitted.Add($"{controller.Name}.{action.Name}");

        Assert.Empty(admitted);
    }

    /// <summary>The refusal is the policy: the same principal with the Admin role claim is admitted.</summary>
    [Fact]
    public async Task TestTheSamePrincipalWithTheAdminRoleIsAdmitted()
    {
        var action = typeof(UsersController).GetMethod("SaveUserWithPermissions")!;

        var admin = Holder();
        ((ClaimsIdentity)admin.Identity!).AddClaim(new Claim(ClaimTypes.Role, "Admin"));
        Assert.True(await AllowedAsync(AuthorizationService(), Provider(), admin, AuthorizeData(typeof(UsersController), action), "PUT"));
    }

    /// <summary>Rule 6: the permission lifts governance rules only — closing still needs close_risks.</summary>
    [Fact]
    public async Task TestAHolderStillNeedsTheClosePermissionToClose()
    {
        var action = typeof(RisksController).GetMethod(nameof(RisksController.CloseRisk))!;
        var data = AuthorizeData(typeof(RisksController), action);
        Assert.Contains(data, d => d.Policy == "RequireCloseRisk");

        Assert.False(await AllowedAsync(AuthorizationService(), Provider(), Holder("riskmanagement"), data, "POST"));
        Assert.True(await AllowedAsync(AuthorizationService(), Provider(), Holder("riskmanagement", "close_risks"), data, "POST"));
    }

    /// <summary>
    /// Finding 5: the SCIM principal, as <c>ScimAuthenticationHandler</c> builds it (the provisioner role, no permission,
    /// no user), cannot reach <c>POST /Risks/{id}/Closure</c> at all.
    /// </summary>
    [Fact]
    public async Task TestAScimPrincipalCannotReachTheClose()
    {
        var action = typeof(RisksController).GetMethod(nameof(RisksController.CloseRisk))!;
        var scim = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.Name, "scim:okta"),
            new Claim(ScimAuthenticationHandler.TokenIdClaimType, "3"),
            new Claim(ClaimTypes.Role, ScimAuthenticationHandler.ScimRole)
        }, ScimAuthenticationHandler.SchemeName));

        Assert.False(await AllowedAsync(AuthorizationService(), Provider(), scim,
            AuthorizeData(typeof(RisksController), action), "POST"));
    }

    /// <summary>No Admin bypass of [PermissionAuthorize]: a permission it does not hold is still refused.</summary>
    [Fact]
    public async Task TestTheKeyIsNoBypassOfAPermissionCheck() =>
        Assert.False(await AllowedAsync(AuthorizationService(), Provider(), Holder(),
            [new PermissionAuthorizeAttribute(EntityPermissions.Manage)], "GET"));
}
