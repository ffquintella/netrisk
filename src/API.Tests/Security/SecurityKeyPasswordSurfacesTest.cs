using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using API.Controllers;
using API.Security;
using API.Tests.APITests;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Mapster;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Model.DTO;
using Model.Exceptions;
using Model.Globalization;
using Model.Users;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using ServerServices.Interfaces;
using SharedServices.Interfaces;
using Xunit;

namespace API.Tests.Security;

/// <summary>
/// S60 T435: every surface that accepts or sets a password refuses a SecurityKey account. Basic is covered with the other
/// paths in <see cref="SignInGateParityTest"/> (same 401 as a wrong password, after the comparison); here: the
/// change-password route answers 409 for the account's own change and for an administrator's, and the account's method and
/// must-enrol state are reported to the client (T431, T438). That a user created through the API is always a Password
/// account, so the one reset link the API mails never names a key account, is the mapping test in ServerServices.Tests.
/// </summary>
[TestSubject(typeof(UsersController))]
public class SecurityKeyPasswordSurfacesTest : BaseControllerTest
{
    private readonly IUsersService _users = Substitute.For<IUsersService>();

    private static User MakeUser(int value, string login, bool admin, SignInMethod method = SignInMethod.Password) => new()
    {
        Value = value, Login = login, Name = login, Email = $"{login}@x.test", Type = "local", Lang = "en", Admin = admin,
        Enabled = true, Password = "secret"u8.ToArray(), Salt = "salt", SignInMethod = method
    };

    private UsersController Controller(User caller)
    {
        _users.GetUser("testUser").Returns(caller);
        _users.GetUserAsync("testUser").Returns(caller);

        var languages = Substitute.For<ILanguageManager>();
        languages.DefaultLanguage.Returns(new LanguageModel("English", "English", "en"));
        languages.AllLanguages.Returns(new List<LanguageModel> { new("English", "English", "en") });
        var links = Substitute.For<ILinksService>();
        links.CreateLink(Arg.Any<string>(), Arg.Any<DateTime>(), Arg.Any<byte[]>()).Returns("https://localhost/reset/x");

        return ResolveController<UsersController>(s =>
        {
            s.AddSingleton(_users);
            s.AddSingleton(links);
            s.AddSingleton(languages);
            s.AddSingleton(Substitute.For<IEmailService>());
            s.AddSingleton(Substitute.For<IPermissionsService>());
            s.AddSingleton(Substitute.For<ITeamsService>());
            s.AddSingleton(Substitute.For<IRolesService>());
            s.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["links:passwordResetDuration"] = "30" }).Build());
        });
    }

    private static void AssertRefusedAsKeyAccount(ActionResult<string> result)
    {
        var conflict = Assert.IsType<ConflictObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status409Conflict, conflict.StatusCode);
        Assert.Contains(PasswordNotAcceptedException.Rule, JsonSerializer.Serialize(conflict.Value));
    }

    /// <summary>[R] The account's own change: 409 before its "old password" is compared, and nothing written.</summary>
    [Fact]
    public void AKeyAccountChangingItsOwnPasswordIsAConflict()
    {
        var self = MakeUser(1, "testUser", admin: false, SignInMethod.SecurityKey);
        var controller = Controller(self);

        var result = controller.ChangePassword(1, new ChangePasswordRequest { OldPassword = "old", NewPassword = "new-one" });

        AssertRefusedAsKeyAccount(result);
        _users.DidNotReceive().VerifyPassword(Arg.Any<int>(), Arg.Any<string>());
        _users.DidNotReceive().ChangePassword(Arg.Any<int>(), Arg.Any<string>());
    }

    /// <summary>[R] An administrator setting a key account's password: 409, and nothing written.</summary>
    [Fact]
    public void AnAdministratorSettingAKeyAccountsPasswordIsAConflict()
    {
        var controller = Controller(MakeUser(1, "testUser", admin: true));
        _users.GetUserById(2).Returns(MakeUser(2, "kay", admin: false, SignInMethod.SecurityKey));

        var result = controller.ChangePassword(2, new ChangePasswordRequest { OldPassword = "", NewPassword = "new-one" });

        AssertRefusedAsKeyAccount(result);
        _users.DidNotReceive().ChangePassword(Arg.Any<int>(), Arg.Any<string>());
    }

    /// <summary>The account switched to a key between the controller's read and the service's write: still 409.</summary>
    [Fact]
    public void TheServicesRefusalIsAConflictToo()
    {
        var controller = Controller(MakeUser(1, "testUser", admin: true));
        _users.GetUserById(2).Returns(MakeUser(2, "pat", admin: false));
        _users.ChangePassword(2, "new-one").Throws(new PasswordNotAcceptedException(2));

        AssertRefusedAsKeyAccount(controller.ChangePassword(2,
            new ChangePasswordRequest { OldPassword = "", NewPassword = "new-one" }));
    }

    /// <summary>A Password account's change is untouched.</summary>
    [Fact]
    public void APasswordAccountStillChangesItsPassword()
    {
        var controller = Controller(MakeUser(1, "testUser", admin: false));
        _users.VerifyPassword(1, "old").Returns(true);
        _users.GetUserById(1).Returns(MakeUser(1, "testUser", admin: false));
        _users.ChangePassword(1, "new-one").Returns(true);

        var result = controller.ChangePassword(1, new ChangePasswordRequest { OldPassword = "old", NewPassword = "new-one" });

        Assert.Equal("Password changed", Assert.IsType<OkObjectResult>(result.Result).Value);
    }

    /// <summary>T431: the method and the flag are read-only fields of every user the API returns.</summary>
    [Fact]
    public void AReturnedUserCarriesItsMethodAndFlag()
    {
        var row = MakeUser(2, "kay", admin: false, SignInMethod.SecurityKey);
        row.SecurityKeyEnrolmentRequired = true;

        var dto = row.Adapt<UserDto>();

        Assert.Equal(SignInMethod.SecurityKey, dto.SignInMethod);
        Assert.True(dto.SecurityKeyEnrolmentRequired);
    }

    // --- GET /Authentication/AuthenticatedUserInfo ---------------------------------------------------------------

    private static AuthenticationController AuthenticationControllerFor(User user, bool marked)
    {
        var claims = new List<Claim> { new(ClaimTypes.Name, user.Login) };
        if (marked) claims.Add(SecurityKeyEnrolmentOnly.Mark());
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer")),
            Connection = { RemoteIpAddress = IPAddress.Loopback }
        };
        var accessor = Substitute.For<IHttpContextAccessor>();
        accessor.HttpContext.Returns(http);

        var users = Substitute.For<IUsersService>();
        users.GetUserAsync(user.Login).Returns(user);
        users.GetUserPermissionsAsync(user.Value).Returns(new List<string>());

        var controller = ResolveController<AuthenticationController>(services =>
        {
            services.AddLogging();
            services.AddSingleton(accessor);
            services.AddSingleton(users);
            services.AddSingleton<IMemoryCache>(new MemoryCache(new MemoryCacheOptions()));
            services.AddSingleton(Substitute.For<IRolesService>());
            services.AddSingleton(Substitute.For<IClientRegistrationService>());
            services.AddSingleton(Substitute.For<IEnvironmentService>());
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
            // T496: the user info also reads the caller's direct risk_administrator grant, so it needs a store.
            services.AddSingleton<ServerServices.Services.IDalService>(
                new API.Tests.Mock.InMemoryDalService(Guid.NewGuid().ToString()));
        });
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        return controller;
    }

    [Theory]
    [InlineData(SignInMethod.Password, false)]
    [InlineData(SignInMethod.SecurityKey, true)]
    public async Task TheSignedInAccountIsToldItsMethodAndWhetherItMustEnrol(SignInMethod method, bool marked)
    {
        var user = MakeUser(4, "kay", admin: false, method);
        user.RoleId = 0;

        var info = await AuthenticationControllerFor(user, marked).GetAuthenticatedUserInfo();

        Assert.Equal(method, info.SignInMethod);
        Assert.Equal(marked, info.MustEnrolSecurityKey);
    }
}
