using System;
using System.Collections.Generic;
using System.Linq;
using DAL.Enums;
using GUIClient.Models.Dashboard;
using GUIClient.Tools.RiskIndex;

namespace GUIClient.Tools.Dashboard;

/// <summary>
/// The closed catalogue of main-dashboard panel types, v1 (S61 §6.3). A key is stable and never reused: renaming a panel
/// changes its resource, not its key. Adding a panel is adding an entry here, its strings and its view
/// (<c>ViewModels/Dashboard/DashboardPanelRegistry</c>).
/// </summary>
public static class DashboardPanelCatalog
{
    /// <summary>The permission of the Risks module (<c>ModuleAccess</c>, <c>/Statistics</c> risk actions after T458).</summary>
    public const string RiskManagementPermission = "riskmanagement";

    /// <summary>The permission of the Vulnerabilities module.</summary>
    public const string VulnerabilitiesPermission = "vulnerabilities";

    /// <summary>
    /// The Governance menu's permission: with <see cref="RiskManagementPermission"/>, what <c>/Statistics/SecurityControls</c>
    /// requires (T458, S61 §10.1 — <c>StatisticsController.ControlsPermission</c>).
    /// </summary>
    public const string GovernancePermission = "governance";

    public const string IcrHeadline = "icr.headline";
    public const string IcrTrend = "icr.trend";
    public const string IcrCategories = "icr.categories";
    public const string IcrAssetClasses = "icr.assetclasses";
    public const string IcrMonthly = "icr.monthly";
    public const string IcrRiskFactors = "icr.riskfactors";
    public const string IcrInventory = "icr.inventory";
    public const string IcrQuality = "icr.quality";
    public const string IcrTopRisks = "icr.toprisks";
    public const string IcrGovernance = "icr.governance";
    public const string VendorV1Cri = "vendor.v1cri";
    public const string VendorIndicators = "vendor.indicators";
    public const string RisksOverTime = "risks.overtime";
    public const string RisksPanel = "risks.panel";
    public const string VulnerabilitiesStats = "vulnerabilities.stats";
    public const string VulnerabilitiesSla = "vulnerabilities.sla";
    public const string ControlsSecurity = "controls.security";

    /// <summary>The trend and reading windows, in days (§6.4).</summary>
    public static readonly IReadOnlyList<string> WindowChoices = ["30", "90", "365"];

    /// <summary>The trend's series: the ICR or one category, as the lower-case names of <see cref="RiskIndexCategory"/>.</summary>
    public static readonly IReadOnlyList<string> SeriesChoices =
        Enum.GetNames<RiskIndexCategory>().Select(n => n.ToLowerInvariant()).ToList();

    /// <summary>The asset-class filter: every class, or one of the module's tab groups (<see cref="NodeKeyRules.TabTerms"/>).</summary>
    public const string AllClasses = "all";

    public static readonly IReadOnlyList<string> ClassChoices =
        new[] { AllClasses }.Concat(NodeKeyRules.TabTerms).ToList();

    /// <summary>
    /// The classes of the risk-factor and inventory panels: the server reads those per class (a tab is required, §8.2),
    /// so they offer no "all" and start on the first tab, as the module does.
    /// </summary>
    public static readonly IReadOnlyList<string> TabClassChoices = NodeKeyRules.TabTerms;

    // Size families, each in non-decreasing area: the order Alt+Up walks.
    private static readonly IReadOnlyList<DashboardPanelSize> Compact = [new(3, 1), new(4, 1), new(6, 1)];
    private static readonly IReadOnlyList<DashboardPanelSize> Reference = [new(3, 1), new(4, 1), new(6, 1), new(6, 2)];
    private static readonly IReadOnlyList<DashboardPanelSize> Strip = [new(6, 1), new(8, 1), new(12, 1), new(6, 2), new(12, 2)];
    private static readonly IReadOnlyList<DashboardPanelSize> Wide = [new(8, 1), new(12, 1), new(12, 2)];

    private static readonly IReadOnlyList<DashboardPanelSize> Chart =
        [new(4, 2), new(6, 2), new(8, 2), new(6, 3), new(12, 2), new(12, 3)];

    private static readonly IReadOnlyList<string> IndexView = [RiskIndexAccess.ViewPermission];
    private static readonly IReadOnlyList<string> Risks = [RiskManagementPermission];
    private static readonly IReadOnlyList<string> Vulnerabilities = [VulnerabilitiesPermission];

    // The controls' statistics sum open risks per control, so they need the risk register's permission too (§10.1).
    private static readonly IReadOnlyList<string> Controls = [GovernancePermission, RiskManagementPermission];

    private static DashboardPanelSetting Window(string @default) =>
        DashboardPanelSetting.Choice(DashboardPanelSetting.WindowDaysKey, @default, WindowChoices);

    private static readonly DashboardPanelSetting Series =
        DashboardPanelSetting.Choice(DashboardPanelSetting.SeriesKey, "icr", SeriesChoices);

    private static readonly DashboardPanelSetting Class =
        DashboardPanelSetting.Choice(DashboardPanelSetting.ClassKey, AllClasses, ClassChoices);

    private static readonly DashboardPanelSetting TabClass =
        DashboardPanelSetting.Choice(DashboardPanelSetting.ClassKey, TabClassChoices[0], TabClassChoices);

    private static readonly DashboardPanelSetting Node = DashboardPanelSetting.Node;

    private static DashboardPanelDescriptor Index(string key, DashboardPanelInstancing instancing, DashboardPanelSize size,
        IReadOnlyList<DashboardPanelSize> sizes, string source, params DashboardPanelSetting[] settings) =>
        new(key, DashboardPanelCategory.RiskIndex, IndexView, sizes, size, instancing, settings, [source],
            DashboardPanelRefresh.RiskIndex);

    public static readonly IReadOnlyList<DashboardPanelDescriptor> All =
    [
        Index(IcrHeadline, DashboardPanelInstancing.Multiple, new(3, 1), Compact, "/RiskIndex/Summary", Node),
        Index(IcrTrend, DashboardPanelInstancing.Multiple, new(6, 1), Strip, "/RiskIndex/Trend", Node, Window("90"), Series),
        Index(IcrCategories, DashboardPanelInstancing.Multiple, new(6, 1), Strip, "/RiskIndex/Summary", Node),
        Index(IcrAssetClasses, DashboardPanelInstancing.Multiple, new(6, 1), Strip, "/RiskIndex/Summary", Node),
        Index(IcrMonthly, DashboardPanelInstancing.Single, new(6, 2), Chart, "/RiskIndex/MonthlySummary", Node, Class),
        Index(IcrRiskFactors, DashboardPanelInstancing.Single, new(6, 2), Chart, "/RiskIndex/RiskFactors", Node, TabClass),
        Index(IcrInventory, DashboardPanelInstancing.Single, new(6, 1), Strip, "/RiskIndex/Inventory", Node, TabClass),
        Index(IcrQuality, DashboardPanelInstancing.Single, new(4, 1), Compact, "/RiskIndex/Quality", Node),
        Index(IcrTopRisks, DashboardPanelInstancing.Single, new(6, 2), Chart, "/RiskIndex/TopRisks", Node) with
        {
            RequiredPermissions = [RiskIndexAccess.ViewPermission, RiskManagementPermission]
        },
        Index(IcrGovernance, DashboardPanelInstancing.Single, new(12, 1), Wide, "/RiskIndex/GovernanceIndicators", Node),
        new(VendorV1Cri, DashboardPanelCategory.Vendors, IndexView, Reference, new(4, 1), DashboardPanelInstancing.PerConnection,
            [DashboardPanelSetting.Connection, Window("90")], ["/RiskIndex/Indicators", "/RiskIndex/Indicators/History"],
            DashboardPanelRefresh.Vendor),
        new(VendorIndicators, DashboardPanelCategory.Vendors, IndexView, Strip, new(6, 1), DashboardPanelInstancing.Single,
            [Node], ["/RiskIndex/Indicators"], DashboardPanelRefresh.Vendor),
        // 90 days: what the panel read before it was configurable (StatisticsRestService sent daysSpan=90), so a user who
        // never configures it sees the same chart (§13, criterion 1).
        new(RisksOverTime, DashboardPanelCategory.Risks, Risks, Chart, new(6, 2), DashboardPanelInstancing.Single,
            [Window("90")], ["/Statistics/RisksOverTime"], DashboardPanelRefresh.Statistics),
        new(RisksPanel, DashboardPanelCategory.Risks, Risks, Chart, new(6, 2), DashboardPanelInstancing.Single,
            [], ["/Statistics/Risks/Numbers", "/Statistics/Risks/TopGroups"], DashboardPanelRefresh.Statistics),
        new(VulnerabilitiesStats, DashboardPanelCategory.Vulnerabilities, Vulnerabilities, Chart, new(6, 2),
            DashboardPanelInstancing.Single, [], ["/Statistics/Vulnerabilities"], DashboardPanelRefresh.Statistics),
        new(VulnerabilitiesSla, DashboardPanelCategory.Vulnerabilities, Vulnerabilities, Chart, new(6, 2),
            DashboardPanelInstancing.Single, [], ["/Vulnerabilities/sla/compliance"], DashboardPanelRefresh.Statistics),
        // S61 §10.1: T458 named the route's permissions, governance and riskmanagement; T459 wires the panel with them.
        new(ControlsSecurity, DashboardPanelCategory.GovernanceAndControls, Controls, Chart, new(6, 2),
            DashboardPanelInstancing.Single, [], ["/Statistics/SecurityControls"], DashboardPanelRefresh.Statistics)
    ];

    private static readonly IReadOnlyDictionary<string, DashboardPanelDescriptor> ByKey =
        All.ToDictionary(d => d.Key, StringComparer.Ordinal);

    /// <summary>The type with <paramref name="key"/>, or null for a key this version does not know.</summary>
    public static DashboardPanelDescriptor? Find(string? key) =>
        key is not null && ByKey.TryGetValue(key, out var descriptor) ? descriptor : null;

    /// <summary>The resource key that names a picker group.</summary>
    public static string CategoryNameKey(DashboardPanelCategory category) => $"DashboardPanelCategory_{category}";
}
