using System;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Threading.Tasks;
using API.Security;
using API.Tests.Mock;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Model.Authentication.SecurityKeys;
using Model.Authentication.WebAuthn;
using Model.Entities;
using NSubstitute;
using ServerServices.Auth;
using ServerServices.Interfaces;
using ServerServices.Security;
using ServerServices.Services;
using Xunit;

namespace API.Tests.Security;

/// <summary>
/// S60 T432, threat case 14: the Basic and JWT handlers ask the one sign-in gate, so an account state answers the same on
/// every path. Every state below runs through the real handlers over an in-memory store: Password accounts behave as
/// before the gate existed, a SecurityKey account's password is refused exactly like a wrong one (T435), and a principal
/// for an account that must enrol carries the enrolment-only mark (T438), computed from the live row.
/// </summary>
[TestSubject(typeof(SignInGate))]
public class SignInGateParityTest
{
    private const string Password = "pw", ClientId = "desktop-1", Issuer = "test-issuer", Audience = "test-audience";
    private const int AdminRole = 30, PlainRole = 31;

    private static readonly byte[] SigningKey =
        Encoding.UTF8.GetBytes("a-test-signing-key-of-sufficient-length-for-hs256!");

    private readonly InMemoryDalService _dal = new(Guid.NewGuid().ToString());
    private readonly ILoginAttemptTracker _attempts = Substitute.For<ILoginAttemptTracker>();

    public SignInGateParityTest()
    {
        using var db = _dal.GetContext();
        db.Roles.Add(new Role { Value = AdminRole, Name = "administrators", Admin = true });
        db.Roles.Add(new Role { Value = PlainRole, Name = "analysts" });
        db.Users.AddRange(
            NewUser(1, "pat"),
            NewUser(2, "dis", u => u.Enabled = false),
            NewUser(3, "loc", u => u.Lockout = 1),
            NewUser(4, "kay", u => u.SignInMethod = SignInMethod.SecurityKey),
            NewUser(5, "pen", u => u.SignInMethod = SignInMethod.SecurityKey),
            NewUser(6, "fla", u => u.SecurityKeyEnrolmentRequired = true),
            NewUser(7, "adm", u => u.Admin = true),
            NewUser(8, "rad", u => u.RoleId = AdminRole),
            NewUser(9, "sam", u => { u.Type = "saml"; u.SecurityKeyEnrolmentRequired = true; }),
            NewUser(10, "kfl", u => { u.SignInMethod = SignInMethod.SecurityKey; u.SecurityKeyEnrolmentRequired = true; }),
            NewUser(11, "sad", u => { u.Type = "saml"; u.Admin = true; }));
        db.WebAuthnCredentials.AddRange(
            Key(1, 4, confirmed: true, revoked: false),
            // "pen" holds a pending key and a confirmed one that was revoked: neither can sign in.
            Key(2, 5, confirmed: false, revoked: false),
            Key(3, 5, confirmed: true, revoked: true),
            Key(4, 10, confirmed: true, revoked: false));
        db.ClientRegistrations.Add(new ClientRegistration
        {
            Id = 1, ExternalId = ClientId, Name = "Desktop", Status = "approved", Hostname = "h", LoggedAccount = "l",
            RegistrationDate = DateTime.UtcNow
        });
        db.SaveChanges();
    }

    private static User NewUser(int id, string login, Action<User>? shape = null)
    {
        var user = new User
        {
            Value = id, Login = login, Name = login, Email = $"{login}@x.test", Type = "local", Enabled = true,
            RoleId = PlainRole, Lang = "en", Salt = "s",
            Password = Encoding.UTF8.GetBytes(BCrypt.Net.BCrypt.HashPassword(Password, 4))
        };
        shape?.Invoke(user);
        return user;
    }

    private static WebAuthnCredential Key(int id, int userId, bool confirmed, bool revoked) => new()
    {
        Id = id, UserId = userId, CredentialId = $"cred-{id}", PublicKey = "pk", Name = $"key {id}",
        CreatedAt = DateTime.UtcNow, ConfirmedAt = confirmed ? DateTime.UtcNow : null,
        RevokedAt = revoked ? DateTime.UtcNow : null
    };

    private SignInGate Gate(bool requireHardwareFactorForAdmins = false) =>
        new(_dal, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [SignInGate.RequireHardwareFactorForAdminsKey] = requireHardwareFactorForAdmins ? "true" : "false"
        }).Build(), _attempts);

    private IUsersService Users()
    {
        var roles = new RolesService(Serilog.Core.Logger.None, _dal);
        return new UsersService(_dal, NullLoggerFactory.Instance, roles, new PermissionsService(_dal, roles));
    }

    private IPrincipalResolver Resolver() => new PrincipalResolver(_dal, new PrincipalCache(TimeSpan.Zero));

    private sealed record Outcome(AuthenticateResult Result, int Status, string Challenge);

    private async Task<Outcome> BasicAsync(string login, string password = Password, bool adminPolicy = false)
    {
        var options = Substitute.For<IOptionsMonitor<AuthenticationSchemeOptions>>();
        options.Get(Arg.Any<string>()).Returns(new AuthenticationSchemeOptions());

        var handler = new BasicAuthenticationHandler(options, NullLoggerFactory.Instance, UrlEncoder.Default,
            Substitute.For<IEnvironmentService>(), Users(), Resolver(), Gate(adminPolicy), _dal);

        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = System.Net.IPAddress.Loopback;
        context.Request.Headers.Authorization =
            "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(login + ":" + password));
        context.Request.Headers["ClientId"] = ClientId;
        await handler.InitializeAsync(
            new AuthenticationScheme("BasicAuthentication", null, typeof(BasicAuthenticationHandler)), context);

        var result = await handler.AuthenticateAsync();
        return new Outcome(result, context.Response.StatusCode, context.Response.Headers.WWWAuthenticate.ToString());
    }

    private static string Token(string login) => new JwtSecurityTokenHandler().WriteToken(
        new JwtSecurityTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity([new Claim(ClaimTypes.Name, login),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())]),
            Issuer = Issuer, Audience = Audience,
            IssuedAt = DateTime.UtcNow.AddMinutes(-1), NotBefore = DateTime.UtcNow.AddMinutes(-1),
            Expires = DateTime.UtcNow.AddMinutes(10),
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(SigningKey), SecurityAlgorithms.HmacSha256)
        }));

    private async Task<Outcome> JwtAsync(string login, bool adminPolicy = false, string? token = null)
    {
        var options = Substitute.For<IOptionsMonitor<JwtBearerOptions>>();
        options.Get(Arg.Any<string>()).Returns(new JwtBearerOptions
        {
            RequireHttpsMetadata = false,
            TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuerSigningKey = true, IssuerSigningKey = new SymmetricSecurityKey(SigningKey),
                ValidIssuer = Issuer, ValidAudience = Audience, ValidateLifetime = true
            }
        });

        var clients = Substitute.For<IClientRegistrationService>();
        clients.FindApprovedRegistrationAsync(ClientId).Returns(new ClientRegistration { Name = "Desktop" });

        var handler = new JwtAuthenticationHandler(options, NullLoggerFactory.Instance, UrlEncoder.Default, clients,
            Substitute.For<IEnvironmentService>(), Users(), Substitute.For<IFaceIDService>(), Resolver(),
            Substitute.For<ITokenRevocationService>(), Gate(adminPolicy));

        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = "Bearer " + (token ?? Token(login));
        context.Request.Headers["ClientId"] = ClientId;
        await handler.InitializeAsync(new AuthenticationScheme("Bearer", null, typeof(JwtAuthenticationHandler)), context);

        var result = await handler.AuthenticateAsync();
        return new Outcome(result, context.Response.StatusCode, context.Response.Headers.WWWAuthenticate.ToString());
    }

    private static bool Marked(Outcome outcome)
    {
        Assert.True(outcome.Result.Succeeded, outcome.Result.Failure?.Message);
        return SecurityKeyEnrolmentOnly.IsEnrolmentOnly(outcome.Result.Principal);
    }

    // --- Password accounts: as before ---------------------------------------------------------------------------

    [Fact]
    public async Task APasswordAccountSignsInOnBothPathsUnmarked()
    {
        Assert.False(Marked(await BasicAsync("pat")));
        Assert.False(Marked(await JwtAsync("pat")));
    }

    [Fact]
    public async Task ADisabledAccountIsRefusedOnBothPathsAsBefore()
    {
        var basic = await BasicAsync("dis");
        Assert.False(basic.Result.Succeeded);
        Assert.Equal("User is not enabled", basic.Result.Failure!.Message);
        Assert.False((await JwtAsync("dis")).Result.Succeeded);
    }

    [Fact]
    public async Task ALockedOutAccountIsRefusedOnBothPathsAsBefore()
    {
        var basic = await BasicAsync("loc");
        Assert.False(basic.Result.Succeeded);
        Assert.Equal("User is locked out", basic.Result.Failure!.Message);
        Assert.False((await JwtAsync("loc")).Result.Succeeded);
    }

    [Fact]
    public async Task AWrongPasswordIsRefusedAndCountedAsBefore()
    {
        var wrong = await BasicAsync("pat", "not-the-password");

        Assert.False(wrong.Result.Succeeded);
        Assert.Equal("Invalid Authorization Header", wrong.Result.Failure!.Message);
        Assert.Equal(StatusCodes.Status401Unauthorized, wrong.Status);
        _attempts.Received(1).RegisterFailure("pat", "127.0.0.1");
    }

    [Fact]
    public async Task TheThrottleIsConsultedThroughTheGateBeforeAnyPasswordIsCompared()
    {
        _attempts.Check("pat", "127.0.0.1").Returns(new LoginAttemptState(true, TimeSpan.FromSeconds(61), 5));

        var outcome = await BasicAsync("pat");

        Assert.False(outcome.Result.Succeeded);
        Assert.Equal("Too many failed attempts", outcome.Result.Failure!.Message);
        _attempts.DidNotReceive().RegisterSuccess(Arg.Any<string?>(), Arg.Any<string?>());
    }

    // --- T435: a SecurityKey account's password ------------------------------------------------------------------

    /// <summary>[R] The right password of a key account answers exactly like a wrong password of a Password account.</summary>
    [Theory]
    [InlineData("kay")]
    [InlineData("pen")]
    [InlineData("kfl")]
    public async Task AKeyAccountsRightPasswordIsRefusedExactlyLikeAWrongOne(string login)
    {
        var wrong = await BasicAsync("pat", "not-the-password");
        var key = await BasicAsync(login);

        Assert.False(key.Result.Succeeded);
        Assert.Equal(wrong.Result.Failure!.Message, key.Result.Failure!.Message);
        Assert.Equal(wrong.Status, key.Status);
        Assert.Equal(wrong.Challenge, key.Challenge);
        _attempts.Received(1).RegisterFailure(login, "127.0.0.1");
        _attempts.DidNotReceive().RegisterSuccess(Arg.Any<string?>(), Arg.Any<string?>());
    }

    /// <summary>
    /// [R] Review finding 6: an unknown login pays the same bcrypt comparison a key account pays (the decoy at the work
    /// factor every stored hash has), so the answer's timing does not tell which logins exist (threat case 3).
    /// </summary>
    [Fact]
    public async Task AnUnknownLoginPaysTheDecoyComparisonAKeyAccountPays()
    {
        var wrong = await BasicAsync("pat", "not-the-password");

        Outcome unknown;
        using (var spent = PasswordComparisonDecoy.Observe())
        {
            unknown = await BasicAsync("nobody");
            Assert.Equal(1, spent.Count);
        }

        using (var spent = PasswordComparisonDecoy.Observe())
        {
            await BasicAsync("kay");
            Assert.Equal(1, spent.Count);
        }

        Assert.False(unknown.Result.Succeeded);
        Assert.Equal(wrong.Result.Failure!.Message, unknown.Result.Failure!.Message);
        Assert.Equal(wrong.Status, unknown.Status);
        Assert.Equal(wrong.Challenge, unknown.Challenge);
        _attempts.Received(1).RegisterFailure("nobody", "127.0.0.1");
    }

    [Fact]
    public async Task AKeyAccountWithAConfirmedKeyKeepsItsSessionUnmarked()
    {
        Assert.False(Marked(await JwtAsync("kay")));
    }

    // --- T438: must enrol ------------------------------------------------------------------------------------------

    [Fact]
    public async Task AKeyAccountWithOnlyAPendingOrRevokedKeyIsMarked()
    {
        Assert.True(Marked(await JwtAsync("pen")));
    }

    [Fact]
    public async Task TheStoredFlagMarksThePrincipalOnBothPaths()
    {
        Assert.True(Marked(await BasicAsync("fla")));
        Assert.True(Marked(await JwtAsync("fla")));
        // The flag wins over a confirmed key.
        Assert.True(Marked(await JwtAsync("kfl")));
    }

    [Fact]
    public async Task AnAdministratorInPasswordIsMarkedOnlyWhileThePolicyIsOn()
    {
        Assert.False(Marked(await BasicAsync("adm")));
        Assert.False(Marked(await JwtAsync("adm")));

        Assert.True(Marked(await BasicAsync("adm", adminPolicy: true)));
        Assert.True(Marked(await JwtAsync("adm", adminPolicy: true)));
        Assert.True(Marked(await JwtAsync("rad", adminPolicy: true)));

        // Not an administrator: the policy does not reach them.
        Assert.False(Marked(await BasicAsync("pat", adminPolicy: true)));
        // An administrator already on keys, with a confirmed key, has nothing to enrol.
        Assert.False(Marked(await JwtAsync("kay", adminPolicy: true)));
    }

    /// <summary>
    /// T495 replaces "a federated account is never marked": its key is now the second factor of its SAML sign-in, so an
    /// administrator's explicit requirement marks it like any account. The administrators' hardware policy still does not:
    /// that policy is about replacing a password, which a federated account does not have.
    /// </summary>
    [Fact]
    public async Task AFederatedAccountIsMarkedByItsOwnFlagOnly()
    {
        Assert.True(Marked(await JwtAsync("sam")));
        Assert.False(Marked(await JwtAsync("sad", adminPolicy: true)));
    }

    /// <summary>D11: the mark comes from the live row on each request, never from the token, so clearing the flag ends it.</summary>
    [Fact]
    public async Task TheMarkFollowsTheLiveRowNotTheToken()
    {
        Assert.True(Marked(await JwtAsync("fla")));

        await using (var db = _dal.GetContext())
        {
            db.Users.Single(u => u.Value == 6).SecurityKeyEnrolmentRequired = false;
            await db.SaveChangesAsync();
        }

        Assert.False(Marked(await JwtAsync("fla")));
    }

    /// <summary>D11: a mark carried in the token is never read. The handler builds the principal from the live row alone.</summary>
    [Fact]
    public async Task AMarkForgedIntoTheTokenIsNotRead()
    {
        var forged = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityTokenHandler().CreateToken(
            new SecurityTokenDescriptor
            {
                Subject = new ClaimsIdentity([new Claim(ClaimTypes.Name, "pat"),
                    new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
                    new Claim(SecurityKeyEnrolmentOnly.ClaimType, "true")]),
                Issuer = Issuer, Audience = Audience,
                IssuedAt = DateTime.UtcNow.AddMinutes(-1), NotBefore = DateTime.UtcNow.AddMinutes(-1),
                Expires = DateTime.UtcNow.AddMinutes(10),
                SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(SigningKey),
                    SecurityAlgorithms.HmacSha256)
            }));

        Assert.False(Marked(await JwtAsync("pat", token: forged)));
    }

    // --- T432: the key path asks the same gate ----------------------------------------------------------------------

    /// <summary>
    /// The whole key sign-in (start, options, assertion, code exchange) over the same rows, with the authenticator's
    /// verdict substituted: the key is accepted for the account's own row. Whatever the gate says for the key path is
    /// what the exchange grants, and the session that grant buys is marked exactly as the JWT handler marks it.
    /// </summary>
    private async Task<(KeySignInGrant? Grant, bool Redirected)> KeyAsync(string login, bool adminPolicy = false)
    {
        int userId, credentialRowId;
        await using (var db = _dal.GetContext())
        {
            userId = db.Users.Single(u => u.Login == login).Value;
            // The account's own live key when it has one (the exchange re-checks it, review finding 5); otherwise a
            // row that does not exist, which only an account the gate already refuses, or "pen", ever presents.
            credentialRowId = db.WebAuthnCredentials
                .Where(c => c.UserId == userId && c.ConfirmedAt != null && c.RevokedAt == null)
                .Select(c => (int?)c.Id).FirstOrDefault() ?? 100 + userId;
        }

        var webAuthn = Substitute.For<IWebAuthnService>();
        webAuthn.BeginSignInAssertionAsync().Returns(new WebAuthnCeremonyOptions { CeremonyId = "c-1", OptionsJson = "{}" });
        webAuthn.CompleteAssertionAsync("c-1", Arg.Any<string>(), Arg.Any<string?>())
            .Returns(WebAuthnAssertionResult.Ok(userId, credentialRowId));

        var service = new KeySignInService(new KeySignInStore(), webAuthn, Gate(adminPolicy),
            Substitute.For<ISecurityKeyEventWriter>(), Substitute.For<ISecurityKeyAccountService>(), _dal,
            new ConfigurationBuilder().Build(), TimeProvider.System, Serilog.Core.Logger.None);

        const string redirect = "http://127.0.0.1:50123/cb";
        var verifier = KeySignInPkce.CreateVerifier();
        var started = service.Start(KeySignInPkce.ChallengeFor(verifier), redirect);
        Assert.True((await service.GetOptionsAsync(started.RequestId, "10.9.9.9")).Ok);

        var asserted = await service.AssertAsync(started.RequestId, "{\"id\":\"x\"}", "10.9.9.9");
        if (!asserted.Ok) return (null, false);

        var code = Uri.UnescapeDataString(asserted.RedirectTo!.Split("code=")[1]);
        return (await service.ExchangeAsync(code, verifier, redirect, "10.9.9.9"), true);
    }

    [Theory]
    [InlineData("pat", false)]
    [InlineData("dis", false)]
    [InlineData("loc", false)]
    [InlineData("fla", false)]
    [InlineData("sam", false)]
    [InlineData("adm", false)]
    [InlineData("kay", true)]
    [InlineData("kfl", true)]
    public async Task TheKeyPathGrantsExactlyWhatTheGateAllows(string login, bool allowed)
    {
        User user;
        await using (var db = _dal.GetContext())
            user = db.Users.Single(u => u.Login == login);
        var decision = await Gate().EvaluateAsync(user, SignInPath.SecurityKey);

        var (grant, redirected) = await KeyAsync(login);

        Assert.Equal(allowed, decision.Allowed);
        Assert.Equal(decision.Allowed, grant != null);
        // A refusal is decided at the assertion, before any code exists; nothing reaches the client to exchange.
        Assert.Equal(decision.Allowed, redirected);
        if (grant == null) return;

        Assert.Equal(decision.MustEnrol, grant.MustEnrol);
        Assert.Equal(grant.MustEnrol, Marked(await JwtAsync(login)));
    }

    /// <summary>
    /// "pen" has only a pending and a revoked key. The gate lets the account through (it must enrol), but no live key
    /// asserted, so even an authenticator verdict naming a key buys nothing at the exchange (review finding 5).
    /// </summary>
    [Fact]
    public async Task AKeyAccountWithNoLiveKeyIsAllowedByTheGateButBuysNoSession()
    {
        User user;
        await using (var db = _dal.GetContext())
            user = db.Users.Single(u => u.Login == "pen");
        var decision = await Gate().EvaluateAsync(user, SignInPath.SecurityKey);

        var (grant, redirected) = await KeyAsync("pen");

        Assert.True(decision.Allowed);
        Assert.True(decision.MustEnrol);
        Assert.True(redirected);
        Assert.Null(grant);
    }

    [Fact]
    public async Task TheAdministratorPolicyReachesTheKeyPathAsItDoesTheOthers()
    {
        await using (var db = _dal.GetContext())
        {
            // "kay" becomes an administrator: a key account with a confirmed key has nothing left to enrol.
            db.Users.Single(u => u.Value == 4).Admin = true;
            await db.SaveChangesAsync();
        }

        var (grant, _) = await KeyAsync("kay", adminPolicy: true);

        Assert.NotNull(grant);
        Assert.False(grant!.MustEnrol);
        Assert.False(Marked(await JwtAsync("kay", adminPolicy: true)));
        // The flagged key account is still marked on every path.
        Assert.True((await KeyAsync("kfl", adminPolicy: true)).Grant!.MustEnrol);
        Assert.True(Marked(await JwtAsync("kfl", adminPolicy: true)));
    }

    // --- the gate on its own ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData("pat", SignInPath.Password, SignInRefusal.None)]
    [InlineData("pat", SignInPath.SecurityKey, SignInRefusal.WrongMethod)]
    [InlineData("pat", SignInPath.Session, SignInRefusal.None)]
    [InlineData("kay", SignInPath.Password, SignInRefusal.WrongMethod)]
    [InlineData("kay", SignInPath.SecurityKey, SignInRefusal.None)]
    [InlineData("kay", SignInPath.Session, SignInRefusal.None)]
    [InlineData("dis", SignInPath.SecurityKey, SignInRefusal.Disabled)]
    [InlineData("loc", SignInPath.Session, SignInRefusal.LockedOut)]
    public async Task EveryPathAsksTheSameChecks(string login, SignInPath path, SignInRefusal expected)
    {
        User user;
        await using (var db = _dal.GetContext())
            user = db.Users.Single(u => u.Login == login);

        var decision = await Gate().EvaluateAsync(user, path);

        Assert.Equal(expected, decision.Refusal);
        Assert.Equal(expected, Gate().CheckAccount(user, path));
        if (!decision.Allowed) Assert.False(decision.MustEnrol);
    }
}
