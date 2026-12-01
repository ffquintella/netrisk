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
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.Security;
using Xunit;

namespace API.Tests.Security;

/// <summary>
/// T418: the FerroGate registration guide (<c>GET /SecretVaults/{id}/ferrogate-registration</c>) is an
/// administrative read. Its policy is evaluated for real: a user without the <c>configuration</c>
/// permission is refused, one with it is admitted, and no anonymous access is declared.
/// </summary>
[TestSubject(typeof(SecretVaultsController))]
public class FerroGateRegistrationAuthorizationTest
{
    private static MethodInfo Action() =>
        typeof(SecretVaultsController).GetMethod(nameof(SecretVaultsController.FerroGateRegistration))!;

    [Fact]
    public void TheActionCarriesTheConfigurationPermissionAndNoAnonymousAccess()
    {
        Assert.Empty(Action().GetCustomAttributes<AllowAnonymousAttribute>(inherit: true));
        Assert.Empty(typeof(SecretVaultsController).GetCustomAttributes<AllowAnonymousAttribute>(inherit: true));

        var permission = Assert.Single(Action().GetCustomAttributes<PermissionAuthorizeAttribute>(inherit: false));
        Assert.Equal("configuration", permission.Permission);
    }

    [Fact]
    public async Task AUserWithoutTheConfigurationPermissionIsForbidden()
    {
        Assert.False(await Allows(Permission("riskmanagement")));
        Assert.False(await Allows(Permission("hosts")));
        Assert.False(await Allows());
    }

    [Fact]
    public async Task AUserWithTheConfigurationPermissionIsAdmitted()
    {
        Assert.True(await Allows(Permission("configuration")));
    }

    private static async Task<bool> Allows(params Claim[] claims)
    {
        var dal = new InMemoryDalService(Guid.NewGuid().ToString());
        using (var db = dal.GetContext())
        {
            db.Users.Add(new User
            {
                Value = 1, Enabled = true, Name = "operator", Login = "operator", Email = "o@x.test", Type = "local",
                Password = "secret"u8.ToArray(), RoleId = 1
            });
            db.SaveChanges();
        }

        var providerType = typeof(ApiBaseController).Assembly.GetType("API.Security.PermissionPolicyProvider")!;
        var provider = (IAuthorizationPolicyProvider)Activator.CreateInstance(providerType,
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build(),
            Substitute.For<IFaceIDService>(), Substitute.For<IPluginsService>())!;

        var policyName = Action().GetCustomAttribute<PermissionAuthorizeAttribute>()!.Policy!;
        var policy = await provider.GetPolicyAsync(policyName);
        Assert.NotNull(policy);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization();
        services.AddSingleton<IAuthorizationHandler>(new ValidUserRequirementHandler(dal));
        services.AddSingleton<IAuthorizationHandler>(
            new PermissionAuthorizationHandler(NullLogger<PermissionAuthorizationHandler>.Instance));

        var authorization = services.BuildServiceProvider().GetRequiredService<IAuthorizationService>();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            claims.Prepend(new Claim(ClaimTypes.Name, "operator")), "Bearer"));

        return (await authorization.AuthorizeAsync(principal, null, policy!)).Succeeded;
    }

    private static Claim Permission(string key) => new("Permission", key);
}
