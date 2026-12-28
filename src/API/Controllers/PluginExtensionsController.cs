using System.Globalization;
using API.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Model.Exceptions;
using Model.Plugins;
using ServerServices.Integrations.Connectors;
using ServerServices.Interfaces;
using ServerServices.Plugins.Extensions;
using ILogger = Serilog.ILogger;

namespace API.Controllers;

/// <summary>
/// The plugins' navigation items, windows and window data (S79 D4, T615, T616). Any signed-in user may ask: what each is
/// answered is decided by the plugin's grants and that user's own permissions, in <see cref="IPluginExtensionService"/>.
/// The bare <see cref="RequireApiScopeAttribute"/> refuses every API token: a window is something a person looks at.
/// </summary>
[Authorize(Policy = "RequireValidUser")]
[RequireApiScope]
[ApiController]
[Route("[controller]")]
public class PluginExtensionsController(
    ILogger logger,
    IHttpContextAccessor httpContextAccessor,
    IUsersService usersService,
    IPluginExtensionService extensions)
    : ApiBaseController(logger, httpContextAccessor, usersService)
{
    /// <summary>More than every declared parameter and filter of a window can need.</summary>
    private const int MaxQueryBodyBytes = 64 * 1024;

    /// <summary>The navigation items and windows the caller is offered, in the caller's language.</summary>
    [HttpGet]
    [Route("ui")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(PluginUiCatalogView))]
    public async Task<ActionResult<PluginUiCatalogView>> Ui() => Ok(await extensions.GetCatalogAsync(CallerCulture()));

    /// <summary>
    /// The data of one declared source. 200 also when the plugin failed, ran out of time or may not read what it needs:
    /// the result's <c>outcome</c> says so, in no words of the plugin's.
    /// </summary>
    [HttpPost]
    [Route("{pluginKey:maxlength(128)}/windows/{windowId:maxlength(32)}/sources/{sourceId:maxlength(32)}/query")]
    [RequestSizeLimit(MaxQueryBodyBytes)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(PluginQueryResultView))]
    [ProducesResponseType(StatusCodes.Status403Forbidden, Type = typeof(PluginQueryError))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(PluginQueryError))]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity, Type = typeof(PluginQueryError))]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests, Type = typeof(PluginQueryError))]
    public async Task<ActionResult<PluginQueryResultView>> Query(string pluginKey, string windowId, string sourceId,
        [FromBody] PluginQueryInput input)
    {
        try
        {
            return Ok(await extensions.QueryAsync(pluginKey, windowId, sourceId, input, CallerCulture()));
        }
        catch (PluginQueryRefusedException refused)
        {
            Logger.Warning("Plugin query refused: {Code}", refused.Code);
            if (refused.RetryAfter is { } wait)
                Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);

            return StatusCode(refused.Code switch
            {
                PluginQueryError.UnknownSource => StatusCodes.Status404NotFound,
                PluginQueryError.InvalidInput => StatusCodes.Status422UnprocessableEntity,
                PluginQueryError.RateLimited => StatusCodes.Status429TooManyRequests,
                _ => StatusCodes.Status403Forbidden
            }, new PluginQueryError { Code = refused.Code, Message = refused.Message });
        }
    }

    /// <summary>The culture the desktop asks for, when the runtime knows it, else the profile's language.</summary>
    private CultureInfo CallerCulture()
    {
        GetUser(); // sets the profile's language as the current one
        return ConnectorStrings.RequestCulture(Request.Headers.AcceptLanguage.ToString()) ?? CultureInfo.CurrentUICulture;
    }
}
