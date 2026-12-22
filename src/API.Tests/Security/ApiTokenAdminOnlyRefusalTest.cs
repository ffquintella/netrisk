using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Encodings.Web;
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
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Model.Findings;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.Security;
using ServerServices.Services;
using Xunit;

namespace API.Tests.Security;

/// <summary>
/// T582 (S77 G2) through the real pipeline: routing, the real <see cref="ApiTokenAuthenticationHandler"/> behind the
/// <c>headerSelector</c> forward, the real policy provider and the authorization middleware. A token of a member of the
/// seeded <c>Administrator</c> role is refused (403) by <c>RequireAdminOnly</c> actions, yet still authenticates.
/// </summary>
[TestSubject(typeof(ApiTokenAuthenticationHandler))]
public class ApiTokenAdminOnlyRefusalTest
{
    private const string PresentedToken = ApiToken.SecretPrefix + "k1_secret";
    private const int OwnerId = 10;
    private const int VictimId = 20;
    private const string OwnerLogin = "roleadmin";

    /// <summary>The selector the API registers (<c>AuthenticationBootstrapper</c>): an <c>nrk_</c> bearer goes to the token scheme.</summary>
    private static string SelectScheme(HttpContext context) =>
        context.Request.Headers.Authorization.ToString()
            .StartsWith("Bearer " + ApiToken.SecretPrefix, StringComparison.Ordinal)
            ? ApiTokenAuthenticationHandler.SchemeName
            : "BasicAuthentication";

    /// <summary>Stands in for the Basic and JWT handlers: neither ever signs an <c>nrk_</c> bearer in.</summary>
    private sealed class NotMineScheme(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
            Task.FromResult(AuthenticateResult.NoResult());
    }

    private static InMemoryDalService SeededDal()
    {
        var dal = new InMemoryDalService(Guid.NewGuid().ToString());
        using var db = dal.GetContext();

        var riskManagement = new Permission
            { Id = 1, Key = "riskmanagement", Name = "Risks", Description = "Risks", Order = 1 };
        var role = new Role { Value = 1, Name = "Administrator", Admin = true };
        role.Permissions.Add(riskManagement);
        db.Roles.Add(role);

        db.Users.Add(new User
        {
            Value = OwnerId, Enabled = true, Lockout = 0, Login = OwnerLogin, Name = "A Role Administrator",
            Email = "roleadmin@example.invalid", Type = "local", Password = "secret"u8.ToArray(), RoleId = 1
        });
        db.Users.Add(new User
        {
            Value = VictimId, Enabled = true, Lockout = 0, Login = "someone", Name = "Someone",
            Email = "someone@example.invalid", Type = "local", Password = "secret"u8.ToArray()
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

    private static (RequestDelegate Pipeline, IServiceProvider Services) Pipeline()
    {
        var dal = SeededDal();

        // Any non-sync scope: the admin-only actions declare none, so only the role rule can refuse the token.
        var tokens = Substitute.For<IApiTokensService>();
        tokens.AuthenticateAsync(PresentedToken).Returns(new ApiToken
        {
            Id = 5, KeyId = "k1", Name = "ci", SecretHash = "h", UserId = OwnerId,
            Scopes = ApiTokenScopes.VulnerabilitiesRead
        });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(new DiagnosticListener(nameof(ApiTokenAdminOnlyRefusalTest)));
        services.AddSingleton<DiagnosticSource>(sp => sp.GetRequiredService<DiagnosticListener>());
        services.AddRouting();
        services.AddControllers().AddApplicationPart(typeof(ApiBaseController).Assembly);

        services.AddSingleton(tokens);
        services.AddSingleton<IUsersService>(new UsersService(dal, NullLoggerFactory.Instance,
            Substitute.For<IRolesService>(), Substitute.For<IPermissionsService>()));
        services.AddSingleton<IPrincipalResolver>(new PrincipalResolver(dal, new PrincipalCache(TimeSpan.Zero)));
        services.AddSingleton<ServerServices.Services.IDalService>(dal);
        var policy = Substitute.For<ServerServices.Findings.IApiTokenPolicySettings>();
        policy.GetAsync(Arg.Any<System.Threading.CancellationToken>()).Returns(Model.Findings.ApiTokenPolicy.Default);
        services.AddSingleton(policy);
        services.AddSingleton<Serilog.ILogger>(Serilog.Core.Logger.None);

        services.AddAuthentication("headerSelector")
            .AddPolicyScheme("headerSelector", "selects the credential's handler", o => o.ForwardDefaultSelector = SelectScheme)
            .AddScheme<AuthenticationSchemeOptions, NotMineScheme>("BasicAuthentication", _ => { })
            .AddScheme<AuthenticationSchemeOptions, NotMineScheme>("Bearer", _ => { })
            .AddScheme<AuthenticationSchemeOptions, ApiTokenAuthenticationHandler>(
                ApiTokenAuthenticationHandler.SchemeName, _ => { });
        services.AddAuthorization();
        services.AddSingleton(Provider());
        services.AddSingleton<IAuthorizationHandler>(new ValidUserRequirementHandler(dal));
        services.AddSingleton<IAuthorizationHandler>(
            new PermissionAuthorizationHandler(NullLogger<PermissionAuthorizationHandler>.Instance));

        var provider = services.BuildServiceProvider();
        var app = new ApplicationBuilder(provider);
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseEndpoints(endpoints => endpoints.MapControllers());

        return (app.Build(), provider);
    }

    /// <summary>
    /// Sends one request with the token. A request the middleware lets through reaches MVC, which cannot build the
    /// controller here: that exception means "authorized", reported as status 0.
    /// </summary>
    private static async Task<int> Send(string method, string url)
    {
        var (pipeline, services) = Pipeline();

        using var scope = services.CreateScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Method = method;
        http.Request.Path = url;
        http.Request.Headers.Authorization = "Bearer " + PresentedToken;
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

    /// <summary>[R] The escalation G2 names: changing another user's permissions with a token.</summary>
    [Fact]
    public async Task TestATokenOfAnAdministratorRoleMemberIsRefusedOnPutUserPermissions()
    {
        Assert.Equal(StatusCodes.Status403Forbidden, await Send("PUT", $"/Users/{VictimId}/permissions"));
    }

    /// <summary>[R] The other admin-only actions G2 lists: deleting a user, reading permissions.</summary>
    [Theory]
    [InlineData("DELETE", "/Users/20")]
    [InlineData("GET", "/Users/permissions")]
    [InlineData("GET", "/Users/20/permissions")]
    public async Task TestATokenOfAnAdministratorRoleMemberIsRefusedOnAdminOnlyActions(string method, string url)
    {
        Assert.Equal(StatusCodes.Status403Forbidden, await Send(method, url));
    }

    /// <summary>
    /// The control: the same token authenticates and passes a <c>RequireValidUser</c> action, so the refusals above are
    /// the admin-only rule refusing an authenticated token, not a failed sign-in (which would be 401).
    /// </summary>
    [Fact]
    public async Task TestTheSameTokenStillReachesAValidUserAction()
    {
        Assert.Equal(0, await Send("GET", $"/Users/Name/{VictimId}"));
    }

    /// <summary>The refused action names the policy under test, so a renamed policy cannot make this pass vacuously.</summary>
    [Fact]
    public void TestTheRefusedActionDeclaresRequireAdminOnly()
    {
        var action = typeof(UsersController).GetMethod(nameof(UsersController.SaveUserPermissions))!;
        Assert.Contains(action.GetCustomAttributes<AuthorizeAttribute>(), a => a.Policy == "RequireAdminOnly");
    }
}
