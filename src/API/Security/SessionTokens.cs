using System;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using ServerServices.Interfaces;
using ServerServices.Services;

namespace API.Security;

/// <summary>A session JWT as issued: the token, and the two facts revocation needs.</summary>
public sealed record IssuedSessionToken(string Token, string Jti, DateTime ExpiresAtUtc);

/// <summary>
/// The one place a session JWT is minted: <c>AuthenticationController</c> (password, renewal, SSO) and the key sign-in
/// (S60) call it, so the claims, issuer, audience and lifetime cannot drift between them. Unchanged from the controller's
/// former private method; only moved.
/// </summary>
public static class SessionTokens
{
    public static IssuedSessionToken Issue(IConfiguration configuration, IEnvironmentService environment, ILogger logger,
        string username)
    {
        var symmetricKey = Convert.FromBase64String(environment.ServerSecretToken);
        var tokenHandler = new JwtSecurityTokenHandler();
        var jti = Guid.NewGuid().ToString();

        var now = DateTime.UtcNow;
        var expires = now.AddMinutes(ResolveLifetimeMinutes(configuration, logger));
        var tokenDescriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.Name, username),
                // Track 8 (NR-2026-028): the revocation key. POST /Sessions/Logout records it in `revoked_tokens`.
                new Claim(JwtRegisteredClaimNames.Jti, jti)
            }),

            // Track 7 milestone 7.3.2: named so the validator can insist on them (see JwtDefaults).
            Issuer = configuration["JWT:Issuer"] ?? JwtDefaults.Issuer,
            Audience = configuration["JWT:Audience"] ?? JwtDefaults.Audience,

            IssuedAt = now,
            NotBefore = now,
            Expires = expires,

            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(symmetricKey),
                SecurityAlgorithms.HmacSha256Signature)
        };

        var token = tokenHandler.WriteToken(tokenHandler.CreateToken(tokenDescriptor));
        return new IssuedSessionToken(token, jti, expires);
    }

    /// <summary>
    /// The access-token lifetime, in minutes: the configured value, an hour by default, and never more than a day,
    /// because a longer value is a mistake rather than a policy.
    /// </summary>
    public static int ResolveLifetimeMinutes(IConfiguration configuration, ILogger logger)
    {
        var configured = configuration["JWT:Timeout"];

        if (!int.TryParse(configured, out var minutes) || minutes <= 0)
        {
            if (!string.IsNullOrWhiteSpace(configured))
                logger.LogWarning("JWT:Timeout '{Configured}' is not a positive number of minutes; "
                                  + "using {Default}", configured, JwtDefaults.TimeoutMinutes);
            return JwtDefaults.TimeoutMinutes;
        }

        if (minutes > JwtDefaults.MaxTimeoutMinutes)
        {
            logger.LogWarning("JWT:Timeout of {Configured} minutes exceeds the {Max}-minute ceiling; "
                              + "clamping", minutes, JwtDefaults.MaxTimeoutMinutes);
            return JwtDefaults.MaxTimeoutMinutes;
        }

        return minutes;
    }

    /// <summary>
    /// The jti and expiry of the bearer token on this request, or null for Basic or a token without a jti. Read unvalidated:
    /// the authentication handler already validated it to get this far.
    /// </summary>
    public static RequesterSession? ReadBearer(HttpContext? context)
    {
        var header = context?.Request.Headers.Authorization.ToString();
        if (string.IsNullOrWhiteSpace(header) || !header.StartsWith("bearer ", StringComparison.OrdinalIgnoreCase))
            return null;

        try
        {
            var token = new JwtSecurityTokenHandler().ReadJwtToken(header["Bearer ".Length..].Trim());
            var jti = string.IsNullOrWhiteSpace(token.Id)
                ? token.Claims.FirstOrDefault(c => c.Type == JwtRegisteredClaimNames.Jti)?.Value
                : token.Id;
            return string.IsNullOrWhiteSpace(jti) ? null : new RequesterSession(jti, token.ValidTo);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
