using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using API.Controllers;
using API.Security;
using API.Tests.Mock;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Model.Findings;
using Model.Plugins;
using NSubstitute;
using ServerServices.Interfaces;
using Xunit;

namespace API.Tests.Security;

/// <summary>
/// T406 (S57, M67): a token whose only scope is <c>plugins:sync</c> reaches only the actions declaring
/// <c>[RequireApiScope(ApiTokenScopes.PluginsSync)]</c>. As in <see cref="ThirdLineReadOnlyInventoryTest"/>, every action's
/// real combined policy is evaluated for a sync token that also holds every permission and both administrator roles, so
/// only the confinement can refuse it; then one request per route goes through routing and the authorization middleware.
/// Other tokens are confined by T585 instead (ApiTokenScopeConfinementTest); people keep today's behaviour.
/// </summary>
[TestSubject(typeof(PluginsSyncTokenConfinementRequirement))]
public class PluginSyncTokenConfinementTest
{
    private const string ServiceLogin = "svc-netrisk-jobs";
    private const string ServiceId = "41";
    private const string SyncProbeRoute = "/plugins/sync/probe";

    /// <summary>Authorized by the SCIM role alone, outside every policy; a token never holds that role (TL-API9).</summary>
    private static readonly HashSet<string> RoleOnlyControllers = new(StringComparer.Ordinal) { "ScimController" };

    /// <summary>The legacy policies' permission claims, as in <see cref="ThirdLineReadOnlyInventoryTest"/>.</summary>
    private static readonly string[] LegacyPermissionKeys =
    [
        "riskmanagement", "governance", "assessments", "submit_risks", "delete_risk", "close_risks", "review_insignificant",
        "review_low", "review_medium", "review_high", "review_veryhigh", "plan_mitigations", "accept_mitigation", "bia_manage",
        "restoration_test_record", "business_risk_review", "compliance", "reports", "modify_risks"
    ];

    // --- the API's actions ---------------------------------------------------------------------------------------

    private static IEnumerable<Type> Controllers() =>
        typeof(ApiBaseController).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: false, IsClass: true } && typeof(ControllerBase).IsAssignableFrom(t));

    private static IEnumerable<(Type Controller, MethodInfo Action)> ActionsOf(Type controller) =>
        controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName && m.GetCustomAttributes<HttpMethodAttribute>(inherit: true).Any())
            .Select(m => (controller, m));

    private static IEnumerable<(Type Controller, MethodInfo Action)> Actions() => Controllers().SelectMany(ActionsOf);

    private static string Key(Type controller, MethodInfo action) => $"{controller.Name}.{action.Name}";

    private static IEnumerable<string> Verbs(MethodInfo action) =>
        action.GetCustomAttributes<HttpMethodAttribute>(inherit: true).SelectMany(h => h.HttpMethods)
            .Distinct(StringComparer.OrdinalIgnoreCase);

    private static bool IsAnonymous(Type controller, MethodInfo action) =>
        action.GetCustomAttributes<AllowAnonymousAttribute>(inherit: true).Any()
        || controller.GetCustomAttributes<AllowAnonymousAttribute>(inherit: true).Any();

    private static bool DeclaresTheSyncScope(Type controller, MethodInfo action) =>
        controller.GetCustomAttributes<RequireApiScopeAttribute>(inherit: true)
            .Concat(action.GetCustomAttributes<RequireApiScopeAttribute>(inherit: true))
            .Any(a => a.Scopes.Contains(ApiTokenScopes.PluginsSync));

    // --- the principals ------------------------------------------------------------------------------------------

    private static IEnumerable<string> EveryPermissionKey() =>
        Actions().SelectMany(a => a.Action.GetCustomAttributes<PermissionAuthorizeAttribute>(inherit: true)
                .Concat(a.Controller.GetCustomAttributes<PermissionAuthorizeAttribute>(inherit: true)))
            .Select(p => p.Permission)
            .Concat(LegacyPermissionKeys)
            .Append(PluginSyncPermissions.Sync)
            .Distinct(StringComparer.Ordinal);

    /// <summary>
    /// Everything any endpoint can ask for, authenticated as <paramref name="authenticationType"/> with
    /// <paramref name="scopes"/>. A real token never carries the Admin roles; this one does so that a refusal can only be
    /// the confinement, never a missing permission.
    /// </summary>
    private static ClaimsPrincipal Omnipotent(string authenticationType, params string[] scopes)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, ServiceLogin), new(ClaimTypes.Sid, ServiceId),
            new(ClaimTypes.Role, "Admin"), new(ClaimTypes.Role, "Administrator"), new("scope", "global")
        };
        claims.AddRange(EveryPermissionKey().Select(k => new Claim("Permission", k)));
        claims.AddRange(scopes.Select(s => new Claim(ApiTokenAuthenticationHandler.ScopeClaimType, s)));

        return new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType));
    }

    /// <summary>What the handler adds to a legacy token under the default <c>api_tokens_scope_confinement=observe</c> (T585).</summary>
    private static ClaimsPrincipal ObservedLegacy(ClaimsPrincipal token)
    {
        var identity = (ClaimsIdentity)token.Identity!;
        identity.AddClaim(new Claim(ApiTokenAuthenticationHandler.KindClaimType, ApiTokenAuthenticationHandler.LegacyKind));
        identity.AddClaim(new Claim(ApiTokenAuthenticationHandler.ConfinementClaimType,
            ApiTokenAuthenticationHandler.ConfinementObserved));
        return token;
    }

    private static ClaimsPrincipal OmnipotentSyncToken() =>
        Omnipotent(ApiTokenAuthenticationHandler.SchemeName, ApiTokenScopes.PluginsSync);

    /// <summary>What <see cref="ApiTokenAuthenticationHandler"/> builds for the auto-provisioned sync token (S57 Q1).</summary>
    private static ClaimsPrincipal ServiceSyncToken() =>
        new(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, ServiceLogin), new Claim(ClaimTypes.Sid, ServiceId),
            new Claim(ApiTokenAuthenticationHandler.TokenIdClaimType, "7"),
            new Claim(ApiTokenAuthenticationHandler.ScopeClaimType, ApiTokenScopes.PluginsSync),
            new Claim("Permission", PluginSyncPermissions.Sync)
        ], ApiTokenAuthenticationHandler.SchemeName));

    private static InMemoryDalService DalWithServiceUser()
    {
        var dal = new InMemoryDalService(Guid.NewGuid().ToString());
        using var db = dal.GetContext();
        db.Users.Add(new User
        {
            Value = int.Parse(ServiceId), Enabled = true, Name = ServiceLogin, Login = ServiceLogin,
            Email = "svc@example.invalid", Type = "local", Password = "secret"u8.ToArray()
        });
        db.SaveChanges();
        return dal;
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

    private static IAuthorizationService AuthorizationService(InMemoryDalService dal)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization();
        services.AddSingleton<IAuthorizationHandler>(new ValidUserRequirementHandler(dal));
        services.AddSingleton<IAuthorizationHandler>(
            new PermissionAuthorizationHandler(NullLogger<PermissionAuthorizationHandler>.Instance));
        return services.BuildServiceProvider().GetRequiredService<IAuthorizationService>();
    }

    private static HttpContext Request(Type controller, MethodInfo action, string verb)
    {
        var http = new DefaultHttpContext();
        http.Request.Method = verb;
        var metadata = controller.GetCustomAttributes(inherit: true).Concat(action.GetCustomAttributes(inherit: true));
        http.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(metadata), Key(controller, action)));
        return http;
    }

    private static async Task<AuthorizationResult> Evaluate(IAuthorizationService authorization,
        IAuthorizationPolicyProvider provider, ClaimsPrincipal user, Type controller, MethodInfo action, string verb)
    {
        var data = controller.GetCustomAttributes<AuthorizeAttribute>(inherit: true)
            .Concat(action.GetCustomAttributes<AuthorizeAttribute>(inherit: true))
            .Cast<IAuthorizeData>()
            .ToList();
        var policy = await AuthorizationPolicy.CombineAsync(provider, data);
        Assert.NotNull(policy);

        return await authorization.AuthorizeAsync(user, Request(controller, action, verb), policy!);
    }

    private static bool RefusedAsConfined(AuthorizationResult result) =>
        !result.Succeeded &&
        result.Failure!.FailureReasons.Any(r => r.Message == PluginsSyncTokenConfinement.RefusalReason);

    /// <summary>Every evaluated (verb, action) the principal was refused on, outside anonymous and role-only actions.</summary>
    private static async Task<(List<string> Refused, int Evaluated)> RefusalsAcrossTheApi(ClaimsPrincipal user)
    {
        var provider = Provider();
        var authorization = AuthorizationService(DalWithServiceUser());
        var refused = new List<string>();
        var evaluated = 0;

        foreach (var (controller, action) in Actions()
                     .Where(a => !IsAnonymous(a.Controller, a.Action) && !RoleOnlyControllers.Contains(a.Controller.Name)))
        foreach (var verb in Verbs(action))
        {
            evaluated++;
            if (!(await Evaluate(authorization, provider, user, controller, action, verb)).Succeeded)
                refused.Add($"{verb} {Key(controller, action)}");
        }

        return (refused, evaluated);
    }

    // --- stand-ins for the sync actions T396 adds (private, so MVC never discovers them) -------------------------

    [PermissionAuthorize(PluginSyncPermissions.Sync)]
    private sealed class SyncProbeController : ControllerBase
    {
        [HttpGet]
        [RequireApiScope(ApiTokenScopes.PluginsSync)]
        public IActionResult Manifest() => Ok();

        [HttpGet]
        [RequireApiScope(ApiTokenScopes.VulnerabilitiesRead)]
        public IActionResult SomethingElse() => Ok();

        [HttpGet]
        public IActionResult Undeclared() => Ok();
    }

    [PermissionAuthorize(PluginSyncPermissions.Sync)]
    [RequireApiScope(ApiTokenScopes.PluginsSync)]
    private sealed class ScopedSyncProbeController : ControllerBase
    {
        [HttpGet]
        public IActionResult Package() => Ok();
    }

    private static MethodInfo ProbeAction(Type controller, string name) =>
        controller.GetMethod(name, BindingFlags.Public | BindingFlags.Instance)!;

    // --- through the policies ------------------------------------------------------------------------------------

    /// <summary>The actions that declare the sync scope (T396); the sync token reaches these and nothing else.</summary>
    private static readonly string[] SyncActions = ["GET PluginSyncController.Manifest", "GET PluginSyncController.Package"];

    /// <summary>
    /// [R] Every action the API exposes refuses the sync token for the confinement reason, although the token holds every
    /// permission and both administrator roles, except the two sync actions, which admit it. <c>GET /Plugins</c>, the
    /// spec's runtime probe (T404), is one of the refusals.
    /// </summary>
    [Fact]
    public async Task APluginsSyncTokenIsRefusedOnAnActionThatDoesNotDeclareTheScope()
    {
        var provider = Provider();
        var authorization = AuthorizationService(DalWithServiceUser());
        var token = OmnipotentSyncToken();

        var admitted = new List<string>();
        var otherReason = new List<string>();
        var declaring = new List<string>();
        var evaluated = 0;

        foreach (var (controller, action) in Actions().Where(a => !IsAnonymous(a.Controller, a.Action)))
        foreach (var verb in Verbs(action))
        {
            evaluated++;

            var result = await Evaluate(authorization, provider, token, controller, action, verb);
            if (DeclaresTheSyncScope(controller, action))
            {
                declaring.Add($"{verb} {Key(controller, action)}");
                Assert.True(result.Succeeded, $"{Key(controller, action)} declares plugins:sync but refuses the sync token");
                continue;
            }

            if (result.Succeeded) admitted.Add($"{verb} {Key(controller, action)}");
            else if (!RefusedAsConfined(result) && !RoleOnlyControllers.Contains(controller.Name))
                otherReason.Add($"{verb} {Key(controller, action)}");
        }

        Assert.True(admitted.Count == 0,
            "A plugins:sync-only token reaches these actions:\n  " + string.Join("\n  ", admitted));
        Assert.True(otherReason.Count == 0,
            "Refused, but not by the confinement: the policy lacks the requirement:\n  " + string.Join("\n  ", otherReason));
        Assert.True(evaluated > 500, $"Only {evaluated} action(s) were evaluated: the enumeration is broken.");
        Assert.Equal(SyncActions, declaring.OrderBy(d => d, StringComparer.Ordinal));

        var list = typeof(PluginsController).GetMethod(nameof(PluginsController.List))!;
        Assert.True(RefusedAsConfined(await Evaluate(authorization, provider, ServiceSyncToken(),
            typeof(PluginsController), list, "GET")));
    }

    /// <summary>
    /// The sync token passes an action that declares the scope (on the action or on its controller), as the service user
    /// that holds only <c>plugins_sync</c>; an action that declares only other scopes, or none, still refuses it.
    /// </summary>
    [Fact]
    public async Task APluginsSyncTokenReachesTheSyncActions()
    {
        var provider = Provider();
        var authorization = AuthorizationService(DalWithServiceUser());
        var token = ServiceSyncToken();

        Assert.True((await Evaluate(authorization, provider, token, typeof(SyncProbeController),
            ProbeAction(typeof(SyncProbeController), "Manifest"), "GET")).Succeeded);
        Assert.True((await Evaluate(authorization, provider, token, typeof(ScopedSyncProbeController),
            ProbeAction(typeof(ScopedSyncProbeController), "Package"), "GET")).Succeeded);

        Assert.True(RefusedAsConfined(await Evaluate(authorization, provider, token, typeof(SyncProbeController),
            ProbeAction(typeof(SyncProbeController), "SomethingElse"), "GET")));
        Assert.True(RefusedAsConfined(await Evaluate(authorization, provider, token, typeof(SyncProbeController),
            ProbeAction(typeof(SyncProbeController), "Undeclared"), "GET")));

        // The scope filter that runs after the middleware lets the same token through.
        var filterContext = new AuthorizationFilterContext(
            new ActionContext(new DefaultHttpContext { User = token }, new RouteData(), new ActionDescriptor()),
            new List<IFilterMetadata>());
        await new RequireApiScopeAttribute(ApiTokenScopes.PluginsSync).OnAuthorizationAsync(filterContext);
        Assert.Null(filterContext.Result);
    }

    /// <summary>A person, even one carrying a forged scope claim, is not a token and keeps today's access everywhere.</summary>
    [Theory]
    [InlineData("Bearer")]
    [InlineData("BasicAuthentication")]
    public async Task AHumanRequestIsUnaffected(string authenticationType)
    {
        var (refused, evaluated) = await RefusalsAcrossTheApi(Omnipotent(authenticationType, ApiTokenScopes.PluginsSync));

        Assert.True(refused.Count == 0, "A person was refused:\n  " + string.Join("\n  ", refused));
        Assert.True(evaluated > 500);
    }

    /// <summary>
    /// This confinement refuses no other token: a CI token, or one holding <c>plugins:sync</c> beside another scope. Their
    /// reach is now T585's (<see cref="ApiTokenScopeConfinementTest"/>), so they are legacy tokens under the default
    /// <c>observe</c> setting here, which that confinement lets through.
    /// </summary>
    [Theory]
    [InlineData(ApiTokenScopes.VulnerabilitiesImport)]
    [InlineData(ApiTokenScopes.VulnerabilitiesRead, ApiTokenScopes.RisksRead)]
    [InlineData(ApiTokenScopes.PluginsSync, ApiTokenScopes.VulnerabilitiesRead)]
    public async Task OtherTokensAreUnaffected(params string[] scopes)
    {
        var (refused, evaluated) =
            await RefusalsAcrossTheApi(ObservedLegacy(Omnipotent(ApiTokenAuthenticationHandler.SchemeName, scopes)));

        Assert.True(refused.Count == 0, "A token that is not sync-only was refused:\n  " + string.Join("\n  ", refused));
        Assert.True(evaluated > 500);
    }

    /// <summary>An imperative check with no request cannot say which action it is for, so the sync token is refused.</summary>
    [Fact]
    public async Task TheConfinementFailsClosedWithoutARequest()
    {
        var authorization = AuthorizationService(DalWithServiceUser());
        var policy = new AuthorizationPolicyBuilder()
            .AddRequirements(PluginsSyncTokenConfinementRequirement.Instance).Build();

        Assert.False((await authorization.AuthorizeAsync(ServiceSyncToken(), null, policy)).Succeeded);
        Assert.True((await authorization.AuthorizeAsync(Omnipotent("Bearer"), null, policy)).Succeeded);
        Assert.True((await authorization.AuthorizeAsync(
            Omnipotent(ApiTokenAuthenticationHandler.SchemeName, ApiTokenScopes.VulnerabilitiesImport), null, policy)).Succeeded);

        Assert.False(PluginsSyncTokenConfinement.IsConfined(null));
        Assert.False(PluginsSyncTokenConfinement.Permits(null));
    }

    /// <summary>The default and fallback policies, and every named policy any action uses, carry the requirement.</summary>
    [Fact]
    public async Task EveryPolicyTheApiBuildsCarriesTheConfinement()
    {
        var provider = Provider();

        Assert.Contains(PluginsSyncTokenConfinementRequirement.Instance, (await provider.GetDefaultPolicyAsync()).Requirements);
        Assert.Contains(PluginsSyncTokenConfinementRequirement.Instance, (await provider.GetFallbackPolicyAsync())!.Requirements);

        var names = Actions()
            .SelectMany(a => a.Controller.GetCustomAttributes<AuthorizeAttribute>(inherit: true)
                .Concat(a.Action.GetCustomAttributes<AuthorizeAttribute>(inherit: true)))
            .Select(a => a.Policy)
            .Where(p => !string.IsNullOrEmpty(p))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        Assert.True(names.Count > 20, $"Only {names.Count} policy name(s) found.");
        foreach (var name in names)
            Assert.Contains(PluginsSyncTokenConfinementRequirement.Instance, (await provider.GetPolicyAsync(name!))!.Requirements);
    }

    // --- through the real pipeline -------------------------------------------------------------------------------

    /// <summary>Signs the request in as the principal named by the <c>X-Principal</c> header.</summary>
    private sealed class TestScheme(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Scheme.Name != "Bearer") return Task.FromResult(AuthenticateResult.NoResult());

            var principal = Request.Headers["X-Principal"].ToString() switch
            {
                "omnipotent-sync-token" => OmnipotentSyncToken(),
                "service-sync-token" => ServiceSyncToken(),
                "ci-token" => ObservedLegacy(Omnipotent(ApiTokenAuthenticationHandler.SchemeName,
                    ApiTokenScopes.VulnerabilitiesImport)),
                _ => Omnipotent("Bearer")
            };
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
        }
    }

    private static (RequestDelegate Pipeline, IServiceProvider Services) Pipeline()
    {
        var dal = DalWithServiceUser();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(new DiagnosticListener(nameof(PluginSyncTokenConfinementTest)));
        services.AddSingleton<DiagnosticSource>(sp => sp.GetRequiredService<DiagnosticListener>());
        services.AddRouting();
        services.AddControllers().AddApplicationPart(typeof(ApiBaseController).Assembly);
        services.AddAuthentication("Bearer")
            .AddScheme<AuthenticationSchemeOptions, TestScheme>("headerSelector", _ => { })
            .AddScheme<AuthenticationSchemeOptions, TestScheme>("BasicAuthentication", _ => { })
            .AddScheme<AuthenticationSchemeOptions, TestScheme>("Bearer", _ => { });
        services.AddAuthorization();
        services.AddSingleton(Provider());
        services.AddSingleton<IAuthorizationHandler>(new ValidUserRequirementHandler(dal));
        services.AddSingleton<IAuthorizationHandler>(
            new PermissionAuthorizationHandler(NullLogger<PermissionAuthorizationHandler>.Instance));
        services.AddSingleton(new PluginSyncClientAddressPolicy(
            new ConfigurationBuilder().Build(), new Serilog.LoggerConfiguration().CreateLogger()));

        var provider = services.BuildServiceProvider();
        var app = new ApplicationBuilder(provider);
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseEndpoints(endpoints =>
        {
            endpoints.MapControllers();
            endpoints.Map(SyncProbeRoute, http =>
                {
                    http.Response.StatusCode = StatusCodes.Status200OK;
                    return Task.CompletedTask;
                })
                .WithMetadata(new PermissionAuthorizeAttribute(PluginSyncPermissions.Sync),
                    new RequireApiScopeAttribute(ApiTokenScopes.PluginsSync));
        });

        return (app.Build(), provider);
    }

    /// <summary>A concrete URL for a route template: every parameter filled with a value its constraint accepts.</summary>
    private static string UrlOf(RouteEndpoint endpoint)
    {
        var raw = "/" + endpoint.RoutePattern.RawText!.TrimStart('/');
        return Regex.Replace(raw, @"\{\*{0,2}([^}:=?]+)(:[^}=?]+)?(=[^}?]*)?\??\}", m =>
        {
            var constraint = m.Groups[2].Value;
            if (constraint.Contains("guid", StringComparison.OrdinalIgnoreCase)) return Guid.NewGuid().ToString();
            if (constraint.Contains("bool", StringComparison.OrdinalIgnoreCase)) return "true";
            if (constraint.Contains("datetime", StringComparison.OrdinalIgnoreCase)) return "2026-01-01";
            return m.Groups[1].Value.Equals("id", StringComparison.OrdinalIgnoreCase) ? "2" : "1";
        });
    }

    /// <summary>
    /// Sends one request through routing and the authorization middleware. A request the middleware lets through reaches
    /// MVC, which cannot build the controller here: that exception means "authorized", reported as status 0.
    /// </summary>
    private static async Task<int> Send(RequestDelegate pipeline, IServiceProvider services, string method, string url,
        string principal)
    {
        using var scope = services.CreateScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Method = method;
        http.Request.Path = url;
        http.Request.Headers["X-Principal"] = principal;
        http.Response.Body = new MemoryStream();

        try
        {
            await pipeline(http);
            return http.Response.StatusCode;
        }
        catch (InvalidOperationException)
        {
            return 0;
        }
    }

    /// <summary>
    /// [R] Observed through routing and the authorization middleware: every route of the API answers 403 to the sync
    /// token before any controller runs, except the two sync routes, which let the service's own token through (status 0:
    /// past the middleware and every filter, into MVC, which cannot build the controller here).
    /// </summary>
    [Fact]
    public async Task ThroughThePipelineEveryRouteRefusesTheSyncTokenAndTheSyncRouteAdmitsIt()
    {
        var (pipeline, services) = Pipeline();
        var endpoints = services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();

        var leaks = new List<string>();
        var syncRoutes = new List<string>();
        var sent = 0;

        foreach (var endpoint in endpoints)
        {
            if (endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null) continue;
            if (endpoint.RoutePattern.RawText == SyncProbeRoute) continue;

            var declaresSync = PluginsSyncTokenConfinement.Permits(endpoint);

            foreach (var method in endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["GET"])
            {
                if (declaresSync)
                {
                    syncRoutes.Add($"{method} {endpoint.RoutePattern.RawText}");
                    Assert.Equal(0, await Send(pipeline, services, method, UrlOf(endpoint), "service-sync-token"));
                    continue;
                }

                var status = await Send(pipeline, services, method, UrlOf(endpoint), "omnipotent-sync-token");
                sent++;
                if (status != StatusCodes.Status403Forbidden)
                    leaks.Add($"{method} {endpoint.RoutePattern.RawText} answered {status} ({endpoint.DisplayName})");
            }
        }

        Assert.True(leaks.Count == 0, "Through the pipeline the sync token was not refused on:\n  " + string.Join("\n  ", leaks));
        Assert.True(sent > 500, $"Only {sent} route(s) were sent: the endpoint enumeration is broken.");
        Assert.Equal(["GET plugins/sync/manifest", "GET plugins/sync/packages/{packageDigest}"],
            syncRoutes.OrderBy(r => r, StringComparer.Ordinal));

        Assert.Equal(StatusCodes.Status200OK, await Send(pipeline, services, "GET", SyncProbeRoute, "service-sync-token"));
        Assert.Equal(StatusCodes.Status403Forbidden, await Send(pipeline, services, "GET", "/Plugins", "service-sync-token"));
    }

    /// <summary>The control: the same routes pass the middleware for a person and for an observed legacy CI token.</summary>
    [Theory]
    [InlineData("GET", "/Plugins", "human")]
    [InlineData("GET", "/ApiTokens/scopes", "human")]
    [InlineData("GET", SyncProbeRoute, "human")]
    [InlineData("GET", "/Plugins", "ci-token")]
    [InlineData("GET", "/Risks", "ci-token")]
    public async Task ThePipelineLetsOtherCallersThrough(string method, string url, string principal)
    {
        var (pipeline, services) = Pipeline();

        var status = await Send(pipeline, services, method, url, principal);

        Assert.True(status is not (StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden
                or StatusCodes.Status404NotFound or StatusCodes.Status405MethodNotAllowed),
            $"{method} {url} answered {status} at the middleware for {principal}");
    }
}
