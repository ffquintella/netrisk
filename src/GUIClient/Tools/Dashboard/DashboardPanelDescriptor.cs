using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using GUIClient.Models.Dashboard;
using GUIClient.Tools.RiskIndex;

namespace GUIClient.Tools.Dashboard;

/// <summary>The groups of the [Add panel] catalogue (S61 §6.2), in the order the picker lists them.</summary>
public enum DashboardPanelCategory
{
    RiskIndex = 1,
    Vendors = 2,
    Risks = 3,
    Vulnerabilities = 4,
    Incidents = 5,
    GovernanceAndControls = 6
}

/// <summary>How many entries of a type one layout may hold (S61 §6.3, "Instâncias").</summary>
public enum DashboardPanelInstancing
{
    /// <summary>Several, up to <see cref="DashboardLayoutRules.MaxInstancesPerType"/> (one per node, for instance).</summary>
    Multiple = 1,

    /// <summary>One.</summary>
    Single = 2,

    /// <summary>One per <c>connection</c> setting value, and no more than the multi-instance limit in all.</summary>
    PerConnection = 3
}

/// <summary>What a setting's value is (S61 §6.4).</summary>
public enum DashboardSettingKind
{
    /// <summary>A closed list; a stored value outside it reads as the type's default.</summary>
    Choice = 1,

    /// <summary>A risk-index node key (<see cref="NodeKeyRules"/>) picked from the nodes the user can see.</summary>
    Node = 2,

    /// <summary>The id of an integration connection, picked from a list.</summary>
    Connection = 3
}

/// <summary>
/// One setting a panel type knows. Values come only from a closed list or a picker: never a credential, a free filter or
/// typed text (§6.4), which is why every value is checked here before an editor stores it.
/// </summary>
public sealed record DashboardPanelSetting(string Key, DashboardSettingKind Kind, IReadOnlyList<string> Choices, string? Default)
{
    public const string NodeKey = "node";
    public const string ConnectionKey = "connection";
    public const string WindowDaysKey = "windowDays";
    public const string SeriesKey = "series";
    public const string ClassKey = "class";

    /// <summary>The node a panel reads; no default of its own, the user's default node is applied (§6.4).</summary>
    public static DashboardPanelSetting Node { get; } = new(NodeKey, DashboardSettingKind.Node, [], null);

    /// <summary>The connection a per-connection panel reads; none until the user picks one.</summary>
    public static DashboardPanelSetting Connection { get; } = new(ConnectionKey, DashboardSettingKind.Connection, [], null);

    public static DashboardPanelSetting Choice(string key, string @default, IReadOnlyList<string> choices)
    {
        if (!choices.Contains(@default, StringComparer.Ordinal))
            throw new ArgumentException($"The default '{@default}' of '{key}' is not one of its choices.", nameof(@default));
        return new DashboardPanelSetting(key, DashboardSettingKind.Choice, choices, @default);
    }

    /// <summary>Whether <paramref name="value"/> may be stored for this setting.</summary>
    public bool Accepts(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > DashboardLayoutRules.MaxSettingValueLength) return false;
        return Kind switch
        {
            DashboardSettingKind.Choice => Choices.Contains(value, StringComparer.Ordinal),
            DashboardSettingKind.Node => IsNodeKey(value),
            DashboardSettingKind.Connection => IsConnectionId(value),
            _ => false
        };
    }

    /// <summary>A key the node grammar accepts, written exactly as given (no blank, no padding).</summary>
    private static bool IsNodeKey(string value) => NodeKeyRules.IsCanonicalText(value);

    /// <summary>A positive integer in its canonical form ("12", never "012" or "+12").</summary>
    private static bool IsConnectionId(string value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 &&
        id.ToString(CultureInfo.InvariantCulture) == value;
}

/// <summary>
/// How often a panel reloads (S61 §6.7): a fixed interval, or for the index panels a check of the latest snapshot's date
/// at that interval with a reread only when the date changes.
/// </summary>
public sealed record DashboardPanelRefresh(TimeSpan Interval, bool GatedBySnapshotDate)
{
    public static DashboardPanelRefresh Statistics { get; } = new(TimeSpan.FromMinutes(1), false);

    public static DashboardPanelRefresh RiskIndex { get; } = new(TimeSpan.FromMinutes(15), true);

    public static DashboardPanelRefresh Vendor { get; } = new(TimeSpan.FromMinutes(15), false);
}

/// <summary>
/// A panel type of the catalogue (S61 §6.3): its stable key, the resource keys of its name and description, its group,
/// the permissions it needs (all of them), the sizes it admits (non-decreasing area), its default size, how many
/// instances a layout may hold, its settings, the routes it reads and its cadence. No view-model factory: that lives
/// in a separate registry, so this stays free of Avalonia.
/// </summary>
public sealed record DashboardPanelDescriptor(
    string Key,
    DashboardPanelCategory Category,
    IReadOnlyList<string> RequiredPermissions,
    IReadOnlyList<DashboardPanelSize> Sizes,
    DashboardPanelSize DefaultSize,
    DashboardPanelInstancing Instancing,
    IReadOnlyList<DashboardPanelSetting> Settings,
    IReadOnlyList<string> Sources,
    DashboardPanelRefresh Refresh)
{
    /// <summary>
    /// The permission that guards the panel's data is not named yet (<c>controls.security</c>, T458). Until it is, only
    /// the <c>Admin</c> role claim, which the server admits for any permission, reads it: fail closed for everyone else.
    /// </summary>
    public bool PermissionPending { get; init; }

    /// <summary><c>DashboardPanel_‹key›_Name</c>, declared in the three <c>Localization*.resx</c> (§9.2).</summary>
    public string NameKey => $"DashboardPanel_{Key}_Name";

    /// <summary><c>DashboardPanel_‹key›_Description</c>, the one-line description the picker shows.</summary>
    public string DescriptionKey => $"DashboardPanel_{Key}_Description";

    /// <summary>The most entries of this type one layout may hold.</summary>
    public int MaxInstances => Instancing == DashboardPanelInstancing.Single ? 1 : DashboardLayoutRules.MaxInstancesPerType;

    public bool Admits(DashboardPanelSize size) => Sizes.Contains(size);

    public DashboardPanelSetting? FindSetting(string? key) =>
        key is null ? null : Settings.FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.Ordinal));
}
