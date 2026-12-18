using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using API.Controllers;
using API.Tests.Mock;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Model.Exceptions;
using Model.Findings;
using NSubstitute;
using ServerServices.Findings;
using ServerServices.Interfaces;
using ServerServices.Services;
using Xunit;

namespace API.Tests.APITests;

/// <summary>
/// T583's on-behalf part (S77 G3): <c>POST /ApiTokens</c> with <c>ActsAsUserId</c>, over the real token service and an
/// in-memory store. The controller only maps the rule's outcome; the rule itself is covered in ServerServices.Tests.
/// </summary>
[TestSubject(typeof(ApiTokensController))]
public class ApiTokensControllerTest : BaseControllerTest
{
    private const int IssuerId = 1;
    private const int AdministratorId = 2;
    private const int RoleAdministratorId = 3;
    private const int AnalystId = 4;
    private const int DeleterId = 5;
    private const int DisabledId = 6;
    private const int OutsiderId = 7;
    private const int UnknownId = 999;

    private readonly InMemoryDalService _dal = new($"{nameof(ApiTokensControllerTest)}-{Guid.NewGuid()}");

    public ApiTokensControllerTest()
    {
        using var db = _dal.GetContext();

        var configuration = Permission(1, "configuration");
        var riskManagement = Permission(2, "riskmanagement");
        var deleteRisk = Permission(3, "delete_risk");
        db.Permissions.AddRange(configuration, riskManagement, deleteRisk);

        var administrators = new Role { Value = 1, Name = "Administrator", Admin = true };
        db.Roles.Add(administrators);

        db.Users.AddRange(
            NewUser(IssuerId, "issuer", configuration, riskManagement),
            NewUser(AdministratorId, "admin", configuration).With(u => u.Admin = true),
            NewUser(RoleAdministratorId, "roleadmin").With(u => u.RoleId = 1),
            NewUser(AnalystId, "analyst", riskManagement),
            NewUser(DeleterId, "deleter", riskManagement, deleteRisk),
            NewUser(DisabledId, "departed", riskManagement).With(u => u.Enabled = false),
            NewUser(OutsiderId, "outsider", riskManagement));

        // The issuer sees entity 100 and its child 101; 200 is another root.
        db.Entities.AddRange(Entity(100, null), Entity(101, 100), Entity(200, null));
        db.UserEntityRoles.AddRange(
            Assignment(1, IssuerId, 100), Assignment(2, AnalystId, 101), Assignment(3, OutsiderId, 200));

        db.SaveChanges();
    }

    private static Permission Permission(int id, string key) =>
        new() { Id = id, Key = key, Name = key, Description = key, Order = id };

    private static User NewUser(int id, string login, params Permission[] permissions)
    {
        var user = new User
        {
            Value = id, Enabled = true, Lockout = 0, Login = login, Name = login, Email = $"{login}@example.invalid",
            Type = "local", Password = "secret"u8.ToArray()
        };
        foreach (var permission in permissions) user.Permissions.Add(permission);
        return user;
    }

    private static Entity Entity(int id, int? parent) => new()
    {
        Id = id, DefinitionName = "unit", DefinitionVersion = "1", Status = "active", Parent = parent,
        Created = DateTime.UtcNow, Updated = DateTime.UtcNow
    };

    private static UserEntityRole Assignment(int id, int userId, int entityId) =>
        new() { Id = id, UserId = userId, EntityId = entityId, RoleId = 1, CreatedAt = DateTime.UtcNow };

    /// <summary>The controller as <paramref name="callerLogin"/> calls it, over the real token service.</summary>
    private ApiTokensController ControllerAs(string callerLogin)
    {
        var accessor = new HttpContextAccessor
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, callerLogin)], "Bearer"))
            }
        };
        var users = new UsersService(_dal, NullLoggerFactory.Instance, Substitute.For<IRolesService>(),
            Substitute.For<IPermissionsService>());

        return ResolveController<ApiTokensController>(services =>
        {
            services.AddSingleton<IHttpContextAccessor>(accessor);
            services.AddSingleton<IUsersService>(users);
            services.AddSingleton<IApiTokensService>(new ApiTokensService(Serilog.Core.Logger.None, _dal));
        });
    }

    private static ApiTokenIssueRequest Request(int? actsAs) =>
        new() { Name = "pipeline", Scopes = ApiTokenScopes.VulnerabilitiesRead, ActsAsUserId = actsAs };

    private int TokenCount()
    {
        using var db = _dal.GetContext();
        return db.ApiTokens.Count();
    }

    private static void AssertRefused(ActionResult<IssuedApiToken> result, int status, string error)
    {
        var refused = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(status, refused.StatusCode);
        Assert.Contains(error, refused.Value!.ToString());
    }

    /// <summary>[R] G3: a non-administrator holder of <c>configuration</c> may not mint a token acting as an administrator.</summary>
    [Fact]
    public async Task TestOnBehalfOfAnAdministratorIsRefusedToANonAdministrator()
    {
        var result = await ControllerAs("issuer").Issue(Request(AdministratorId));

        AssertRefused(result, StatusCodes.Status403Forbidden, ApiTokenIssuanceRefusedException.OwnerMorePrivilegedError);
        Assert.Equal(0, TokenCount());
    }

    /// <summary>[R] A member of the seeded <c>Administrator</c> role is an administrator owner too (G2's other half).</summary>
    [Fact]
    public async Task TestOnBehalfOfAnAdministratorRoleMemberIsRefusedToANonAdministrator()
    {
        var result = await ControllerAs("issuer").Issue(Request(RoleAdministratorId));

        AssertRefused(result, StatusCodes.Status403Forbidden, ApiTokenIssuanceRefusedException.OwnerMorePrivilegedError);
        Assert.Equal(0, TokenCount());
    }

    /// <summary>[R] An unknown owner was a foreign-key failure answered 500 (in this store, a token for nobody); now 400.</summary>
    [Fact]
    public async Task TestOnBehalfOfAnUnknownUserIs400()
    {
        var result = await ControllerAs("issuer").Issue(Request(UnknownId));

        AssertRefused(result, StatusCodes.Status400BadRequest, ApiTokenIssuanceRefusedException.OwnerUnavailableError);
        Assert.Equal(0, TokenCount());
    }

    /// <summary>[R] A disabled owner gets the unknown owner's answer, word for word.</summary>
    [Fact]
    public async Task TestOnBehalfOfADisabledUserIs400LikeAnUnknownOne()
    {
        var disabled = await ControllerAs("issuer").Issue(Request(DisabledId));
        var unknown = await ControllerAs("issuer").Issue(Request(UnknownId));

        AssertRefused(disabled, StatusCodes.Status400BadRequest, ApiTokenIssuanceRefusedException.OwnerUnavailableError);
        Assert.Equal(((ObjectResult)unknown.Result!).Value!.ToString(), ((ObjectResult)disabled.Result!).Value!.ToString());
        Assert.Equal(0, TokenCount());
    }

    /// <summary>[R] An owner holding a permission the issuer lacks, or an entity outside the issuer's scope: 403.</summary>
    [Theory]
    [InlineData(DeleterId)]
    [InlineData(OutsiderId)]
    public async Task TestOnBehalfOfAMorePrivilegedUserIsRefused(int ownerId)
    {
        var result = await ControllerAs("issuer").Issue(Request(ownerId));

        AssertRefused(result, StatusCodes.Status403Forbidden, ApiTokenIssuanceRefusedException.OwnerMorePrivilegedError);
        Assert.Equal(0, TokenCount());
    }

    /// <summary>An owner within the issuer's permissions and scope is issued, and the token acts as that owner.</summary>
    [Fact]
    public async Task TestOnBehalfOfALesserUserIsIssued()
    {
        var result = await ControllerAs("issuer").Issue(Request(AnalystId));

        Assert.IsType<CreatedResult>(result.Result);
        await using var db = _dal.GetContext();
        var token = Assert.Single(db.ApiTokens);
        Assert.Equal(AnalystId, token.UserId);
        Assert.Equal(IssuerId, token.CreatedById);
    }

    /// <summary>An administrator may issue for any enabled user, an administrator included.</summary>
    [Theory]
    [InlineData(RoleAdministratorId)]
    [InlineData(DeleterId)]
    [InlineData(OutsiderId)]
    public async Task TestAnAdministratorMayIssueForAnyEnabledUser(int ownerId)
    {
        Assert.IsType<CreatedResult>((await ControllerAs("admin").Issue(Request(ownerId))).Result);
    }

    /// <summary>...but not for an unknown one, which is still 400, not 500.</summary>
    [Fact]
    public async Task TestAnAdministratorIssuingForAnUnknownUserIs400()
    {
        AssertRefused(await ControllerAs("admin").Issue(Request(UnknownId)), StatusCodes.Status400BadRequest,
            ApiTokenIssuanceRefusedException.OwnerUnavailableError);
    }

    /// <summary>Issuing for oneself is unchanged, whether the id is omitted or names the caller.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(IssuerId)]
    public async Task TestIssuingForOneselfIsUnchanged(int? actsAs)
    {
        var result = await ControllerAs("issuer").Issue(Request(actsAs));

        Assert.IsType<CreatedResult>(result.Result);
        await using var db = _dal.GetContext();
        Assert.Equal(IssuerId, Assert.Single(db.ApiTokens).UserId);
    }

    /// <summary>The request's own validation still answers 400 invalid_parameter for oneself.</summary>
    [Fact]
    public async Task TestAnInvalidRequestIsStillABadRequest()
    {
        var result = await ControllerAs("issuer").Issue(new ApiTokenIssueRequest { Name = "x", Scopes = "" });

        Assert.IsType<BadRequestObjectResult>(result.Result);
    }
}

internal static class UserTestExtensions
{
    public static User With(this User user, Action<User> change)
    {
        change(user);
        return user;
    }
}
