using API.Security;
using DAL.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Model.Entities;
using Model.Exceptions;
using ServerServices.Interfaces;
using ILogger = Serilog.ILogger;

namespace API.Controllers;

/// <summary>
/// Documentation files of a business process (T504). Reading follows who may see the entity: any valid user whose
/// entity scope holds it. Writing follows who may edit it: <c>entities_manage</c> here and the scope in the service.
/// Content is downloaded through <c>GET /Files/{uniqueName}</c>; the generic <c>/Files</c> write routes refuse these
/// files, so these are the only routes that create or delete them.
/// </summary>
[ApiController]
[Authorize(Policy = "RequireValidUser")]
[Route("Entities/{entityId:int}/Documents")]
public class EntityDocumentsController(
    ILogger logger,
    IHttpContextAccessor httpContextAccessor,
    IUsersService usersService,
    IEntityDocumentsService documents)
    : ApiBaseController(logger, httpContextAccessor, usersService)
{
    /// <summary>Every document of the process, oldest first. Never the content.</summary>
    [HttpGet]
    [Route("")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<EntityDocument>))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<List<EntityDocument>>> GetDocuments(int entityId)
    {
        var user = GetUser();

        try
        {
            var list = await documents.GetDocumentsAsync(entityId);
            Logger.Information("User:{User} listed the documents of entity {Entity}", user.Value, entityId);
            return Ok(list);
        }
        catch (Exception ex)
        {
            return Fail(ex, $"listing the documents of entity {entityId}");
        }
    }

    /// <summary>Completes an upload staged through <c>POST /Files/local/chunk</c> as a document of the process.</summary>
    [HttpPost]
    [PermissionAuthorize(EntityPermissions.Manage)]
    [Route("")]
    [ProducesResponseType(StatusCodes.Status201Created, Type = typeof(EntityDocument))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<EntityDocument>> AttachDocument(int entityId,
        [FromBody] EntityDocumentUploadRequest? request)
    {
        var user = GetUser();

        if (request is null)
            return BadRequest(new { error = "invalid_parameter", ParameterName = "request",
                Message = "The upload description is missing." });

        try
        {
            var created = await documents.AttachDocumentAsync(entityId, request, user);
            return Created($"Files/{created.UniqueName}", created);
        }
        catch (Exception ex)
        {
            return Fail(ex, $"attaching a document to entity {entityId}");
        }
    }

    /// <summary>Deletes one document of the process.</summary>
    [HttpDelete]
    [PermissionAuthorize(EntityPermissions.Manage)]
    [Route("{uniqueName}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> DeleteDocument(int entityId, string uniqueName)
    {
        var user = GetUser();

        try
        {
            await documents.DeleteDocumentAsync(entityId, uniqueName, user);
            return Ok();
        }
        catch (Exception ex)
        {
            return Fail(ex, $"deleting a document of entity {entityId}");
        }
    }

    /// <summary>
    /// The domain exceptions onto status codes; anything else is logged and answered 500 with no detail. A missing
    /// entity or file is 404 whatever the reason — out of scope included.
    /// </summary>
    private ActionResult Fail(Exception exception, string operation)
    {
        switch (exception)
        {
            case InvalidParameterException ex:
                Logger.Warning("Refused {Operation}: invalid {Parameter}", operation, ex.ParameterName);
                return BadRequest(new { error = "invalid_parameter", ex.ParameterName, ex.Message });
            case DataNotFoundException:
                Logger.Warning("Refused {Operation}: not found in the caller's scope", operation);
                return NotFound();
            case RuleBrokenException ex:
                Logger.Warning("Refused {Operation}: {Rule}", operation, ex.RuleName);
                return Conflict(new { error = ex.RuleName, ex.Message });
            default:
                Logger.Error(exception, "Unknown error {Operation}", operation);
                return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }
}
