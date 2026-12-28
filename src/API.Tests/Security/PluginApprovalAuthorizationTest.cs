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
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Model.Findings;
using NSubstitute;
using ServerServices.Interfaces;
using Xunit;

namespace API.Tests.Security;

/// <summary>
/// S79 D2.2 and D2.12 (T607): every plugin-approval action — and the plugin upload — is an administrator's, declared
/// and not anonymous, and refuses every API token, an administrator's included. The policy and the scope filter are run
/// here as the API runs them.
/// </summary>
[TestSubject(typeof(PluginApprovalsController))]
public class PluginApprovalAuthorizationTest
{
    private static IEnumerable<MethodInfo> Actions() =>
        typeof(PluginApprovalsController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any());

    /// <summary>
    /// The plugin actions that write approval records — an administrator's decisions, never a token's (D2.2) — and the list
    /// of what runs without a manifest (T619).
    /// </summary>
    private static IEnumerable<MethodInfo> PluginActions() => new[]
    {
        nameof(PluginsController.Upload), nameof(PluginsController.Uninstall), nameof(PluginsController.EnablePlugin),
        nameof(PluginsController.DisablePlugin), nameof(PluginsController.WithoutManifest)
    }.Select(name => typeof(PluginsController).GetMethod(name)!);

    /// <summary>Every action under test: the nine approval actions, and the upload, uninstall and switches.</summary>
    private static IEnumerable<(Type Controller, MethodInfo Action)> Guarded() =>
        Actions().Select(a => (typeof(PluginApprovalsController), a))
            .Concat(PluginActions().Select(a => (typeof(PluginsController), a)));

    internal static T[] Declared<T>(Type controller, MethodInfo action) where T : Attribute =>
        controller.GetCustomAttributes<T>(inherit: true).Concat(action.GetCustomAttributes<T>(inherit: true)).ToArray();

    [Fact]
    public void TheApprovalActionsAreTheOnesTheSpecificationLists()
    {
        var routes = Actions()
            .Select(a => string.Join(",", a.GetCustomAttribute<HttpMethodAttribute>()!.HttpMethods) + " " +
                         a.GetCustomAttribute<RouteAttribute>()!.Template)
            .OrderBy(r => r, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(
        [
            "GET pending", "GET {installationId:int}", "GET {pluginKey}/access-log", "GET {pluginKey}/history",
            "POST {installationId:int}/decision", "POST {installationId:int}/decision/proof", "POST {installationId:int}/reject", "POST {installationId:int}/revoke", "POST {installationId:int}/verify"
        ], routes);
    }

    /// <summary>[R] Declared, not open: admin-only, a bare scope attribute, and no anonymous attribute anywhere.</summary>
    [Fact]
    public void EveryActionIsAdminOnlyAndRefusesTokens()
    {
        foreach (var (controller, action) in Guarded())
        {
            Assert.Empty(Declared<AllowAnonymousAttribute>(controller, action));
            Assert.Contains(Declared<AuthorizeAttribute>(controller, action), a => a.Policy == "RequireAdminOnly");
            Assert.Empty(Declared<PermissionAuthorizeAttribute>(controller, action));
            Assert.Empty(Assert.Single(Declared<RequireApiScopeAttribute>(controller, action)).Scopes);
        }
    }

    internal static async Task<IActionResult?> RunScopeFilter(Type controller, MethodInfo action, ClaimsPrincipal user)
    {
        var context = new AuthorizationFilterContext(
            new ActionContext(new DefaultHttpContext { User = user }, new RouteData(), new ActionDescriptor()),
            new List<IFilterMetadata>());
        await Assert.Single(Declared<RequireApiScopeAttribute>(controller, action)).OnAuthorizationAsync(context);
        return context.Result;
    }

    /// <summary>[R] D2.2: a token is refused even when it carries the Admin role, which no token is ever given.</summary>
    [Fact]
    public async Task AnApiTokenIs403EvenForAnAdministratorsToken()
    {
        var token = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, "admin"), new Claim(ClaimTypes.Sid, "1"), new Claim(ClaimTypes.Role, "Admin"),
            new Claim(ApiTokenAuthenticationHandler.ScopeClaimType, ApiTokenScopes.VulnerabilitiesRead)
        ], ApiTokenAuthenticationHandler.SchemeName));

        foreach (var (controller, action) in Guarded())
            Assert.Equal(StatusCodes.Status403Forbidden,
                Assert.IsType<ObjectResult>(await RunScopeFilter(controller, action, token)).StatusCode);
    }

    internal static async Task<AuthorizationResult> Evaluate(Type controller, MethodInfo action, ClaimsPrincipal user)
    {
        var type = typeof(ApiBaseController).Assembly.GetType("API.Security.PermissionPolicyProvider")!;
        var provider = (IAuthorizationPolicyProvider)Activator.CreateInstance(type,
            new ConfigurationBuilder().Build(), Substitute.For<IFaceIDService>(), Substitute.For<IPluginsService>())!;
        var dal = new API.Tests.Mock.InMemoryDalService(Guid.NewGuid().ToString());
        using (var db = dal.GetContext())
        {
            foreach (var (id, login) in new[] { (1, "admin"), (2, "analyst") })
                db.Users.Add(new DAL.Entities.User
                {
                    Value = id, Enabled = true, Name = login, Login = login, Email = login + "@example.invalid",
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
        var authorization = services.BuildServiceProvider().GetRequiredService<IAuthorizationService>();

        var policy = (await AuthorizationPolicy.CombineAsync(provider,
            Declared<AuthorizeAttribute>(controller, action).Cast<IAuthorizeData>()))!;
        var http = new DefaultHttpContext { User = user };
        http.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(
            controller.GetCustomAttributes(inherit: true).Concat(action.GetCustomAttributes(inherit: true))),
            controller.Name + "." + action.Name));

        return await authorization.AuthorizeAsync(user, http, policy);
    }

    /// <summary>An administrator passes the policy and the scope filter; a person with the plugins permission does not.</summary>
    [Fact]
    public async Task OnlyAnAdministratorPasses()
    {
        var admin = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, "admin"), new Claim(ClaimTypes.Sid, "1"), new Claim(ClaimTypes.Role, "Admin")],
            "Bearer"));
        var person = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, "analyst"), new Claim(ClaimTypes.Sid, "2"), new Claim("Permission", "plugins")],
            "Bearer"));

        foreach (var (controller, action) in Guarded())
        {
            Assert.True((await Evaluate(controller, action, admin)).Succeeded, action.Name);
            Assert.Null(await RunScopeFilter(controller, action, admin));
            Assert.False((await Evaluate(controller, action, person)).Succeeded, action.Name);
        }
    }

    /// <summary>
    /// The API registers one approval service for the process, so the singleton plugins service is built with it and its
    /// load gate can consult approvals (a host without one loads no manifest plugin: <c>PluginLoadGateHostTest</c>).
    /// </summary>
    [Fact]
    public void TheApiRegistersTheApprovalServiceAsASingleton()
    {
        var approvals = Assert.Single(ApiServices(), d => d.ServiceType == typeof(ServerServices.Plugins.Approval.IPluginApprovalService));
        Assert.Equal(ServiceLifetime.Singleton, approvals.Lifetime);
        Assert.Equal(typeof(ServerServices.Plugins.Approval.PluginApprovalService), approvals.ImplementationType);
    }

    /// <summary>
    /// T620: the API registers the security-key step, with one store of pending proofs for the process — a second store
    /// would refuse every approval. The job host registers neither (<c>PluginSyncJobHostApprovalTest</c>).
    /// </summary>
    [Fact]
    public void TheApiRegistersTheSecurityKeyStepWithOneStore()
    {
        var services = ApiServices();

        Assert.Equal(typeof(ServerServices.Auth.SecurityKeyStepUpService),
            Assert.Single(services, d => d.ServiceType == typeof(ServerServices.Auth.ISecurityKeyStepUpService)).ImplementationType);
        Assert.Equal(ServiceLifetime.Singleton,
            Assert.Single(services, d => d.ServiceType == typeof(ServerServices.Auth.SecurityKeyStepUpStore)).Lifetime);
    }

    /// <summary>
    /// T610 (S79 D3): the API opens plugin readers. The job host, which has no person to read for, does not
    /// (<c>PluginSyncJobHostApprovalTest</c>).
    /// </summary>
    [Fact]
    public void TheApiRegistersThePluginDataReaderFactory()
    {
        var factory = Assert.Single(ApiServices(), d => d.ServiceType == typeof(ServerServices.Plugins.Data.IPluginDataReaderFactory));
        Assert.Equal(ServiceLifetime.Transient, factory.Lifetime);
        Assert.Equal(typeof(ServerServices.Plugins.Data.PluginDataReaderFactory), factory.ImplementationType);
    }

    internal static ServiceCollection ApiServices()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["email:from"] = "no-reply@netrisk.test",
                ["email:smtp:server"] = "localhost",
                ["email:smtp:port"] = "25",
                ["languages:availableLocales:0"] = "en-US",
                ["languages:defaultLocale"] = "en-US",
            })
            .Build();
        var services = new ServiceCollection();

        API.ServicesBootstrapper.RegisterServices(services, config);
        return services;
    }
}
