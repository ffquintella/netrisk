using System;
using System.Collections.Generic;
using System.Linq;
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
using Model.Users;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.Security;
using Xunit;

namespace API.Tests.APITests;

/// <summary>
/// S60 T438: <c>PUT /Users/{id}/security-key/enrolment-required</c>. Administrators only; a federated account and the
/// caller's own account are refused with 422; the change reaches the account service with the actor and the client
/// address, which is what writes the <c>security_key_events</c> row (that row is tested on the real service).
/// </summary>
[TestSubject(typeof(UsersController))]
public class SecurityKeyEnrolmentRouteTest : BaseControllerTest
{
    private const int CallerId = 1;

    private readonly ISecurityKeyAccountService _accounts = MockedSecurityKeyAccountService.Create();

    private UsersController Controller()
    {
        var users = Substitute.For<IUsersService>();
        var caller = new User
        {
            Value = CallerId, Login = "testUser", Name = "Test User", Email = "t@x.test", Type = "local", Admin = true,
            Enabled = true, Password = "secret"u8.ToArray()
        };
        users.GetUser("testUser").Returns(caller);
        users.GetUserAsync("testUser").Returns(caller);

        return ResolveController<UsersController>(s =>
        {
            s.AddSingleton(users);
            s.AddSingleton(_accounts);
            s.AddSingleton(Substitute.For<IEmailService>());
            s.AddSingleton(Substitute.For<ILinksService>());
            s.AddSingleton(Substitute.For<SharedServices.Interfaces.ILanguageManager>());
            s.AddSingleton(Substitute.For<IPermissionsService>());
            s.AddSingleton(Substitute.For<ITeamsService>());
            s.AddSingleton(Substitute.For<IRolesService>());
            s.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnAdministratorSetsAndClearsTheRequirementAndTheActorIsRecorded(bool required)
    {
        var result = await Controller().SetSecurityKeyEnrolmentRequired(MockedSecurityKeyAccountService.KnownUserId,
            new SecurityKeyEnrolmentRequiredRequest { Required = required });

        var state = Assert.IsType<SecurityKeySignInState>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(required, state.EnrolmentRequired);
        await _accounts.Received(1).SetEnrolmentRequiredAsync(MockedSecurityKeyAccountService.KnownUserId, required,
            Arg.Is<SecurityKeyActor>(a => a.UserId == CallerId && a.Name == "testUser"), "127.0.0.2",
            Arg.Any<CancellationToken>());
    }

    /// <summary>T495: a federated account's key is its SAML second factor, so the requirement applies to it too.</summary>
    [Fact]
    public async Task AFederatedAccountMayBeRequiredToEnrol()
    {
        var result = await Controller().SetSecurityKeyEnrolmentRequired(MockedSecurityKeyAccountService.FederatedUserId,
            new SecurityKeyEnrolmentRequiredRequest { Required = true });

        var state = Assert.IsType<SecurityKeySignInState>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.True(state.EnrolmentRequired);
    }

    [Fact]
    public async Task RequiringItOnTheCallersOwnAccountIsUnprocessable()
    {
        var result = await Controller().SetSecurityKeyEnrolmentRequired(CallerId,
            new SecurityKeyEnrolmentRequiredRequest { Required = true });

        var refused = Assert.IsType<UnprocessableEntityObjectResult>(result.Result);
        Assert.Contains(ISecurityKeyAccountService.OwnAccountRule, JsonSerializer.Serialize(refused.Value));
    }

    [Fact]
    public async Task AnUnknownUserIsNotFound()
    {
        var result = await Controller().SetSecurityKeyEnrolmentRequired(99,
            new SecurityKeyEnrolmentRequiredRequest { Required = true });

        Assert.IsType<NotFoundObjectResult>(result.Result);
    }

    [Fact]
    public async Task AnEmptyBodyIsABadRequest()
    {
        var result = await Controller().SetSecurityKeyEnrolmentRequired(MockedSecurityKeyAccountService.KnownUserId, null);

        Assert.IsType<BadRequestObjectResult>(result.Result);
        await _accounts.DidNotReceiveWithAnyArgs().SetEnrolmentRequiredAsync(default, default, default, default, default);
    }

    // --- who may call it -------------------------------------------------------------------------------------------

    private static async Task<AuthorizationResult> AuthorizeAsync(params Claim[] extra)
    {
        var action = typeof(UsersController).GetMethod(nameof(UsersController.SetSecurityKeyEnrolmentRequired))!;
        var data = typeof(UsersController).GetCustomAttributes<AuthorizeAttribute>(inherit: true)
            .Concat(action.GetCustomAttributes<AuthorizeAttribute>(inherit: true)).Cast<IAuthorizeData>().ToList();

        var faceId = Substitute.For<IFaceIDService>();
        var providerType = typeof(ApiBaseController).Assembly.GetType("API.Security.PermissionPolicyProvider")!;
        var provider = (IAuthorizationPolicyProvider)Activator.CreateInstance(providerType,
            new ConfigurationBuilder().Build(), faceId, Substitute.For<IPluginsService>())!;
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
        http.Request.Method = "PUT";
        http.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(
            typeof(UsersController).GetCustomAttributes(inherit: true).Concat(action.GetCustomAttributes(inherit: true))),
            "UsersController.SetSecurityKeyEnrolmentRequired"));

        var claims = new List<Claim> { new(ClaimTypes.Name, "someone"), new(ClaimTypes.Sid, "5") };
        claims.AddRange(extra);
        return await authorization.AuthorizeAsync(new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer")), http, policy);
    }

    [Fact]
    public async Task OnlyAnAdministratorPassesTheRoutesPolicy()
    {
        Assert.True((await AuthorizeAsync(new Claim(ClaimTypes.Role, "Admin"))).Succeeded);

        // A user holding every ordinary permission, but no administrator role.
        Assert.False((await AuthorizeAsync(new Claim("Permission", "configuration"),
            new Claim("Permission", "riskmanagement"), new Claim(ClaimTypes.Role, "user"))).Succeeded);

        // An administrator who must enrol a key first cannot manage anyone else's until they have.
        Assert.False((await AuthorizeAsync(new Claim(ClaimTypes.Role, "Admin"), SecurityKeyEnrolmentOnly.Mark())).Succeeded);
    }
}
