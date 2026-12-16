using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using API.Controllers;
using API.Security;
using API.Tests.Mock;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Model.Authentication.SecurityKeys;
using Model.Authentication.WebAuthn;
using Model.Exceptions;
using Model.Users;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using ServerServices.Auth;
using ServerServices.Interfaces;
using ServerServices.Security;
using Xunit;

namespace API.Tests.APITests;

/// <summary>
/// S60 T436/T437 over HTTP: the administrator routes (return to password, enrolment code, revoke) are administrator-only,
/// and an enrolment-only administrator is not one; the self-service key routes (ticket, rename, remove) map the service's
/// refusals onto 403/404/422. The rules behind each answer are tested on the real services in ServerServices.Tests.
/// </summary>
[TestSubject(typeof(WebAuthnController))]
public class SecurityKeyAdminRoutesTest : BaseControllerTest
{
    private const int CallerId = 1;
    private const string Origin = "https://netrisk.example";

    private readonly ISecurityKeyAccountService _accounts = MockedSecurityKeyAccountService.Create();
    private readonly IEnrolmentTicketService _tickets = MockedEnrolmentTicketService.Create();

    private static IUsersService Users()
    {
        var users = Substitute.For<IUsersService>();
        var caller = new User
        {
            Value = CallerId, Login = "testUser", Name = "Test User", Email = "t@x.test", Type = "local", Admin = true,
            Enabled = true, Password = "secret"u8.ToArray()
        };
        users.GetUser("testUser").Returns(caller);
        users.GetUserAsync("testUser").Returns(caller);
        return users;
    }

    private static IConfiguration Configuration() => new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?> { ["authentication:webauthn:origins"] = Origin }).Build();

    private UsersController UsersRoutes() => ResolveController<UsersController>(s =>
    {
        s.AddSingleton(Users());
        s.AddSingleton(_accounts);
        s.AddSingleton(Substitute.For<IEmailService>());
        s.AddSingleton(Substitute.For<ILinksService>());
        s.AddSingleton(Substitute.For<SharedServices.Interfaces.ILanguageManager>());
        s.AddSingleton(Substitute.For<IPermissionsService>());
        s.AddSingleton(Substitute.For<ITeamsService>());
        s.AddSingleton(Substitute.For<IRolesService>());
        s.AddSingleton(Configuration());
    });

    private WebAuthnController KeyRoutes(params Claim[] extra) => ResolveController<WebAuthnController>(s =>
    {
        s.AddSingleton(Users());
        s.AddSingleton(_accounts);
        s.AddSingleton(_tickets);
        s.AddSingleton(Configuration());
        if (extra.Length == 0) return;

        var claims = new List<Claim> { new(ClaimTypes.Name, "testUser") };
        claims.AddRange(extra);
        var accessor = Substitute.For<IHttpContextAccessor>();
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer")) };
        http.Connection.RemoteIpAddress = IPAddress.Parse("127.0.0.2");
        accessor.HttpContext.Returns(http);
        s.AddSingleton(accessor);
    });

    private static string Body(object? value) => JsonSerializer.Serialize(value);

    // --- return to password ------------------------------------------------------------------------------------------

    [Fact]
    public async Task AnAdministratorReturnsAKeyAccountToAPasswordAndIsNamedAsTheActor()
    {
        var result = await UsersRoutes().ReturnToPassword(MockedSecurityKeyAccountService.KnownUserId);

        var state = Assert.IsType<SecurityKeySignInState>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(DAL.Enums.SignInMethod.Password, state.SignInMethod);
        await _accounts.Received(1).ReturnToPasswordAsync(MockedSecurityKeyAccountService.KnownUserId,
            Arg.Is<SecurityKeyActor>(a => a.UserId == CallerId), "127.0.0.2", Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(MockedSecurityKeyAccountService.FederatedUserId, ISecurityKeyAccountService.FederatedAccountRule)]
    [InlineData(MockedSecurityKeyAccountService.AdministratorUserId, ISecurityKeyAccountService.AdministratorPolicyRule)]
    public async Task AReturnTheRulesRefuseIsUnprocessable(int userId, string rule)
    {
        var refused = Assert.IsType<UnprocessableEntityObjectResult>((await UsersRoutes().ReturnToPassword(userId)).Result);

        Assert.Contains(rule, Body(refused.Value));
    }

    [Fact]
    public async Task ReturningAnUnknownAccountIsNotFound() =>
        Assert.IsType<NotFoundObjectResult>((await UsersRoutes().ReturnToPassword(99)).Result);

    // --- the enrolment code ------------------------------------------------------------------------------------------

    [Fact]
    public async Task AnIssuedCodeIsReturnedOnce()
    {
        var result = await UsersRoutes().IssueSecurityKeyEnrolmentCode(MockedSecurityKeyAccountService.KnownUserId);

        var issued = Assert.IsType<SecurityKeyEnrolmentCodeIssued>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(MockedSecurityKeyAccountService.IssuedCode, issued.Code);
        Assert.Equal(60, issued.ValidForMinutes);
        await _accounts.Received(1).IssueEnrolmentCodeAsync(MockedSecurityKeyAccountService.KnownUserId,
            Arg.Is<SecurityKeyActor>(a => a.UserId == CallerId), "127.0.0.2", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ACodeForAFederatedOrUnknownAccountIsRefused()
    {
        var federated = await UsersRoutes().IssueSecurityKeyEnrolmentCode(MockedSecurityKeyAccountService.FederatedUserId);
        var unknown = await UsersRoutes().IssueSecurityKeyEnrolmentCode(99);

        Assert.Contains(ISecurityKeyAccountService.FederatedAccountRule,
            Body(Assert.IsType<UnprocessableEntityObjectResult>(federated.Result).Value));
        Assert.IsType<NotFoundObjectResult>(unknown.Result);
    }

    // --- enrolment tickets -------------------------------------------------------------------------------------------

    [Fact]
    public async Task ATicketOpensTheRegistrationPageWithTheTicketInTheFragment()
    {
        var result = await KeyRoutes().CreateEnrolmentTicket(new EnrolmentTicketRequest { CurrentPassword = "pw" });

        var ticket = Assert.IsType<EnrolmentTicketResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(Origin + "/Authentication/key/page#mode=register&ticket=" + MockedEnrolmentTicketService.Ticket,
            ticket.Url);
        Assert.Equal(300, ticket.ExpiresInSeconds);
        await _tickets.Received(1).IssueAsync(
            Arg.Is<TicketRequester>(r => r.UserId == CallerId && !r.IsAdministrator && !r.IsEnrolmentOnly),
            Arg.Any<EnrolmentTicketRequest>(), "127.0.0.2", Arg.Any<CancellationToken>());
    }

    /// <summary>T446: a native ticket is the desktop's to run: it comes back bare, with no page address to open.</summary>
    [Fact]
    public async Task ANativeTicketIsReturnedBareWithNoPageAddress()
    {
        var result = await KeyRoutes().CreateEnrolmentTicket(new EnrolmentTicketRequest
        {
            CurrentPassword = "pw", Native = true
        });

        var ticket = Assert.IsType<EnrolmentTicketResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(MockedEnrolmentTicketService.Ticket, ticket.Ticket);
        Assert.Equal(string.Empty, ticket.Url);
        await _tickets.Received(1).IssueAsync(Arg.Any<TicketRequester>(), Arg.Is<EnrolmentTicketRequest>(r => r.Native),
            Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    /// <summary>T446: the advance route tells the service who presents the ticket: the caller and their bearer session.</summary>
    [Fact]
    public async Task TheAdvanceRouteNamesTheCallerAndTheirSession()
    {
        _tickets.AdvanceNativeAsync(default, default, default, default!, default, default).ReturnsForAnyArgs(
            Task.FromResult(new EnrolmentTicketStep(EnrolmentTicketStage.Register, "pat name", "pat", "pat",
                OptionsJson: "{}")));
        var jwt = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().WriteToken(
            new System.IdentityModel.Tokens.Jwt.JwtSecurityToken(claims: [new Claim("jti", "jti-1")]));

        var controller = ResolveController<WebAuthnController>(s =>
        {
            s.AddSingleton(Users());
            s.AddSingleton(_accounts);
            s.AddSingleton(_tickets);
            s.AddSingleton(Configuration());
            var http = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "testUser")], "Bearer"))
            };
            http.Request.Headers.Authorization = "Bearer " + jwt;
            http.Connection.RemoteIpAddress = IPAddress.Parse("127.0.0.2");
            var accessor = Substitute.For<IHttpContextAccessor>();
            accessor.HttpContext.Returns(http);
            s.AddSingleton(accessor);
        });

        var result = await controller.AdvanceEnrolmentTicket(new EnrolmentTicketAdvanceRequest
        {
            Ticket = "t", Response = "r", Name = "n"
        });

        var step = Assert.IsType<SecurityKeyTicketStep>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal("register", step.Stage);
        Assert.Equal("{}", step.OptionsJson);
        await _tickets.Received(1).AdvanceNativeAsync("t", "r", "n",
            Arg.Is<TicketPresenter>(p => p.UserId == CallerId && p.SessionJti == "jti-1"), "127.0.0.2",
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TheAdministratorAndEnrolmentOnlyMarksReachTheProofTable()
    {
        await KeyRoutes(new Claim(ClaimTypes.Role, "Admin"), SecurityKeyEnrolmentOnly.Mark())
            .CreateEnrolmentTicket(new EnrolmentTicketRequest { UserId = 5 });

        await _tickets.Received(1).IssueAsync(Arg.Is<TicketRequester>(r => r.IsAdministrator && r.IsEnrolmentOnly),
            Arg.Is<EnrolmentTicketRequest>(t => t.UserId == 5), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AWrongProofIsA403WithTheUniformMessage()
    {
        _tickets.IssueAsync(default!, default!, default, default).ReturnsForAnyArgs(
            Task.FromException<(string, int)>(new SecurityKeyProofRefusedException()));

        var refused = Assert.IsType<ObjectResult>((await KeyRoutes().CreateEnrolmentTicket(new EnrolmentTicketRequest())).Result);

        Assert.Equal(StatusCodes.Status403Forbidden, refused.StatusCode);
        Assert.Contains(SecurityKeyProofRefusedException.Rule, Body(refused.Value));
        Assert.Contains(SecurityKeyProofRefusedException.UniformMessage, Body(refused.Value));
    }

    [Fact]
    public async Task ANonAdministratorActingForAnotherAccountIsA403()
    {
        _tickets.IssueAsync(default!, default!, default, default).ReturnsForAnyArgs(
            Task.FromException<(string, int)>(new PermissionInvalidException("admin", CallerId, "enrol another account")));

        var refused = Assert.IsType<ObjectResult>((await KeyRoutes()
            .CreateEnrolmentTicket(new EnrolmentTicketRequest { UserId = 5 })).Result);

        Assert.Equal(StatusCodes.Status403Forbidden, refused.StatusCode);
    }

    [Fact]
    public async Task AFederatedAccountsTicketIsUnprocessable()
    {
        _tickets.IssueAsync(default!, default!, default, default).ReturnsForAnyArgs(
            Task.FromException<(string, int)>(new RuleBrokenException("federated",
                ISecurityKeyAccountService.FederatedAccountRule)));

        var refused = await KeyRoutes().CreateEnrolmentTicket(new EnrolmentTicketRequest());

        Assert.Contains(ISecurityKeyAccountService.FederatedAccountRule,
            Body(Assert.IsType<UnprocessableEntityObjectResult>(refused.Result).Value));
    }

    // --- own keys ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OwnKeysAreRenamedAndRemoved()
    {
        var renamed = await KeyRoutes().RenameMine(MockedSecurityKeyAccountService.KnownCredentialId,
            new SecurityKeyRenameRequest { Name = "Desk key" });
        var removed = await KeyRoutes().RemoveMine(MockedSecurityKeyAccountService.KnownCredentialId);

        Assert.Equal("Desk key", Assert.IsType<WebAuthnCredentialView>(Assert.IsType<OkObjectResult>(renamed.Result).Value).Name);
        Assert.Equal(true, Assert.IsType<OkObjectResult>(removed.Result).Value);
        await _accounts.Received(1).RenameOwnKeyAsync(CallerId, MockedSecurityKeyAccountService.KnownCredentialId,
            "Desk key", Arg.Any<SecurityKeyActor>(), "127.0.0.2", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AnotherAccountsKeyIsNotFoundAndTheLastKeyIsUnprocessable()
    {
        Assert.IsType<NotFoundObjectResult>((await KeyRoutes().RenameMine(404, new SecurityKeyRenameRequest { Name = "x" })).Result);
        Assert.IsType<NotFoundObjectResult>((await KeyRoutes().RemoveMine(404)).Result);

        var last = await KeyRoutes().RemoveMine(MockedSecurityKeyAccountService.LastCredentialId);
        Assert.Contains(ISecurityKeyAccountService.LastKeyRule,
            Body(Assert.IsType<UnprocessableEntityObjectResult>(last.Result).Value));
    }

    // --- who may call the administrator routes -----------------------------------------------------------------------

    public static TheoryData<Type, string> AdministratorRoutes => new()
    {
        { typeof(UsersController), nameof(UsersController.ReturnToPassword) },
        { typeof(UsersController), nameof(UsersController.IssueSecurityKeyEnrolmentCode) },
        { typeof(WebAuthnController), nameof(WebAuthnController.Revoke) }
    };

    private static async Task<AuthorizationResult> AuthorizeAsync(Type controller, string actionName,
        params Claim[] extra)
    {
        var action = controller.GetMethod(actionName)!;
        var data = controller.GetCustomAttributes<AuthorizeAttribute>(inherit: true)
            .Concat(action.GetCustomAttributes<AuthorizeAttribute>(inherit: true)).Cast<IAuthorizeData>().ToList();

        var providerType = typeof(ApiBaseController).Assembly.GetType("API.Security.PermissionPolicyProvider")!;
        var provider = (IAuthorizationPolicyProvider)Activator.CreateInstance(providerType,
            new ConfigurationBuilder().Build(), Substitute.For<IFaceIDService>(), Substitute.For<IPluginsService>())!;
        var policy = (await AuthorizationPolicy.CombineAsync(provider, data))!;

        var dal = new InMemoryDalService(Guid.NewGuid().ToString());
        await using (var db = dal.GetContext())
        {
            db.Users.Add(new User
            {
                Value = 5, Login = "someone", Name = "someone", Email = "s@x.test", Type = "local", Enabled = true,
                Password = "secret"u8.ToArray()
            });
            await db.SaveChangesAsync();
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization();
        services.AddSingleton<IAuthorizationHandler>(new ValidUserRequirementHandler(dal));
        services.AddSingleton<IAuthorizationHandler>(
            new PermissionAuthorizationHandler(NullLogger<PermissionAuthorizationHandler>.Instance));
        var authorization = services.BuildServiceProvider().GetRequiredService<IAuthorizationService>();

        var http = new DefaultHttpContext();
        http.Request.Method = "POST";
        http.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(
            controller.GetCustomAttributes(inherit: true).Concat(action.GetCustomAttributes(inherit: true))),
            $"{controller.Name}.{actionName}"));

        var claims = new List<Claim> { new(ClaimTypes.Name, "someone"), new(ClaimTypes.Sid, "5") };
        claims.AddRange(extra);
        return await authorization.AuthorizeAsync(new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer")), http, policy);
    }

    [Theory]
    [MemberData(nameof(AdministratorRoutes))]
    public void TheRouteNamesTheAdministratorPolicy(Type controller, string action) =>
        Assert.Contains(controller.GetMethod(action)!.GetCustomAttributes<AuthorizeAttribute>(),
            a => a.Policy == "RequireAdminOnly");

    [Theory]
    [MemberData(nameof(AdministratorRoutes))]
    public async Task OnlyAnAdministratorPasses(Type controller, string action)
    {
        Assert.True((await AuthorizeAsync(controller, action, new Claim(ClaimTypes.Role, "Admin"))).Succeeded);

        // Every ordinary permission, the configuration one included, is not the administrator role.
        Assert.False((await AuthorizeAsync(controller, action, new Claim("Permission", "configuration"),
            new Claim("Permission", "riskmanagement"), new Claim(ClaimTypes.Role, "user"))).Succeeded);

        // An administrator who must enrol a key first manages no one else's until they have.
        Assert.False((await AuthorizeAsync(controller, action, new Claim(ClaimTypes.Role, "Admin"),
            SecurityKeyEnrolmentOnly.Mark())).Succeeded);
    }
}
