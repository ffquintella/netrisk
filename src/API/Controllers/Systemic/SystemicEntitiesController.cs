using System.Text.Json;
using API.Security;
using Microsoft.AspNetCore.Mvc;
using Model.Entities;
using Model.Findings;
using ServerServices.Systemic;

namespace API.Controllers.Systemic;

/// <summary>
/// T588 (S77 D6 rows 1-6): entities for other systems. Reads need <c>asset</c> and <c>entities:read</c>; writes also
/// <c>entities_manage</c> and <c>entities:write</c>. Everything is scoped to the caller's effective entity scope, which
/// the service reads; an id outside it answers exactly as a missing one.
/// </summary>
[Route("Systemic/v1/Entities")]
[PermissionAuthorize("asset")]
public sealed class SystemicEntitiesController(ISystemicEntitiesService entities) : SystemicControllerBase
{
    [HttpGet]
    [RequireApiScope(ApiTokenScopes.EntitiesRead)]
    public Task<IActionResult> List([FromQuery] string? type = null, [FromQuery] int? parentId = null,
        [FromQuery] string? q = null, [FromQuery] string? status = null, [FromQuery] DateTime? updatedSince = null,
        [FromQuery] string? sort = null, [FromQuery] int? page = null, [FromQuery] int? pageSize = null,
        [FromQuery] string? externalProvider = null, [FromQuery] string? externalId = null) =>
        Answer(async () => Paged(await entities.ListAsync(new SystemicEntityQuery(type, parentId, q, status, updatedSince,
            sort, page, pageSize, externalProvider, externalId))));

    [HttpGet("{id:int}")]
    [RequireApiScope(ApiTokenScopes.EntitiesRead)]
    public Task<IActionResult> Get(int id) =>
        Answer(async () =>
        {
            var detail = await entities.GetAsync(id);
            return WithEtag(detail, detail.Etag);
        });

    [HttpGet("{id:int}/Children")]
    [RequireApiScope(ApiTokenScopes.EntitiesRead)]
    public Task<IActionResult> Children(int id, [FromQuery] int? page = null, [FromQuery] int? pageSize = null) =>
        Answer(async () => Paged(await entities.ChildrenAsync(id, page, pageSize)));

    [HttpGet("Types")]
    [RequireApiScope(ApiTokenScopes.EntitiesRead)]
    public Task<IActionResult> Types() => Answer(async () => Ok(await entities.TypesAsync()));

    [HttpPost]
    [PermissionAuthorize(EntityPermissions.Manage)]
    [RequireApiScope(ApiTokenScopes.EntitiesWrite)]
    public Task<IActionResult> Create([FromBody] JsonElement body) =>
        Answer(async () =>
        {
            var detail = await entities.CreateAsync(ActorUserId(), body);
            Response.Headers.Location = $"/Systemic/v1/Entities/{detail.Summary.Id}";
            return WithEtag(detail, detail.Etag, StatusCodes.Status201Created);
        });

    [HttpPatch("{id:int}")]
    [PermissionAuthorize(EntityPermissions.Manage)]
    [RequireApiScope(ApiTokenScopes.EntitiesWrite)]
    public Task<IActionResult> Update(int id, [FromBody] JsonElement body) =>
        Answer(async () =>
        {
            var detail = await entities.UpdateAsync(ActorUserId(), id, IfMatch(), body);
            return WithEtag(detail, detail.Etag);
        });

    /// <summary>
    /// T681 (S82 D1.5): the idempotent upsert of an external register. Creates (201) the entity no one has this identity
    /// for, or updates (200, <c>If-Match</c> required) the one in scope that has it; one outside the scope is 404. The id
    /// is a catch-all, so an id holding <c>/</c> is sent as is; the service validates both segments before any lookup.
    /// </summary>
    [HttpPut("by-external/{provider}/{**externalId}")]
    [PermissionAuthorize(EntityPermissions.Manage)]
    [RequireApiScope(ApiTokenScopes.EntitiesWrite)]
    public Task<IActionResult> UpsertByExternal(string provider, string externalId, [FromBody] JsonElement body) =>
        Answer(async () =>
        {
            var (detail, created) = await entities.UpsertByExternalAsync(ActorUserId(), provider, externalId, IfMatch(),
                IfNoneMatch(), body);
            if (!created) return WithEtag(detail, detail.Etag);
            Response.Headers.Location = $"/Systemic/v1/Entities/{detail.Summary.Id}";
            return WithEtag(detail, detail.Etag, StatusCodes.Status201Created);
        });
}
