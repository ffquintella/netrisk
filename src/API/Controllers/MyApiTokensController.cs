using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using API.Security;
using DAL.Enums;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Model.Exceptions;
using Model.Findings;
using ServerServices.Findings;
using ServerServices.Interfaces;
using ILogger = Serilog.ILogger;

namespace API.Controllers;

/// <summary>
/// Self-service API tokens (S77 D8, T590): a holder of <c>api_tokens_own</c> lists, issues, rotates and revokes the tokens
/// acting as themselves, those issued on their behalf included. A token acting as anybody else answers 404, as a missing
/// one does. Closed to API tokens, like the administration: no token mints or manages tokens.
/// </summary>
[PermissionAuthorize(ApiTokenPolicy.OwnTokensPermission)]
[RequireApiScope]
[ApiController]
[Route("ApiTokens/mine")]
public class MyApiTokensController(
    ILogger logger,
    IHttpContextAccessor httpContextAccessor,
    IUsersService usersService,
    IApiTokensService tokensService)
    : ApiBaseController(logger, httpContextAccessor, usersService)
{
    /// <summary>The fields a self-service request may carry; anything else, an owner or a rate limit first, is refused.</summary>
    public static readonly IReadOnlyList<string> IssueFields =
        ["name", "scopes", "expiresAt", "entityId", "permissions", ApiTokenResults.AllowedNetworksField];

    private static readonly JsonSerializerOptions ReadOptions = new(JsonSerializerDefaults.Web);

    /// <summary>The caller's tokens, newest first, issued by them or on their behalf.</summary>
    [HttpGet]
    [Route("")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<ApiTokenView>))]
    public async Task<ActionResult<List<ApiTokenView>>> GetMine([FromQuery] bool includeRevoked = false,
        [FromQuery] ApiTokenState? state = null)
    {
        var user = GetUser();

        try
        {
            var tokens = await tokensService.ListAsync(new ApiTokenListFilter
                { OwnerId = user.Value, State = state, IncludeRevoked = includeRevoked });
            return Ok(tokens.Select(ApiTokenView.From).ToList());
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Unknown error listing the API tokens of user {User}", user.Value);
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    [HttpGet]
    [Route("{id:int}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ApiTokenView))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiTokenView>> GetOne(int id)
    {
        var user = GetUser();

        try
        {
            return Ok(ApiTokenView.From(await tokensService.GetRecordAsync(id, user.Value)));
        }
        catch (DataNotFoundException)
        {
            return NotFound();
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Unknown error reading API token {Id} for user {User}", id, user.Value);
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    /// <summary>The caller's delegable keys and whether global scope is offered.</summary>
    [HttpGet]
    [Route("delegable")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ApiTokenDelegable))]
    public async Task<ActionResult<ApiTokenDelegable>> GetDelegable()
    {
        var user = GetUser();

        try
        {
            return Ok(await tokensService.GetDelegableAsync(user.Value));
        }
        catch (ApiTokenIssuanceRefusedException ex)
        {
            return ApiTokenResults.Refused(this, ex);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Unknown error reading what user {User} may delegate", user.Value);
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    /// <summary>The scope catalogue the issue dialog chooses from, as the administration serves it.</summary>
    [HttpGet]
    [Route("scope-catalog")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<ApiTokenScopeDefinition>))]
    public ActionResult<List<ApiTokenScopeDefinition>> GetScopeCatalog()
    {
        GetUser();
        return Ok(ApiTokenResults.ScopeCatalog());
    }

    /// <summary>
    /// Issues a token acting as the caller. The body is read strictly: an <c>actsAsUserId</c>, a <c>rateLimitPerMinute</c>
    /// or any other field outside <see cref="IssueFields"/> is 400 <c>unknown_field</c>, and nothing is written.
    /// </summary>
    [HttpPost]
    [Route("")]
    [ProducesResponseType(StatusCodes.Status201Created, Type = typeof(IssuedApiToken))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<IssuedApiToken>> Issue([FromBody] JsonElement body)
    {
        var user = GetUser();

        if (body.ValueKind != JsonValueKind.Object)
            return BadRequest(new { error = "invalid_body", message = "The body must be a JSON object." });

        foreach (var field in body.EnumerateObject())
            if (!IssueFields.Contains(field.Name, StringComparer.OrdinalIgnoreCase))
                return BadRequest(new
                {
                    error = "unknown_field", field = field.Name.Length <= 64 ? field.Name : field.Name[..64],
                    message = $"A self-service token takes only {string.Join(", ", IssueFields)}; it always acts as you."
                });

        OwnTokenRequest? request;
        try
        {
            request = body.Deserialize<OwnTokenRequest>(ReadOptions);
        }
        catch (JsonException)
        {
            return BadRequest(new { error = "invalid_body", message = "A field of the request has the wrong type." });
        }

        if (request is null) return BadRequest(new { error = "invalid_body", message = "A token request is required." });

        try
        {
            var issued = await tokensService.IssueOwnAsync(user.Value, request.Name ?? string.Empty,
                request.Scopes ?? string.Empty, request.ExpiresAt, request.EntityId, request.Permissions,
                request.AllowedNetworks);
            Logger.Information("User:{User} issued their own API token {KeyId}", user.Value, issued.KeyId);
            return Created($"ApiTokens/mine/{issued.Id}", issued);
        }
        catch (ApiTokenIssuanceRefusedException ex)
        {
            return ApiTokenResults.Refused(this, ex);
        }
        catch (InvalidParameterException ex)
        {
            return ApiTokenResults.Invalid(this, ex);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Unknown error issuing an API token for user {User}", user.Value);
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    /// <summary>Rotates one of the caller's tokens: the new secret, once, and when the old one stops working.</summary>
    [HttpPost]
    [Route("{id:int}/rotate")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(IssuedApiToken))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<IssuedApiToken>> Rotate(int id)
    {
        var user = GetUser();

        try
        {
            var rotated = await tokensService.RotateAsync(id, user.Value, user.Value);
            Logger.Information("User:{User} rotated their API token {Id} into {KeyId}", user.Value, id, rotated.KeyId);
            return Ok(rotated);
        }
        catch (DataNotFoundException)
        {
            return NotFound();
        }
        catch (ApiTokenIssuanceRefusedException ex)
        {
            return ApiTokenResults.Refused(this, ex);
        }
        catch (InvalidParameterException ex)
        {
            return ApiTokenResults.Invalid(this, ex);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Unknown error rotating API token {Id} for user {User}", id, user.Value);
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    /// <summary>Revokes one of the caller's tokens, one issued on their behalf included, at once and for good.</summary>
    [HttpPost]
    [Route("{id:int}/revoke")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ApiTokenView))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiTokenView>> Revoke(int id)
    {
        var user = GetUser();

        try
        {
            var revoked = await tokensService.RevokeAsync(id, user.Value, ApiTokenRevocationReason.Manual, user.Value);
            Logger.Information("User:{User} revoked their API token {KeyId}", user.Value, revoked.KeyId);
            return Ok(ApiTokenView.From(revoked));
        }
        catch (DataNotFoundException)
        {
            return NotFound();
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Unknown error revoking API token {Id} for user {User}", id, user.Value);
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    /// <summary>
    /// Narrows one of the caller's tokens' allowed networks (T596): every entry must lie inside one the token already
    /// accepts, and a list is never emptied — widening is 403 <c>allowed_networks_widened</c>, for an administrator to do.
    /// </summary>
    [HttpPut]
    [Route("{id:int}/allowed-networks")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ApiTokenView))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiTokenView>> SetAllowedNetworks(int id, [FromBody] JsonElement body)
    {
        var user = GetUser();
        if (ApiTokenResults.ReadAllowedNetworks(this, body, out var networks) is { } invalid) return invalid;

        try
        {
            var record = await tokensService.SetAllowedNetworksAsync(id, user.Value, networks, user.Value);
            Logger.Information("User:{User} narrowed the allowed networks of their API token {KeyId}", user.Value,
                record.Token.KeyId);
            return Ok(ApiTokenView.From(record));
        }
        catch (DataNotFoundException)
        {
            return NotFound();
        }
        catch (ApiTokenIssuanceRefusedException ex)
        {
            return ApiTokenResults.Refused(this, ex);
        }
        catch (InvalidParameterException ex)
        {
            return ApiTokenResults.Invalid(this, ex);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Unknown error setting the allowed networks of API token {Id} for user {User}", id, user.Value);
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    /// <summary>A self-service request: no owner, no rate limit — fields the body is checked not to carry.</summary>
    public sealed class OwnTokenRequest
    {
        public string? Name { get; set; }

        public string? Scopes { get; set; }

        public DateTime? ExpiresAt { get; set; }

        public int? EntityId { get; set; }

        public string[]? Permissions { get; set; }

        /// <summary>T596: the networks the token is accepted from; omitted or empty, anywhere.</summary>
        public string[]? AllowedNetworks { get; set; }
    }
}
