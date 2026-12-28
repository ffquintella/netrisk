using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Threading.Tasks;
using API.Controllers;
using API.Security;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.Extensions.Configuration;
using Model.Authentication;
using NSubstitute;
using ServerServices.Interfaces;
using Xunit;

namespace API.Tests.Security;

/// <summary>
/// T610 (S79 D3.1): the controllers carry their permission in an attribute, which cannot read a table, so this pins each
/// one to <see cref="ModulePermissions"/>. Changing a module's key in one place only would let a plugin read a module the
/// API refuses the same user, or refuse one it serves.
/// </summary>
[TestSubject(typeof(ModulePermissions))]
public class ModulePermissionPolicyTest
{
    [Theory]
    [InlineData(typeof(HostsController), ApplicationModule.Hosts)]
    [InlineData(typeof(VulnerabilitiesController), ApplicationModule.Vulnerabilities)]
    [InlineData(typeof(IncidentsController), ApplicationModule.Incidents)]
    [InlineData(typeof(RiskIndexController), ApplicationModule.RiskOverview)]
    public void TheControllerAsksTheModulesPermission(Type controller, ApplicationModule module)
    {
        var permission = Assert.Single(controller.GetCustomAttributes<PermissionAuthorizeAttribute>(inherit: true)).Permission;

        Assert.Equal(ModulePermissions.For(module), permission);
    }

    /// <summary>The risk and assessment controllers use named policies; each admits the table's key and no other module's.</summary>
    [Theory]
    [InlineData("RequireRiskmanagement", ApplicationModule.Risks)]
    [InlineData("RequireAssessmentAccess", ApplicationModule.Assessments)]
    public async Task TheNamedPolicyAsksTheModulesPermission(string policyName, ApplicationModule module)
    {
        Assert.True(await Admits(policyName, ModulePermissions.For(module)));
        foreach (var other in ModulePermissions.All.Where(p => p.Key != module))
            Assert.False(await Admits(policyName, other.Value), $"{policyName} admits {other.Value}");
    }

    /// <summary>Evaluates the permission part of a real policy: its claim or assertion requirements, without the sign-in ones.</summary>
    private static async Task<bool> Admits(string policyName, string permission)
    {
        var providerType = typeof(ApiBaseController).Assembly.GetType("API.Security.PermissionPolicyProvider")!;
        var provider = (IAuthorizationPolicyProvider)Activator.CreateInstance(providerType,
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build(),
            Substitute.For<IFaceIDService>(), Substitute.For<IPluginsService>())!;
        var policy = await provider.GetPolicyAsync(policyName);
        var requirements = policy!.Requirements
            .Where(r => r is AssertionRequirement or ClaimsAuthorizationRequirement).ToList();
        Assert.NotEmpty(requirements);

        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim("Permission", permission)], "Bearer"));
        var context = new AuthorizationHandlerContext(requirements, user, null);
        foreach (var handler in requirements.Cast<IAuthorizationHandler>()) await handler.HandleAsync(context);
        return context.HasSucceeded;
    }
}
