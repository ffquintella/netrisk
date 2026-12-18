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
}
