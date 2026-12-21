using System;
using System.Collections.Generic;

namespace Model.Layouts;

// M71, T452 (S61 §8.1) — the wire contract of /DashboardLayouts. The namespace is Model.Layouts, not the one S61 §8.1
// suggests: T294's MasterDashboardRetirementTest scans src as plain text for the retired Master Dashboard's namespace,
// and the suggested name starts with it. That test is not loosened (S61 §8.1), so the namespace moves instead.

/// <summary>
/// The caller's saved layout of one dashboard (S61 §7.2): the panels in display order, the format version and the
/// <paramref name="Revision"/> a later save must name — incremented by every save (optimistic concurrency, S61 §8.1).
/// Only ever the caller's own: no route carries a user id. <paramref name="UpdatedAtUtc"/> is the last write, in UTC.
/// </summary>
public record DashboardLayoutDto(string Key, int Schema, int Revision, DateTime UpdatedAtUtc,
    IReadOnlyList<DashboardPanelDto> Panels);

/// <summary>
/// One panel (S61 §7.2). The server checks its shape and bounds (S61 §7.3), never its meaning: a <paramref name="Type"/>
/// it does not know is stored on purpose, so a newer client can keep a panel an older one shows as unavailable.
/// <paramref name="Settings"/> holds keys the panel type knows — never a credential or free text (S61 §6.4).
/// </summary>
public record DashboardPanelDto(string Id, string Type, int ColSpan, int RowSpan,
    IReadOnlyDictionary<string, string> Settings);

/// <summary>
/// The body of <c>PUT /DashboardLayouts/{key}</c>. <paramref name="Revision"/> is the one the client last read; null
/// means "create", which is refused as stale when the caller already has a layout.
/// </summary>
public record DashboardLayoutSaveRequest(int Schema, int? Revision, IReadOnlyList<DashboardPanelDto> Panels);

/// <summary>
/// T460 (S61 §6.2, §8.1) — the answer of <c>GET /DashboardLayouts/{key}/Default/Reach</c>: how many enabled users have no
/// layout of their own, and so see the organisation default. Only the count, for the confirmation before the default is
/// set or removed; never who they are.
/// </summary>
public record DashboardDefaultLayoutReach(int UsersWithoutOwnLayout);

/// <summary>What the client learned from <c>GET /DashboardLayouts/{key}</c> (S61 §8.3).</summary>
public enum DashboardLayoutAvailability
{
    /// <summary>The caller has a layout of their own (200).</summary>
    Saved = 1,

    /// <summary>The caller has no layout (204): the client shows the default.</summary>
    NotSaved = 2,

    /// <summary>The server has no <c>/DashboardLayouts</c> (404, an older server): default layout, customising disabled.</summary>
    ServerUnsupported = 3
}

/// <summary>The client's reading of the caller's layout: whether there is one, and if so the layout itself.</summary>
public sealed record DashboardLayoutLookup(DashboardLayoutAvailability Availability, DashboardLayoutDto? Layout)
{
    public static DashboardLayoutLookup Found(DashboardLayoutDto layout) =>
        new(DashboardLayoutAvailability.Saved, layout ?? throw new ArgumentNullException(nameof(layout)));

    public static DashboardLayoutLookup None { get; } = new(DashboardLayoutAvailability.NotSaved, null);

    public static DashboardLayoutLookup Unsupported { get; } = new(DashboardLayoutAvailability.ServerUnsupported, null);
}

/// <summary>
/// A layout the server refused, with the rule's code (S61 §7.3, §8.1): a 400 code of <see cref="DashboardLayoutRules"/>
/// or <see cref="DashboardLayoutRules.LayoutStale"/> (409). Thrown by the server's validator and service, and by the
/// client when the server answers with one, so a screen picks its own localized sentence by code. The message is English
/// for the log and never quotes the submitted layout.
/// </summary>
public sealed class DashboardLayoutRefusedException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;

    /// <summary>Whether this is the optimistic-concurrency refusal (409), as opposed to a shape or size one (400).</summary>
    public bool IsStale => string.Equals(Code, DashboardLayoutRules.LayoutStale, StringComparison.Ordinal);
}
