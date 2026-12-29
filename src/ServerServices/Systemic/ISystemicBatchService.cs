using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Model.Systemic;

namespace ServerServices.Systemic;

/// <summary>
/// The operations a <c>POST /Systemic/v1/Batch</c> item may name (T691, S82 D7), each standing for one single route:
/// the by-external <c>PUT</c> and the <c>PATCH</c> of an entity and of a host. Links, services, tags routes and deletion are
/// not batch operations.
/// </summary>
public enum SystemicBatchOp
{
    /// <summary><c>put-entity</c>: <c>PUT /Systemic/v1/Entities/by-external/{provider}/{externalId}</c>.</summary>
    PutEntity,

    /// <summary><c>patch-entity</c>: <c>PATCH /Systemic/v1/Entities/{id}</c>.</summary>
    PatchEntity,

    /// <summary><c>put-host</c>: <c>PUT /Systemic/v1/Hosts/by-external/{provider}/{externalId}</c>.</summary>
    PutHost,

    /// <summary><c>patch-host</c>: <c>PATCH /Systemic/v1/Hosts/{id}</c>.</summary>
    PatchHost
}

/// <summary>
/// Who runs a batch, as the controller established it: the actor the entity writes record, the operations the caller's
/// scopes and permissions cover (an item naming another is 403 <c>scope_missing</c>, alone), whether a host's detail
/// may carry finding counts, as the single host routes decide it, and whether an entity item may change a parent (T719:
/// <c>entities:move</c>, as the single entity routes decide it; an item that would is 403 <c>insufficient_scope</c> alone).
/// </summary>
public sealed record SystemicBatchCaller(int ActorUserId, IReadOnlySet<SystemicBatchOp> Permitted, bool IncludeFindings,
    bool MayMove = false);

/// <summary>
/// T691 (S82 D7): runs a batch of up to <see cref="SystemicBatchService.MaxItems"/> items, one after the other in array
/// order, each through the same service method its single route calls, with no atomicity across items. A malformed
/// envelope is refused whole (<see cref="SystemicRequestException"/>) before any item runs.
/// </summary>
public interface ISystemicBatchService
{
    Task<SystemicBatchResponse> RunAsync(JsonElement body, SystemicBatchCaller caller,
        CancellationToken cancellation = default);
}
