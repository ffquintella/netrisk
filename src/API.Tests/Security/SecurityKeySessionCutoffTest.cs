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
using Model.Entities;
using NSubstitute;
using ServerServices.Auth;
using ServerServices.Interfaces;
using ServerServices.Security;
using ServerServices.Services;
using Xunit;

namespace API.Tests.Security;

/// <summary>
/// Review finding 2: revoking or removing a key, the console reset and the return to a password end every session the
/// account has, with no tolerance. They used to move last_password_change_date to "now", which the JWT handler reads
/// with the 30 seconds a password change allows, so a token minted (or renewed through GetToken) in the 30 seconds
/// before the operation survived it. Each case mints a real session token through <see cref="SessionTokens"/> just
/// before the operation and presents it to the real <see cref="JwtAuthenticationHandler"/> just after.
/// </summary>
[TestSubject(typeof(JwtAuthenticationHandler))]
public class SecurityKeySessionCutoffTest
{
    private const string ClientId = "desktop-1", Issuer = "test-issuer", Audience = "test-audience", Password = "pw";
    private const int PlainRole = 31, Pat = 1, Ada = 2, FirstKey = 1, SecondKey = 2;

    private static readonly byte[] SigningKey =
        Encoding.UTF8.GetBytes("a-test-signing-key-of-sufficient-length-for-hs256!");

    private readonly InMemoryDalService _dal = new(Guid.NewGuid().ToString());

    private readonly IConfiguration _configuration = new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?> { ["JWT:Issuer"] = Issuer, ["JWT:Audience"] = Audience }).Build();

    public SecurityKeySessionCutoffTest()
    {
        using var db = _dal.GetContext();
        db.Roles.Add(new Role { Value = PlainRole, Name = "analysts" });
        db.Users.AddRange(
            NewUser(Pat, "pat", SignInMethod.SecurityKey),
            NewUser(Ada, "ada", SignInMethod.Password, admin: true));
        db.WebAuthnCredentials.AddRange(Key(FirstKey), Key(SecondKey));
        db.ClientRegistrations.Add(new ClientRegistration
        {
            Id = 1, ExternalId = ClientId, Name = "Desktop", Status = "approved", Hostname = "h", LoggedAccount = "l",
            RegistrationDate = DateTime.UtcNow
        });
        db.SaveChanges();
    }

    private static User NewUser(int id, string login, SignInMethod method, bool admin = false) => new()
    {
        Value = id, Login = login, Name = login, Email = $"{login}@x.test", Type = "local", Enabled = true,
        RoleId = PlainRole, Lang = "en", Salt = "s", Admin = admin, SignInMethod = method,
        Password = Encoding.UTF8.GetBytes(BCrypt.Net.BCrypt.HashPassword(Password, 4))
    };

    private static WebAuthnCredential Key(int id) => new()
    {
        Id = id, UserId = Pat, CredentialId = $"cred-{id}", PublicKey = "pk", Name = $"key {id}",
        CreatedAt = DateTime.UtcNow, ConfirmedAt = DateTime.UtcNow
    };

    private IUsersService Users()
    {
        var roles = new RolesService(Serilog.Core.Logger.None, _dal);
        return new UsersService(_dal, NullLoggerFactory.Instance, roles, new PermissionsService(_dal, roles));
    }

    private SecurityKeyAccountService Accounts() =>
        new(_dal, new SecurityKeyEventWriter(_dal), Serilog.Core.Logger.None, _configuration,
            Substitute.For<ITokenRevocationService>(), new SecurityKeyCodeSessions(), TimeProvider.System);

    /// <summary>A session JWT exactly as sign-in and GetToken mint one.</summary>
    private string Mint(string login)
    {
        var environment = Substitute.For<IEnvironmentService>();
        environment.ServerSecretToken.Returns(Convert.ToBase64String(SigningKey));
        return SessionTokens.Issue(_configuration, environment, NullLogger.Instance, login).Token;
    }

    /// <summary>A token whose iat is <paramref name="issuedAt"/>, signed like a real one.</summary>
    private static string TokenIssuedAt(string login, DateTime issuedAt) => new JwtSecurityTokenHandler().WriteToken(
        new JwtSecurityTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity([new Claim(ClaimTypes.Name, login),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())]),
            Issuer = Issuer, Audience = Audience,
            IssuedAt = issuedAt, NotBefore = DateTime.UtcNow.AddMinutes(-1), Expires = DateTime.UtcNow.AddMinutes(10),
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(SigningKey), SecurityAlgorithms.HmacSha256)
        }));

    private async Task<AuthenticateResult> PresentAsync(string token)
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
            Substitute.For<IEnvironmentService>(), Users(), Substitute.For<IFaceIDService>(),
            new PrincipalResolver(_dal, new PrincipalCache(TimeSpan.Zero)), Substitute.For<ITokenRevocationService>(),
            new SignInGate(_dal, _configuration, Substitute.For<ILoginAttemptTracker>()));

        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = "Bearer " + token;
        context.Request.Headers["ClientId"] = ClientId;
        await handler.InitializeAsync(new AuthenticationScheme("Bearer", null, typeof(JwtAuthenticationHandler)), context);
        return await handler.AuthenticateAsync();
    }

    public static TheoryData<string> Operations => new() { "revoke", "remove", "returnToPassword", "consoleReset" };

    private Task RunAsync(string operation) => operation switch
    {
        "revoke" => Accounts().RevokeKeyAsync(FirstKey, new SecurityKeyActor(Ada, "ada"), "10.0.0.1"),
        "remove" => Accounts().RemoveOwnKeyAsync(Pat, FirstKey, new SecurityKeyActor(Pat, "pat"), "10.0.0.1"),
        "returnToPassword" => Accounts().ReturnToPasswordAsync(Pat, new SecurityKeyActor(Ada, "ada"), "10.0.0.1"),
        "consoleReset" => Accounts().ResetSignInAsync(Pat, SecurityKeyActor.Console, null),
        _ => throw new ArgumentOutOfRangeException(nameof(operation))
    };

    /// <summary>[R] A token minted (or renewed) just before the operation is refused just after it.</summary>
    [Theory]
    [MemberData(nameof(Operations))]
    public async Task ATokenMintedJustBeforeTheOperationIsRefusedAfterIt(string operation)
    {
        var justBefore = Mint("pat");
        Assert.True((await PresentAsync(justBefore)).Succeeded);

        await RunAsync(operation);

        Assert.False((await PresentAsync(justBefore)).Succeeded);
    }

    /// <summary>
    /// [R] Renewal is GET /Authentication/GetToken under the old bearer: the handler refuses that bearer, so the request
    /// never reaches the action that would mint a fresh token. A renewal done in the 30 seconds before the operation is
    /// itself a token issued before it, and is refused too.
    /// </summary>
    [Theory]
    [MemberData(nameof(Operations))]
    public async Task NoTokenFromTheToleranceWindowSurvivesToBeRenewed(string operation)
    {
        var renewedTwentySecondsBefore = TokenIssuedAt("pat", DateTime.UtcNow.AddSeconds(-20));
        Assert.True((await PresentAsync(renewedTwentySecondsBefore)).Succeeded);

        await RunAsync(operation);

        var renewal = await PresentAsync(renewedTwentySecondsBefore);
        Assert.False(renewal.Succeeded);
        Assert.Equal("Invalid Authorization Header", renewal.Failure!.Message);
    }

    /// <summary>The account is not locked out of sessions for good: a token issued after the cut-off is accepted.</summary>
    [Theory]
    [MemberData(nameof(Operations))]
    public async Task ASessionOpenedAfterTheOperationIsAccepted(string operation)
    {
        await RunAsync(operation);

        DateTime stored;
        await using (var db = _dal.GetContext()) stored = db.Users.Single(u => u.Value == Pat).LastPasswordChangeDate;
        var after = TokenIssuedAt("pat",
            DateTime.SpecifyKind(stored, DateTimeKind.Utc).AddSeconds(-SessionCutoff.ToleranceSeconds));

        Assert.True((await PresentAsync(after)).Succeeded);
    }

    /// <summary>An ordinary password change keeps the tolerance it always had: a token minted just before survives.</summary>
    [Fact]
    public async Task AnOrdinaryPasswordChangeKeepsItsTolerance()
    {
        var justBefore = Mint("ada");

        Assert.True(Users().ChangePassword(Ada, "Another-pw-1!"));

        Assert.True((await PresentAsync(justBefore)).Succeeded);
    }
}
