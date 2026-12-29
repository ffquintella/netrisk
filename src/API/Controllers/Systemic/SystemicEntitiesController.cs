using System.Text.Json;
using API.Security;
using Microsoft.AspNetCore.Mvc;
using Model.Entities;
using Model.Findings;
using Model.Systemic;
using ServerServices.Systemic;

namespace API.Controllers.Systemic;

/// <summary>
/// T588 (S77 D6 rows 1-6): entities for other systems. Reads need <c>asset</c> and <c>entities:read</c>; writes also
/// <c>entities_manage</c> and <c>entities:write</c>. Everything is scoped to the caller's effective entity scope, which
/// the service reads; an id outside it answers exactly as a missing one. T719 (S82 D10): a write that changes a parent
/// also needs <c>entities:move</c> from a token (<see cref="MayMove"/>); no action declares it, so it never admits a token
/// to a route on its own.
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
        [FromQuery] string? externalProvider = null, [FromQuery] string? externalId = null,
        [FromQuery(Name = "tag")] string[]? tags = null) =>
        Answer(async () => Paged(await entities.ListAsync(new SystemicEntityQuery(type, parentId, q, status, updatedSince,
            sort, page, pageSize, externalProvider, externalId, tags))));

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
            var detail = await entities.UpdateAsync(ActorUserId(), id, IfMatch(), body, MayMove(User));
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
                IfNoneMatch(), body, MayMove(User));
            if (!created) return WithEtag(detail, detail.Etag);
            Response.Headers.Location = $"/Systemic/v1/Entities/{detail.Summary.Id}";
            return WithEtag(detail, detail.Etag, StatusCodes.Status201Created);
        });

    /// <summary>
    /// T686 (S82 D4): names 1 to 5 existing people, by id, responsible for the entity — an idempotent addition under its own
    /// scope, <c>entities:links</c>, never <c>entities:write</c>. The answer is the entity's detail and each id named.
    /// </summary>
    [HttpPost("{id:int}/Responsible")]
    [PermissionAuthorize(EntityPermissions.Manage)]
    [RequireApiScope(ApiTokenScopes.EntitiesLinks)]
    public Task<IActionResult> AddResponsible(int id, [FromBody] JsonElement body) =>
        Links(() => entities.AddLinksAsync(ActorUserId(), id, SystemicLinkKind.Responsible, IfMatch(), body));

    /// <summary>T686: removes 1 to 5 people, each a repeated <c>personId</c> query value (proxies drop a DELETE body).</summary>
    [HttpDelete("{id:int}/Responsible")]
    [PermissionAuthorize(EntityPermissions.Manage)]
    [RequireApiScope(ApiTokenScopes.EntitiesLinks)]
    public Task<IActionResult> RemoveResponsible(int id, [FromQuery(Name = "personId")] string[]? personIds = null) =>
        Links(() => entities.RemoveLinksAsync(ActorUserId(), id, SystemicLinkKind.Responsible, IfMatch(), personIds));

    /// <summary>T687 (S82 D4): links 1 to 20 existing applications to a type whose configuration gives it one application link.</summary>
    [HttpPost("{id:int}/Applications")]
    [PermissionAuthorize(EntityPermissions.Manage)]
    [RequireApiScope(ApiTokenScopes.EntitiesLinks)]
    public Task<IActionResult> AddApplications(int id, [FromBody] JsonElement body) =>
        Links(() => entities.AddLinksAsync(ActorUserId(), id, SystemicLinkKind.Applications, IfMatch(), body));

    /// <summary>T687: unlinks 1 to 20 applications, each a repeated <c>applicationId</c> query value.</summary>
    [HttpDelete("{id:int}/Applications")]
    [PermissionAuthorize(EntityPermissions.Manage)]
    [RequireApiScope(ApiTokenScopes.EntitiesLinks)]
    public Task<IActionResult> RemoveApplications(int id,
        [FromQuery(Name = "applicationId")] string[]? applicationIds = null) =>
        Links(() => entities.RemoveLinksAsync(ActorUserId(), id, SystemicLinkKind.Applications, IfMatch(), applicationIds));

    /// <summary>
    /// T719 (S82 D10): whether this caller may change an entity's parent — a token only when it holds <c>entities:move</c>,
    /// a person always (its permissions govern it, as on the Entities screen). The scope filter's own rule
    /// (<see cref="RequireApiScopeAttribute.Admits"/>), so the single routes and the batch decide it alike.
    /// </summary>
    public static bool MayMove(System.Security.Claims.ClaimsPrincipal user) => MoveScope.Admits(user);

    private static readonly RequireApiScopeAttribute MoveScope = new(ApiTokenScopes.EntitiesMove);

    private Task<IActionResult> Links(Func<Task<SystemicEntityDetail>> change) =>
        Answer(async () =>
        {
            var detail = await change();
            return WithEtag(detail, detail.Etag);
        });
}
