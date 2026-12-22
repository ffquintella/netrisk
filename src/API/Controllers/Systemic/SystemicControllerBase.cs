using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Model.Systemic;
using ServerServices.Systemic;

namespace API.Controllers.Systemic;

/// <summary>
/// The common answer of the <c>/Systemic/v1</c> controllers (S77 D6): a <see cref="SystemicRequestException"/> becomes
/// <c>{ error, message }</c> with its status (and the current <c>ETag</c> on a 412), and a read carries its <c>ETag</c>.
/// Anything else propagates to the API's own error handling, so no stack trace reaches the caller from here.
/// </summary>
[ApiController]
public abstract class SystemicControllerBase : ControllerBase
{
    protected async Task<IActionResult> Answer(Func<Task<IActionResult>> action)
    {
        try
        {
            return await action();
        }
        catch (SystemicRequestException refused)
        {
            if (refused.CurrentEtag is { } etag) Response.Headers.ETag = etag;
            return new ObjectResult(new SystemicError(refused.Error, refused.Message)) { StatusCode = refused.Status };
        }
    }

    protected IActionResult WithEtag(object value, string etag, int status = StatusCodes.Status200OK)
    {
        Response.Headers.ETag = etag;
        return new ObjectResult(value) { StatusCode = status };
    }

    protected IActionResult Paged<T>(SystemicPage<T> page)
    {
        Response.Headers["X-Total-Count"] = page.Total.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Ok(page);
    }

    /// <summary>The caller's user id: every authentication path (JWT, Basic, API token) sets <see cref="ClaimTypes.Sid"/>.</summary>
    protected int ActorUserId() =>
        int.TryParse(User.FindFirst(ClaimTypes.Sid)?.Value, out var id) ? id : 0;

    protected string? IfMatch() => Request.Headers.IfMatch.Count == 0 ? null : Request.Headers.IfMatch.ToString();
}
