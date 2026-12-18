using System;
using System.Collections.Generic;
using System.Linq;
using GUIClient.Models.Dashboard;
using GUIClient.Tools.RiskIndex;

namespace GUIClient.Tools.Dashboard;

/// <summary>
/// A panel's settings as the type reads them (S61 §6.4): what a new entry starts with, and what a stored entry means when
/// a value is missing or outside its list (the type's default). A missing node or connection stays missing: the panel
/// then asks the user to choose one rather than guessing.
/// </summary>
public static class DashboardPanelSettings
{
    /// <summary>
    /// The settings a new entry of <paramref name="descriptor"/> starts with: every closed list at its default, the node
    /// at <paramref name="defaultNode"/> and the connection at <paramref name="connection"/>, each only when valid.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Initial(DashboardPanelDescriptor descriptor, string? defaultNode,
        string? connection)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var settings = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var setting in descriptor.Settings)
        {
            var value = setting.Kind switch
            {
                DashboardSettingKind.Node => defaultNode,
                DashboardSettingKind.Connection => connection,
                _ => setting.Default
            };
            if (setting.Accepts(value)) settings[setting.Key] = value!;
        }

        return settings;
    }

    /// <summary>Each declared setting's effective value: the stored one when valid, else the default (null for node and connection).</summary>
    public static IReadOnlyDictionary<string, string?> Effective(DashboardPanelDescriptor descriptor, DashboardPanel panel)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(panel);
        return descriptor.Settings.ToDictionary(s => s.Key,
            s => panel.Setting(s.Key) is { } stored && s.Accepts(stored) ? stored : s.Default, StringComparer.Ordinal);
    }

    /// <summary>
    /// The node a user's panels default to (§6.4): the organisation for unrestricted scope, the scope's node when it is
    /// exactly one, otherwise none, and the panel opens on "choose the unit".
    /// </summary>
    public static string? DefaultNode(bool unrestrictedScope, IReadOnlyCollection<string>? scopeNodes)
    {
        if (unrestrictedScope) return NodeKeyRules.Organization;
        if (scopeNodes is not { Count: 1 }) return null;
        var single = scopeNodes.First();
        return DashboardPanelSetting.Node.Accepts(single) ? single : null;
    }
}
