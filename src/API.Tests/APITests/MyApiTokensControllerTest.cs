using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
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
/// T590 (S77 D8): <c>/ApiTokens/mine</c> over the real token service and an in-memory store. A caller sees and acts on
/// the tokens acting as themselves only — another user's answers 404 like a missing one — issues only as themselves
/// (an owner or a rate limit in the body is 400 <c>unknown_field</c>), and gets the secret once. Every test was seen failing.
/// </summary>
[TestSubject(typeof(MyApiTokensController))]
public class MyApiTokensControllerTest : BaseControllerTest
{
    private const int MeId = 1;
    private const int OtherId = 2;
    private const int AdminId = 3;

    private readonly InMemoryDalService _dal = new($"{nameof(MyApiTokensControllerTest)}-{Guid.NewGuid()}");

    public MyApiTokensControllerTest()
    {
        using var db = _dal.GetContext();

        var hosts = Permission(1, "hosts");
        var vulnerabilities = Permission(2, "vulnerabilities");
        var own = Permission(3, ApiTokenPolicy.OwnTokensPermission);
        var configuration = Permission(4, "configuration");
        db.Permissions.AddRange(hosts, vulnerabilities, own, configuration);

        db.Users.AddRange(
            NewUser(MeId, "me", hosts, vulnerabilities, own),
            NewUser(OtherId, "other", hosts, vulnerabilities, own),
            NewUser(AdminId, "admin", configuration, vulnerabilities).With(u => u.Admin = true));
        db.Settings.Add(new Setting { Name = ApiTokenPolicy.MaxActivePerUserSetting, Value = "3" });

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

    private ApiTokensService Service() => new(Serilog.Core.Logger.None, _dal);

    private MyApiTokensController ControllerAs(string login)
    {
        var accessor = new HttpContextAccessor
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, login)], "Bearer"))
            }
        };
        var users = new UsersService(_dal, NullLoggerFactory.Instance, Substitute.For<IRolesService>(),
            Substitute.For<IPermissionsService>());

        return ResolveController<MyApiTokensController>(services =>
        {
            services.AddSingleton<IHttpContextAccessor>(accessor);
            services.AddSingleton<IUsersService>(users);
            services.AddSingleton<IApiTokensService>(Service());
        });
    }

    private static JsonElement Body(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private int TokenCount()
    {
        using var db = _dal.GetContext();
        return db.ApiTokens.Count();
    }

    private static T OkValue<T>(ActionResult<T> result) => Assert.IsType<T>(Assert.IsType<OkObjectResult>(result.Result).Value);

    /// <summary>[R] Issuing as oneself: 201, the secret once, the token acting as and issued by the caller.</summary>
    [Fact]
    public async Task TestIssuingAsOneselfAnswersTheSecretOnce()
    {
        var result = await ControllerAs("me").Issue(Body("""{"name":"inventory","scopes":"hosts:read","permissions":["hosts"]}"""));

        var issued = Assert.IsType<IssuedApiToken>(Assert.IsType<CreatedResult>(result.Result).Value);
        Assert.StartsWith(ApiToken.SecretPrefix, issued.Secret);
        Assert.True(issued.ExpiryDefaulted);

        await using var db = _dal.GetContext();
        var token = Assert.Single(db.ApiTokens);
        Assert.Equal((MeId, (int?)MeId), (token.UserId, token.CreatedById));
        Assert.NotEqual(issued.Secret, token.SecretHash);

        var listed = Assert.Single(OkValue(await ControllerAs("me").GetMine()));
        Assert.Equal(issued.KeyId, listed.KeyId);
        Assert.DoesNotContain(typeof(ApiTokenView).GetProperties(), p => p.Name.Contains("Secret", StringComparison.Ordinal));
    }

    /// <summary>[R] D8: an owner, a rate limit or any other unknown field is 400 <c>unknown_field</c>, and nothing is written.</summary>
    [Theory]
    [InlineData("actsAsUserId", "2")]
    [InlineData("rateLimitPerMinute", "1000")]
    [InlineData("ActsAsUserId", "2")]
    [InlineData("comment", "\"hello\"")]
    public async Task TestAFieldSelfServiceDoesNotTakeIsRefused(string field, string value)
    {
        var result = await ControllerAs("me").Issue(Body($$"""{"name":"inventory","scopes":"hosts:read","{{field}}":{{value}}}"""));

        var refused = Assert.IsType<BadRequestObjectResult>(result.Result);
        Assert.Contains("unknown_field", JsonSerializer.Serialize(refused.Value));
        Assert.Equal(0, TokenCount());
    }

    /// <summary>[R] A body that is not a JSON object is a 400, not a 500.</summary>
    [Fact]
    public async Task TestABodyThatIsNotAnObjectIsABadRequest()
    {
        Assert.IsType<BadRequestObjectResult>((await ControllerAs("me").Issue(Body("[1,2]"))).Result);
        Assert.Equal(0, TokenCount());
    }

    /// <summary>[R] The service's refusals keep their status: a key the caller does not hold 403, too many tokens 409.</summary>
    [Fact]
    public async Task TestRefusalsKeepTheirStatus()
    {
        var notDelegable = await ControllerAs("me").Issue(Body("""{"name":"a","scopes":"hosts:write"}"""));
        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(notDelegable.Result).StatusCode);

        foreach (var name in new[] { "a", "b", "c" })
            Assert.IsType<CreatedResult>((await ControllerAs("me").Issue(Body($$"""{"name":"{{name}}","scopes":"hosts:read"}"""))).Result);

        var tooMany = await ControllerAs("me").Issue(Body("""{"name":"d","scopes":"hosts:read"}"""));
        var conflict = Assert.IsType<ObjectResult>(tooMany.Result);
        Assert.Equal(StatusCodes.Status409Conflict, conflict.StatusCode);
        Assert.Contains(ApiTokenIssuanceRefusedException.TooManyTokensError, JsonSerializer.Serialize(conflict.Value));
    }

    /// <summary>[R] The list holds the caller's tokens, those issued on their behalf included, and nobody else's.</summary>
    [Fact]
    public async Task TestTheListHoldsTheCallersTokensOnly()
    {
        var mine = await Service().IssueOwnAsync(MeId, "mine", ApiTokenScopes.HostsRead);
        var onBehalf = await Service().IssueRequestedAsync(AdminId, MeId, "issued-for-me", ApiTokenScopes.HostsRead);
        await Service().IssueOwnAsync(OtherId, "theirs", ApiTokenScopes.HostsRead);

        var listed = OkValue(await ControllerAs("me").GetMine());

        Assert.Equal([mine.Id, onBehalf.Id], listed.Select(v => v.Id).Order());
        Assert.Equal("admin", listed.Single(v => v.Id == onBehalf.Id).CreatedByLogin);
        Assert.All(listed, v => Assert.Equal(ApiTokenState.Active, v.State));
    }

    /// <summary>[R] Another user's token is 404 to read, rotate and revoke — the same answer as a missing id — and stays as it was.</summary>
    [Fact]
    public async Task TestAnotherUsersTokenIsNotFound()
    {
        var theirs = await Service().IssueOwnAsync(OtherId, "theirs", ApiTokenScopes.HostsRead);
        var controller = ControllerAs("me");

        Assert.IsType<NotFoundResult>((await controller.GetOne(theirs.Id)).Result);
        Assert.IsType<NotFoundResult>((await controller.Rotate(theirs.Id)).Result);
        Assert.IsType<NotFoundResult>((await controller.Revoke(theirs.Id)).Result);
        Assert.IsType<NotFoundResult>((await controller.Revoke(9999)).Result);

        await using var db = _dal.GetContext();
        var row = Assert.Single(db.ApiTokens);
        Assert.Null(row.RevokedAt);
    }

    /// <summary>[R] Rotating one's own token answers the new secret once, the link and the old token's end of overlap.</summary>
    [Fact]
    public async Task TestRotatingOnesOwnTokenAnswersTheNewSecretAndTheOverlap()
    {
        var mine = await Service().IssueOwnAsync(MeId, "mine", ApiTokenScopes.HostsRead);

        var rotated = OkValue(await ControllerAs("me").Rotate(mine.Id));

        Assert.StartsWith(ApiToken.SecretPrefix, rotated.Secret);
        Assert.NotEqual(mine.Secret, rotated.Secret);
        Assert.Equal(mine.Id, rotated.ReplacesTokenId);
        Assert.InRange(rotated.ReplacedTokenExpiresAt!.Value, DateTime.UtcNow.AddHours(23), DateTime.UtcNow.AddHours(25));
    }

    /// <summary>[R] Revoking one's own token is immediate and recorded as by hand.</summary>
    [Fact]
    public async Task TestRevokingOnesOwnToken()
    {
        var mine = await Service().IssueOwnAsync(MeId, "mine", ApiTokenScopes.HostsRead);

        var view = OkValue(await ControllerAs("me").Revoke(mine.Id));

        Assert.NotNull(view.RevokedAt);
        Assert.Equal(DAL.Enums.ApiTokenRevocationReason.Manual, view.RevocationReason);
        Assert.False(view.IsUsable);
    }

    /// <summary>[R] The caller's delegable keys, and the catalogue without the system scope.</summary>
    [Fact]
    public async Task TestTheDelegableKeysAndTheCatalogue()
    {
        var delegable = OkValue(await ControllerAs("me").GetDelegable());
        Assert.Equal(MeId, delegable.UserId);
        Assert.Equal(["hosts", "vulnerabilities"], delegable.Permissions.Select(p => p.Key).Order(StringComparer.Ordinal));

        var catalogue = OkValue(ControllerAs("me").GetScopeCatalog());
        Assert.DoesNotContain(catalogue, s => s.Name == ApiTokenScopes.PluginsSync);
        Assert.True(catalogue.Single(s => s.Name == ApiTokenScopes.RisksRead).DeclaredByNoAction);
    }
}
