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
using Model.Entities;
using Model.Findings;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.Security;
using ServerServices.Services;
using Xunit;

namespace API.Tests.Security;

/// <summary>
/// S60 D11, T438: a principal the handlers marked enrolment-only reaches the reviewed allowlist and nothing else. As in
/// <see cref="PluginSyncTokenConfinementTest"/>, every action's real combined policy is evaluated for a principal that holds
/// every permission and both administrator roles, so only the enrolment requirement can refuse it; then one request per
/// route goes through routing and the authorization middleware. An unmarked principal and an API token keep today's reach.
/// </summary>
[TestSubject(typeof(SecurityKeyEnrolmentOnlyRequirement))]
public class EnrolmentOnlyInventoryTest
{
    private const string Login = "enrolling";
    private const string UserId = "42";

    /// <summary>
    /// The reviewed allowlist (S60 T438, T436), pinned: adding to it is a security decision, like an anonymous endpoint.
    /// T436 added the enrolment-ticket route. The value is the route, checked through the pipeline.
    /// </summary>
    private static readonly Dictionary<string, string> Allowlist = new(StringComparer.Ordinal)
    {
        ["AuthenticationController.GetToken"] = "GET Authentication/GetToken",
        ["AuthenticationController.GetAuthenticatedUserInfo"] = "GET Authentication/AuthenticatedUserInfo",
        ["SessionsController.Logout"] = "POST Sessions/Logout",
        ["WebAuthnController.GetMine"] = "GET WebAuthn/credentials",
        ["WebAuthnController.CreateEnrolmentTicket"] = "POST WebAuthn/enrolment-tickets",
        // T446: the desktop runs the ticket's ceremonies itself, through this route only.
        ["WebAuthnController.AdvanceEnrolmentTicket"] = "POST WebAuthn/enrolment-tickets/advance"
    };

    /// <summary>Authorized by the SCIM role alone, outside every policy (as in the sibling inventories).</summary>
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

    private static string Key(Type controller, MethodInfo action) => $"{controller.Name}.{action.Name}";

    private static IEnumerable<string> Verbs(MethodInfo action) =>
        action.GetCustomAttributes<HttpMethodAttribute>(inherit: true).SelectMany(h => h.HttpMethods)
            .Distinct(StringComparer.OrdinalIgnoreCase);

    private static bool IsAnonymous(Type controller, MethodInfo action) =>
        action.GetCustomAttributes<AllowAnonymousAttribute>(inherit: true).Any()
        || controller.GetCustomAttributes<AllowAnonymousAttribute>(inherit: true).Any();

    // --- the principals ------------------------------------------------------------------------------------------

    private static IEnumerable<string> EveryPermissionKey() =>
        Actions().SelectMany(a => a.Action.GetCustomAttributes<PermissionAuthorizeAttribute>(inherit: true)
                .Concat(a.Controller.GetCustomAttributes<PermissionAuthorizeAttribute>(inherit: true)))
            .Select(p => p.Permission)
            .Concat(LegacyPermissionKeys)
            .Distinct(StringComparer.Ordinal);

    /// <summary>Everything any endpoint can ask for, so that a refusal can only be the enrolment requirement.</summary>
    private static ClaimsPrincipal Omnipotent(string authenticationType, bool marked)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, Login), new(ClaimTypes.Sid, UserId),
            new(ClaimTypes.Role, "Admin"), new(ClaimTypes.Role, "Administrator"), new("scope", "global")
        };
        claims.AddRange(EveryPermissionKey().Select(k => new Claim("Permission", k)));
        if (marked) claims.Add(SecurityKeyEnrolmentOnly.Mark());

        return new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType));
    }

    private static InMemoryDalService DalWithUser()
    {
        var dal = new InMemoryDalService(Guid.NewGuid().ToString());
        using var db = dal.GetContext();
        db.Users.Add(new User
        {
            Value = int.Parse(UserId), Enabled = true, Name = Login, Login = Login, Email = "e@example.invalid",
            Type = "local", Password = "secret"u8.ToArray(), SecurityKeyEnrolmentRequired = true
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

    private static bool RefusedAsEnrolmentOnly(AuthorizationResult result) =>
        !result.Succeeded &&
        result.Failure!.FailureReasons.Any(r => r.Message == SecurityKeyEnrolmentOnly.RefusalReason);

    // --- through the policies ------------------------------------------------------------------------------------

    /// <summary>
    /// [R] Every action the API exposes refuses the marked principal for the enrolment reason, although it holds every
    /// permission and both administrator roles, except the allowlist, which admits it.
    /// </summary>
    [Fact]
    public async Task AnEnrolmentOnlyPrincipalIsRefusedEverywhereButTheAllowlist()
    {
        var provider = Provider();
        var authorization = AuthorizationService(DalWithUser());
        var marked = Omnipotent("Bearer", marked: true);

        var admitted = new List<string>();
        var otherReason = new List<string>();
        var allowed = new List<string>();
        var evaluated = 0;

        foreach (var (controller, action) in Actions().Where(a => !IsAnonymous(a.Controller, a.Action)))
        foreach (var verb in Verbs(action))
        {
            evaluated++;
            var result = await Evaluate(authorization, provider, marked, controller, action, verb);

            if (Allowlist.ContainsKey(Key(controller, action)))
            {
                allowed.Add(Key(controller, action));
                Assert.True(result.Succeeded, $"{Key(controller, action)} is on the allowlist but refuses the principal");
                continue;
            }

            if (result.Succeeded) admitted.Add($"{verb} {Key(controller, action)}");
            else if (!RefusedAsEnrolmentOnly(result) && !RoleOnlyControllers.Contains(controller.Name))
                otherReason.Add($"{verb} {Key(controller, action)}");
        }

        Assert.True(admitted.Count == 0,
            "An account that must enrol a security key reaches these actions:\n  " + string.Join("\n  ", admitted));
        Assert.True(otherReason.Count == 0,
            "Refused, but not by the enrolment requirement: the policy lacks it:\n  " + string.Join("\n  ", otherReason));
        Assert.True(evaluated > 500, $"Only {evaluated} action(s) were evaluated: the enumeration is broken.");
        Assert.Equal(Allowlist.Keys.OrderBy(k => k, StringComparer.Ordinal), allowed.OrderBy(k => k, StringComparer.Ordinal));
    }

    /// <summary>The allowlist is the attribute, and the attribute is the pinned list, each with its reason.</summary>
    [Fact]
    public void TheAllowlistIsTheReviewedListEachWithAReason()
    {
        var declared = Actions()
            .Where(a => a.Action.GetCustomAttribute<AllowedDuringSecurityKeyEnrolmentAttribute>() is not null)
            .ToDictionary(a => Key(a.Controller, a.Action),
                a => a.Action.GetCustomAttribute<AllowedDuringSecurityKeyEnrolmentAttribute>()!);

        Assert.Equal(Allowlist.Keys.OrderBy(k => k, StringComparer.Ordinal), declared.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.All(declared.Values, attribute => Assert.True(attribute.Reason.Length > 20, attribute.Reason));
    }

    /// <summary>An unmarked principal, a person signed in by Basic or JWT, keeps today's access everywhere.</summary>
    [Theory]
    [InlineData("Bearer")]
    [InlineData("BasicAuthentication")]
    public async Task AnUnmarkedPrincipalIsUnaffected(string authenticationType)
    {
        var provider = Provider();
        var authorization = AuthorizationService(DalWithUser());
        var user = Omnipotent(authenticationType, marked: false);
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

        Assert.True(refused.Count == 0, "An unmarked principal was refused:\n  " + string.Join("\n  ", refused));
        Assert.True(evaluated > 500);
    }

    /// <summary>An imperative check with no request cannot say which action it is for, so a marked principal is refused.</summary>
    [Fact]
    public async Task TheRequirementFailsClosedWithoutARequest()
    {
        var authorization = AuthorizationService(DalWithUser());
        var policy = new AuthorizationPolicyBuilder().AddRequirements(SecurityKeyEnrolmentOnlyRequirement.Instance).Build();

        Assert.False((await authorization.AuthorizeAsync(Omnipotent("Bearer", marked: true), null, policy)).Succeeded);
        Assert.True((await authorization.AuthorizeAsync(Omnipotent("Bearer", marked: false), null, policy)).Succeeded);

        Assert.False(SecurityKeyEnrolmentOnly.IsEnrolmentOnly(null));
        Assert.False(SecurityKeyEnrolmentOnly.Permits(null));
        // Only the exact mark counts.
        Assert.False(SecurityKeyEnrolmentOnly.IsEnrolmentOnly(new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(SecurityKeyEnrolmentOnly.ClaimType, "false")], "Bearer"))));
    }

    /// <summary>The default and fallback policies, and every named policy any action uses, carry the requirement.</summary>
    [Fact]
    public async Task EveryPolicyTheApiBuildsCarriesTheRequirement()
    {
        var provider = Provider();

        Assert.Contains(SecurityKeyEnrolmentOnlyRequirement.Instance, (await provider.GetDefaultPolicyAsync()).Requirements);
        Assert.Contains(SecurityKeyEnrolmentOnlyRequirement.Instance, (await provider.GetFallbackPolicyAsync())!.Requirements);

        var names = Actions()
            .SelectMany(a => a.Controller.GetCustomAttributes<AuthorizeAttribute>(inherit: true)
                .Concat(a.Action.GetCustomAttributes<AuthorizeAttribute>(inherit: true)))
            .Select(a => a.Policy)
            .Where(p => !string.IsNullOrEmpty(p))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        Assert.True(names.Count > 20, $"Only {names.Count} policy name(s) found.");
        foreach (var name in names)
            Assert.Contains(SecurityKeyEnrolmentOnlyRequirement.Instance, (await provider.GetPolicyAsync(name!))!.Requirements);
    }

    /// <summary>
    /// API tokens are not restricted by the flag (S60 T438): the token handler, run for an owner who must enrol, builds a
    /// principal with no mark, and that principal passes the requirement on an action outside the allowlist.
    /// </summary>
    [Fact]
    public async Task AnApiTokenOfAnAccountThatMustEnrolIsNotMarked()
    {
        const string presented = ApiToken.SecretPrefix + "k1_secret";
        var dal = DalWithUser();
        var tokens = Substitute.For<IApiTokensService>();
        tokens.AuthenticateAsync(presented).Returns(new ApiToken
        {
            Id = 5, KeyId = "k1", Name = "ci", SecretHash = "h", UserId = int.Parse(UserId),
            Scopes = ApiTokenScopes.VulnerabilitiesRead
        });
        var permissions = Substitute.For<IPermissionsService>();
        permissions.GetUserPermissionsAsync(Arg.Any<User>()).Returns(new List<string>());
        var users = new UsersService(dal, NullLoggerFactory.Instance, Substitute.For<IRolesService>(), permissions);

        var options = Substitute.For<IOptionsMonitor<AuthenticationSchemeOptions>>();
        options.Get(Arg.Any<string>()).Returns(new AuthenticationSchemeOptions());
        var tokenPolicy = Substitute.For<ServerServices.Findings.IApiTokenPolicySettings>();
        tokenPolicy.GetAsync(Arg.Any<System.Threading.CancellationToken>()).Returns(ApiTokenPolicy.Default);
        var handler = new ApiTokenAuthenticationHandler(options, NullLoggerFactory.Instance, UrlEncoder.Default, tokens,
            users, new PrincipalResolver(dal, new PrincipalCache(TimeSpan.Zero)), dal, tokenPolicy, Serilog.Core.Logger.None);
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = "Bearer " + presented;
        await handler.InitializeAsync(
            new AuthenticationScheme(ApiTokenAuthenticationHandler.SchemeName, null, typeof(ApiTokenAuthenticationHandler)),
            context);

        var result = await handler.AuthenticateAsync();

        Assert.True(result.Succeeded, result.Failure?.Message);
        Assert.False(SecurityKeyEnrolmentOnly.IsEnrolmentOnly(result.Principal));

        var policy = new AuthorizationPolicyBuilder().AddRequirements(SecurityKeyEnrolmentOnlyRequirement.Instance).Build();
        var http = new DefaultHttpContext();
        http.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(), "UsersController.ListUsersAsync"));
        Assert.True((await AuthorizationService(dal).AuthorizeAsync(result.Principal!, http, policy)).Succeeded);
    }

    // --- through the real pipeline -------------------------------------------------------------------------------

    /// <summary>Signs the request in as the principal named by the <c>X-Principal</c> header.</summary>
    private sealed class TestScheme(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Scheme.Name != "Bearer") return Task.FromResult(AuthenticateResult.NoResult());

            var principal = Omnipotent("Bearer", marked: Request.Headers["X-Principal"].ToString() == "enrolment-only");
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
        }
    }

    private static (RequestDelegate Pipeline, IServiceProvider Services) Pipeline()
    {
        var dal = DalWithUser();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(new DiagnosticListener(nameof(EnrolmentOnlyInventoryTest)));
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

    /// <summary>One request through routing and the authorization middleware; status 0 means it reached MVC (authorized).</summary>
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
    /// [R] Observed through routing and the authorization middleware: every route answers 403 to the enrolment-only
    /// principal before any controller runs, except the allowlisted routes, which let it through.
    /// </summary>
    [Fact]
    public async Task ThroughThePipelineEveryRouteRefusesTheMarkedPrincipalButTheAllowlist()
    {
        var (pipeline, services) = Pipeline();
        var endpoints = services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();

        var leaks = new List<string>();
        var allowedRoutes = new List<string>();
        var sent = 0;

        foreach (var endpoint in endpoints)
        {
            if (endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null) continue;

            var permitted = SecurityKeyEnrolmentOnly.Permits(endpoint);

            foreach (var method in endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["GET"])
            {
                if (permitted)
                {
                    allowedRoutes.Add($"{method} {endpoint.RoutePattern.RawText}");
                    Assert.Equal(0, await Send(pipeline, services, method, UrlOf(endpoint), "enrolment-only"));
                    continue;
                }

                var status = await Send(pipeline, services, method, UrlOf(endpoint), "enrolment-only");
                sent++;
                if (status != StatusCodes.Status403Forbidden)
                    leaks.Add($"{method} {endpoint.RoutePattern.RawText} answered {status} ({endpoint.DisplayName})");
            }
        }

        Assert.True(leaks.Count == 0,
            "Through the pipeline the enrolment-only principal was not refused on:\n  " + string.Join("\n  ", leaks));
        Assert.True(sent > 500, $"Only {sent} route(s) were sent: the endpoint enumeration is broken.");
        Assert.Equal(Allowlist.Values.OrderBy(r => r, StringComparer.Ordinal),
            allowedRoutes.OrderBy(r => r, StringComparer.Ordinal));
    }

    /// <summary>The control: the same allowlisted and ordinary routes pass the middleware for an unmarked person.</summary>
    [Theory]
    [InlineData("GET", "/Users/Listings")]
    [InlineData("PUT", "/Users/2/security-key/enrolment-required")]
    [InlineData("GET", "/WebAuthn/credentials")]
    [InlineData("POST", "/WebAuthn/enrolment-tickets")]
    [InlineData("POST", "/WebAuthn/enrolment-tickets/advance")]
    public async Task ThePipelineLetsAnUnmarkedPersonThrough(string method, string url)
    {
        var (pipeline, services) = Pipeline();

        var status = await Send(pipeline, services, method, url, "person");

        Assert.True(status is not (StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden
                or StatusCodes.Status404NotFound or StatusCodes.Status405MethodNotAllowed),
            $"{method} {url} answered {status} at the middleware for an unmarked person");
    }
}
