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
/// T585 (S77 D4, NR-2026-038): a token reaches only the actions declaring one of its scopes — always when delegated, and
/// when legacy under <c>enforce</c>. Modelled on <see cref="PluginSyncTokenConfinementTest"/>: the token holds every
/// permission and both administrator roles, so only the confinement can refuse it. [R]: seen failing before the change.
/// </summary>
[TestSubject(typeof(ApiTokenScopeConfinementRequirement))]
public class ApiTokenScopeConfinementTest
{
    private const string OwnerLogin = "pipeline-owner";
    private const string OwnerId = "41";

    /// <summary>The scopes the CI recipes use; none of them is <c>plugins:sync</c>, whose own confinement stays (T406).</summary>
    private static readonly string[] CiScopes =
        [ApiTokenScopes.VulnerabilitiesRead, ApiTokenScopes.VulnerabilitiesImport, ApiTokenScopes.VulnerabilitiesWrite];

    /// <summary>Authorized by the SCIM role alone, outside every policy; a token never holds that role (TL-API9).</summary>
    private static readonly HashSet<string> RoleOnlyControllers = new(StringComparer.Ordinal) { "ScimController" };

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

    private static IEnumerable<(Type Controller, MethodInfo Action)> Actions() =>
        Controllers().SelectMany(c => c.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName && m.GetCustomAttributes<HttpMethodAttribute>(inherit: true).Any())
            .Select(m => (c, m)));

    private static IEnumerable<(Type Controller, MethodInfo Action)> EvaluatedActions() =>
        Actions().Where(a => !IsAnonymous(a.Controller, a.Action) && !RoleOnlyControllers.Contains(a.Controller.Name));

    private static string Key(Type controller, MethodInfo action) => $"{controller.Name}.{action.Name}";

    private static IEnumerable<string> Verbs(MethodInfo action) =>
        action.GetCustomAttributes<HttpMethodAttribute>(inherit: true).SelectMany(h => h.HttpMethods)
            .Distinct(StringComparer.OrdinalIgnoreCase);

    private static bool IsAnonymous(Type controller, MethodInfo action) =>
        action.GetCustomAttributes<AllowAnonymousAttribute>(inherit: true).Any()
        || controller.GetCustomAttributes<AllowAnonymousAttribute>(inherit: true).Any();

    /// <summary>What the confinement admits: at least one declaration, and every one names a scope the token holds.</summary>
    private static bool DeclaresOneOf(IReadOnlyList<RequireApiScopeAttribute> declared, IReadOnlyCollection<string> scopes) =>
        declared.Count > 0 &&
        declared.All(d => d.Scopes.Any(s => scopes.Contains(s, StringComparer.OrdinalIgnoreCase)));

    private static bool DeclaresOneOf(Type controller, MethodInfo action, IReadOnlyCollection<string> scopes) =>
        DeclaresOneOf(controller.GetCustomAttributes<RequireApiScopeAttribute>(inherit: true)
            .Concat(action.GetCustomAttributes<RequireApiScopeAttribute>(inherit: true)).ToList(), scopes);

    // --- the principals ------------------------------------------------------------------------------------------

    private static IEnumerable<string> EveryPermissionKey() =>
        Actions().SelectMany(a => a.Action.GetCustomAttributes<PermissionAuthorizeAttribute>(inherit: true)
                .Concat(a.Controller.GetCustomAttributes<PermissionAuthorizeAttribute>(inherit: true)))
            .Select(p => p.Permission)
            .Concat(LegacyPermissionKeys)
            .Append(PluginSyncPermissions.Sync)
            .Distinct(StringComparer.Ordinal);

    /// <summary>Everything any endpoint can ask for, so that a refusal can only be the confinement.</summary>
    private static ClaimsPrincipal Omnipotent(string authenticationType, string? kind, string? confinement,
        params string[] scopes)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, OwnerLogin), new(ClaimTypes.Sid, OwnerId),
            new(ClaimTypes.Role, "Admin"), new(ClaimTypes.Role, "Administrator"), new("scope", "global"),
            new(ApiTokenAuthenticationHandler.TokenIdClaimType, "12")
        };
        if (kind is not null) claims.Add(new Claim(ApiTokenAuthenticationHandler.KindClaimType, kind));
        if (confinement is not null) claims.Add(new Claim(ApiTokenAuthenticationHandler.ConfinementClaimType, confinement));
        claims.AddRange(EveryPermissionKey().Select(k => new Claim("Permission", k)));
        claims.AddRange(scopes.Select(s => new Claim(ApiTokenAuthenticationHandler.ScopeClaimType, s)));

        return new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType));
    }

    private static ClaimsPrincipal DelegatedToken(params string[] scopes) =>
        Omnipotent(ApiTokenAuthenticationHandler.SchemeName, ApiTokenAuthenticationHandler.DelegatedKind,
            ApiTokenAuthenticationHandler.ConfinementEnforced, scopes);

    private static ClaimsPrincipal LegacyToken(string confinement, params string[] scopes) =>
        Omnipotent(ApiTokenAuthenticationHandler.SchemeName, ApiTokenAuthenticationHandler.LegacyKind, confinement, scopes);

    /// <summary>A person carrying forged token claims: still not a token.</summary>
    private static ClaimsPrincipal Human(string authenticationType) =>
        Omnipotent(authenticationType, ApiTokenAuthenticationHandler.DelegatedKind,
            ApiTokenAuthenticationHandler.ConfinementEnforced, CiScopes);

    private static InMemoryDalService DalWithOwner()
    {
        var dal = new InMemoryDalService(Guid.NewGuid().ToString());
        using var db = dal.GetContext();
        db.Users.Add(new User
        {
            Value = int.Parse(OwnerId), Enabled = true, Name = OwnerLogin, Login = OwnerLogin,
            Email = "owner@example.invalid", Type = "local", Password = "secret"u8.ToArray()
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
        result.Failure!.FailureReasons.Any(r => r.Message == ApiTokenScopeConfinement.RefusalReason);

    /// <summary>Every (verb, action) evaluated for <paramref name="user"/>, refused or not.</summary>
    private static async Task<List<(string Name, Type Controller, MethodInfo Action, AuthorizationResult Result)>>
        AcrossTheApi(ClaimsPrincipal user)
    {
        var provider = Provider();
        var authorization = AuthorizationService(DalWithOwner());
        var results = new List<(string, Type, MethodInfo, AuthorizationResult)>();

        foreach (var (controller, action) in EvaluatedActions())
        foreach (var verb in Verbs(action))
            results.Add(($"{verb} {Key(controller, action)}", controller, action,
                await Evaluate(authorization, provider, user, controller, action, verb)));

        return results;
    }

    /// <summary>
    /// Undeclared actions refuse the token for the confinement reason, and the actions declaring one of
    /// <paramref name="scopes"/> admit it.
    /// </summary>
    private static async Task AssertConfined(ClaimsPrincipal token, IReadOnlyCollection<string> scopes)
    {
        var results = await AcrossTheApi(token);

        var declared = results.Where(r => DeclaresOneOf(r.Controller, r.Action, scopes)).ToList();
        var undeclared = results.Except(declared).ToList();

        var admitted = undeclared.Where(r => r.Result.Succeeded).Select(r => r.Name).ToList();
        var otherReason = undeclared.Where(r => !r.Result.Succeeded && !RefusedAsConfined(r.Result)).Select(r => r.Name).ToList();
        var declaredRefused = declared.Where(r => !r.Result.Succeeded).Select(r => r.Name).ToList();

        Assert.True(admitted.Count == 0, "The token reaches these undeclared actions:\n  " + string.Join("\n  ", admitted));
        Assert.True(otherReason.Count == 0,
            "Refused, but not by the confinement: the policy lacks the requirement:\n  " + string.Join("\n  ", otherReason));
        Assert.True(declaredRefused.Count == 0,
            "These actions declare one of the token's scopes but refuse it:\n  " + string.Join("\n  ", declaredRefused));
        Assert.True(results.Count > 500, $"Only {results.Count} action(s) were evaluated: the enumeration is broken.");
        Assert.NotEmpty(declared);
    }

    private static async Task AssertNeverRefused(ClaimsPrincipal user, string who)
    {
        var refused = (await AcrossTheApi(user)).Where(r => !r.Result.Succeeded).Select(r => r.Name).ToList();

        Assert.True(refused.Count == 0, $"{who} was refused:\n  " + string.Join("\n  ", refused));
    }

    // --- through the policies ------------------------------------------------------------------------------------

    /// <summary>[R] A delegated token is refused, for the confinement reason, on every action declaring none of its scopes.</summary>
    [Fact]
    public async Task TestADelegatedTokenIsRefusedOnEveryActionThatDeclaresNoneOfItsScopes() =>
        await AssertConfined(DelegatedToken(CiScopes), CiScopes);

    /// <summary>[R] Under <c>enforce</c>, a legacy token is confined exactly as a delegated one.</summary>
    [Fact]
    public async Task TestALegacyTokenUnderEnforcementIsConfined() =>
        await AssertConfined(
            LegacyToken(ApiTokenAuthenticationHandler.ConfinementEnforced, ApiTokenScopes.VulnerabilitiesImport),
            [ApiTokenScopes.VulnerabilitiesImport]);

    /// <summary>[R] Fail closed: a token stating no confinement, or one this build does not know, is confined.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("relaxed")]
    public async Task TestATokenThatStatesNoKnownConfinementIsConfined(string? confinement) =>
        await AssertConfined(Omnipotent(ApiTokenAuthenticationHandler.SchemeName, null, confinement, CiScopes), CiScopes);

    /// <summary>
    /// Under <c>observe</c> (the default after the upgrade, Q1) a legacy token keeps the reach it had, which is what
    /// <see cref="PluginSyncTokenConfinementTest"/> pinned before T585; a sync-only token keeps its own confinement.
    /// </summary>
    [Theory]
    [InlineData(ApiTokenScopes.VulnerabilitiesImport)]
    [InlineData(ApiTokenScopes.VulnerabilitiesRead, ApiTokenScopes.RisksRead)]
    [InlineData(ApiTokenScopes.PluginsSync, ApiTokenScopes.VulnerabilitiesRead)]
    public async Task TestALegacyTokenUnderObservationKeepsItsReach(params string[] scopes) =>
        await AssertNeverRefused(LegacyToken(ApiTokenAuthenticationHandler.ConfinementObserved, scopes),
            "An observed legacy token");

    /// <summary>A person, even one carrying forged token claims, is not a token and keeps today's access everywhere.</summary>
    [Theory]
    [InlineData("Bearer")]
    [InlineData("BasicAuthentication")]
    public async Task TestAHumanRequestIsUnaffected(string authenticationType) =>
        await AssertNeverRefused(Human(authenticationType), "A person");

    /// <summary>[R] With no request there is no action to read, so every token is refused, an observed one too; a person is not.</summary>
    [Fact]
    public async Task TestTheConfinementFailsClosedWithoutARequest()
    {
        var authorization = AuthorizationService(DalWithOwner());
        var policy = new AuthorizationPolicyBuilder()
            .AddRequirements(ApiTokenScopeConfinementRequirement.Instance).Build();

        Assert.False((await authorization.AuthorizeAsync(DelegatedToken(CiScopes), null, policy)).Succeeded);
        Assert.False((await authorization.AuthorizeAsync(
            LegacyToken(ApiTokenAuthenticationHandler.ConfinementObserved, CiScopes), null, policy)).Succeeded);
        Assert.True((await authorization.AuthorizeAsync(Human("Bearer"), null, policy)).Succeeded);
    }

    /// <summary>The default and fallback policies, and every named policy any action uses, carry the requirement.</summary>
    [Fact]
    public async Task TestEveryPolicyTheApiBuildsCarriesTheConfinement()
    {
        var provider = Provider();

        Assert.Contains(ApiTokenScopeConfinementRequirement.Instance, (await provider.GetDefaultPolicyAsync()).Requirements);
        Assert.Contains(ApiTokenScopeConfinementRequirement.Instance, (await provider.GetFallbackPolicyAsync())!.Requirements);

        var names = Actions()
            .SelectMany(a => a.Controller.GetCustomAttributes<AuthorizeAttribute>(inherit: true)
                .Concat(a.Action.GetCustomAttributes<AuthorizeAttribute>(inherit: true)))
            .Select(a => a.Policy)
            .Where(p => !string.IsNullOrEmpty(p))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        Assert.True(names.Count > 20, $"Only {names.Count} policy name(s) found.");
        foreach (var name in names)
            Assert.Contains(ApiTokenScopeConfinementRequirement.Instance, (await provider.GetPolicyAsync(name!))!.Requirements);
    }

    /// <summary>[R] Observation logs one Warning per token and route per hour, never one per request.</summary>
    [Fact]
    public void TestObservationLogsOncePerTokenAndRoutePerHour()
    {
        var token = Guid.NewGuid().ToString("N");
        var start = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

        Assert.True(ApiTokenScopeConfinement.ShouldLogObservation(token, "Risks", start));
        Assert.False(ApiTokenScopeConfinement.ShouldLogObservation(token, "Risks", start.AddMinutes(59)));
        Assert.True(ApiTokenScopeConfinement.ShouldLogObservation(token, "Hosts", start.AddMinutes(1)));
        Assert.True(ApiTokenScopeConfinement.ShouldLogObservation(token, "Risks", start.AddMinutes(61)));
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
                "delegated-token" => DelegatedToken(CiScopes),
                "hosts-reader-token" => DelegatedToken(ApiTokenScopes.HostsRead),
                "entities-reader-token" => DelegatedToken(ApiTokenScopes.EntitiesRead),
                "entities-writer-token" => DelegatedToken(ApiTokenScopes.EntitiesRead, ApiTokenScopes.EntitiesWrite),
                "entities-linker-token" => DelegatedToken(ApiTokenScopes.EntitiesLinks),
                // T719: the wire name, so the row also pins what an integrator asks for.
                "entities-mover-token" => DelegatedToken("entities:move"),
                "hosts-writer-token" => DelegatedToken(ApiTokenScopes.HostsRead, ApiTokenScopes.HostsWrite),
                "synchroniser-token" => DelegatedToken(ApiTokenScopes.EntitiesWrite, ApiTokenScopes.HostsWrite),
                "observed-legacy-token" => LegacyToken(ApiTokenAuthenticationHandler.ConfinementObserved,
                    ApiTokenScopes.VulnerabilitiesImport),
                _ => Human("Bearer")
            };
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
        }
    }

    private static (RequestDelegate Pipeline, IServiceProvider Services) Pipeline()
    {
        var dal = DalWithOwner();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(new DiagnosticListener(nameof(ApiTokenScopeConfinementTest)));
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
        app.UseEndpoints(endpoints => endpoints.MapControllers());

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

    /// <summary>One request through routing and the authorization middleware; 0 means past it, into MVC.</summary>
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
    /// [R] Through routing and the authorization middleware: every route declaring none of a delegated token's scopes
    /// answers 403 before any controller runs; every route declaring one lets it through (status 0).
    /// </summary>
    [Fact]
    public async Task TestThroughThePipelineADelegatedTokenReachesOnlyTheRoutesThatDeclareItsScopes()
    {
        var (pipeline, services) = Pipeline();
        var endpoints = services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();

        var leaks = new List<string>();
        var declared = 0;
        var sent = 0;

        foreach (var endpoint in endpoints)
        {
            if (endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null) continue;
            if (endpoint.DisplayName?.Contains("ScimController", StringComparison.Ordinal) == true) continue;

            var declares = DeclaresOneOf(endpoint.Metadata.GetOrderedMetadata<RequireApiScopeAttribute>(), CiScopes);

            foreach (var method in endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["GET"])
            {
                var status = await Send(pipeline, services, method, UrlOf(endpoint), "delegated-token");
                sent++;

                if (declares)
                {
                    declared++;
                    Assert.True(status == 0, $"{method} {endpoint.RoutePattern.RawText} declares a CI scope but answered {status}");
                }
                else if (status != StatusCodes.Status403Forbidden)
                {
                    leaks.Add($"{method} {endpoint.RoutePattern.RawText} answered {status} ({endpoint.DisplayName})");
                }
            }
        }

        Assert.True(leaks.Count == 0, "Through the pipeline the delegated token was not refused on:\n  " + string.Join("\n  ", leaks));
        Assert.True(sent > 500, $"Only {sent} route(s) were sent: the endpoint enumeration is broken.");
        Assert.True(declared >= 8, $"Only {declared} route(s) declare a CI scope.");
    }

    /// <summary>The control: an undeclared route passes the middleware for a person and for an observed legacy token.</summary>
    [Theory]
    [InlineData("GET", "/Risks", "human")]
    [InlineData("GET", "/Risks", "observed-legacy-token")]
    [InlineData("GET", "/Hosts", "observed-legacy-token")]
    public async Task TestThePipelineLetsPeopleAndObservedLegacyTokensThrough(string method, string url, string principal)
    {
        var (pipeline, services) = Pipeline();

        var status = await Send(pipeline, services, method, url, principal);

        Assert.True(status is not (StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden
                or StatusCodes.Status404NotFound or StatusCodes.Status405MethodNotAllowed),
            $"{method} {url} answered {status} at the middleware for {principal}");
    }

    /// <summary>
    /// T588, T589: a delegated token granted only <c>hosts:read</c> reaches the host reads and Whoami, and is refused at
    /// the middleware on the entity surface and on every host write, although it holds every permission key.
    /// </summary>
    [Theory]
    [InlineData("GET", "/Systemic/v1/Hosts", 0)]
    [InlineData("GET", "/Systemic/v1/Hosts/2", 0)]
    [InlineData("GET", "/Systemic/v1/Whoami", 0)]
    [InlineData("GET", "/Systemic/v1/Entities", StatusCodes.Status403Forbidden)]
    [InlineData("GET", "/Systemic/v1/Entities/Types", StatusCodes.Status403Forbidden)]
    [InlineData("POST", "/Systemic/v1/Hosts", StatusCodes.Status403Forbidden)]
    [InlineData("PATCH", "/Systemic/v1/Hosts/2", StatusCodes.Status403Forbidden)]
    [InlineData("POST", "/Systemic/v1/Hosts/2/Services", StatusCodes.Status403Forbidden)]
    [InlineData("PUT", "/Systemic/v1/Entities/by-external/ExampleCmdb/app-0001", StatusCodes.Status403Forbidden)]
    [InlineData("PUT", "/Systemic/v1/Hosts/by-external/ExampleCmdb/srv-0001", StatusCodes.Status403Forbidden)]
    public async Task TestAHostsReaderTokenReachesOnlyTheHostReadsAndWhoami(string method, string url, int expected)
    {
        var (pipeline, services) = Pipeline();

        Assert.Equal(expected, await Send(pipeline, services, method, url, "hosts-reader-token"));
    }

    /// <summary>
    /// T702: a token granted only <c>entities:read</c> creates and edits nothing, of any type: every entity write route is
    /// refused at the middleware, although it holds every permission key.
    /// </summary>
    [Theory]
    [InlineData("GET", "/Systemic/v1/Entities/2", 0)]
    [InlineData("POST", "/Systemic/v1/Entities", StatusCodes.Status403Forbidden)]
    [InlineData("PATCH", "/Systemic/v1/Entities/2", StatusCodes.Status403Forbidden)]
    [InlineData("PUT", "/Systemic/v1/Entities/by-external/ExampleCmdb/person-0001", StatusCodes.Status403Forbidden)]
    [InlineData("POST", "/Systemic/v1/Batch", StatusCodes.Status403Forbidden)]
    public async Task TestAnEntitiesReaderTokenWritesNothing(string method, string url, int expected)
    {
        var (pipeline, services) = Pipeline();

        Assert.Equal(expected, await Send(pipeline, services, method, url, "entities-reader-token"));
    }

    /// <summary>
    /// T686, T687 (S82 D4, Q1): the link routes answer only <c>entities:links</c>. A token holding <c>entities:read</c> and
    /// <c>entities:write</c> — every permission key too — is refused on all four at the middleware; a token holding only
    /// <c>entities:links</c> reaches them and Whoami, and nothing else on the entity surface.
    /// </summary>
    [Theory]
    [InlineData("POST", "/Systemic/v1/Entities/2/Responsible", "entities-writer-token", StatusCodes.Status403Forbidden)]
    [InlineData("DELETE", "/Systemic/v1/Entities/2/Responsible", "entities-writer-token", StatusCodes.Status403Forbidden)]
    [InlineData("POST", "/Systemic/v1/Entities/2/Applications", "entities-writer-token", StatusCodes.Status403Forbidden)]
    [InlineData("DELETE", "/Systemic/v1/Entities/2/Applications", "entities-writer-token", StatusCodes.Status403Forbidden)]
    [InlineData("PATCH", "/Systemic/v1/Entities/2", "entities-writer-token", 0)]
    [InlineData("POST", "/Systemic/v1/Entities/2/Responsible", "entities-linker-token", 0)]
    [InlineData("DELETE", "/Systemic/v1/Entities/2/Responsible", "entities-linker-token", 0)]
    [InlineData("POST", "/Systemic/v1/Entities/2/Applications", "entities-linker-token", 0)]
    [InlineData("DELETE", "/Systemic/v1/Entities/2/Applications", "entities-linker-token", 0)]
    [InlineData("GET", "/Systemic/v1/Whoami", "entities-linker-token", 0)]
    [InlineData("GET", "/Systemic/v1/Entities/2", "entities-linker-token", StatusCodes.Status403Forbidden)]
    [InlineData("PATCH", "/Systemic/v1/Entities/2", "entities-linker-token", StatusCodes.Status403Forbidden)]
    [InlineData("POST", "/Systemic/v1/Entities", "entities-linker-token", StatusCodes.Status403Forbidden)]
    [InlineData("GET", "/Systemic/v1/Hosts", "entities-linker-token", StatusCodes.Status403Forbidden)]
    public async Task TestOnlyTheLinkScopeReachesTheLinkRoutes(string method, string url, string principal, int expected)
    {
        var (pipeline, services) = Pipeline();

        Assert.Equal(expected, await Send(pipeline, services, method, url, principal));
    }

    /// <summary>
    /// T691 (S82 D7): the batch declares <c>entities:write</c> and <c>hosts:write</c> as two attributes, which S77's
    /// confinement reads as an AND. A token holding only one of them — every permission key too — is refused at the
    /// middleware; a token holding both reaches it; the link scope reaches it never.
    /// </summary>
    [Theory]
    [InlineData("entities-writer-token", StatusCodes.Status403Forbidden)]
    [InlineData("hosts-writer-token", StatusCodes.Status403Forbidden)]
    [InlineData("entities-linker-token", StatusCodes.Status403Forbidden)]
    [InlineData("hosts-reader-token", StatusCodes.Status403Forbidden)]
    [InlineData("synchroniser-token", 0)]
    public async Task TestTheBatchNeedsBothWriteScopes(string principal, int expected)
    {
        var (pipeline, services) = Pipeline();

        Assert.Equal(expected, await Send(pipeline, services, "POST", "/Systemic/v1/Batch", principal));
    }

    /// <summary>
    /// T719 (S82 D10): <c>entities:move</c> is declared by no write action — it only widens what <c>PATCH</c> and the
    /// by-external <c>PUT</c> do for a token that already reaches them with <c>entities:write</c>. A token holding it alone
    /// is refused at the middleware on every entity and host route and the batch, and reaches Whoami only.
    /// </summary>
    [Theory]
    [InlineData("PATCH", "/Systemic/v1/Entities/2", StatusCodes.Status403Forbidden)]
    [InlineData("PUT", "/Systemic/v1/Entities/by-external/ExampleCmdb/app-0001", StatusCodes.Status403Forbidden)]
    [InlineData("POST", "/Systemic/v1/Entities", StatusCodes.Status403Forbidden)]
    [InlineData("GET", "/Systemic/v1/Entities/2", StatusCodes.Status403Forbidden)]
    [InlineData("POST", "/Systemic/v1/Batch", StatusCodes.Status403Forbidden)]
    [InlineData("GET", "/Systemic/v1/Hosts", StatusCodes.Status403Forbidden)]
    [InlineData("GET", "/Systemic/v1/Whoami", 0)]
    public async Task TestTheMoveScopeAloneReachesNoWriteRoute(string method, string url, int expected)
    {
        var (pipeline, services) = Pipeline();

        Assert.Equal(expected, await Send(pipeline, services, method, url, "entities-mover-token"));
    }
}
