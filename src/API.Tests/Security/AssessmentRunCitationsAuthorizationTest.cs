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
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using ServerServices.Interfaces;
using Xunit;

namespace API.Tests.Security;

/// <summary>
/// M86 (S72 D14): <c>GET /Risks/{riskId}/assessment-runs</c> answers with assessment data — the assessment's name, the
/// run's date, entity and status, the citing questions — which D9 keeps behind the assessments permission. So the action
/// needs the risk register's policy AND <c>RequireAssessmentAccess</c>. ASP.NET Core requires every
/// <c>[Authorize]</c> on the class and the action, so the test evaluates each real policy, as the host builds it, against
/// one principal and refuses the call when any of them refuses (the 403 the pipeline would answer).
/// </summary>
[TestSubject(typeof(RisksController))]
public class AssessmentRunCitationsAuthorizationTest
{
    private static MethodInfo Action => typeof(RisksController).GetMethod(nameof(RisksController.GetAssessmentRunsCitingRisk))!;

    /// <summary>Every policy the pipeline evaluates for the action: the controller's and the action's.</summary>
    private static string[] Policies() =>
        typeof(RisksController).GetCustomAttributes<AuthorizeAttribute>(inherit: true)
            .Concat(Action.GetCustomAttributes<AuthorizeAttribute>(inherit: false))
            .Select(a => a.Policy ?? "").Distinct().ToArray();

    [Fact]
    public void TestTheActionCarriesTheRiskAndTheAssessmentsPolicies()
    {
        var onAction = Action.GetCustomAttributes<AuthorizeAttribute>(inherit: false).Select(a => a.Policy).ToArray();

        Assert.Contains("RequireRiskmanagement", onAction);
        Assert.Contains("RequireAssessmentAccess", onAction);
        Assert.Empty(Action.GetCustomAttributes<AllowAnonymousAttribute>());
    }

    private static async Task<bool> PipelineAllows(params Claim[] claims)
    {
        var dal = new InMemoryDalService(Guid.NewGuid().ToString());
        using (var db = dal.GetContext())
        {
            db.Users.Add(new User
            {
                Value = 1, Enabled = true, Name = "analyst", Login = "analyst", Email = "a@x.test", Type = "local",
                Password = "secret"u8.ToArray(), RoleId = 1
            });
            db.SaveChanges();
        }

        // Internal to the API; instantiated as the host's DI would, with the collaborators it never touches for a legacy
        // policy name substituted.
        var providerType = typeof(ApiBaseController).Assembly.GetType("API.Security.PermissionPolicyProvider")!;
        var provider = (IAuthorizationPolicyProvider)Activator.CreateInstance(providerType,
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build(),
            Substitute.For<IFaceIDService>(), Substitute.For<IPluginsService>())!;

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization();
        services.AddSingleton<IAuthorizationHandler>(new ValidUserRequirementHandler(dal));
        var authorization = services.BuildServiceProvider().GetRequiredService<IAuthorizationService>();

        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            claims.Prepend(new Claim(ClaimTypes.Name, "analyst")), "Bearer"));

        foreach (var name in Policies())
        {
            var policy = await provider.GetPolicyAsync(name);
            Assert.NotNull(policy);
            if (!(await authorization.AuthorizeAsync(principal, null, policy!)).Succeeded) return false;
        }

        return true;
    }

    /// <summary>Security (S72 D14): the risk register's audience alone no longer reads the citing runs.</summary>
    [Fact]
    public async Task TestARiskReaderWithoutTheAssessmentsPermissionIsRefused()
    {
        Assert.False(await PipelineAllows(new Claim("Permission", "riskmanagement")));
        Assert.False(await PipelineAllows(new Claim(ClaimTypes.Role, "Administrator")));
    }

    [Fact]
    public async Task TestAnAssessorWithoutTheRiskPolicyIsRefused()
    {
        Assert.False(await PipelineAllows(new Claim("Permission", "assessments")));
    }

    [Fact]
    public async Task TestBothPermissionsAreAccepted()
    {
        Assert.True(await PipelineAllows(new Claim("Permission", "riskmanagement"), new Claim("Permission", "assessments")));
        Assert.True(await PipelineAllows(new Claim(ClaimTypes.Role, "Administrator"), new Claim("Permission", "assessments")));
    }
}
