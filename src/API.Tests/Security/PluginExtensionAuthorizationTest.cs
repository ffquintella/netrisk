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
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.DependencyInjection;
using Model.Findings;
using ServerServices.Plugins.Extensions;
using Xunit;
using static API.Tests.Security.PluginApprovalAuthorizationTest;

namespace API.Tests.Security;

/// <summary>
/// S79 D2.12, D4 (T615, T616): the plugin windows are for a signed-in person and closed to every API token. The policy and
/// the scope filter are run here as the API runs them.
/// </summary>
[TestSubject(typeof(PluginExtensionsController))]
public class PluginExtensionAuthorizationTest
{
    private static readonly Type Controller = typeof(PluginExtensionsController);

    private static List<MethodInfo> Actions() =>
        Controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any()).ToList();

    private static ClaimsPrincipal Principal(string scheme, params Claim[] claims) => new(new ClaimsIdentity(claims, scheme));

    /// <summary>The two endpoints of D2.12. The identifiers of the route are as long as a manifest lets them be.</summary>
    [Fact]
    public void TheActionsAreTheOnesTheSpecificationLists()
    {
        Assert.Equal(
        [
            "GET ui",
            "POST {pluginKey:maxlength(128)}/windows/{windowId:maxlength(32)}/sources/{sourceId:maxlength(32)}/query"
        ], Actions().Select(a => string.Join(",", a.GetCustomAttribute<HttpMethodAttribute>()!.HttpMethods) + " " +
                                 a.GetCustomAttribute<RouteAttribute>()!.Template).Order(StringComparer.Ordinal));
        Assert.NotNull(Controller.GetMethod(nameof(PluginExtensionsController.Query))!.GetCustomAttribute<RequestSizeLimitAttribute>());
    }

    /// <summary>[R] A token is refused whatever it holds: the Admin role, or any scope there is.</summary>
    [Fact]
    public async Task ApiTokensAreRefused()
    {
        var token = Principal(ApiTokenAuthenticationHandler.SchemeName,
            [new Claim(ClaimTypes.Name, "admin"), new Claim(ClaimTypes.Sid, "1"), new Claim(ClaimTypes.Role, "Admin"),
                new Claim(ApiTokenAuthenticationHandler.ScopeClaimType, ApiTokenScopes.VulnerabilitiesRead)]);

        foreach (var action in Actions())
        {
            Assert.Empty(Declared<AllowAnonymousAttribute>(Controller, action));
            Assert.Empty(Assert.Single(Declared<RequireApiScopeAttribute>(Controller, action)).Scopes);
            Assert.Equal(StatusCodes.Status403Forbidden,
                Assert.IsType<ObjectResult>(await RunScopeFilter(Controller, action, token)).StatusCode);
        }
    }

    /// <summary>A person needs no permission to ask: what each is answered depends on theirs. Nobody at all is refused.</summary>
    [Fact]
    public async Task AnySignedInPersonPassesAndNobodyElseDoes()
    {
        var person = Principal("Bearer", new Claim(ClaimTypes.Name, "analyst"), new Claim(ClaimTypes.Sid, "2"));

        foreach (var action in Actions())
        {
            Assert.True((await Evaluate(Controller, action, person)).Succeeded, action.Name);
            Assert.Null(await RunScopeFilter(Controller, action, person));
            Assert.False((await Evaluate(Controller, action, new ClaimsPrincipal(new ClaimsIdentity()))).Succeeded, action.Name);
        }
    }

    /// <summary>One limiter for the process: one per request would never count to two.</summary>
    [Fact]
    public void TheApiRegistersTheServiceAndOneLimiter()
    {
        var services = ApiServices();

        Assert.Equal(ServiceLifetime.Singleton, Assert.Single(services, d => d.ServiceType == typeof(PluginQueryRateLimiter)).Lifetime);
        var service = Assert.Single(services, d => d.ServiceType == typeof(IPluginExtensionService));
        Assert.Equal((typeof(PluginExtensionService), ServiceLifetime.Transient), (service.ImplementationType, service.Lifetime));
    }
}
