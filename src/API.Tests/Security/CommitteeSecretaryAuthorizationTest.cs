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
using Model.DecisionCycle;
using NSubstitute;
using ServerServices.Interfaces;
using Xunit;

namespace API.Tests.Security;

/// <summary>
/// M75 (S65 §Permissions, §API) — who may call the committee secretary's endpoints. One <see cref="PermissionAuthorizeAttribute"/>
/// per action, pinned here by reflection and evaluated through the API's own policy provider. The attribute is only half of
/// it: the designation (D8) and the capacity (D5) are the service's, covered by <c>RiskCommitteeSecretaryServiceInMemoryTest</c>.
/// D7 is pinned here at the HTTP surface: no route of the API edits or deletes minutes or resolutions.
/// </summary>
[TestSubject(typeof(RiskCommitteeSecretaryController))]
public class CommitteeSecretaryAuthorizationTest
{
    private static readonly Dictionary<string, string> Expected = new()
    {
        [nameof(RiskCommitteeSecretaryController.GetSecretary)] = CommitteeSecretaryPermissions.RecordsView,
        [nameof(RiskCommitteeSecretaryController.AppointSecretary)] = CommitteeSecretaryPermissions.Manage,
        [nameof(RiskCommitteeSecretaryController.EndSecretary)] = CommitteeSecretaryPermissions.Manage,
        [nameof(RiskCommitteeSecretaryController.GetMeetings)] = CommitteeSecretaryPermissions.RecordsView,
        [nameof(RiskCommitteeSecretaryController.RequestMeeting)] = CommitteeSecretaryPermissions.MeetingRequest,
        [nameof(RiskCommitteeSecretaryController.GetMeeting)] = CommitteeSecretaryPermissions.RecordsView,
        [nameof(RiskCommitteeSecretaryController.UpdateMeeting)] = CommitteeSecretaryPermissions.MeetingRequest,
        [nameof(RiskCommitteeSecretaryController.GetMinutes)] = CommitteeSecretaryPermissions.RecordsView,
        [nameof(RiskCommitteeSecretaryController.RegisterMinutes)] = CommitteeSecretaryPermissions.MinutesRegister,
        [nameof(RiskCommitteeSecretaryController.GetResolutions)] = CommitteeSecretaryPermissions.RecordsView,
        [nameof(RiskCommitteeSecretaryController.RegisterResolution)] = CommitteeSecretaryPermissions.ResolutionRegister
    };

    private static List<MethodInfo> Actions() => typeof(RiskCommitteeSecretaryController)
        .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
        .Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any())
        .ToList();

    private static IEnumerable<string> Verbs(MethodInfo action) =>
        action.GetCustomAttributes<HttpMethodAttribute>().SelectMany(h => h.HttpMethods);

    [Fact]
    public void TestEachActionCarriesExactlyItsPermission()
    {
        var actions = Actions();
        Assert.Equal(Expected.Keys.OrderBy(k => k), actions.Select(a => a.Name).OrderBy(k => k));

        foreach (var action in actions)
        {
            Assert.Empty(action.GetCustomAttributes<AllowAnonymousAttribute>(inherit: false));
            var only = Assert.Single(action.GetCustomAttributes<AuthorizeAttribute>(inherit: false));
            Assert.Equal(Expected[action.Name], Assert.IsType<PermissionAuthorizeAttribute>(only).Permission);
        }
    }

    /// <summary>Every read is a GET under the read key, and no write is: the read audience never writes through it.</summary>
    [Fact]
    public void TestReadsAndOnlyReadsCarryTheReadPermission()
    {
        foreach (var action in Actions())
        {
            var isRead = Verbs(action).All(v => v == "GET");
            var permission = action.GetCustomAttribute<PermissionAuthorizeAttribute>(inherit: false)!.Permission;
            Assert.True(isRead == (permission == CommitteeSecretaryPermissions.RecordsView), action.Name);
        }
    }

    [Fact]
    public void TestTheClassRequiresAValidUserAndAllowsNoAnonymous()
    {
        var type = typeof(RiskCommitteeSecretaryController);
        Assert.Equal("RequireValidUser", Assert.Single(type.GetCustomAttributes<AuthorizeAttribute>(inherit: true)).Policy);
        Assert.Empty(type.GetCustomAttributes<AllowAnonymousAttribute>(inherit: true));
    }

    /// <summary>
    /// D7 — no update path exists: across every controller of the API, a route that reaches minutes or resolutions answers GET
    /// and POST only. A future PUT, PATCH or DELETE on them fails here.
    /// </summary>
    [Fact]
    public void TestD7_NoRouteEditsOrDeletesMinutesOrResolutions()
    {
        var reaching = typeof(ApiBaseController).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: false, IsClass: true } && typeof(ControllerBase).IsAssignableFrom(t))
            .SelectMany(c => c.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
                .Select(m => (Controller: c, Action: m)))
            .Where(x => x.Action.GetCustomAttributes<HttpMethodAttribute>().Any())
            .Where(x => Templates(x.Controller, x.Action).Any(t =>
                t.Contains("Minutes", StringComparison.OrdinalIgnoreCase) ||
                t.Contains("Resolutions", StringComparison.OrdinalIgnoreCase)))
            .ToList();

        Assert.Equal(4, reaching.Count);
        Assert.All(reaching, x => Assert.All(Verbs(x.Action), v => Assert.Contains(v, new[] { "GET", "POST" })));
    }

    private static IEnumerable<string> Templates(Type controller, MethodInfo action)
    {
        var prefix = controller.GetCustomAttribute<RouteAttribute>()?.Template ?? string.Empty;
        return action.GetCustomAttributes<RouteAttribute>().Select(r => r.Template)
            .Concat(action.GetCustomAttributes<HttpMethodAttribute>().Select(h => h.Template ?? string.Empty))
            .Select(t => $"{prefix}/{t}");
    }

    // --- the permissions, evaluated -----------------------------------------------------------------------------

    private static async Task<bool> Allows(string permission, string method, params Claim[] claims)
    {
        var dal = new InMemoryDalService(Guid.NewGuid().ToString());
        using (var db = dal.GetContext())
        {
            db.Users.Add(new User
            {
                Value = 1, Enabled = true, Name = "someone", Login = "someone", Email = "s@x.test", Type = "local",
                Password = "secret"u8.ToArray()
            });
            db.SaveChanges();
        }

        var providerType = typeof(ApiBaseController).Assembly.GetType("API.Security.PermissionPolicyProvider")!;
        var provider = (IAuthorizationPolicyProvider)Activator.CreateInstance(providerType,
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build(),
            Substitute.For<IFaceIDService>(), Substitute.For<IPluginsService>())!;
        var policy = await provider.GetPolicyAsync(new PermissionAuthorizeAttribute(permission).Policy!);
        Assert.NotNull(policy);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization();
        services.AddSingleton<IAuthorizationHandler>(new ValidUserRequirementHandler(dal));
        services.AddSingleton<IAuthorizationHandler>(
            new PermissionAuthorizationHandler(NullLogger<PermissionAuthorizationHandler>.Instance));
        var authorization = services.BuildServiceProvider().GetRequiredService<IAuthorizationService>();

        var http = new DefaultHttpContext();
        http.Request.Method = method;
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims.Prepend(new Claim(ClaimTypes.Name, "someone")), "Bearer"));

        return (await authorization.AuthorizeAsync(principal, http, policy!)).Succeeded;
    }

    private static Claim Permission(string key) => new("Permission", key);

    /// <summary>Each write key admits its holder, and no other secretary key — the read key included — stands in for it.</summary>
    [Theory]
    [InlineData(CommitteeSecretaryPermissions.Manage, "PUT")]
    [InlineData(CommitteeSecretaryPermissions.MeetingRequest, "POST")]
    [InlineData(CommitteeSecretaryPermissions.MinutesRegister, "POST")]
    [InlineData(CommitteeSecretaryPermissions.ResolutionRegister, "POST")]
    public async Task TestEachWriteKeyAdmitsOnlyItsHolder(string key, string method)
    {
        Assert.True(await Allows(key, method, Permission(key)));

        Assert.False(await Allows(key, method));
        Assert.False(await Allows(key, method, Permission(CommitteeSecretaryPermissions.RecordsView)));
        Assert.False(await Allows(key, method, Permission("riskmanagement")));
        foreach (var other in CommitteeSecretaryPermissions.SecretaryActs.Append(CommitteeSecretaryPermissions.Manage)
                     .Where(k => k != key))
            Assert.False(await Allows(key, method, Permission(other)), other);
    }

    [Fact]
    public async Task TestTheReadKeyAdmitsReadersAndNobodyElse()
    {
        Assert.True(await Allows(CommitteeSecretaryPermissions.RecordsView, "GET",
            Permission(CommitteeSecretaryPermissions.RecordsView)));
        Assert.False(await Allows(CommitteeSecretaryPermissions.RecordsView, "GET", Permission("riskmanagement")));
    }

    /// <summary>
    /// The Admin role passes every permission attribute — which is exactly why the designation is checked in the service
    /// (D8, <c>TestD8_APermissionWithoutTheDesignationIsRefused</c>). The third line is refused every write even holding the key.
    /// </summary>
    [Fact]
    public async Task TestTheAdministratorPassesTheAttributeAndTheThirdLineNeverWrites()
    {
        Assert.True(await Allows(CommitteeSecretaryPermissions.MinutesRegister, "POST", new Claim(ClaimTypes.Role, "Admin")));

        Assert.False(await Allows(CommitteeSecretaryPermissions.MinutesRegister, "POST",
            Permission(CommitteeSecretaryPermissions.MinutesRegister), Permission(ThirdLineAssurance.PermissionKey)));
        Assert.True(await Allows(CommitteeSecretaryPermissions.RecordsView, "GET",
            Permission(CommitteeSecretaryPermissions.RecordsView), Permission(ThirdLineAssurance.PermissionKey)));
    }
}
