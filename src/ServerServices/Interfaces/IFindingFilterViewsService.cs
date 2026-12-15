using Model.Findings;

namespace ServerServices.Interfaces;

/// <summary>
/// Saved views of the findings list (M81, T528, S69). A caller reads their own views and the shared ones, and edits and
/// deletes only their own. Another user's view the caller cannot see is a <see cref="Model.Exceptions.DataNotFoundException"/>
/// (no existence oracle); a shared one they can see but do not own is a <see cref="Model.Exceptions.PermissionInvalidException"/>.
/// </summary>
public interface IFindingFilterViewsService
{
    /// <summary>The caller's own views and every shared one, by name.</summary>
    Task<List<FindingFilterViewDto>> GetVisibleAsync(int callerId, CancellationToken ct = default);

    /// <param name="callerMayShare">
    /// Whether the caller holds <see cref="FindingFilterViewRules.SharePermission"/> (or the Admin role); a shared result
    /// without it is a <see cref="Model.Exceptions.PermissionInvalidException"/>.
    /// </param>
    Task<FindingFilterViewDto> CreateAsync(int callerId, bool callerMayShare, FindingFilterViewRequest request,
        CancellationToken ct = default);

    Task<FindingFilterViewDto> UpdateAsync(int callerId, bool callerMayShare, int id, FindingFilterViewRequest request,
        CancellationToken ct = default);

    Task DeleteAsync(int callerId, int id, CancellationToken ct = default);
}
