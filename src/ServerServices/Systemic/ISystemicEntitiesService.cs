using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using Model.Systemic;

namespace ServerServices.Systemic;

/// <summary>
/// The filters of <c>GET /Systemic/v1/Entities</c> (S77 D6 row 1), named parameters only. <see cref="ExternalProvider"/>
/// and <see cref="ExternalId"/> (S82 D1.4) are given together, and match exactly. <see cref="Tags"/> (T689, S82 D6): the
/// repeated <c>tag</c> values, up to 5, every one of which an entity must carry.
/// </summary>
public sealed record SystemicEntityQuery(
    string? Type = null, int? ParentId = null, string? Q = null, string? Status = null, DateTime? UpdatedSince = null,
    string? Sort = null, int? Page = null, int? PageSize = null, string? ExternalProvider = null,
    string? ExternalId = null, IReadOnlyList<string>? Tags = null);

/// <summary>What an upsert by external identity did: the entity as stored, and whether it was created (201) or not (200).</summary>
public sealed record SystemicUpsertResult(SystemicEntityDetail Detail, bool Created);

/// <summary>
/// T588 (S77 D5, D6): entities for other systems, scoped to the caller's effective entity scope and projected through
/// <c>EntityPropertyPolicy</c>. Refusals are <see cref="SystemicRequestException"/>.
/// </summary>
public interface ISystemicEntitiesService
{
    Task<SystemicPage<SystemicEntitySummary>> ListAsync(SystemicEntityQuery query);

    Task<SystemicEntityDetail> GetAsync(int id);

    Task<SystemicPage<SystemicEntitySummary>> ChildrenAsync(int id, int? page, int? pageSize);

    Task<IReadOnlyList<SystemicEntityType>> TypesAsync();

    Task<SystemicEntityDetail> CreateAsync(int actorUserId, JsonElement body);

    /// <summary>
    /// S77 D6 row 6: changes the writable fields of an entity in the caller's scope, <paramref name="ifMatch"/> required.
    /// T719 (S82 D10): a <c>parentId</c> other than the stored one moves the entity only when <paramref name="mayMove"/> — a
    /// token holding <c>entities:move</c>, or a person — and the scope, type and cycle rules allow it; the default refuses.
    /// </summary>
    Task<SystemicEntityDetail> UpdateAsync(int actorUserId, int id, string? ifMatch, JsonElement body, bool mayMove = false);

    /// <summary>
    /// S82 D1.5: creates the entity <paramref name="provider"/>/<paramref name="externalId"/> names with the <c>POST</c> body
    /// when none has that identity, or updates it with the <c>PATCH</c> rules (<paramref name="ifMatch"/> required) when one
    /// in the caller's scope has it. One outside the scope is 404; <paramref name="ifNoneMatch"/> <c>*</c> makes it
    /// create-only. A <c>parentId</c> other than the stored one moves the entity under the <see cref="UpdateAsync"/> rules
    /// (T719), <paramref name="mayMove"/> included.
    /// </summary>
    Task<SystemicUpsertResult> UpsertByExternalAsync(int actorUserId, string? provider, string? externalId,
        string? ifMatch, string? ifNoneMatch, JsonElement body, bool mayMove = false);

    /// <summary>
    /// S82 D4 (T686, T687): adds the ids the body names to the entity's <paramref name="kind"/> links — what is missing is
    /// added, what is there is left — with <paramref name="ifMatch"/> required. The ETag changes only when the set does.
    /// </summary>
    Task<SystemicEntityDetail> AddLinksAsync(int actorUserId, int id, SystemicLinkKind kind, string? ifMatch,
        JsonElement body);

    /// <summary>S82 D4: removes the ids named by the repeated query values (<paramref name="ids"/>) that the entity holds.</summary>
    Task<SystemicEntityDetail> RemoveLinksAsync(int actorUserId, int id, SystemicLinkKind kind, string? ifMatch,
        IReadOnlyList<string>? ids);
}

/// <summary>The two families of links the systemic API writes (S82 D4), each under <c>entities:links</c>.</summary>
public enum SystemicLinkKind
{
    /// <summary><c>…/Responsible</c>: the people responsible for the entity, 1 to 5 per call, at most 5 held.</summary>
    Responsible,

    /// <summary><c>…/Applications</c>: the applications a process, a sub-process or an IT service uses, 1 to 20 per call.</summary>
    Applications
}
