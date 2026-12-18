using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Threading.Tasks;
using API.Controllers;
using API.Security;
using API.Tests.Mock;
using DAL.Context;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Model.DTO.Statistics;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.Services;
using Xunit;

namespace API.Tests.Security;

/// <summary>
/// T458 (S61 §10.1, decision P-3): each <c>/Statistics</c> action requires the permission of the module whose data it
/// returns; it used to require only a valid user. The reflection test pins each action's exact set, so a new action
/// cannot be born on the valid-user policy alone. The status tests hand each action's real endpoint metadata to the
/// real <see cref="AuthorizationMiddleware"/>, with the API's policy provider and handlers and an existing user, and read
/// the status it leaves. Only authentication is stubbed: it hands over the principal and answers a forbid with 403.
/// </summary>
[TestSubject(typeof(StatisticsController))]
public class StatisticsControllerAuthorizationTest : APITests.BaseControllerTest
{
    private const string Risks = "riskmanagement", Vulnerabilities = "vulnerabilities", Governance = "governance";
    private const string Login = "analyst";

    /// <summary>S61 §10.1, with the two decisions T458 made: <c>SecurityControls</c> and the root list.</summary>
    private static readonly Dictionary<string, string[]> Expected = new()
    {
        // The names of three modules' statistics: the most restrictive, which for three unrelated modules is all three.
        [nameof(StatisticsController.ListAvailable)] = [Risks, Vulnerabilities, Governance],

        [nameof(StatisticsController.ListAvailableVulnerabilities)] = [Vulnerabilities],
        [nameof(StatisticsController.VulnerabilitiesDistribution)] = [Vulnerabilities],
        [nameof(StatisticsController.VulnerabilitiesVerifiedPercentage)] = [Vulnerabilities],
        [nameof(StatisticsController.VulnerabilitiesNumbers)] = [Vulnerabilities],
        [nameof(StatisticsController.VulnerabilitiesNumbersByStatus)] = [Vulnerabilities],
        [nameof(StatisticsController.VulnerabilitiesNumbersByTime)] = [Vulnerabilities],
        [nameof(StatisticsController.VulnerabilitiesSources)] = [Vulnerabilities],
        [nameof(StatisticsController.GetVulnerabilitiesServerityByImport)] = [Vulnerabilities],

        [nameof(StatisticsController.GetRisksOverTime)] = [Risks],
        [nameof(StatisticsController.RisksVsCosts)] = [Risks],
        [nameof(StatisticsController.RisksImpactVsProbability)] = [Risks],
        [nameof(StatisticsController.RisksNumbers)] = [Risks],
        [nameof(StatisticsController.RisksTop)] = [Risks],
        [nameof(StatisticsController.RisksTopGroups)] = [Risks],
        [nameof(StatisticsController.RisksTopEntities)] = [Risks],
        [nameof(StatisticsController.EntitiesRiskValues)] = [Risks],

        // The controls belong to the Governance module, and each one carries the summed score of its open risks.
        [nameof(StatisticsController.GetSecurityControls)] = [Governance, Risks]
    };

    private static readonly string[] EveryModule = [Risks, Vulnerabilities, Governance];

    private readonly InMemoryDalService _dal = new(Guid.NewGuid().ToString());

    public StatisticsControllerAuthorizationTest()
    {
        using var db = _dal.GetContext();
        db.Users.Add(new User
        {
            Value = 1, Enabled = true, Name = "Analyst", Login = Login, Email = "analyst@example.test", Type = "local",
            Password = "unused"u8.ToArray(), RoleId = 1
        });
        db.SaveChanges();
    }

    public static TheoryData<string> ActionNames()
    {
        var data = new TheoryData<string>();
        foreach (var name in Expected.Keys.Order(StringComparer.Ordinal)) data.Add(name);
        return data;
    }

    private static List<MethodInfo> Actions() => typeof(StatisticsController)
        .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
        .Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any())
        .ToList();

    // --- the attributes ---------------------------------------------------------------------------------------

    [Fact]
    public void TestEveryActionCarriesExactlyItsModulePermissions()
    {
        var actions = Actions();
        Assert.Equal(Expected.Keys.Order(StringComparer.Ordinal), actions.Select(a => a.Name).Order(StringComparer.Ordinal));

        foreach (var action in actions)
        {
            var attributes = action.GetCustomAttributes<AuthorizeAttribute>(inherit: false).ToList();

            // Only permission attributes on the action, and at least one: none leans on the class's valid-user policy.
            Assert.NotEmpty(attributes);
            Assert.All(attributes, a => Assert.IsType<PermissionAuthorizeAttribute>(a));
            Assert.Equal(Expected[action.Name].Order(StringComparer.Ordinal),
                attributes.Cast<PermissionAuthorizeAttribute>().Select(a => a.Permission).Order(StringComparer.Ordinal));
            Assert.Empty(action.GetCustomAttributes<AllowAnonymousAttribute>(inherit: true));
        }
    }

    [Fact]
    public void TestTheClassKeepsTheValidUserPolicyAndAllowsNoAnonymous()
    {
        var policies = typeof(StatisticsController).GetCustomAttributes<AuthorizeAttribute>(inherit: true).ToList();

        Assert.Equal("RequireValidUser", Assert.Single(policies).Policy);
        Assert.Empty(typeof(StatisticsController).GetCustomAttributes<AllowAnonymousAttribute>(inherit: true));
    }

    // --- the status, observed through the authorization middleware ------------------------------------------------

    [Theory]
    [MemberData(nameof(ActionNames))]
    public async Task TestAValidUserWithoutAnyModulePermissionGets403(string action)
    {
        Assert.Equal(StatusCodes.Status403Forbidden, await StatusAsync(action));
    }

    /// <summary>Holding every other module's permission is not enough: each permission the action names is required.</summary>
    [Theory]
    [MemberData(nameof(ActionNames))]
    public async Task TestEachRequiredPermissionIsNecessary(string action)
    {
        foreach (var missing in Expected[action])
        {
            var held = EveryModule.Where(p => p != missing).Select(Permission).ToArray();
            Assert.Equal(StatusCodes.Status403Forbidden, await StatusAsync(action, held));
        }
    }

    [Theory]
    [MemberData(nameof(ActionNames))]
    public async Task TestTheModulePermissionReachesTheAction(string action)
    {
        Assert.Equal(StatusCodes.Status200OK, await StatusAsync(action, Expected[action].Select(Permission).ToArray()));
    }

    [Theory]
    [MemberData(nameof(ActionNames))]
    public async Task TestTheAdminRoleReachesTheAction(string action)
    {
        Assert.Equal(StatusCodes.Status200OK, await StatusAsync(action, new Claim(ClaimTypes.Role, "Admin")));
    }

    /// <summary>The permission does not replace the account check: a name with no user row is still refused.</summary>
    [Fact]
    public async Task TestThePermissionWithoutAnExistingUserIsRefused()
    {
        Assert.Equal(StatusCodes.Status403Forbidden,
            await StatusAsync(nameof(StatisticsController.RisksNumbers), "someone-else", Permission(Risks)));
    }

    // --- entity scope of the one action that reads the database itself ---------------------------------------------

    /// <summary>
    /// <c>GetSecurityControls</c> queries the context itself. The control catalogue is organisation configuration, but
    /// each control's total is a sum of risks, and the model-level <c>Risk</c> filter keeps it to the caller's scope.
    /// </summary>
    [Fact]
    public void TestSecurityControlsSumOnlyTheRisksInTheCallersScope()
    {
        const int entityA = 100, entityB = 200;
        using (var db = _dal.GetContext())
        {
            db.Entities.AddRange(NewEntity(entityA), NewEntity(entityB));
            db.Frameworks.Add(new Framework { Value = 1, Name = "Framework A", Description = "d", Status = 1, Order = 1 });
            db.FrameworkControls.Add(new FrameworkControl
            {
                Id = 10, ShortName = "Control", ControlNumber = "C.1", ControlMaturity = 2, DesiredMaturity = 4, Status = 1,
                MitigationPercent = 0, SubmissionDate = new DateTime(2026, 1, 1)
            });
            db.FrameworkControlMappings.Add(new FrameworkControlMapping { Id = 1, ControlId = 10, Framework = 1, ReferenceName = "C.1" });
            db.Risks.AddRange(NewRisk(1, entityA), NewRisk(2, entityB));
            db.RiskScorings.AddRange(new RiskScoring { Id = 1, CalculatedRisk = 3f }, new RiskScoring { Id = 2, CalculatedRisk = 7f });
            db.SaveChanges();
        }

        var controller = ResolveController<StatisticsController>(s =>
        {
            s.AddSingleton<IDalService>(_dal);
            s.AddSingleton(Substitute.For<IStatisticsService>());
        });

        _dal.Scope = EntityScope.ForEntities([entityA]);
        var scoped = Assert.IsType<SecurityControlsStatistics>(controller.GetSecurityControls().Value);

        _dal.Scope = EntityScope.DenyAll;
        var none = Assert.IsType<SecurityControlsStatistics>(controller.GetSecurityControls().Value);

        _dal.Scope = EntityScope.Unrestricted;
        var everything = Assert.IsType<SecurityControlsStatistics>(controller.GetSecurityControls().Value);

        Assert.Equal(3d, Assert.Single(scoped.SecurityControls).TotalRisk);
        Assert.Equal(0d, Assert.Single(none.SecurityControls).TotalRisk);
        Assert.Equal(10d, Assert.Single(everything.SecurityControls).TotalRisk);
    }

    private static Entity NewEntity(int id) => new()
    {
        Id = id, DefinitionName = "organizationUnit", DefinitionVersion = "1", Status = "active",
        Created = new DateTime(2026, 1, 1), Updated = new DateTime(2026, 1, 1)
    };

    private static Risk NewRisk(int id, int entityId) => new()
    {
        Id = id, Status = "New", Subject = $"Risk {id}", ReferenceId = $"R{id}", ControlNumber = "C.1", Assessment = "",
        Notes = "", RiskCatalogMapping = "", ThreatCatalogMapping = "", EntityId = entityId,
        SubmissionDate = new DateTime(2026, 1, 1), LastUpdate = new DateTime(2026, 1, 2)
    };

    // --- the middleware harness ----------------------------------------------------------------------------------

    private static Claim Permission(string key) => new("Permission", key);

    private Task<int> StatusAsync(string action, params Claim[] claims) => StatusAsync(action, Login, claims);

    /// <summary>
    /// Runs <paramref name="action"/>'s endpoint through the real authorization middleware as <paramref name="userName"/>
    /// holding <paramref name="claims"/>, and returns the status it leaves: 200 when it reaches the action.
    /// </summary>
    private async Task<int> StatusAsync(string action, string userName, params Claim[] claims)
    {
        var method = typeof(StatisticsController).GetMethod(action)!;

        // MVC's endpoint metadata: the controller's attributes (inherited ones included), then the action's.
        var metadata = typeof(StatisticsController).GetCustomAttributes(inherit: true)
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
        context.Request.Method = HttpMethods.Get;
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

        // A refusal must not reach the action, whatever status it leaves.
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

    /// <summary>
    /// The one stub: the bearer scheme authenticates the request as the given principal, the others find nothing, and a
    /// forbid or a challenge sets the status the JWT handler sets.
    /// </summary>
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
