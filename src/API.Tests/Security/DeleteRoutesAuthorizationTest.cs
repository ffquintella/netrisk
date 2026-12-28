using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Threading.Tasks;
using API.Controllers;
using API.Security;
using API.Tests.APITests;
using API.Tests.Mock;
using DAL.Entities;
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
/// T658 — who may delete a risk, its scoring, a finding, a response plan, a plan's task, a task's execution and, T662, an
/// incident's timeline entry. Each route's
/// own attributes (the class's and the action's) are combined and evaluated by the product's policy provider and handlers,
/// as the pipeline does, and the action runs only when they admit the caller — so a test fails when an attribute goes, not
/// only when a policy changes. The desktop and the agent tools hide these deletions by the same permissions; this is what
/// refuses a caller who has neither.
/// </summary>
public class DeleteRoutesAuthorizationTest : BaseControllerTest
{
    private const string DeleteRisk = "DELETE Risks/{id}";
    private const string DeleteRiskScoring = "DELETE Risks/{id}/Scoring";
    private const string DeleteFinding = "DELETE Vulnerabilities/{id}";
    private const string DeletePlan = "DELETE IncidentResponsePlans/{id}";
    private const string DeletePlanTask = "DELETE IncidentResponsePlans/{id}/Tasks/{taskId}";
    private const string DeleteTimelineEntry = "DELETE Incidents/{id}/Timeline/{entryId}";
    private const string DeleteTaskExecution = "DELETE IncidentResponsePlans/{id}/Tasks/{taskId}/Executions/{executionId}";

    /// <param name="Key">The permission the route's deletion needs.</param>
    /// <param name="Module">The permission its controller needs besides; null when a signed-in user is enough.</param>
    /// <param name="ServiceCall">The service method a deletion reaches.</param>
    private sealed record Route(Type Controller, string Action, string Template, string Key, string? Module, string ServiceCall);

    private static readonly Dictionary<string, Route> Routes = new()
    {
        [DeleteRisk] = new(typeof(RisksController), nameof(RisksController.Delete), "{id}", "delete_risk", null,
            nameof(IRisksService.DeleteRisk)),
        [DeleteRiskScoring] = new(typeof(RisksController), nameof(RisksController.DeleteScoring), "{id}/Scoring", "delete_risk",
            null, nameof(IRisksService.DeleteRiskScoring)),
        [DeleteFinding] = new(typeof(VulnerabilitiesController), nameof(VulnerabilitiesController.DeleteOne), "{id}",
            "vulnerabilities_delete", "vulnerabilities", nameof(IVulnerabilitiesService.Delete)),
        [DeletePlan] = new(typeof(IncidentResponsePlansController), nameof(IncidentResponsePlansController.DeleteAsync), "{id}",
            "irp-delete", "incident-response-plans", nameof(IIncidentResponsePlansService.DeleteAsync)),
        [DeletePlanTask] = new(typeof(IncidentResponsePlansController), nameof(IncidentResponsePlansController.DeleteTaskAsync),
            "{id}/Tasks/{taskId}", "irp-delete", "incident-response-plans", nameof(IIncidentResponsePlansService.DeleteTaskAsync)),
        [DeleteTaskExecution] = new(typeof(IncidentResponsePlansController),
            nameof(IncidentResponsePlansController.DeleteTaskExecutionsAsync), "{id}/Tasks/{taskId}/Executions/{executionId}",
            "irp-delete", "incident-response-plans", nameof(IIncidentResponsePlansService.DeleteTaskExecutionAsync)),
        // T662 (M108): an entry is its author's, under the incident screen's own permission; the author check is the service's.
        [DeleteTimelineEntry] = new(typeof(IncidentsController), nameof(IncidentsController.DeleteTimelineEntryAsync),
            "{id}/Timeline/{entryId}", "incident_management", null, nameof(IIncidentsService.DeleteTimelineEntryAsync))
    };

    /// <summary>Everything else a user of these screens holds: none of it deletes.</summary>
    private static readonly string[] OtherPermissions =
    {
        "riskmanagement", "submit_risks", "close_risks", "plan_mitigations", "vulnerabilities", "vulnerabilities_create",
        "incident-response-plans", "incident_management", "assessments", "hosts", "hosts_delete"
    };

    private readonly IRisksService _risks = Substitute.For<IRisksService>();
    private readonly IVulnerabilitiesService _findings = Substitute.For<IVulnerabilitiesService>();
    private readonly IIncidentResponsePlansService _plans = Substitute.For<IIncidentResponsePlansService>();
    private readonly IIncidentsService _incidents = Substitute.For<IIncidentsService>();

    public static TheoryData<string> AllRoutes()
    {
        var data = new TheoryData<string>();
        foreach (var name in Routes.Keys) data.Add(name);
        return data;
    }

    private static Claim Permission(string key) => new("Permission", key);

    private static Claim[] Permissions(IEnumerable<string> keys) => keys.Select(Permission).ToArray();

    private static IEnumerable<string> Needed(Route route) => route.Module is null ? [route.Key] : [route.Module, route.Key];

    [Theory]
    [MemberData(nameof(AllRoutes))]
    public void TestTheRouteIsTheDeletionItSays(string name)
    {
        var route = Routes[name];
        var action = ActionOf(route);

        Assert.Equal(new[] { "DELETE" }, action.GetCustomAttributes<HttpMethodAttribute>().SelectMany(h => h.HttpMethods));
        Assert.Equal(route.Template, Assert.Single(action.GetCustomAttributes<RouteAttribute>()).Template);
        Assert.Empty(action.GetCustomAttributes<AllowAnonymousAttribute>(inherit: true));
        Assert.Empty(route.Controller.GetCustomAttributes<AllowAnonymousAttribute>(inherit: true));
    }

    [Theory]
    [MemberData(nameof(AllRoutes))]
    public async Task TestAUserWithoutTheDeletePermissionIsRefusedAndNothingIsDeleted(string name)
    {
        var route = Routes[name];

        // Everything but the deletion's own permission, and then that permission's module alone.
        Assert.Null(await Send(route, Permissions(OtherPermissions.Where(p => p != route.Key))));
        Assert.Null(await Send(route, route.Module is null ? [] : [Permission(route.Module)]));

        Assert.Equal(0, Deletions(route));
    }

    [Theory]
    [MemberData(nameof(AllRoutes))]
    public async Task TestAUserWithTheDeletePermissionIsAdmittedAndTheItemIsDeleted(string name)
    {
        var route = Routes[name];

        Assert.IsType<OkResult>(await Send(route, Permissions(Needed(route))));

        Assert.Equal(1, Deletions(route));
    }

    [Theory]
    [MemberData(nameof(AllRoutes))]
    public async Task TestTheDeletePermissionAloneDoesNotReplaceTheModules(string name)
    {
        var route = Routes[name];
        if (route.Module is null) return; // the risk routes ask a signed-in user with delete_risk, nothing more

        Assert.Null(await Send(route, Permission(route.Key)));

        Assert.Equal(0, Deletions(route));
    }

    [Theory]
    [MemberData(nameof(AllRoutes))]
    public async Task TestTheThirdLineIsRefusedEvenHoldingThePermission(string name)
    {
        // S50 §6: the assurance line reads everything it audits and writes none of it.
        var route = Routes[name];

        Assert.Null(await Send(route, Permissions(Needed(route).Append(ThirdLineAssurance.PermissionKey))));

        Assert.Equal(0, Deletions(route));
    }

    private static MethodInfo ActionOf(Route route) => route.Controller
        .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly).Single(m => m.Name == route.Action);

    private int Deletions(Route route) => new[]
            { _risks.ReceivedCalls(), _findings.ReceivedCalls(), _plans.ReceivedCalls(), _incidents.ReceivedCalls() }
        .SelectMany(calls => calls).Count(call => call.GetMethodInfo().Name == route.ServiceCall);

    /// <summary>The request as the pipeline handles it: null when authorization refuses it, else what the action answered.</summary>
    private async Task<IActionResult?> Send(Route route, params Claim[] claims)
    {
        if (!await IsAdmitted(route, claims)) return null;

        var controller = typeof(BaseControllerTest).GetMethod(nameof(ResolveController), BindingFlags.Static | BindingFlags.NonPublic)!
            .MakeGenericMethod(route.Controller).Invoke(null, [(Action<IServiceCollection>)(services =>
            {
                services.AddSingleton(_risks);
                services.AddSingleton(_findings);
                services.AddSingleton(_plans);
                services.AddSingleton(_incidents);
            })])!;
        var action = ActionOf(route);
        var answer = action.Invoke(controller, action.GetParameters().Select((_, i) => (object)(i + 1)).ToArray());
        return answer is Task<ActionResult> pending ? await pending : (IActionResult)answer!;
    }

    private static async Task<bool> IsAdmitted(Route route, Claim[] claims)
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
        var policy = await AuthorizationPolicy.CombineAsync(provider,
            route.Controller.GetCustomAttributes<AuthorizeAttribute>(inherit: true)
                .Concat(ActionOf(route).GetCustomAttributes<AuthorizeAttribute>(inherit: true)));
        Assert.NotNull(policy);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization();
        services.AddSingleton<IAuthorizationHandler>(new ValidUserRequirementHandler(dal));
        services.AddSingleton<IAuthorizationHandler>(
            new PermissionAuthorizationHandler(NullLogger<PermissionAuthorizationHandler>.Instance));
        var authorization = services.BuildServiceProvider().GetRequiredService<IAuthorizationService>();

        var http = new DefaultHttpContext();
        http.Request.Method = "DELETE";
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims.Prepend(new Claim(ClaimTypes.Name, "someone")), "Bearer"));
        return (await authorization.AuthorizeAsync(principal, http, policy)).Succeeded;
    }
}
