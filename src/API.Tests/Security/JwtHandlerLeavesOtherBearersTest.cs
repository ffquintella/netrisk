using System.Text.Encodings.Web;
using System.Threading.Tasks;
using API.Security;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.Security;
using Xunit;

namespace API.Tests.Security;

/// <summary>
/// T594 (S77): every policy lists the <c>Bearer</c> scheme beside <c>headerSelector</c>, so the JWT handler also runs for an
/// API token or a SCIM token. Seen against a running API: it tried to parse each one as a JWT, logged an error and set 401
/// with a Basic challenge on the response, on every token request. A token that is not a JWT is not this handler's.
/// </summary>
[TestSubject(typeof(JwtAuthenticationHandler))]
public class JwtHandlerLeavesOtherBearersTest
{
    private static async Task<(AuthenticateResult Result, HttpContext Context)> AuthenticateAsync(string bearer)
    {
        var options = Substitute.For<IOptionsMonitor<JwtBearerOptions>>();
        options.Get(Arg.Any<string>()).Returns(new JwtBearerOptions { RequireHttpsMetadata = false });

        var users = Substitute.For<IUsersService>();
        var handler = new JwtAuthenticationHandler(options, NullLoggerFactory.Instance, UrlEncoder.Default,
            Substitute.For<IClientRegistrationService>(), Substitute.For<IEnvironmentService>(), users,
            Substitute.For<IFaceIDService>(), Substitute.For<IPrincipalResolver>(), Substitute.For<ITokenRevocationService>(),
            Substitute.For<ISignInGate>());

        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = "Bearer " + bearer;
        await handler.InitializeAsync(new AuthenticationScheme("Bearer", null, typeof(JwtAuthenticationHandler)), context);
        return (await handler.AuthenticateAsync(), context);
    }

    /// <summary>[R] Neither a failure nor a 401 or challenge on the response: the token's own handler answers for it.</summary>
    [Theory]
    [InlineData("nrk_0123456789abcdef_not-a-jwt-secret")]
    [InlineData("scim_not-a-jwt-secret")]
    public async Task TestATokenOfAnotherSchemeIsLeftToItsOwnHandler(string bearer)
    {
        var (result, context) = await AuthenticateAsync(bearer);

        Assert.True(result.None, result.Failure?.Message);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.False(context.Response.Headers.ContainsKey("WWW-Authenticate"));
    }

    /// <summary>Anything else that is not a valid JWT is still this handler's to refuse, as before.</summary>
    [Fact]
    public async Task TestAMalformedJwtIsStillRefused()
    {
        var (result, context) = await AuthenticateAsync("not-a-jwt");

        Assert.NotNull(result.Failure);
        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
    }
}
