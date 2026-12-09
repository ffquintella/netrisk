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
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.Security;
using ServerServices.Services;
using Xunit;

namespace API.Tests.Security;

/// <summary>
/// T495: the SAML browser cookie of an account whose sign-in asks for a security key reaches the SAML approval and
/// nothing else, so the browser cannot mint its own session at <c>GET /Authentication/GetToken</c> without the key. Every
/// action's real combined policy is evaluated for a marked principal holding every permission, as in
/// <see cref="EnrolmentOnlyInventoryTest"/>; then the mark itself is tested from the account state.
/// </summary>
[TestSubject(typeof(FederatedBrowserSessionRequirement))]
public class FederatedBrowserSessionInventoryTest
{
    private const string SamlName = "alice@corp.example";

    /// <summary>The reviewed allowlist, pinned: adding to it is a security decision, like an anonymous endpoint.</summary>
    private static readonly HashSet<string> Allowlist = new(StringComparer.Ordinal)
    {
        "AuthenticationController.SAMLSingIn",
        "AuthenticationController.ApproveSamlSignIn"
    };

    private static readonly HashSet<string> RoleOnlyControllers = new(StringComparer.Ordinal) { "ScimController" };

    private static readonly string[] LegacyPermissionKeys =
    [
        "riskmanagement", "governance", "assessments", "submit_risks", "delete_risk", "close_risks", "review_insignificant",
        "review_low", "review_medium", "review_high", "review_veryhigh", "plan_mitigations", "accept_mitigation", "bia_manage",
        "restoration_test_record", "business_risk_review", "compliance", "reports", "modify_risks"
    ];

    private static IEnumerable<(Type Controller, MethodInfo Action)> Actions() =>
        typeof(ApiBaseController).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: false, IsClass: true } && typeof(ControllerBase).IsAssignableFrom(t))
            .SelectMany(c => c.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => !m.IsSpecialName && m.GetCustomAttributes<HttpMethodAttribute>(inherit: true).Any())
                .Select(m => (c, m)));

    private static string Key(Type controller, MethodInfo action) => $"{controller.Name}.{action.Name}";

    private static bool IsAnonymous(Type controller, MethodInfo action) =>
        action.GetCustomAttributes<AllowAnonymousAttribute>(inherit: true).Any()
        || controller.GetCustomAttributes<AllowAnonymousAttribute>(inherit: true).Any();

    private static ClaimsPrincipal Omnipotent(bool marked)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, SamlName), new(ClaimTypes.Sid, "7"),
            new(ClaimTypes.Role, "Admin"), new(ClaimTypes.Role, "Administrator"), new("scope", "global")
        };
        claims.AddRange(Actions().SelectMany(a => a.Action.GetCustomAttributes<PermissionAuthorizeAttribute>(inherit: true)
                .Concat(a.Controller.GetCustomAttributes<PermissionAuthorizeAttribute>(inherit: true)))
            .Select(p => p.Permission).Concat(LegacyPermissionKeys).Distinct(StringComparer.Ordinal)
            .Select(k => new Claim("Permission", k)));
        if (marked) claims.Add(FederatedBrowserSession.Mark());

        return new ClaimsPrincipal(new ClaimsIdentity(claims, "saml2.cookies"));
    }

    private static InMemoryDalService Dal(bool withKey = false, bool flagged = false)
    {
        var dal = new InMemoryDalService(Guid.NewGuid().ToString());
        using var db = dal.GetContext();
        db.Users.AddRange(
            new User
            {
                Value = 7, Enabled = true, Name = "Alice", Login = "alice", Email = SamlName, Type = "saml",
                Password = [1], SecurityKeyEnrolmentRequired = flagged
            },
            new User
            {
                Value = 8, Enabled = true, Name = "Kim", Login = "kim", Email = "kim@x.test", Type = "local",
                Password = [1], SignInMethod = DAL.Enums.SignInMethod.SecurityKey
            });
        if (withKey)
            db.WebAuthnCredentials.Add(new WebAuthnCredential
            {
                Id = 1, UserId = 7, CredentialId = "alice-key", PublicKey = "pk", Name = "key",
                CreatedAt = DateTime.UtcNow, ConfirmedAt = DateTime.UtcNow
            });
        db.SaveChanges();
        return dal;
    }

    private static SignInGate Gate(IDalService dal) =>
        new(dal, new ConfigurationBuilder().Build(), Substitute.For<ILoginAttemptTracker>());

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

    private static async Task<AuthorizationResult> Evaluate(IAuthorizationService authorization,
        IAuthorizationPolicyProvider provider, ClaimsPrincipal user, Type controller, MethodInfo action, string verb)
    {
        var data = controller.GetCustomAttributes<AuthorizeAttribute>(inherit: true)
            .Concat(action.GetCustomAttributes<AuthorizeAttribute>(inherit: true)).Cast<IAuthorizeData>().ToList();
        var policy = await AuthorizationPolicy.CombineAsync(provider, data);
        Assert.NotNull(policy);

        var http = new DefaultHttpContext();
        http.Request.Method = verb;
        var metadata = controller.GetCustomAttributes(inherit: true).Concat(action.GetCustomAttributes(inherit: true));
        http.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(metadata), Key(controller, action)));

        return await authorization.AuthorizeAsync(user, http, policy!);
    }

    private static bool RefusedAsConfined(AuthorizationResult result) =>
        !result.Succeeded &&
        result.Failure!.FailureReasons.Any(r => r.Message == FederatedBrowserSession.RefusalReason);

    // --- through the policies ------------------------------------------------------------------------------------

    /// <summary>
    /// [R] Every action refuses the marked SAML browser session for the confinement reason, GetToken included, although it
    /// holds every permission; the SAML approval admits it. Before T495 nothing refused it, so the browser that had only
    /// passed the identity provider could mint a session.
    /// </summary>
    [Fact]
    public async Task AConfinedSamlBrowserSessionIsRefusedEverywhereButTheApproval()
    {
        var provider = Provider();
        var authorization = AuthorizationService(Dal(withKey: true));
        var marked = Omnipotent(marked: true);

        var admitted = new List<string>();
        var otherReason = new List<string>();
        var allowed = new List<string>();
        var evaluated = 0;

        foreach (var (controller, action) in Actions().Where(a => !IsAnonymous(a.Controller, a.Action)))
        foreach (var verb in action.GetCustomAttributes<HttpMethodAttribute>(inherit: true).SelectMany(h => h.HttpMethods)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            evaluated++;
            var result = await Evaluate(authorization, provider, marked, controller, action, verb);

            if (Allowlist.Contains(Key(controller, action)))
            {
                allowed.Add(Key(controller, action));
                Assert.True(result.Succeeded, $"{Key(controller, action)} is on the allowlist but refuses the principal");
                continue;
            }

            if (result.Succeeded) admitted.Add($"{verb} {Key(controller, action)}");
            else if (!RefusedAsConfined(result) && !RoleOnlyControllers.Contains(controller.Name))
                otherReason.Add($"{verb} {Key(controller, action)}");
        }

        Assert.True(admitted.Count == 0,
            "A confined SAML browser session reaches these actions:\n  " + string.Join("\n  ", admitted));
        Assert.True(otherReason.Count == 0,
            "Refused, but not by the confinement: the policy lacks it:\n  " + string.Join("\n  ", otherReason));
        Assert.True(evaluated > 500, $"Only {evaluated} action(s) were evaluated: the enumeration is broken.");
        Assert.Equal(Allowlist.OrderBy(k => k, StringComparer.Ordinal), allowed.OrderBy(k => k, StringComparer.Ordinal));
    }

    /// <summary>[R] The bypass this closes, named: the browser's own GetToken.</summary>
    [Fact]
    public async Task TheConfinedBrowserCannotMintASessionAtGetToken()
    {
        var action = typeof(AuthenticationController).GetMethod(nameof(AuthenticationController.GetToken))!;

        var refused = await Evaluate(AuthorizationService(Dal(withKey: true)), Provider(), Omnipotent(marked: true),
            typeof(AuthenticationController), action, "GET");
        var unmarked = await Evaluate(AuthorizationService(Dal()), Provider(), Omnipotent(marked: false),
            typeof(AuthenticationController), action, "GET");

        Assert.True(RefusedAsConfined(refused));
        Assert.True(unmarked.Succeeded);
    }

    [Fact]
    public void TheAllowlistIsTheReviewedListEachWithAReason()
    {
        var declared = Actions()
            .Where(a => a.Action.GetCustomAttribute<AllowedBeforeFederatedSecondFactorAttribute>() is not null)
            .ToDictionary(a => Key(a.Controller, a.Action),
                a => a.Action.GetCustomAttribute<AllowedBeforeFederatedSecondFactorAttribute>()!);

        Assert.Equal(Allowlist.OrderBy(k => k, StringComparer.Ordinal), declared.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.All(declared.Values, attribute => Assert.True(attribute.Reason.Length > 20, attribute.Reason));
    }

    /// <summary>An imperative check with no request cannot say which action it is for, so a marked principal is refused.</summary>
    [Fact]
    public async Task WithoutAnEndpointAMarkedPrincipalIsRefused()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization();
        var authorization = services.BuildServiceProvider().GetRequiredService<IAuthorizationService>();
        var policy = new AuthorizationPolicyBuilder().AddRequirements(FederatedBrowserSessionRequirement.Instance).Build();

        Assert.False((await authorization.AuthorizeAsync(Omnipotent(marked: true), null, policy)).Succeeded);
        Assert.True((await authorization.AuthorizeAsync(Omnipotent(marked: false), null, policy)).Succeeded);
    }

    // --- the mark ------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(SamlName, false, false, false)] // a SAML account with no key keeps today's reach
    [InlineData(SamlName, true, false, true)] // its sign-in asks for a key
    [InlineData(SamlName, false, true, true)] // it must enrol one
    [InlineData("kim@idp.example", false, false, true)] // a SAML name colliding with a local login reaches nothing
    [InlineData("nobody@corp.example", false, false, false)] // unknown: ValidUserRequirement refuses it anyway
    public async Task TheMarkFollowsTheAccountState(string name, bool withKey, bool flagged, bool confined)
    {
        var dal = Dal(withKey, flagged);
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, name)], "saml2.cookies"));

        Assert.Equal(confined, await FederatedBrowserSession.MustConfineAsync(principal, dal, Gate(dal)));
    }

    /// <summary>The cookie's validation marks the principal it built, from the services of the request.</summary>
    [Fact]
    public async Task TheCookieValidationMarksThePrincipal()
    {
        var dal = Dal(withKey: true);
        var services = new ServiceCollection()
            .AddSingleton<IDalService>(dal)
            .AddSingleton<ISignInGate>(Gate(dal))
            .BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, SamlName)], "saml2"));
        var options = new CookieAuthenticationOptions();
        var context = new CookieValidatePrincipalContext(http,
            new AuthenticationScheme("saml2.cookies", null, typeof(CookieAuthenticationHandler)), options,
            new AuthenticationTicket(principal, "saml2.cookies"));

        await FederatedBrowserSession.ValidatePrincipalAsync(context);

        Assert.True(FederatedBrowserSession.IsConfined(context.Principal));
    }

    /// <summary>Fails closed: an account that cannot be read is confined.</summary>
    [Fact]
    public async Task AnUnreadableAccountIsConfined()
    {
        var http = new DefaultHttpContext { RequestServices = new ServiceCollection().BuildServiceProvider() };
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, SamlName)], "saml2"));
        var context = new CookieValidatePrincipalContext(http,
            new AuthenticationScheme("saml2.cookies", null, typeof(CookieAuthenticationHandler)),
            new CookieAuthenticationOptions(), new AuthenticationTicket(principal, "saml2.cookies"));

        await FederatedBrowserSession.ValidatePrincipalAsync(context);

        Assert.True(FederatedBrowserSession.IsConfined(context.Principal));
    }

    /// <summary>The bootstrapper wires the validation into the SAML cookie's options.</summary>
    [Fact]
    public void TheSamlCookieRunsTheValidation()
    {
        var options = new CookieAuthenticationOptions();

        AuthenticationBootstrapper.ConfigureSamlCookieEvents(options);

        Assert.Equal((Func<CookieValidatePrincipalContext, Task>)FederatedBrowserSession.ValidatePrincipalAsync,
            options.Events.OnValidatePrincipal);
    }
}
