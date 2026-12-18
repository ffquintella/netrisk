using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Model.Exceptions;
using Model.Layouts;
using ServerServices.Interfaces;
using ILogger = Serilog.ILogger;

namespace API.Controllers;

/// <summary>
/// M71, T452 (S61 §8.1, §10) — the caller's own dashboard layouts. The user is always the token's: no route, query or
/// body carries a user id, so there is nothing to tamper with (no IDOR). Thin: the rules are
/// <see cref="IDashboardLayoutsService"/>'s and <c>DashboardLayoutValidator</c>'s. Refusals answer
/// <c>{ error, message }</c> with the S61 §7.3 code; the message never quotes the submitted layout.
/// </summary>
[ApiController]
[Authorize(Policy = "RequireValidUser")]
[Route("[controller]")]
public class DashboardLayoutsController(
    ILogger logger,
    IHttpContextAccessor httpContextAccessor,
    IUsersService usersService,
    IDashboardLayoutsService layouts)
    : ApiBaseController(logger, httpContextAccessor, usersService)
{
    /// <summary>The caller's layout: 200, or 204 when they have none (the client shows the default); 404 for an unknown key.</summary>
    [Authorize(Policy = "RequireValidUser")]
    [HttpGet]
    [Route("{key}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(DashboardLayoutDto))]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DashboardLayoutDto>> GetLayout(string key, CancellationToken ct = default)
    {
        var user = await GetUserAsync();

        try
        {
            var layout = await layouts.GetAsync(user.Value, key, ct);
            return layout is null ? NoContent() : Ok(layout);
        }
        catch (DataNotFoundException)
        {
            return NotFound();
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Unknown error reading dashboard layout {Key} of user {User}", key, user.Value);
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    /// <summary>
    /// Creates or replaces the caller's layout from a <see cref="DashboardLayoutSaveRequest"/> body of at most 32 KiB.
    /// The body is read here rather than bound, so its size is checked before it is buffered and its JSON is checked
    /// strictly (unknown properties refused) by the validator instead of being forgiven by the binder.
    /// 400 for a layout S61 §7.3 refuses, 409 <c>layout_stale</c> when the revision is not the current one.
    /// </summary>
    [Authorize(Policy = "RequireValidUser")]
    [HttpPut]
    [Route("{key}")]
    [Consumes("application/json")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(DashboardLayoutDto))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<DashboardLayoutDto>> SaveLayout(string key, CancellationToken ct = default)
    {
        var user = await GetUserAsync();

        // Before the body is read: an unknown dashboard is a 404 whatever is sent.
        if (!DashboardLayoutRules.IsKnownKey(key)) return NotFound();

        try
        {
            var body = await ReadBodyAsync(ct)
                       ?? throw new DashboardLayoutRefusedException(DashboardLayoutRules.LayoutTooLarge,
                           $"The layout is larger than {DashboardLayoutRules.MaxBodyBytes} bytes.");

            return Ok(await layouts.SaveAsync(user.Value, key, body, ct));
        }
        catch (DashboardLayoutRefusedException ex)
        {
            Logger.Warning("User:{User} save of dashboard layout {Key} refused: {Code}", user.Value, key, ex.Code);
            var refusal = new { error = ex.Code, message = ex.Message };
            return ex.IsStale ? Conflict(refusal) : BadRequest(refusal);
        }
        catch (DataNotFoundException)
        {
            return NotFound();
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Unknown error saving dashboard layout {Key} of user {User}", key, user.Value);
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    /// <summary>Deletes the caller's layout so the default applies again: 204 whether or not there was one; 404 for an unknown key.</summary>
    [Authorize(Policy = "RequireValidUser")]
    [HttpDelete]
    [Route("{key}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> ResetLayout(string key, CancellationToken ct = default)
    {
        var user = await GetUserAsync();

        try
        {
            await layouts.ResetAsync(user.Value, key, ct);
            return NoContent();
        }
        catch (DataNotFoundException)
        {
            return NotFound();
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Unknown error resetting dashboard layout {Key} of user {User}", key, user.Value);
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    /// <summary>
    /// The request body, or null when it exceeds <see cref="DashboardLayoutRules.MaxBodyBytes"/>: refused from the
    /// declared length when there is one, and otherwise by reading at most one byte past the limit — the rest is never
    /// buffered.
    /// </summary>
    private async Task<byte[]?> ReadBodyAsync(CancellationToken ct)
    {
        var request = HttpContext.Request;
        if (request.ContentLength > DashboardLayoutRules.MaxBodyBytes) return null;

        var buffer = new byte[DashboardLayoutRules.MaxBodyBytes + 1];
        var total = 0;
        int read;
        while (total < buffer.Length && (read = await request.Body.ReadAsync(buffer.AsMemory(total), ct)) > 0)
            total += read;

        return total > DashboardLayoutRules.MaxBodyBytes ? null : buffer[..total];
    }
}
