using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using GUIClient.Models.Dashboard;
using GUIClient.Tools.RiskIndex;
using Model.Authentication;

namespace GUIClient.Tools.Dashboard;

/// <summary>One type in the [Add panel] catalogue: whether it can be added now and how many entries the layout already has.</summary>
public sealed record DashboardPanelChoice(DashboardPanelDescriptor Descriptor, DashboardPanelAvailability Availability, int InstanceCount)
{
    public bool IsEnabled => Availability == DashboardPanelAvailability.Available;

    /// <summary>Already on the dashboard: a single-instance type is shown marked (§6.2).</summary>
    public bool IsPresent => InstanceCount > 0;
}

/// <summary>One group of the catalogue, with the resource key of its name.</summary>
public sealed record DashboardPanelChoiceGroup(DashboardPanelCategory Category, IReadOnlyList<DashboardPanelChoice> Choices)
{
    public string NameKey => DashboardPanelCatalog.CategoryNameKey(Category);
}

/// <summary>
/// The [Add panel] catalogue (S61 §6.2): every type, grouped by category in the category order. A type the user cannot
/// read is listed disabled with the reason, never hidden; the editor's <c>Add</c> applies the same availability rule.
/// </summary>
public static class DashboardPanelPicker
{
    public static IReadOnlyList<DashboardPanelChoiceGroup> Groups(DashboardLayout layout, AuthenticatedUserInfo? user)
    {
        ArgumentNullException.ThrowIfNull(layout);
        return DashboardPanelCatalog.All
            .GroupBy(d => d.Category)
            .OrderBy(g => g.Key)
            .Select(g => new DashboardPanelChoiceGroup(g.Key, g
                .Select(d => new DashboardPanelChoice(d, DashboardLayoutEditor.Availability(layout, d, user), layout.CountOf(d.Key)))
                .ToList()))
            .ToList();
    }
}

/// <summary>
/// The text of a refusal or of a disabled catalogue entry (S61 §6.2, §9.2), from the three <c>Localization*.resx</c>. A
/// missing permission is named by the module it opens ("requires the Vulnerabilities permission").
/// </summary>
public static class DashboardEditMessages
{
    public const string RequiresPermission = "DashboardPanelRequiresPermissionFMT";
    public const string RequiresPermissions = "DashboardPanelRequiresPermissionsFMT";
    public const string PermissionPending = "DashboardPanelPermissionPending";
    public const string AlreadyPresent = "DashboardPanelAlreadyPresent";
    public const string InstanceLimit = "DashboardPanelInstanceLimitFMT";
    public const string LayoutFull = "DashboardLayoutFullFMT";
    public const string ConnectionInUse = "DashboardPanelConnectionInUse";
    public const string UnavailableInVersion = "DashboardPanelUnavailableInVersion";
    public const string Refused = "DashboardPanelEditRefused";

    /// <summary>Every resource key this class reads.</summary>
    public static IReadOnlyList<string> AllKeys { get; } =
    [
        RequiresPermission, RequiresPermissions, PermissionPending, AlreadyPresent, InstanceLimit, LayoutFull, ConnectionInUse,
        UnavailableInVersion, Refused
    ];

    /// <summary>The resource key of an outcome's message; null for <c>Changed</c> and <c>Unchanged</c>, which say nothing.</summary>
    public static string? Key(DashboardEditOutcome outcome) => outcome switch
    {
        DashboardEditOutcome.Changed or DashboardEditOutcome.Unchanged => null,
        DashboardEditOutcome.PermissionMissing => RequiresPermission,
        DashboardEditOutcome.PermissionPending => PermissionPending,
        DashboardEditOutcome.AlreadyPresent => AlreadyPresent,
        DashboardEditOutcome.InstanceLimit => InstanceLimit,
        DashboardEditOutcome.LayoutFull => LayoutFull,
        DashboardEditOutcome.ConnectionInUse => ConnectionInUse,
        DashboardEditOutcome.UnknownType => UnavailableInVersion,
        _ => Refused
    };

    /// <summary>Why a catalogue entry is disabled; null when it is available.</summary>
    public static string? Text(DashboardPanelChoice choice, AuthenticatedUserInfo? user, TextLookup text, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(choice);
        return choice.IsEnabled
            ? null
            : Text(DashboardLayoutEditor.Outcome(choice.Availability), choice.Descriptor, user, text, culture);
    }

    /// <summary>The message of an outcome for the type it concerns (null when unknown); null for <c>Changed</c> and <c>Unchanged</c>.</summary>
    public static string? Text(DashboardEditOutcome outcome, DashboardPanelDescriptor? descriptor, AuthenticatedUserInfo? user,
        TextLookup text, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Key(outcome) is not { } key) return null;

        switch (outcome)
        {
            case DashboardEditOutcome.PermissionMissing when descriptor is not null:
                var missing = DashboardPanelAccess.MissingPermissions(descriptor, user);
                if (missing.Count == 0) return Lookup(text, Refused);
                var names = missing.Select(p => DashboardPanelAccess.PermissionNameKey(p) is { } nameKey ? Lookup(text, nameKey) : p);
                return string.Format(culture, Lookup(text, missing.Count == 1 ? RequiresPermission : RequiresPermissions),
                    string.Join(", ", names));
            case DashboardEditOutcome.PermissionMissing:
                return Lookup(text, Refused);
            case DashboardEditOutcome.InstanceLimit:
                return string.Format(culture, Lookup(text, key), descriptor?.MaxInstances ?? DashboardLayoutRules.MaxInstancesPerType);
            case DashboardEditOutcome.LayoutFull:
                return string.Format(culture, Lookup(text, key), DashboardLayoutRules.MaxPanels);
            default:
                return Lookup(text, key);
        }
    }

    /// <summary>As the localizer does: a key with no resource reads as itself rather than as nothing.</summary>
    private static string Lookup(TextLookup text, string key) => text(key) ?? key;
}
