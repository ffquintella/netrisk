using System.Threading.Tasks;
using Model.Layouts;

namespace ClientServices.Interfaces;

/// <summary>
/// M71, T452 (S61 §8.3) — the signed-in user's dashboard layouts, over <c>/DashboardLayouts</c>. Always the caller's own:
/// the server takes the user from the token. The desktop surface that uses it is T455.
/// </summary>
public interface IDashboardLayoutsService
{
    /// <summary>
    /// The caller's layout (<see cref="DashboardLayoutAvailability.Saved"/>), none (<see cref="DashboardLayoutAvailability.NotSaved"/>,
    /// show the default) or a server without the route (<see cref="DashboardLayoutAvailability.ServerUnsupported"/>: show the
    /// default and disable customising).
    /// </summary>
    Task<DashboardLayoutLookup> GetAsync(string key = DashboardLayoutRules.MainKey);

    /// <summary>
    /// Creates (<c>Revision</c> null) or replaces the caller's layout. A refusal with a rule — 400 shape or size, 409
    /// <see cref="DashboardLayoutRules.LayoutStale"/> — is a <see cref="DashboardLayoutRefusedException"/> carrying its code.
    /// </summary>
    Task<DashboardLayoutDto> SaveAsync(DashboardLayoutSaveRequest request, string key = DashboardLayoutRules.MainKey);

    /// <summary>Deletes the caller's layout so the default applies again. Succeeds whether or not there was one.</summary>
    Task ResetAsync(string key = DashboardLayoutRules.MainKey);

    // T460 (S61 §6.5, §8.1, §8.3) — the organisation default, read by every user, written only with `configuration`.

    /// <summary>
    /// The organisation default: <see cref="DashboardLayoutAvailability.Saved"/> with it, <see cref="DashboardLayoutAvailability.NotSaved"/>
    /// when none is set, or <see cref="DashboardLayoutAvailability.ServerUnsupported"/> for a server older than T460 (404).
    /// </summary>
    Task<DashboardLayoutLookup> GetDefaultAsync(string key = DashboardLayoutRules.MainKey);

    /// <summary>
    /// Sets the organisation default (create with <c>Revision</c> null, or replace). A 400 or 409 refusal is a
    /// <see cref="DashboardLayoutRefusedException"/>, <see cref="DashboardLayoutRules.DefaultLayoutNodeNotAllowed"/> included.
    /// </summary>
    Task<DashboardLayoutDto> SaveDefaultAsync(DashboardLayoutSaveRequest request, string key = DashboardLayoutRules.MainKey);

    /// <summary>Removes the organisation default so the factory default applies again. Succeeds whether or not one was set.</summary>
    Task ResetDefaultAsync(string key = DashboardLayoutRules.MainKey);

    /// <summary>How many enabled users have no layout of their own, for the confirmation before the default changes.</summary>
    Task<DashboardDefaultLayoutReach> GetDefaultReachAsync(string key = DashboardLayoutRules.MainKey);
}
