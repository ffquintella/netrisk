using Model.Layouts;

namespace ServerServices.Interfaces;

/// <summary>
/// M71, T452 (S61 §8.1) — each user's dashboard layouts. Every method takes the caller's id, resolved by the API from the
/// token, and reads or writes that user's row only: there is no way to name another user. An unknown dashboard key is a
/// <see cref="Model.Exceptions.DataNotFoundException"/>; a refused layout a <see cref="DashboardLayoutRefusedException"/>.
/// </summary>
public interface IDashboardLayoutsService
{
    /// <summary>The caller's layout of <paramref name="key"/>, or null when they have none (the client shows the default).</summary>
    Task<DashboardLayoutDto?> GetAsync(int callerId, string key, CancellationToken ct = default);

    /// <summary>
    /// Creates or replaces the caller's layout from the request body (S61 §7.3), bumping its revision. A body naming a
    /// revision that is not the current one — or a null revision when a layout exists — is refused as
    /// <see cref="DashboardLayoutRules.LayoutStale"/>, as is the loser of two simultaneous saves.
    /// </summary>
    Task<DashboardLayoutDto> SaveAsync(int callerId, string key, ReadOnlyMemory<byte> utf8Body,
        CancellationToken ct = default);

    /// <summary>Deletes the caller's layout, so the default applies again. Idempotent: no layout is not an error.</summary>
    Task ResetAsync(int callerId, string key, CancellationToken ct = default);
}
