using System;
using System.Collections.Generic;
using System.Globalization;
using GUIClient.Models.Dashboard;
using GUIClient.Tools.RiskIndex;
using Model.Authentication;

namespace GUIClient.Tools.Dashboard;

/// <summary>
/// The words of the panel host (S61 §6.6, §9.2): the state messages, the qualifiers, the footer with the date of the data
/// and the header's "last updated", each a key in the three <c>Localization*.resx</c>. A key with no resource reads as
/// itself, as the localizer does, so a missing string is visible rather than blank.
/// </summary>
public static class DashboardHostTexts
{
    public const string Loading = "DashboardPanelLoadingMSG";
    public const string Empty = "DashboardPanelEmptyMSG";
    public const string ServerUnsupported = "DashboardPanelServerUnsupportedMSG";
    public const string Shadow = "DashboardPanelShadowMSG";
    public const string NoAccess = "DashboardPanelNoAccessMSG";
    public const string Error = "DashboardPanelErrorMSG";
    public const string Retry = "DashboardPanelRetry";
    public const string Partial = "DashboardPanelPartialMSG";

    /// <summary>The fixed alert of a vendor reading while the index is in shadow (§5.1, P-1): not dismissable.</summary>
    public const string Unofficial = "DashboardPanelUnofficialMSG";

    public const string AsOf = "DashboardPanelAsOfFMT";
    public const string Snapshot = "DashboardPanelSnapshotFMT";
    public const string LastUpdated = "DashboardLastUpdatedFMT";

    /// <summary>Nothing left after the default was filtered by the user's permissions (§6.5).</summary>
    public const string NoPanels = "DashboardNoPanelsMSG";

    /// <summary>Every resource key this class and the host read.</summary>
    public static IReadOnlyList<string> AllKeys { get; } =
    [
        Loading, Empty, ServerUnsupported, Shadow, NoAccess, Error, Retry, Partial, Unofficial, AsOf, Snapshot, LastUpdated,
        NoPanels
    ];

    /// <summary>The panel's title: the type's name, or the stored type key for a type this version does not know.</summary>
    public static string Title(DashboardPanel panel, DashboardPanelDescriptor? descriptor, TextLookup text)
    {
        ArgumentNullException.ThrowIfNull(panel);
        ArgumentNullException.ThrowIfNull(text);
        return descriptor is null ? panel.Type : Lookup(text, descriptor.NameKey);
    }

    /// <summary>
    /// The message card's text for <paramref name="status"/>; null when the panel shows content or its skeleton. A type
    /// whose permission the user lacks says which (§6.2's "requires the Vulnerabilities permission"); a refusal by the
    /// server, whose reason the client cannot know (scope, a permission revoked since sign-in), says so generically.
    /// </summary>
    public static string? StateText(DashboardPanelStatus status, DashboardPanelDescriptor? descriptor, AuthenticatedUserInfo? user,
        TextLookup text, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(text);
        if (status.State is DashboardPanelState.Loading or DashboardPanelState.Ready) return null;

        if (status.State == DashboardPanelState.NoAccess && status.MessageKey is null)
        {
            var outcome = descriptor?.PermissionPending == true
                ? DashboardEditOutcome.PermissionPending
                : DashboardEditOutcome.PermissionMissing;
            return DashboardEditMessages.Text(outcome, descriptor, user, text, culture) ?? Lookup(text, NoAccess);
        }

        return Lookup(text, status.MessageKey ?? Error);
    }

    /// <summary>
    /// The footer: the day of the snapshot the data comes from, or the time it was read, in the user's time zone; null
    /// when the panel shows no content or the data carries no date.
    /// </summary>
    public static string? DataDateText(DashboardPanelStatus status, TextLookup text, CultureInfo culture, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(status);
        if (!status.ShowsContent) return null;
        if (status.SnapshotDate is { } day)
            return string.Format(culture, Lookup(text, Snapshot), day.ToString("d", culture));
        return status.AsOf is { } asOf
            ? string.Format(culture, Lookup(text, AsOf), TimeZoneInfo.ConvertTime(asOf, zone).ToString("g", culture))
            : null;
    }

    /// <summary>The header's "last updated", or null before anything has loaded.</summary>
    public static string? LastUpdatedText(DateTimeOffset? at, TextLookup text, CultureInfo culture, TimeZoneInfo zone) =>
        at is { } value
            ? string.Format(culture, Lookup(text, LastUpdated), TimeZoneInfo.ConvertTime(value, zone).ToString("g", culture))
            : null;

    public static string Lookup(TextLookup text, string key) => text(key) ?? key;
}
