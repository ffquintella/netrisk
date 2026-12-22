using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using Model.Systemic;

namespace ServerServices.Systemic;

/// <summary>The filters of <c>GET /Systemic/v1/Entities</c> (S77 D6 row 1), named parameters only.</summary>
public sealed record SystemicEntityQuery(
    string? Type = null, int? ParentId = null, string? Q = null, string? Status = null, DateTime? UpdatedSince = null,
    string? Sort = null, int? Page = null, int? PageSize = null);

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

    Task<SystemicEntityDetail> UpdateAsync(int actorUserId, int id, string? ifMatch, JsonElement body);
}
