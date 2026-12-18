using System;
using System.Collections.Generic;
using System.Linq;
using GUIClient.Models.Dashboard;

namespace GUIClient.Tools.Dashboard;

/// <summary>A rule a layout breaks: a code (the server's where the rule is the server's) and the panel it concerns, if any.</summary>
public sealed record DashboardLayoutViolation(string Code, string? PanelId);

/// <summary>
/// What makes a layout valid. The shape rules mirror the server's validation (S61 §7.3) so the editor can never build a
/// layout the server refuses; the catalogue rules are the client's own (sizes a type admits, instance limits, setting
/// values) and skip types this version does not know, whose entries are preserved as they came.
/// </summary>
public static class DashboardLayoutRules
{
    public const string SchemaUnsupported = "layout_schema_unsupported";
    public const string TooManyPanels = "layout_too_many_panels";
    public const string Invalid = "layout_invalid";
    public const string SizeNotAllowed = "panel_size_not_allowed";
    public const string InstanceLimit = "panel_instance_limit";
    public const string SettingInvalid = "panel_setting_invalid";
    public const string ConnectionInUse = "panel_connection_in_use";

    /// <summary>The most panels one layout holds (§6.2, §7.3).</summary>
    public const int MaxPanels = 24;

    /// <summary>The most entries of one multi-instance type (§6.2).</summary>
    public const int MaxInstancesPerType = 4;

    public const int MaxIdLength = 16;
    public const int MaxTypeLength = 64;
    public const int MaxSettings = 8;
    public const int MaxSettingKeyLength = 32;
    public const int MaxSettingValueLength = 128;

    public static readonly IReadOnlyList<int> ColSpans = [3, 4, 6, 8, 12];
    public static readonly IReadOnlyList<int> RowSpans = [1, 2, 3];

    /// <summary><c>^[a-z0-9]{1,16}$</c>.</summary>
    public static bool IsValidId(string? id) =>
        id is { Length: > 0 and <= MaxIdLength } && id.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9');

    /// <summary><c>^[a-z0-9]+(\.[a-z0-9_]+){1,3}$</c>, at most 64 characters.</summary>
    public static bool IsValidType(string? type)
    {
        if (type is not { Length: > 0 and <= MaxTypeLength }) return false;
        var segments = type.Split('.');
        if (segments.Length is < 2 or > 4) return false;
        if (segments[0].Length == 0 || !segments[0].All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9')) return false;
        return segments.Skip(1).All(s => s.Length > 0 && s.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_'));
    }

    /// <summary><c>^[a-zA-Z][a-zA-Z0-9]{0,31}$</c>.</summary>
    public static bool IsValidSettingKey(string? key) =>
        key is { Length: > 0 and <= MaxSettingKeyLength } && IsAsciiLetter(key[0]) &&
        key.All(c => IsAsciiLetter(c) || c is >= '0' and <= '9');

    public static bool IsValidSize(DashboardPanelSize size) => ColSpans.Contains(size.ColSpan) && RowSpans.Contains(size.RowSpan);

    /// <summary>The server's rules (§7.3), less the body size, which depends on the serializer.</summary>
    public static IReadOnlyList<DashboardLayoutViolation> ShapeViolations(DashboardLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var violations = new List<DashboardLayoutViolation>();
        if (layout.Schema != DashboardLayout.CurrentSchema) violations.Add(new(SchemaUnsupported, null));
        if (layout.Count > MaxPanels) violations.Add(new(TooManyPanels, null));

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var panel in layout.Panels)
        {
            var valid = IsValidId(panel.Id) && seen.Add(panel.Id) && IsValidType(panel.Type) && IsValidSize(panel.Size) &&
                        panel.Settings.Count <= MaxSettings &&
                        panel.Settings.All(kv => IsValidSettingKey(kv.Key) && kv.Value.Length <= MaxSettingValueLength);
            if (!valid) violations.Add(new(Invalid, panel.Id));
        }

        return violations;
    }

    /// <summary>The client's rules for the types it knows: admitted size, instance limits, declared settings' values.</summary>
    public static IReadOnlyList<DashboardLayoutViolation> CatalogueViolations(DashboardLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var violations = new List<DashboardLayoutViolation>();
        foreach (var group in layout.Panels.GroupBy(p => p.Type, StringComparer.Ordinal))
        {
            if (DashboardPanelCatalog.Find(group.Key) is not { } descriptor) continue;
            var panels = group.ToList();
            if (panels.Count > descriptor.MaxInstances) violations.Add(new(InstanceLimit, panels[^1].Id));

            if (descriptor.Instancing == DashboardPanelInstancing.PerConnection)
                violations.AddRange(panels
                    .GroupBy(p => p.Setting(DashboardPanelSetting.ConnectionKey) ?? "", StringComparer.Ordinal)
                    .Where(g => g.Count() > 1)
                    .Select(g => new DashboardLayoutViolation(ConnectionInUse, g.Last().Id)));

            foreach (var panel in panels)
            {
                if (!descriptor.Admits(panel.Size)) violations.Add(new(SizeNotAllowed, panel.Id));
                if (panel.Settings.Any(kv => descriptor.FindSetting(kv.Key) is { } setting && !setting.Accepts(kv.Value)))
                    violations.Add(new(SettingInvalid, panel.Id));
            }
        }

        return violations;
    }

    public static IReadOnlyList<DashboardLayoutViolation> Violations(DashboardLayout layout) =>
        ShapeViolations(layout).Concat(CatalogueViolations(layout)).ToList();

    public static bool IsValid(DashboardLayout layout) => Violations(layout).Count == 0;

    private static bool IsAsciiLetter(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z';
}
