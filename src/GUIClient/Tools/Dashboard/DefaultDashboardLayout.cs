using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using GUIClient.Models.Dashboard;
using GUIClient.Tools.RiskIndex;
using Model.Authentication;

namespace GUIClient.Tools.Dashboard;

/// <summary>
/// What a default is resolved for: the signed-in user, the node their panels default to
/// (<see cref="DashboardPanelSettings.DefaultNode"/>; null means "choose the unit") and a Vision One connection with a
/// posture reading the user can see, if any.
/// </summary>
public sealed record DashboardDefaultContext(AuthenticatedUserInfo? User, string? DefaultNode, string? VisionOneConnection);

/// <summary>
/// The layout of a user with none of their own (S61 §6.5): the organisation default when there is one, otherwise the
/// factory layout, a pure function of the user's permissions. Either way the panels the user cannot read are taken out
/// (a default never shows a "no access" card), every node is the user's own default node and every Vision One connection
/// the user's own (T459) — so a default never names a unit or a unit's connection. Nothing is copied to the user: until
/// they save, they follow the default.
/// </summary>
public static class DefaultDashboardLayout
{
    /// <summary>The layout a user without one of their own sees; empty when nothing is left after filtering.</summary>
    public static DashboardLayout Resolve(DashboardLayout? organisationDefault, DashboardDefaultContext context) =>
        organisationDefault is null ? Factory(context) : ForUser(organisationDefault, context);

    /// <summary>
    /// The factory layout. With the index readable: the headline (3), the trend (6) and the Vision One CRI (3) — or,
    /// without a connection, the headline (4) and the trend (8), since 9 is not a span a layout may hold — then the
    /// categories and the asset classes (6 each). Then today's four panels (6×2), in today's order.
    /// </summary>
    public static DashboardLayout Factory(DashboardDefaultContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var connection = DashboardPanelSetting.Connection.Accepts(context.VisionOneConnection) ? context.VisionOneConnection : null;
        var template = new List<DashboardPanel>();

        if (RiskIndexAccess.CanView(context.User))
        {
            if (connection is not null)
            {
                template.Add(Entry(DashboardPanelCatalog.IcrHeadline, new(3, 1)));
                template.Add(Entry(DashboardPanelCatalog.IcrTrend, new(6, 1)));
                template.Add(Entry(DashboardPanelCatalog.VendorV1Cri, new(3, 1), connection));
            }
            else
            {
                template.Add(Entry(DashboardPanelCatalog.IcrHeadline, new(4, 1)));
                template.Add(Entry(DashboardPanelCatalog.IcrTrend, new(8, 1)));
            }

            template.Add(Entry(DashboardPanelCatalog.IcrCategories, new(6, 1)));
            template.Add(Entry(DashboardPanelCatalog.IcrAssetClasses, new(6, 1)));
        }

        template.Add(Entry(DashboardPanelCatalog.RisksOverTime, new(6, 2)));
        template.Add(Entry(DashboardPanelCatalog.VulnerabilitiesStats, new(6, 2)));
        template.Add(Entry(DashboardPanelCatalog.RisksPanel, new(6, 2)));
        template.Add(Entry(DashboardPanelCatalog.VulnerabilitiesSla, new(6, 2)));

        var resolved = ForUser(new DashboardLayout(Numbered(template)), context);
        return resolved with { Panels = Numbered(resolved.Panels) };
    }

    /// <summary>
    /// A default (the organisation's, or the factory template) as this user sees it: unknown types and types the user
    /// cannot read dropped, instance and panel limits applied, sizes the type does not admit set to its default size,
    /// undeclared or invalid settings dropped, the node replaced by the user's default node, the connection by the user's
    /// Vision One connection — a per-connection entry is dropped when the user has none, as the factory leaves it out —
    /// and ids made valid and unique.
    /// </summary>
    public static DashboardLayout ForUser(DashboardLayout template, DashboardDefaultContext context)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(context);
        var kept = new List<DashboardPanel>();

        foreach (var panel in template.Panels)
        {
            if (kept.Count == DashboardLayoutRules.MaxPanels) break;
            if (DashboardPanelCatalog.Find(panel.Type) is not { } descriptor) continue;
            if (!DashboardPanelAccess.CanRead(descriptor, context.User)) continue;

            var candidate = new DashboardPanel(panel.Id, descriptor.Key, descriptor.Admits(panel.Size) ? panel.Size : descriptor.DefaultSize,
                DefaultSettings(descriptor, panel, context));
            if (descriptor.Instancing == DashboardPanelInstancing.PerConnection &&
                candidate.Setting(DashboardPanelSetting.ConnectionKey) is null)
                continue;
            var layoutSoFar = new DashboardLayout(kept);
            if (layoutSoFar.CountOf(descriptor.Key) >= descriptor.MaxInstances) continue;
            if (descriptor.Instancing == DashboardPanelInstancing.PerConnection &&
                kept.Any(p => p.Type == descriptor.Key &&
                              p.Setting(DashboardPanelSetting.ConnectionKey) == candidate.Setting(DashboardPanelSetting.ConnectionKey)))
                continue;

            if (!DashboardLayoutRules.IsValidId(candidate.Id) || layoutSoFar.IndexOf(candidate.Id) >= 0)
                candidate = candidate with { Id = DashboardLayoutEditor.NextId(new DashboardLayout(kept.Concat(template.Panels))) };
            kept.Add(candidate);
        }

        return new DashboardLayout(kept);
    }

    private static IEnumerable<KeyValuePair<string, string>> DefaultSettings(DashboardPanelDescriptor descriptor, DashboardPanel panel,
        DashboardDefaultContext context)
    {
        foreach (var setting in descriptor.Settings)
        {
            var value = setting.Kind switch
            {
                DashboardSettingKind.Node => context.DefaultNode,
                DashboardSettingKind.Connection => ConnectionFor(descriptor, context),
                _ => panel.Setting(setting.Key)
            };
            if (setting.Accepts(value)) yield return new KeyValuePair<string, string>(setting.Key, value!);
        }
    }

    /// <summary>
    /// The connection a default's entry shows: the user's Vision One connection for <c>vendor.v1cri</c>, whatever the
    /// stored one (an administrator's connection may sit outside this user's scope); none for a type of another vendor.
    /// </summary>
    private static string? ConnectionFor(DashboardPanelDescriptor descriptor, DashboardDefaultContext context) =>
        descriptor.Key == DashboardPanelCatalog.VendorV1Cri ? context.VisionOneConnection : null;

    /// <summary>A template entry: the node is written as the organisation and replaced per user by <see cref="ForUser"/>.</summary>
    private static DashboardPanel Entry(string type, DashboardPanelSize size, string? connection = null)
    {
        var descriptor = DashboardPanelCatalog.Find(type)!;
        return new DashboardPanel("", type, size, DashboardPanelSettings.Initial(descriptor, NodeKeyRules.Organization, connection));
    }

    private static List<DashboardPanel> Numbered(IEnumerable<DashboardPanel> panels) =>
        panels.Select((p, i) => p with { Id = DashboardLayoutEditor.IdPrefix + (i + 1).ToString(CultureInfo.InvariantCulture) }).ToList();
}
