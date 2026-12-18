using System;
using System.Net;
using System.Net.Http;
using GUIClient.Tools.RiskIndex;
using Model.Exceptions;

namespace GUIClient.Tools.Dashboard;

/// <summary>
/// What a panel of the main dashboard shows (S61 §6.6). "Partial" and "not official" are not states of their own: they
/// qualify content that is shown, so they are flags of <see cref="DashboardPanelStatus"/>.
/// </summary>
public enum DashboardPanelState
{
    /// <summary>The first load, or a load after a failure: a skeleton under the title, which is already visible.</summary>
    Loading = 1,

    /// <summary>Content, with the date of the data in the footer.</summary>
    Ready = 2,

    /// <summary>The source answered without data (no snapshot, a connection with no reading), or not at all (an older server).</summary>
    Empty = 3,

    /// <summary><c>403 risk_index_in_shadow</c> on an index panel: "the index has not been published yet", and no value at all.</summary>
    Shadow = 4,

    /// <summary>A 403 for permission or scope, or a type whose permission the user does not hold: the name and the reason.</summary>
    NoAccess = 5,

    /// <summary>A network failure or a 5xx: a short message and "try again". The last good reading is not shown as current.</summary>
    Error = 6,

    /// <summary>A type this version cannot show (a layout saved by a newer client): the entry is preserved, never read.</summary>
    Unavailable = 7
}

/// <summary>What a failed read means for the panel that made it (S61 §6.6, §8.3).</summary>
public enum DashboardFailureKind
{
    /// <summary>The index is in shadow (<c>risk_index_in_shadow</c>).</summary>
    Shadow = 1,

    /// <summary>A 403 for permission or scope.</summary>
    NoAccess = 2,

    /// <summary>A 404 with no code: the server predates the route, so the panel is empty with that reason (§8.3).</summary>
    Unsupported = 3,

    /// <summary>Anything else: no answer, a 5xx, a timeout, an unreadable body.</summary>
    Error = 4
}

/// <summary>
/// What a panel's read produced (S61 §6.6): whether there is anything to show, the date of the data — the time it was
/// read, or the day of the index snapshot it comes from — and the two qualifiers, partial view (S40 §11.3) and a vendor
/// reading shown while the index is in shadow (P-1, §5.1).
/// </summary>
public sealed record DashboardPanelData(
    bool HasData,
    DateTimeOffset? AsOf = null,
    DateOnly? SnapshotDate = null,
    bool IsPartial = false,
    bool IsUnofficial = false,
    string? EmptyReasonKey = null)
{
    /// <summary>Data read at <paramref name="asOf"/>.</summary>
    public static DashboardPanelData Loaded(DateTimeOffset asOf) => new(true, asOf);

    /// <summary>
    /// The source answered without data. <paramref name="reasonKey"/> is the resource that says what is missing; null
    /// reads as <see cref="DashboardHostTexts.Empty"/>.
    /// </summary>
    public static DashboardPanelData NoData(DateTimeOffset asOf, string? reasonKey = null) => new(false, asOf, EmptyReasonKey: reasonKey);
}

/// <summary>Maps a failed read to what the panel shows. A pure function of the exception chain the REST services throw.</summary>
public static class DashboardPanelFailures
{
    /// <summary>
    /// The kind of <paramref name="failure"/>. The services wrap the transport's exception (<c>RestComunicationException</c>
    /// around an <c>HttpRequestException</c> that carries the status), so the whole chain is read; the first status found
    /// decides. A cancellation is a timeout here: the host has already set aside the cancellations it asked for.
    /// </summary>
    public static DashboardFailureKind Classify(Exception failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        for (var current = failure; current is not null; current = current.InnerException)
        {
            switch (current)
            {
                case InvalidHttpRequestException { ErrorCode: RiskApiCodes.InShadow }:
                    return DashboardFailureKind.Shadow;
                // §6.4: a node the user no longer sees (moved, deleted, out of scope) is a no-access card, not an error.
                case InvalidHttpRequestException { ErrorCode: RiskApiCodes.NodeNotFound }:
                    return DashboardFailureKind.NoAccess;
                case PermissionInvalidException:
                    return DashboardFailureKind.NoAccess;
                case DataNotFoundException:
                    return DashboardFailureKind.Unsupported;
                case InvalidHttpRequestException { StatusCode: { } status } refusal:
                    return FromStatus(status, refusal.ErrorCode);
                case HttpRequestException { StatusCode: { } status }:
                    return FromStatus(status, null);
            }
        }

        return DashboardFailureKind.Error;
    }

    private static DashboardFailureKind FromStatus(HttpStatusCode status, string? code) => status switch
    {
        HttpStatusCode.Forbidden => DashboardFailureKind.NoAccess,
        // A 404 that names a code is a refusal about the request (node_not_found…), not a missing route.
        HttpStatusCode.NotFound when code is null => DashboardFailureKind.Unsupported,
        _ => DashboardFailureKind.Error
    };
}

/// <summary>
/// The state of one panel and the transitions between states (S61 §6.6). Immutable: every transition returns the next
/// status, so the rules are tested without a window. <see cref="MessageKey"/> is the resource of the text a message card
/// shows; <see cref="IsRefreshing"/> marks a reload under content that stays visible.
/// </summary>
public sealed record DashboardPanelStatus(
    DashboardPanelState State,
    bool IsRefreshing = false,
    bool IsPartial = false,
    bool IsUnofficial = false,
    string? MessageKey = null,
    DateTimeOffset? AsOf = null,
    DateOnly? SnapshotDate = null)
{
    public static DashboardPanelStatus Initial { get; } = new(DashboardPanelState.Loading);

    /// <summary>A type this version does not show (§6.6, "Tipo desconhecido").</summary>
    public static DashboardPanelStatus UnavailableInVersion { get; } =
        new(DashboardPanelState.Unavailable, MessageKey: DashboardEditMessages.UnavailableInVersion);

    /// <summary>A type whose permission the user does not hold: never read, the reason comes from the catalogue.</summary>
    public static DashboardPanelStatus PermissionMissing { get; } = new(DashboardPanelState.NoAccess);

    /// <summary>Whether the content is shown. Only fresh data is: an error never leaves the last reading on screen.</summary>
    public bool ShowsContent => State == DashboardPanelState.Ready;

    /// <summary>Whether the last load ended in data or in an answer without data — what the snapshot gate trusts.</summary>
    public bool IsSettled =>
        (State is DashboardPanelState.Ready or DashboardPanelState.Empty) && MessageKey != DashboardHostTexts.ServerUnsupported;

    /// <summary>A reload: content and an empty answer stay on screen while it runs; anything else goes back to the skeleton.</summary>
    public DashboardPanelStatus BeginLoad() =>
        State is DashboardPanelState.Ready or DashboardPanelState.Empty
            ? this with { IsRefreshing = true }
            : Initial;

    /// <summary>The read succeeded.</summary>
    public DashboardPanelStatus Complete(DashboardPanelData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return data.HasData
            ? new DashboardPanelStatus(DashboardPanelState.Ready, false, data.IsPartial, data.IsUnofficial, null, data.AsOf, data.SnapshotDate)
            : new DashboardPanelStatus(DashboardPanelState.Empty, false, false, data.IsUnofficial,
                data.EmptyReasonKey ?? DashboardHostTexts.Empty, data.AsOf, data.SnapshotDate);
    }

    /// <summary>The read failed. Nothing of the previous reading survives: no value, no date, no qualifier.</summary>
    public DashboardPanelStatus Fail(DashboardFailureKind kind) => kind switch
    {
        DashboardFailureKind.Shadow => new DashboardPanelStatus(DashboardPanelState.Shadow, MessageKey: DashboardHostTexts.Shadow),
        DashboardFailureKind.NoAccess => new DashboardPanelStatus(DashboardPanelState.NoAccess, MessageKey: DashboardHostTexts.NoAccess),
        DashboardFailureKind.Unsupported => new DashboardPanelStatus(DashboardPanelState.Empty, MessageKey: DashboardHostTexts.ServerUnsupported),
        _ => new DashboardPanelStatus(DashboardPanelState.Error, MessageKey: DashboardHostTexts.Error)
    };
}
