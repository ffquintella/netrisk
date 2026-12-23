using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using API.Security;
using DAL.Entities;
using DAL.Enums;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Model.Exceptions;
using Model.Findings;
using Model.Plugins;
using ServerServices.Findings;
using ServerServices.Interfaces;
using ILogger = Serilog.ILogger;

namespace API.Controllers;

/// <summary>
/// Issue, list and revoke scoped CI API tokens (Track 3 milestone 3.5.1).
///
/// Administration only, and closed to API tokens themselves: a pipeline credential that can mint
/// further credentials defeats the point of scoping it. The scope filter with no scopes is how that
/// is expressed.
/// </summary>
[PermissionAuthorize("configuration")]
[RequireApiScope]
[ApiController]
[Route("[controller]")]
public class ApiTokensController(
    ILogger logger,
    IHttpContextAccessor httpContextAccessor,
    IUsersService usersService,
    IApiTokensService tokensService,
    IPluginSyncCredentialService pluginSyncCredential)
    : ApiBaseController(logger, httpContextAccessor, usersService)
{
    /// <summary>
    /// Tokens, newest first. No secret is included — none is stored, so there is nothing to leak
    /// here even by accident.
    /// </summary>
    [HttpGet]
    [Route("")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<ApiTokenView>))]
    public async Task<ActionResult<List<ApiTokenView>>> GetAll([FromQuery] bool includeRevoked = false,
        [FromQuery] int? userId = null, [FromQuery] ApiTokenState? state = null)
    {
        var user = GetUser();

        try
        {
            // T590 (S77 D8): the owner and state filters; a state, given, decides alone whether revoked tokens are in.
            var tokens = await tokensService.ListAsync(new ApiTokenListFilter
                { OwnerId = userId, State = state, IncludeRevoked = includeRevoked });
            Logger.Information("User:{User} listed API tokens (owner {Owner}, state {State})", user.Value, userId, state);
            return Ok(tokens.Select(ApiTokenView.From).ToList());
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Unknown error listing API tokens");
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    [HttpGet]
    [Route("scopes")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(string[]))]
    public ActionResult<string[]> GetScopes()
    {
        GetUser();
        return Ok(ApiTokenScopes.All);
    }

    /// <summary>
    /// Issues a token. The response carries the secret, once and only once: it is stored hashed and
    /// there is no endpoint that can show it again.
    /// </summary>
    [HttpPost]
    [Route("")]
    [ProducesResponseType(StatusCodes.Status201Created, Type = typeof(IssuedApiToken))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<IssuedApiToken>> Issue([FromBody] ApiTokenIssueRequest request)
    {
        var user = GetUser();

        if (request == null) return BadRequest("A token request is required.");

        try
        {
            // Defaults to acting as the requesting user. Naming another user is allowed — a shared
            // service account is the usual arrangement — but it is an explicit choice, not the
            // default, because a token silently acting as somebody else is a confusing audit trail.
            // Whom the caller may name is the service's rule (T583, S77 G3); this only maps its answer.
            var actsAs = request.ActsAsUserId ?? user.Value;

            var issued = await tokensService.IssueRequestedAsync(user.Value, request.ActsAsUserId,
                request.Name ?? string.Empty, request.Scopes ?? string.Empty, request.ExpiresAt, request.EntityId,
                request.RateLimitPerMinute, request.Permissions, request.AllowedNetworks);

            Logger.Information("User:{User} issued API token {KeyId} acting as user {ActsAs}",
                user.Value, issued.KeyId, actsAs);

            return Created($"ApiTokens/{issued.Id}", issued);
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
            Logger.Error(ex, "Unknown error issuing an API token");
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    /// <summary>One token, with the permissions it carries now and those dormant (T590, S77 D8).</summary>
    [HttpGet]
    [Route("{id:int}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ApiTokenView))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiTokenView>> GetOne(int id)
    {
        GetUser();

        try
        {
            return Ok(ApiTokenView.From(await tokensService.GetRecordAsync(id)));
        }
        catch (DataNotFoundException)
        {
            return NotFound();
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Unknown error reading API token {Id}", id);
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    /// <summary>The scope catalogue (S77 D2, D8) without the system-provisioned sync scope.</summary>
    [HttpGet]
    [Route("scope-catalog")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<ApiTokenScopeDefinition>))]
    public ActionResult<List<ApiTokenScopeDefinition>> GetScopeCatalog()
    {
        GetUser();
        return Ok(ApiTokenResults.ScopeCatalog());
    }

    /// <summary>What the caller may delegate to a token acting as <paramref name="userId"/>, themselves when omitted (T590).</summary>
    [HttpGet]
    [Route("delegable")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ApiTokenDelegable))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<ApiTokenDelegable>> GetDelegable([FromQuery] int? userId = null)
    {
        var user = GetUser();

        try
        {
            return Ok(await tokensService.GetDelegableAsync(user.Value, userId));
        }
        catch (ApiTokenIssuanceRefusedException ex)
        {
            return ApiTokenResults.Refused(this, ex);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Unknown error reading what may be delegated to user {Owner}", userId);
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    /// <summary>
    /// Rotates any token (T590, S77 D7): the answer carries the new secret, once, and when the old one stops working.
    /// Issuance's rules apply with the caller as issuer, so a token of a more privileged owner is refused as issuing is.
    /// </summary>
    [HttpPost]
    [Route("{id:int}/rotate")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(IssuedApiToken))]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<IssuedApiToken>> Rotate(int id)
    {
        var user = GetUser();

        try
        {
            var rotated = await tokensService.RotateAsync(id, user.Value);
            Logger.Information("User:{User} rotated API token {Id} into {KeyId}", user.Value, id, rotated.KeyId);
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
            Logger.Error(ex, "Unknown error rotating API token {Id}", id);
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    /// <summary>Revokes a token, immediately and irreversibly.</summary>
    [HttpPost]
    [Route("{id:int}/revoke")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ApiTokenView))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiTokenView>> Revoke(int id,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)]
        ApiTokenRevokeRequest? request = null)
    {
        var user = GetUser();

        try
        {
            var revoked = await tokensService.RevokeAsync(id, user.Value,
                request?.Reason ?? ApiTokenRevocationReason.Manual);
            Logger.Information("User:{User} revoked API token {KeyId}", user.Value, revoked.KeyId);

            var view = ApiTokenView.From(revoked);
            if (await IsCurrentPluginSyncTokenAsync(id))
            {
                // S57 Q1: a revocation of the sync token is a forced rotation, and is said so rather than left silent.
                view.Note = PluginSyncToken.RevokedNote;
                Logger.Warning("User:{User} revoked API token {KeyId}: {Note}", user.Value, revoked.KeyId, view.Note);
            }

            return Ok(view);
        }
        catch (DataNotFoundException)
        {
            return NotFound();
        }
        catch (InvalidParameterException ex)
        {
            return ApiTokenResults.Invalid(this, ex);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Unknown error revoking API token {Id}", id);
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    /// <summary>
    /// Replaces any token's allowed networks (T596, S77 D7): <c>{ "allowedNetworks": [ … ] }</c>, <c>[]</c> for no
    /// restriction. Widening a more privileged owner's token is refused as issuing for them is; narrowing never is.
    /// </summary>
    [HttpPut]
    [Route("{id:int}/allowed-networks")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ApiTokenView))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiTokenView>> SetAllowedNetworks(int id, [FromBody] System.Text.Json.JsonElement body)
    {
        var user = GetUser();
        if (ApiTokenResults.ReadAllowedNetworks(this, body, out var networks) is { } invalid) return invalid;

        try
        {
            var record = await tokensService.SetAllowedNetworksAsync(id, user.Value, networks);
            Logger.Information("User:{User} set the allowed networks of API token {KeyId}", user.Value, record.Token.KeyId);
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
            Logger.Error(ex, "Unknown error setting the allowed networks of API token {Id}", id);
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    /// <summary>Whether <paramref name="id"/> is the token <c>plugins_sync_token_state</c> names; false when unreadable.</summary>
    private async Task<bool> IsCurrentPluginSyncTokenAsync(int id)
    {
        try
        {
            return (await pluginSyncCredential.ReadStateAsync())?.TokenId == id;
        }
        catch (Exception ex)
        {
            Logger.Warning("Could not read the plugin-sync token state after revoking API token {Id}: {Message}", id,
                ex.Message);
            return false;
        }
    }
}

/// <summary>The answers both token controllers give, so a refusal reads the same from either (T590).</summary>
internal static class ApiTokenResults
{
    /// <summary>A rule's refusal: its status and <c>{ error, message }</c>; which key or entity refused is only logged.</summary>
    public static ObjectResult Refused(ControllerBase controller, ApiTokenIssuanceRefusedException ex) =>
        controller.StatusCode(ex.StatusCode, new { error = ex.Error, message = ex.Message });

    public static BadRequestObjectResult Invalid(ControllerBase controller, InvalidParameterException ex) =>
        controller.BadRequest(new { error = "invalid_parameter", ex.ParameterName, ex.Message });

    /// <summary>The D2 table a person chooses from: every scope but the system-provisioned sync one.</summary>
    public static List<ApiTokenScopeDefinition> ScopeCatalog() =>
        ApiTokenScopeCatalog.Entries.Where(e => e.Name != ApiTokenScopes.PluginsSync).ToList();

    /// <summary>The one field a network change takes (T596).</summary>
    public const string AllowedNetworksField = "allowedNetworks";

    /// <summary>
    /// Reads a network change strictly (T596): an object whose only field is <c>allowedNetworks</c>, an array of strings,
    /// present and not null (so a client cannot clear a list by omission). At most one entry past the limit is read, so the
    /// service refuses an oversized list without this walking it. Null when the body is acceptable, else the 400.
    /// </summary>
    public static ObjectResult? ReadAllowedNetworks(ControllerBase controller, System.Text.Json.JsonElement body,
        out List<string?> networks)
    {
        networks = [];
        if (body.ValueKind != System.Text.Json.JsonValueKind.Object)
            return controller.BadRequest(new { error = "invalid_body", message = "The body must be a JSON object." });

        System.Text.Json.JsonElement? list = null;
        foreach (var field in body.EnumerateObject())
        {
            if (!string.Equals(field.Name, AllowedNetworksField, StringComparison.OrdinalIgnoreCase))
                return controller.BadRequest(new
                {
                    error = "unknown_field", field = field.Name.Length <= 64 ? field.Name : field.Name[..64],
                    message = $"The body takes only {AllowedNetworksField}."
                });
            list = field.Value;
        }

        if (list is not { ValueKind: System.Text.Json.JsonValueKind.Array } array)
            return controller.BadRequest(new
            {
                error = "invalid_body",
                message = $"{AllowedNetworksField} is required: an array of addresses and CIDR ranges, or [] for no restriction."
            });

        foreach (var entry in array.EnumerateArray())
        {
            if (entry.ValueKind != System.Text.Json.JsonValueKind.String)
                return controller.BadRequest(new { error = "invalid_body", message = "Each allowed network is a string." });
            networks.Add(entry.GetString());
            if (networks.Count > ApiTokenNetworks.MaxEntries) break;
        }

        return null;
    }
}

/// <summary>What the caller asks for when issuing a token.</summary>
public class ApiTokenIssueRequest
{
    public string? Name { get; set; }

    /// <summary>Comma-separated scopes. At least one is required.</summary>
    public string? Scopes { get; set; }

    /// <summary>The user the token acts as. Defaults to the caller.</summary>
    public int? ActsAsUserId { get; set; }

    public DateTime? ExpiresAt { get; set; }

    /// <summary>Binds the token to one entity's data (Track 2.3).</summary>
    public int? EntityId { get; set; }

    public int? RateLimitPerMinute { get; set; }

    /// <summary>
    /// The permission keys the token may use (T584, S77 D3): it then carries, on every request, those of them its owner
    /// still holds, and is confined to the actions declaring one of its scopes. Each must be held by both the caller and
    /// the owner, used by a chosen scope, and every key a chosen scope requires must be listed (T587). Omitted (an older
    /// desktop), the token is delegated its scopes' required keys, never every permission of its owner.
    /// </summary>
    public string[]? Permissions { get; set; }

    /// <summary>
    /// T596: the client networks the token is accepted from — addresses and CIDR ranges, at most 20. Omitted or empty, the
    /// token is accepted from anywhere, as before.
    /// </summary>
    public string[]? AllowedNetworks { get; set; }
}

/// <summary>
/// An optional revocation body (S77 D8, T590): why. An older desktop sends none and the reason is
/// <see cref="ApiTokenRevocationReason.Manual"/>. <see cref="ApiTokenRevocationReason.Rotated"/> is the rotation's own.
/// </summary>
public class ApiTokenRevokeRequest
{
    public ApiTokenRevocationReason? Reason { get; set; }
}

/// <summary>
/// A token as shown in a list. A projection rather than the entity so the hash never leaves the
/// server — serialising <see cref="ApiToken"/> directly would put <c>secret_hash</c> on the wire.
/// </summary>
public class ApiTokenView
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string KeyId { get; set; } = string.Empty;

    public string[] Scopes { get; set; } = [];

    public DateTime CreatedAt { get; set; }

    public DateTime? ExpiresAt { get; set; }

    public DateTime? LastUsedAt { get; set; }

    public DateTime? RevokedAt { get; set; }

    public int? EntityId { get; set; }

    public int UserId { get; set; }

    public string? UserName { get; set; }

    public int? RateLimitPerMinute { get; set; }

    public bool IsUsable { get; set; }

    /// <summary>Set when the token is the auto-provisioned plugin-sync token, which the API replaces (S57 Q1).</summary>
    public string? Note { get; set; }

    // --- S77 D8 (T590): additive, so an older desktop ignores them ------------------------------------------------------

    public string? UserLogin { get; set; }

    public int? CreatedById { get; set; }

    public string? CreatedByLogin { get; set; }

    /// <summary>True for a legacy token, which carries every permission of its owner.</summary>
    public bool InheritsUserPermissions { get; set; }

    public string[] DelegatedPermissions { get; set; } = [];

    /// <summary>The keys the token carries now; null when the view was built without its owner's live keys.</summary>
    public string[]? EffectivePermissions { get; set; }

    /// <summary>Delegated keys the owner no longer holds; null when the view was built without its owner's live keys.</summary>
    public string[]? DormantPermissions { get; set; }

    public string? EntityName { get; set; }

    public bool IsEntityBound { get; set; }

    /// <summary>Null when the view was built from the row alone (a revocation's answer); every list sets it.</summary>
    public ApiTokenState? State { get; set; }

    public int? ReplacesTokenId { get; set; }

    public int? ReplacedByTokenId { get; set; }

    public ApiTokenRevocationReason? RevocationReason { get; set; }

    public string? LastUsedIp { get; set; }

    /// <summary>T596: the networks the token is accepted from, normalised; empty is no restriction.</summary>
    public string[] AllowedNetworks { get; set; } = [];

    public static ApiTokenView From(ApiToken token) => new()
    {
        Id = token.Id,
        Name = token.Name,
        KeyId = token.KeyId,
        Scopes = ApiTokenScopes.Parse(token.Scopes),
        CreatedAt = token.CreatedAt,
        ExpiresAt = token.ExpiresAt,
        LastUsedAt = token.LastUsedAt,
        RevokedAt = token.RevokedAt,
        EntityId = token.EntityId,
        UserId = token.UserId,
        UserName = token.User?.Name,
        UserLogin = token.User?.Login,
        CreatedById = token.CreatedById,
        CreatedByLogin = token.CreatedBy?.Login,
        RateLimitPerMinute = token.RateLimitPerMinute,
        IsUsable = token.IsUsable(DateTime.UtcNow),
        InheritsUserPermissions = token.InheritsUserPermissions,
        DelegatedPermissions = token.InheritsUserPermissions
            ? []
            : token.Permissions.Select(p => p.Permission?.Key).OfType<string>().Order(StringComparer.Ordinal).ToArray(),
        IsEntityBound = token.IsEntityBound,
        ReplacesTokenId = token.ReplacesTokenId,
        RevocationReason = token.RevocationReason,
        LastUsedIp = token.LastUsedIp,
        AllowedNetworks = ApiTokenNetworks.ToDisplay(token.AllowedNetworks).ToArray()
    };

    /// <summary>A list's or a detail's view: the row's fields, with the state and what the token carries now.</summary>
    public static ApiTokenView From(ServerServices.Findings.ApiTokenRecord record)
    {
        var view = From(record.Token);
        view.State = record.State;
        view.DelegatedPermissions = record.DelegatedPermissions.ToArray();
        view.EffectivePermissions = record.EffectivePermissions.ToArray();
        view.DormantPermissions = record.DormantPermissions.ToArray();
        view.ReplacedByTokenId = record.ReplacedByTokenId;
        view.EntityName = record.EntityName;
        return view;
    }
}
