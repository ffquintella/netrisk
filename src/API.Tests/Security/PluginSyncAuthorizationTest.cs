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
using Model.Plugins;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.Plugins;
using Xunit;

namespace API.Tests.Security;

/// <summary>
/// T396 (S57 Q1): both sync actions are declared behind the <c>plugins_sync</c> permission, the <c>plugins:sync</c> scope
/// and the optional client-address filter, and nothing on them is anonymous. API.Tests has no pipeline host for the
/// 401 itself (observed in T404); the permission and scope gates are run here as the API runs them.
/// </summary>
[TestSubject(typeof(PluginSyncController))]
public class PluginSyncAuthorizationTest
{
    private static IEnumerable<MethodInfo> Actions() =>
        typeof(PluginSyncController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any());

    /// <summary>The two actions a sync token uses; the status action (T401) is an administrator's, not a sync action.</summary>
    private static IEnumerable<MethodInfo> SyncActions() =>
        Actions().Where(m => m.Name != nameof(PluginSyncController.Status));

    private static MethodInfo StatusAction => typeof(PluginSyncController).GetMethod(nameof(PluginSyncController.Status))!;

    private static T[] Declared<T>(MethodInfo action) where T : Attribute =>
        typeof(PluginSyncController).GetCustomAttributes<T>(inherit: true)
            .Concat(action.GetCustomAttributes<T>(inherit: true)).ToArray();

    [Fact]
    public void TheSyncActionsAreTheManifestAndThePackage()
    {
        Assert.Equal(["Manifest", "Package", "Status"], Actions().Select(a => a.Name).OrderBy(n => n, StringComparer.Ordinal));

        var routes = SyncActions()
            .Select(a => (Verbs: string.Join(",", a.GetCustomAttribute<HttpMethodAttribute>()!.HttpMethods),
                Route: typeof(PluginSyncController).GetCustomAttribute<RouteAttribute>()!.Template + "/" +
                       a.GetCustomAttribute<HttpMethodAttribute>()!.Template))
            .OrderBy(r => r.Route, StringComparer.Ordinal)
            .ToList();

        Assert.Equal([("GET", "plugins/sync/manifest"), ("GET", "plugins/sync/packages/{packageDigest}")], routes);
    }

    /// <summary>[R] Declared, not open: no anonymous attribute anywhere, and both gates on each action.</summary>
    [Fact]
    public void SyncActionsAreNeitherAnonymousNorUnannotated()
    {
        Assert.Empty(typeof(PluginSyncController).GetCustomAttributes<AllowAnonymousAttribute>(inherit: true));

        foreach (var action in SyncActions())
        {
            Assert.Empty(action.GetCustomAttributes<AllowAnonymousAttribute>(inherit: true));
            Assert.NotEmpty(Declared<AuthorizeAttribute>(action));
            Assert.NotEmpty(Declared<RequirePluginSyncClientAddressAttribute>(action));
        }
    }

    [Fact]
    public void SyncActionsRequireThePluginsSyncPermission()
    {
        foreach (var action in SyncActions())
        {
            var permission = Assert.Single(Declared<PermissionAuthorizeAttribute>(action));
            Assert.Equal(PluginSyncPermissions.Sync, permission.Permission);
        }
    }

    [Fact]
    public void SyncActionsRequireThePluginsSyncScope()
    {
        foreach (var action in SyncActions())
        {
            var scope = Assert.Single(Declared<RequireApiScopeAttribute>(action));
            Assert.Equal([ApiTokenScopes.PluginsSync], scope.Scopes);
        }
    }

    /// <summary>A CI token (another scope) is refused by the scope filter the API runs on the sync actions.</summary>
    [Theory]
    [InlineData(ApiTokenScopes.VulnerabilitiesImport)]
    [InlineData(ApiTokenScopes.VulnerabilitiesRead)]
    public async Task ATokenWithoutTheScopeGets403(string scope)
    {
        foreach (var action in SyncActions())
        {
            var token = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.Name, "ci"), new Claim("Permission", PluginSyncPermissions.Sync),
                new Claim(ApiTokenAuthenticationHandler.ScopeClaimType, scope)
            ], ApiTokenAuthenticationHandler.SchemeName));
            var context = new AuthorizationFilterContext(
                new ActionContext(new DefaultHttpContext { User = token }, new RouteData(), new ActionDescriptor()),
                new List<IFilterMetadata>());

            await Assert.Single(Declared<RequireApiScopeAttribute>(action)).OnAuthorizationAsync(context);

            Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(context.Result).StatusCode);
        }
    }

    /// <summary>The permission is enforced through the API's own policy provider and handler; Admin passes, as S57 says.</summary>
    [Fact]
    public async Task AUserWithoutThePermissionIsRefused()
    {
        var type = typeof(ApiBaseController).Assembly.GetType("API.Security.PermissionPolicyProvider")!;
        var provider = (IAuthorizationPolicyProvider)Activator.CreateInstance(type,
            new ConfigurationBuilder().Build(), Substitute.For<IFaceIDService>(), Substitute.For<IPluginsService>())!;

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization();
        services.AddSingleton<IAuthorizationHandler>(
            new PermissionAuthorizationHandler(NullLogger<PermissionAuthorizationHandler>.Instance));
        var authorization = services.BuildServiceProvider().GetRequiredService<IAuthorizationService>();

        static ClaimsPrincipal Person(params Claim[] claims) =>
            new(new ClaimsIdentity(claims.Append(new Claim(ClaimTypes.Name, "someone")), "Bearer"));

        foreach (var action in SyncActions())
        {
            var policy = (await AuthorizationPolicy.CombineAsync(provider,
                Declared<AuthorizeAttribute>(action).Cast<IAuthorizeData>()))!;
            var permissionOnly = new AuthorizationPolicy(
                policy.Requirements.OfType<PermissionRequirement>().ToList(), policy.AuthenticationSchemes);

            Assert.Contains(policy.Requirements, r => r is PermissionRequirement p && p.Permission == PluginSyncPermissions.Sync);
            Assert.False((await authorization.AuthorizeAsync(Person(new Claim("Permission", "plugins")), permissionOnly)).Succeeded);
            Assert.True((await authorization.AuthorizeAsync(Person(new Claim("Permission", PluginSyncPermissions.Sync)), permissionOnly)).Succeeded);
            Assert.True((await authorization.AuthorizeAsync(Person(new Claim(ClaimTypes.Role, "Admin")), permissionOnly)).Succeeded);
        }
    }

    // --- T401: GET /plugins/sync/status ------------------------------------------------------------------------------

    /// <summary>[R] Admin-only, declared and not anonymous, with no sync scope: the sync token must never read it.</summary>
    [Fact]
    public void StatusIsAdminOnly()
    {
        Assert.Equal("status", StatusAction.GetCustomAttribute<HttpGetAttribute>()!.Template);
        Assert.Empty(StatusAction.GetCustomAttributes<AllowAnonymousAttribute>(inherit: true));
        Assert.Equal("RequireAdminOnly", Assert.Single(Declared<AuthorizeAttribute>(StatusAction)).Policy);
        Assert.Empty(Declared<PermissionAuthorizeAttribute>(StatusAction));

        var scope = Assert.Single(Declared<RequireApiScopeAttribute>(StatusAction));
        Assert.Empty(scope.Scopes);
        Assert.DoesNotContain(ApiTokenScopes.PluginsSync, scope.Scopes);
    }

    private static async Task<AuthorizationResult> EvaluateStatus(ClaimsPrincipal user)
    {
        var type = typeof(ApiBaseController).Assembly.GetType("API.Security.PermissionPolicyProvider")!;
        var provider = (IAuthorizationPolicyProvider)Activator.CreateInstance(type,
            new ConfigurationBuilder().Build(), Substitute.For<IFaceIDService>(), Substitute.For<IPluginsService>())!;
        // The real handlers, over users that exist, so only the Admin requirement and the confinement can refuse.
        var dal = new API.Tests.Mock.InMemoryDalService(Guid.NewGuid().ToString());
        using (var db = dal.GetContext())
        {
            foreach (var (id, login) in new[] { (1, "admin"), (2, "analyst"), (41, "svc-netrisk-jobs") })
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
            Declared<AuthorizeAttribute>(StatusAction).Cast<IAuthorizeData>()))!;
        var http = new DefaultHttpContext { User = user };
        http.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(
            typeof(PluginSyncController).GetCustomAttributes(inherit: true).Concat(StatusAction.GetCustomAttributes(inherit: true))),
            "PluginSyncController.Status"));

        return await authorization.AuthorizeAsync(user, http, policy);
    }

    private static async Task<IActionResult?> RunScopeFilter(ClaimsPrincipal user)
    {
        var context = new AuthorizationFilterContext(
            new ActionContext(new DefaultHttpContext { User = user }, new RouteData(), new ActionDescriptor()),
            new List<IFilterMetadata>());
        await Assert.Single(Declared<RequireApiScopeAttribute>(StatusAction)).OnAuthorizationAsync(context);
        return context.Result;
    }

    /// <summary>An administrator passes the policy and the scope filter; a person without the Admin role is refused.</summary>
    [Fact]
    public async Task StatusAdmitsAnAdministratorAndRefusesAnyoneElse()
    {
        var admin = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, "admin"), new Claim(ClaimTypes.Sid, "1"), new Claim(ClaimTypes.Role, "Admin")],
            "Bearer"));
        var person = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, "analyst"), new Claim(ClaimTypes.Sid, "2"),
             new Claim("Permission", PluginSyncPermissions.Sync),
             new Claim("Permission", "plugins")], "Bearer"));

        Assert.True((await EvaluateStatus(admin)).Succeeded);
        Assert.Null(await RunScopeFilter(admin));
        Assert.False((await EvaluateStatus(person)).Succeeded);
    }

    /// <summary>[R] The sync-only token is refused by the confinement and, after it, by the scope filter (403).</summary>
    [Fact]
    public async Task StatusRefusesTheSyncToken()
    {
        // Even granted the Admin role, which no token ever is, so only the confinement and the filter can refuse it.
        var token = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, "svc-netrisk-jobs"), new Claim(ClaimTypes.Sid, "41"), new Claim(ClaimTypes.Role, "Admin"),
            new Claim("Permission", PluginSyncPermissions.Sync),
            new Claim(ApiTokenAuthenticationHandler.ScopeClaimType, ApiTokenScopes.PluginsSync)
        ], ApiTokenAuthenticationHandler.SchemeName));

        var result = await EvaluateStatus(token);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Failure!.FailureReasons, r => r.Message == PluginsSyncTokenConfinement.RefusalReason);
        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(await RunScopeFilter(token)).StatusCode);
    }

    /// <summary>The composition root registers what the actions need, so the filter never fails closed for lack of it.</summary>
    [Fact]
    public void TheApiRegistersTheCatalogueAndTheAddressPolicyAsSingletons()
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

        var catalog = Assert.Single(services, d => d.ServiceType == typeof(IPluginSyncCatalog));
        Assert.Equal(ServiceLifetime.Singleton, catalog.Lifetime);
        Assert.Equal(typeof(PluginSyncCatalog), catalog.ImplementationType);
        Assert.Equal(ServiceLifetime.Singleton,
            Assert.Single(services, d => d.ServiceType == typeof(PluginSyncClientAddressPolicy)).Lifetime);

        // T401/T402: the status store, the provisioner (a singleton, so its log-once state holds), and its hosted check,
        // registered after the master-key start-up resolve so a missing managed key is reported first.
        Assert.Single(services, d => d.ServiceType == typeof(IPluginSyncStatusStore));
        Assert.Equal(ServiceLifetime.Singleton,
            Assert.Single(services, d => d.ServiceType == typeof(IPluginSyncCredentialService)).Lifetime);
        var hosted = services.Where(d => d.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService))
            .Select(d => d.ImplementationType).ToList();
        Assert.True(hosted.IndexOf(typeof(API.Tools.MasterKeyStartupCheck)) is >= 0 and var check &&
                    check < hosted.IndexOf(typeof(API.Tools.PluginSyncCredentialHostedService)));
    }
}
