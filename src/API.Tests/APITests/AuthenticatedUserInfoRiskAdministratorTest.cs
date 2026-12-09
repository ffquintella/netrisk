using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using API.Controllers;
using API.Tests.Mock;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Model.Entities;
using NSubstitute;
using ServerServices.Interfaces;
using Xunit;

namespace API.Tests.APITests;

/// <summary>
/// T496 (S66), finding 4: <c>GET /Authentication/AuthenticatedUserInfo</c> tells the desktop whether the signed-in user
/// holds <c>risk_administrator</c> as a direct grant — the only grant the close's override honours — so the dialog is
/// not offered to a role-only holder or to an administrator for being one. The caller's own row only.
/// </summary>
[TestSubject(typeof(AuthenticationController))]
public class AuthenticatedUserInfoRiskAdministratorTest : BaseControllerTest
{
    private const int UserId = 1; // MockedUsersService's testUser, an administrator

    private static async Task<bool> HeldAsync(Action<ServerServices.Services.IDalService> seed)
    {
        var dal = new InMemoryDalService(Guid.NewGuid().ToString());
        seed(dal);

        var users = MockedUsersService.Create();
        users.GetUserPermissionsAsync(UserId).Returns(new List<string> { RiskAdministratorPermission.PermissionKey });

        var controller = ResolveController<AuthenticationController>(services =>
        {
            services.AddLogging();
            services.AddSingleton(users);
            services.AddSingleton(Substitute.For<IRolesService>());
            services.AddSingleton<ServerServices.Services.IDalService>(dal);
            // The rest of the controller's constructor, unused by this action.
            services.AddSingleton<Microsoft.Extensions.Configuration.IConfiguration>(
                new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
            services.AddSingleton<Microsoft.Extensions.Caching.Memory.IMemoryCache>(
                new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()));
            services.AddSingleton(Substitute.For<IEnvironmentService>());
            services.AddSingleton(Substitute.For<IClientRegistrationService>());
            services.AddSingleton(Substitute.For<ServerServices.Security.ISignInGate>());
            services.AddSingleton(Substitute.For<ServerServices.Auth.IKeySignInService>());
        });

        return (await controller.GetAuthenticatedUserInfo()).HoldsRiskAdministratorDirectly;
    }

    private static void SeedUser(ServerServices.Services.IDalService dal, bool directGrant, bool roleGrant)
    {
        using var db = dal.GetContext();
        var key = new Permission { Id = 900, Key = RiskAdministratorPermission.PermissionKey, Name = "ra", Description = "" };
        db.Permissions.Add(key);
        var user = new User
        {
            Value = UserId, Name = "testUser", Login = "testUser", Enabled = true, Admin = true, Type = "local",
            Email = "testUser@teste.com", Password = "x"u8.ToArray()
        };
        if (directGrant) user.Permissions.Add(key);
        if (roleGrant)
        {
            db.Roles.Add(new Role { Value = 50, Name = "Risk office", Permissions = [key] });
            user.RoleId = 50;
        }
        db.Users.Add(user);
        db.SaveChanges();
    }

    [Fact]
    public async Task TestADirectGrantIsReported() =>
        Assert.True(await HeldAsync(dal => SeedUser(dal, directGrant: true, roleGrant: false)));

    /// <summary>The merged permission list holds the key either way; the flag does not follow it.</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task TestARoleGrantOrTheAdministratorFlagIsNotReported(bool directGrant, bool roleGrant) =>
        Assert.False(await HeldAsync(dal => SeedUser(dal, directGrant, roleGrant)));
}
