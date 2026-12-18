using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using GUIClient.Models.Dashboard;
using Model.Authentication;

namespace GUIClient.Tools.Dashboard;

/// <summary>What an edit did. Anything other than <see cref="Changed"/> and <see cref="Unchanged"/> is a refusal.</summary>
public enum DashboardEditOutcome
{
    Changed = 1,
    Unchanged = 2,
    PanelNotFound = 3,
    UnknownType = 4,
    PermissionMissing = 5,
    PermissionPending = 6,
    LayoutFull = 7,
    AlreadyPresent = 8,
    InstanceLimit = 9,
    ConnectionInUse = 10,
    SizeNotAllowed = 11,
    SettingNotDeclared = 12,
    SettingValueInvalid = 13,
    InvalidPosition = 14
}

/// <summary>Whether a type can be added to a layout now, and if not, why (S61 §6.2: disabled with the reason, never hidden).</summary>
public enum DashboardPanelAvailability
{
    Available = 1,
    PermissionMissing = 2,
    PermissionPending = 3,
    AlreadyPresent = 4,
    InstanceLimit = 5,
    LayoutFull = 6
}

/// <summary>
/// The layout after an edit, what happened, and the panel that should hold keyboard focus next (§9.2: the tab order is
/// the layout order). A refusal returns the very layout it was given.
/// </summary>
public sealed record DashboardEditResult(DashboardLayout Layout, DashboardEditOutcome Outcome, string? FocusPanelId)
{
    public bool IsChanged => Outcome == DashboardEditOutcome.Changed;

    public bool IsRefused => Outcome is not (DashboardEditOutcome.Changed or DashboardEditOutcome.Unchanged);
}

/// <summary>
/// The customise mode's operations (S61 §6.2, §9.1) as pure functions: add, remove, move by a step or to any position
/// (what drag and drop uses, T456), resize and configure. Each one keeps the layout valid
/// (<see cref="DashboardLayoutRules"/>) and leaves every other entry, including one of an unknown type, untouched.
/// </summary>
public static class DashboardLayoutEditor
{
    /// <summary>New entries are named <c>p1</c>, <c>p2</c>, …: the lowest number not in use.</summary>
    public const string IdPrefix = "p";

    public static DashboardPanelAvailability Availability(DashboardLayout layout, DashboardPanelDescriptor descriptor,
        AuthenticatedUserInfo? user)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(descriptor);
        if (!DashboardPanelAccess.CanRead(descriptor, user))
            return descriptor.PermissionPending ? DashboardPanelAvailability.PermissionPending : DashboardPanelAvailability.PermissionMissing;

        var count = layout.CountOf(descriptor.Key);
        if (descriptor.Instancing == DashboardPanelInstancing.Single && count > 0) return DashboardPanelAvailability.AlreadyPresent;
        if (count >= descriptor.MaxInstances) return DashboardPanelAvailability.InstanceLimit;
        return layout.Count >= DashboardLayoutRules.MaxPanels ? DashboardPanelAvailability.LayoutFull : DashboardPanelAvailability.Available;
    }

    /// <summary>
    /// Adds an entry of <paramref name="type"/> at its default size, at the end or at <paramref name="insertAt"/> (0 to
    /// count). Without <paramref name="settings"/> it starts with the closed lists at their defaults and no node or
    /// connection; the caller passes <see cref="DashboardPanelSettings.Initial"/> with the user's default node.
    /// </summary>
    public static DashboardEditResult Add(DashboardLayout layout, string type, AuthenticatedUserInfo? user,
        IReadOnlyDictionary<string, string>? settings = null, int? insertAt = null)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (DashboardPanelCatalog.Find(type) is not { } descriptor) return Refuse(layout, DashboardEditOutcome.UnknownType, null);

        var availability = Availability(layout, descriptor, user);
        if (availability != DashboardPanelAvailability.Available) return Refuse(layout, Outcome(availability), null);

        var initial = settings ?? DashboardPanelSettings.Initial(descriptor, null, null);
        foreach (var (key, value) in initial)
        {
            if (descriptor.FindSetting(key) is not { } setting) return Refuse(layout, DashboardEditOutcome.SettingNotDeclared, null);
            if (!setting.Accepts(value)) return Refuse(layout, DashboardEditOutcome.SettingValueInvalid, null);
        }

        var position = insertAt ?? layout.Count;
        if (position < 0 || position > layout.Count) return Refuse(layout, DashboardEditOutcome.InvalidPosition, null);

        var panel = new DashboardPanel(NextId(layout), descriptor.Key, descriptor.DefaultSize, initial);
        if (ConnectionTaken(layout, descriptor, panel.Id, panel.Setting(DashboardPanelSetting.ConnectionKey)))
            return Refuse(layout, DashboardEditOutcome.ConnectionInUse, null);

        var panels = layout.Panels.ToList();
        panels.Insert(position, panel);
        return Changed(layout, panels, panel.Id);
    }

    /// <summary>Removes the entry, whatever its type or the user's permissions; focus goes to the next entry, or the previous.</summary>
    public static DashboardEditResult Remove(DashboardLayout layout, string panelId)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var index = layout.IndexOf(panelId);
        if (index < 0) return Refuse(layout, DashboardEditOutcome.PanelNotFound, null);

        var panels = layout.Panels.ToList();
        panels.RemoveAt(index);
        var focus = panels.Count == 0 ? null : panels[Math.Min(index, panels.Count - 1)].Id;
        return Changed(layout, panels, focus);
    }

    /// <summary>Moves the entry <paramref name="delta"/> places (−1 is "before", +1 "after"); at an edge it stays put.</summary>
    public static DashboardEditResult MoveBy(DashboardLayout layout, string panelId, int delta)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var index = layout.IndexOf(panelId);
        if (index < 0) return Refuse(layout, DashboardEditOutcome.PanelNotFound, null);
        var target = (int)Math.Clamp((long)index + delta, 0, layout.Count - 1);
        return MoveTo(layout, panelId, target);
    }

    /// <summary>Moves the entry so that it ends at <paramref name="index"/> (0 to count − 1).</summary>
    public static DashboardEditResult MoveTo(DashboardLayout layout, string panelId, int index)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var current = layout.IndexOf(panelId);
        if (current < 0) return Refuse(layout, DashboardEditOutcome.PanelNotFound, null);
        if (index < 0 || index >= layout.Count) return Refuse(layout, DashboardEditOutcome.InvalidPosition, panelId);
        if (index == current) return new DashboardEditResult(layout, DashboardEditOutcome.Unchanged, panelId);

        var panels = layout.Panels.ToList();
        var panel = panels[current];
        panels.RemoveAt(current);
        panels.Insert(index, panel);
        return Changed(layout, panels, panelId);
    }

    /// <summary>
    /// Moves the entry to an insertion mark (0 to count): the gap before the entry at that position, as drag and drop
    /// shows it. The gaps on either side of the entry itself leave it where it is.
    /// </summary>
    public static DashboardEditResult MoveToInsertionPoint(DashboardLayout layout, string panelId, int insertionIndex)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var current = layout.IndexOf(panelId);
        if (current < 0) return Refuse(layout, DashboardEditOutcome.PanelNotFound, null);
        if (insertionIndex < 0 || insertionIndex > layout.Count) return Refuse(layout, DashboardEditOutcome.InvalidPosition, panelId);
        return MoveTo(layout, panelId, insertionIndex > current ? insertionIndex - 1 : insertionIndex);
    }

    /// <summary>Gives the entry one of the sizes its type admits. An entry of an unknown type is never resized.</summary>
    public static DashboardEditResult Resize(DashboardLayout layout, string panelId, DashboardPanelSize size)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var index = layout.IndexOf(panelId);
        if (index < 0) return Refuse(layout, DashboardEditOutcome.PanelNotFound, null);
        var panel = layout.Panels[index];
        if (DashboardPanelCatalog.Find(panel.Type) is not { } descriptor) return Refuse(layout, DashboardEditOutcome.UnknownType, panelId);
        if (!descriptor.Admits(size)) return Refuse(layout, DashboardEditOutcome.SizeNotAllowed, panelId);
        if (panel.Size == size) return new DashboardEditResult(layout, DashboardEditOutcome.Unchanged, panelId);

        var panels = layout.Panels.ToList();
        panels[index] = panel.WithSize(size);
        return Changed(layout, panels, panelId);
    }

    /// <summary>
    /// Steps through the sizes the type admits (positive is larger, Alt+↑), stopping at either end. A size the type does
    /// not list (a layout from another version) steps to the type's default size.
    /// </summary>
    public static DashboardEditResult StepSize(DashboardLayout layout, string panelId, int steps)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var panel = layout.Find(panelId);
        if (panel is null) return Refuse(layout, DashboardEditOutcome.PanelNotFound, null);
        if (DashboardPanelCatalog.Find(panel.Type) is not { } descriptor) return Refuse(layout, DashboardEditOutcome.UnknownType, panelId);

        var position = IndexOfSize(descriptor.Sizes, panel.Size);
        var target = position < 0
            ? descriptor.DefaultSize
            : descriptor.Sizes[(int)Math.Clamp((long)position + steps, 0, descriptor.Sizes.Count - 1)];
        return Resize(layout, panelId, target);
    }

    /// <summary>
    /// Sets a setting the type declares to a value it accepts, or clears it with null (back to the default, or to "choose"
    /// for a node or connection). A connection another entry of the type already reads is refused.
    /// </summary>
    public static DashboardEditResult Configure(DashboardLayout layout, string panelId, string key, string? value)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var index = layout.IndexOf(panelId);
        if (index < 0) return Refuse(layout, DashboardEditOutcome.PanelNotFound, null);
        var panel = layout.Panels[index];
        if (DashboardPanelCatalog.Find(panel.Type) is not { } descriptor) return Refuse(layout, DashboardEditOutcome.UnknownType, panelId);
        if (descriptor.FindSetting(key) is not { } setting) return Refuse(layout, DashboardEditOutcome.SettingNotDeclared, panelId);
        if (value is not null && !setting.Accepts(value)) return Refuse(layout, DashboardEditOutcome.SettingValueInvalid, panelId);
        if (setting.Kind == DashboardSettingKind.Connection && ConnectionTaken(layout, descriptor, panelId, value))
            return Refuse(layout, DashboardEditOutcome.ConnectionInUse, panelId);
        if (string.Equals(panel.Setting(key), value, StringComparison.Ordinal))
            return new DashboardEditResult(layout, DashboardEditOutcome.Unchanged, panelId);

        var panels = layout.Panels.ToList();
        panels[index] = panel.WithSetting(key, value);
        return Changed(layout, panels, panelId);
    }

    /// <summary>The lowest free <c>p‹n›</c>; always within the server's id rule, since a layout holds at most 24 entries.</summary>
    public static string NextId(DashboardLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var used = layout.Panels.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        for (var n = 1; ; n++)
        {
            var id = IdPrefix + n.ToString(CultureInfo.InvariantCulture);
            if (!used.Contains(id)) return id;
        }
    }

    /// <summary>The refusal an availability other than <see cref="DashboardPanelAvailability.Available"/> becomes.</summary>
    public static DashboardEditOutcome Outcome(DashboardPanelAvailability availability) => availability switch
    {
        DashboardPanelAvailability.Available => DashboardEditOutcome.Changed,
        DashboardPanelAvailability.PermissionMissing => DashboardEditOutcome.PermissionMissing,
        DashboardPanelAvailability.PermissionPending => DashboardEditOutcome.PermissionPending,
        DashboardPanelAvailability.AlreadyPresent => DashboardEditOutcome.AlreadyPresent,
        DashboardPanelAvailability.InstanceLimit => DashboardEditOutcome.InstanceLimit,
        DashboardPanelAvailability.LayoutFull => DashboardEditOutcome.LayoutFull,
        _ => throw new ArgumentOutOfRangeException(nameof(availability), availability, null)
    };

    /// <summary>Whether another entry of a per-connection type already reads <paramref name="connection"/> (none counts as a value).</summary>
    private static bool ConnectionTaken(DashboardLayout layout, DashboardPanelDescriptor descriptor, string panelId,
        string? connection) =>
        descriptor.Instancing == DashboardPanelInstancing.PerConnection &&
        layout.Panels.Any(p => string.Equals(p.Type, descriptor.Key, StringComparison.Ordinal) &&
                               !string.Equals(p.Id, panelId, StringComparison.Ordinal) &&
                               string.Equals(p.Setting(DashboardPanelSetting.ConnectionKey), connection, StringComparison.Ordinal));

    private static int IndexOfSize(IReadOnlyList<DashboardPanelSize> sizes, DashboardPanelSize size)
    {
        for (var i = 0; i < sizes.Count; i++)
            if (sizes[i] == size)
                return i;
        return -1;
    }

    private static DashboardEditResult Changed(DashboardLayout layout, List<DashboardPanel> panels, string? focus) =>
        new(layout with { Panels = panels }, DashboardEditOutcome.Changed, focus);

    private static DashboardEditResult Refuse(DashboardLayout layout, DashboardEditOutcome outcome, string? focus) =>
        new(layout, outcome, focus);
}
