using System;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using API.Controllers.Systemic;
using API.Security;
using API.Tests.Mock;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Model.Findings;
using Model.Systemic;
using ServerServices.Systemic;
using Xunit;

namespace API.Tests.APITests;

/// <summary>
/// T589 (S77 D6 row 12): the calling token describes itself from its row and its live claims. The delegated token was
/// given <c>hosts</c> and <c>vulnerabilities</c>; its owner has since lost <c>vulnerabilities</c>, so that key is dormant.
/// </summary>
[TestSubject(typeof(SystemicWhoamiController))]
public class SystemicWhoamiControllerTest : BaseControllerTest
{
    private const int OwnerId = 3, TokenId = 41, BoundEntity = 100;
    private const string StoredHash = "stored-hash-never-returned";

    private static InMemoryDalService Seed(string name)
    {
        var dal = new InMemoryDalService(nameof(SystemicWhoamiControllerTest) + "." + name);
        using var ctx = dal.GetContext();
        var hosts = new Permission { Id = 1, Key = "hosts", Name = "hosts", Description = "hosts", Order = 1 };
        var vulnerabilities = new Permission { Id = 2, Key = "vulnerabilities", Name = "v", Description = "v", Order = 2 };
        ctx.Permissions.AddRange(hosts, vulnerabilities);
        ctx.Users.Add(new User
        {
            Value = OwnerId, Enabled = true, Lockout = 0, Login = "integration-owner", Name = "Owner",
            Email = "owner@example.invalid", Type = "local", Password = "x"u8.ToArray()
        });
        ctx.Entities.Add(new Entity { Id = BoundEntity, DefinitionName = "application", DefinitionVersion = "2.10", Status = "active" });
        ctx.ApiTokens.Add(new ApiToken
        {
            Id = TokenId, Name = "inventory sync", KeyId = "0123456789abcdef", SecretHash = StoredHash,
            Scopes = $"{ApiTokenScopes.HostsRead},{ApiTokenScopes.EntitiesRead}", UserId = OwnerId,
            CreatedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
            ExpiresAt = new DateTime(2027, 3, 1, 0, 0, 0, DateTimeKind.Utc), InheritsUserPermissions = false,
            EntityId = BoundEntity, IsEntityBound = true, RateLimitPerMinute = 60,
            Permissions =
            {
                new ApiTokenPermission { Id = 1, Permission = hosts, CreatedAt = DateTime.UtcNow },
                new ApiTokenPermission { Id = 2, Permission = vulnerabilities, CreatedAt = DateTime.UtcNow }
            }
        });
        ctx.SaveChanges();
        return dal;
    }

    private static SystemicWhoamiController Controller(InMemoryDalService dal, ClaimsPrincipal user)
    {
        var controller = ResolveController<SystemicWhoamiController>(s =>
            s.AddSingleton<ISystemicWhoamiService>(new SystemicWhoamiService(dal)));
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = user } };
        return controller;
    }

    private static ClaimsPrincipal Token(int tokenId) =>
        new(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, "integration-owner"), new Claim(ClaimTypes.Sid, OwnerId.ToString()),
            new Claim(ApiTokenAuthenticationHandler.TokenIdClaimType, tokenId.ToString()),
            new Claim(ApiTokenAuthenticationHandler.KindClaimType, ApiTokenAuthenticationHandler.DelegatedKind),
            new Claim(ApiTokenAuthenticationHandler.RateLimitClaimType, "60"),
            new Claim(ApiTokenAuthenticationHandler.ScopeClaimType, ApiTokenScopes.HostsRead),
            new Claim("Permission", "hosts"), new Claim("entity_id", BoundEntity.ToString())
        ], ApiTokenAuthenticationHandler.SchemeName));

    [Fact]
    public async Task TestATokenSeesItsOwnGrantAndNeverItsHash()
    {
        var result = Assert.IsType<OkObjectResult>(await Controller(Seed(nameof(TestATokenSeesItsOwnGrantAndNeverItsHash)), Token(TokenId)).Get());
        var me = Assert.IsType<SystemicWhoami>(result.Value);

        Assert.Equal((TokenId, "0123456789abcdef", "inventory sync", "integration-owner"), (me.TokenId, me.KeyId, me.Name, me.OwnerLogin));
        Assert.Equal([ApiTokenScopes.EntitiesRead, ApiTokenScopes.HostsRead], me.Scopes.Order());
        Assert.Equal(["hosts"], me.EffectivePermissions);
        Assert.Equal(["vulnerabilities"], me.DormantPermissions);
        Assert.Equal((BoundEntity, false, ApiTokenAuthenticationHandler.DelegatedKind, 60),
            (me.BoundEntityId, me.Global, me.Kind, me.RateLimitPerMinute));
        Assert.Equal(new DateTime(2027, 3, 1, 0, 0, 0, DateTimeKind.Utc), me.ExpiresAt);
        Assert.DoesNotContain(StoredHash, JsonSerializer.Serialize(me));
    }

    /// <summary>
    /// [R] T594: an administrator owner holds no <c>global_scope</c> key, yet grants global scope, so a token delegated it
    /// is unrestricted and carries it as <c>scope=global</c>, not as a permission claim. Seen against a running API: Whoami
    /// listed it dormant while <c>global</c> was true, contradicting the administration view of the same token.
    /// </summary>
    [Fact]
    public async Task TestGlobalScopeInEffectIsListedEffectiveNotDormant()
    {
        var dal = Seed(nameof(TestGlobalScopeInEffectIsListedEffectiveNotDormant));
        using (var ctx = dal.GetContext())
        {
            var global = new Permission
                { Id = 3, Key = GlobalScopePermissionKey, Name = "g", Description = "g", Order = 3 };
            ctx.Permissions.Add(global);
            ctx.ApiTokens.Add(new ApiToken
            {
                Id = TokenId + 1, Name = "global inventory", KeyId = "fedcba9876543210", SecretHash = StoredHash,
                Scopes = ApiTokenScopes.HostsRead, UserId = OwnerId, CreatedAt = DateTime.UtcNow,
                ExpiresAt = DateTime.UtcNow.AddDays(30), InheritsUserPermissions = false,
                Permissions =
                {
                    new ApiTokenPermission { Id = 3, PermissionId = 1, CreatedAt = DateTime.UtcNow },
                    new ApiTokenPermission { Id = 4, Permission = global, CreatedAt = DateTime.UtcNow }
                }
            });
            ctx.SaveChanges();
        }

        var claims = Token(TokenId + 1).Claims.Where(c => c.Type != "entity_id").Append(new Claim("scope", "global"));
        var user = new ClaimsPrincipal(new ClaimsIdentity(claims, ApiTokenAuthenticationHandler.SchemeName));
        var me = Assert.IsType<SystemicWhoami>(Assert.IsType<OkObjectResult>(await Controller(dal, user).Get()).Value);

        Assert.True(me.Global);
        Assert.Equal([GlobalScopePermissionKey, "hosts"], me.EffectivePermissions);
        Assert.Empty(me.DormantPermissions);
    }

    private const string GlobalScopePermissionKey = Model.Entities.GlobalScopePermission.PermissionKey;

    /// <summary>
    /// [R] T596: a token sees the networks it is accepted from — it is calling from inside them — and none when it has no
    /// list, so an integrator can check the restriction without an administrator.
    /// </summary>
    [Fact]
    public async Task TestATokenSeesItsAllowedNetworks()
    {
        var dal = Seed(nameof(TestATokenSeesItsAllowedNetworks));
        var unrestricted = Assert.IsType<SystemicWhoami>(
            Assert.IsType<OkObjectResult>(await Controller(dal, Token(TokenId)).Get()).Value);
        Assert.Empty(unrestricted.AllowedNetworks);

        using (var ctx = dal.GetContext())
        {
            ctx.ApiTokens.Single(t => t.Id == TokenId).AllowedNetworks = "192.0.2.0/24,2001:db8::/32";
            ctx.SaveChanges();
        }

        var me = Assert.IsType<SystemicWhoami>(Assert.IsType<OkObjectResult>(await Controller(dal, Token(TokenId)).Get()).Value);
        Assert.Equal(["192.0.2.0/24", "2001:db8::/32"], me.AllowedNetworks);
    }

    [Fact]
    public async Task TestAPersonAndAVanishedTokenAreNotFound()
    {
        var dal = Seed(nameof(TestAPersonAndAVanishedTokenAreNotFound));
        var person = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "integration-owner")], "Bearer"));

        var asPerson = Assert.IsAssignableFrom<ObjectResult>(await Controller(dal, person).Get());
        var vanished = Assert.IsAssignableFrom<ObjectResult>(await Controller(dal, Token(999)).Get());

        Assert.Equal(404, asPerson.StatusCode);
        Assert.Equal(404, vanished.StatusCode);
        Assert.Equal(asPerson.Value, vanished.Value);
    }
}
