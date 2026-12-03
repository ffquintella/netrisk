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
using Model.RiskIndex;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.Security;
using Xunit;

namespace API.Tests.Security;

/// <summary>
/// T463 (S40 §11.4.1): what the policies make of a non-administrator holding <c>risk_index_exceptional_publish</c> and
/// nothing of the committee's. Every action's real policy, evaluated as the middleware does (the
/// <see cref="GlobalScopeAdminOnlyTest"/> harness): it is no administration, it grants nobody anything, and it reaches the
/// exceptional actions without <c>risk_index_approve</c> — while the committee's own actions still refuse it.
/// </summary>
[TestSubject(typeof(RiskIndexProfilesController))]
public class ExceptionalPublishPolicyTest
{
    private const string Login = "edna", UserId = "43";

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

    /// <summary>What the JWT handler builds for a non-administrator granted the exceptional key and the index's read.</summary>
    private static ClaimsPrincipal ExceptionHolder()
    {
        string[] permissions = [RiskIndexPermissions.View, ExceptionalPublishPermission.PermissionKey];
        var claims = new List<Claim> { new(ClaimTypes.Name, Login), new(ClaimTypes.Role, "analyst"), new(ClaimTypes.Sid, UserId) };
        claims.AddRange(permissions.Select(p => new Claim("Permission", p)));
        claims.AddRange(EntityScopeClaims.ForUser(isAdmin: false, permissions, []));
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
                Value = int.Parse(UserId), Enabled = true, Name = Login, Login = Login, Email = "edna@x.test", Type = "local",
                Password = "secret"u8.ToArray()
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

    private static Task<bool> AllowedAsync(Type controller, string action, string verb) =>
        AllowedAsync(controller, controller.GetMethod(action)!, verb);

    private static async Task<bool> AllowedAsync(Type controller, MethodInfo action, string verb)
    {
        var data = AuthorizeData(controller, action);
        var policy = await AuthorizationPolicy.CombineAsync(Provider(), data);
        Assert.NotNull(policy);
        var http = new DefaultHttpContext();
        http.Request.Method = verb;
        return (await AuthorizationService().AuthorizeAsync(ExceptionHolder(), http, policy!)).Succeeded;
    }

    [Fact]
    public void TestTheKeyGrantsNeitherAdministrationNorGlobalScope()
    {
        var user = ExceptionHolder();

        Assert.False(user.IsInRole("Admin"));
        Assert.False(EntityScopeClaims.IsUnrestricted(user));
    }

    /// <summary>Every RequireAdminOnly action — user, role and permission administration among them — refuses it.</summary>
    [Fact]
    public async Task TestEveryAdminOnlyActionRefusesAHolderOfTheKey()
    {
        var adminOnly = Actions().Where(a => AuthorizeData(a.Controller, a.Action).Any(d => d.Policy == "RequireAdminOnly")).ToList();
        Assert.Contains(adminOnly, a => a.Controller == typeof(UsersController) && a.Action.Name == "SaveUserWithPermissions");

        var admitted = new List<string>();
        foreach (var (controller, action) in adminOnly)
            if (await AllowedAsync(controller, action, "GET"))
                admitted.Add($"{controller.Name}.{action.Name}");

        Assert.Empty(admitted);
    }

    /// <summary>The exceptional actions admit it without risk_index_approve; the service then requires the direct grant.</summary>
    [Theory]
    [InlineData(nameof(RiskIndexProfilesController.ExceptionalRegime), "GET")]
    [InlineData(nameof(RiskIndexProfilesController.ApproveByException), "POST")]
    [InlineData(nameof(RiskIndexProfilesController.PublishByException), "POST")]
    public async Task TestTheExceptionalActionsAdmitItWithoutTheApprovePermission(string action, string verb) =>
        Assert.True(await AllowedAsync(typeof(RiskIndexProfilesController), action, verb));

    /// <summary>The committee's rite is untouched: approve, suspend, the eligibility and the publication switch refuse it.</summary>
    [Theory]
    [InlineData(typeof(RiskIndexProfilesController), nameof(RiskIndexProfilesController.Approve), "POST")]
    [InlineData(typeof(RiskIndexProfilesController), nameof(RiskIndexProfilesController.Retire), "POST")]
    [InlineData(typeof(RiskIndexProfilesController), nameof(RiskIndexProfilesController.ApprovalEligibility), "GET")]
    [InlineData(typeof(RiskIndexController), nameof(RiskIndexController.SetPublication), "PUT")]
    public async Task TestTheCommitteesActionsStillRefuseIt(Type controller, string action, string verb) =>
        Assert.False(await AllowedAsync(controller, action, verb));
}
