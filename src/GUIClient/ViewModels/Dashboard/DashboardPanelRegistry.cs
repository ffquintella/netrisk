using System;
using System.Collections.Generic;
using System.Linq;
using GUIClient.Models.Dashboard;
using GUIClient.Tools.Dashboard;
using GUIClient.ViewModels.Dashboard.Panels;
using GUIClient.ViewModels.Dashboard.RiskIndex;

namespace GUIClient.ViewModels.Dashboard;

/// <summary>
/// The view-model factories of the panel types this version can show (S61 §6.3, §9.1: "a fábrica do view-model fica num
/// registro separado"), kept apart from the Avalonia-free catalogue. A type the catalogue declares and this registry does
/// not know — the vendor panels, until T459 adds theirs — is left out of a default layout and shown as unavailable in a
/// saved one. The ICR panels (T457) come from <see cref="IcrPanelFactories"/>, beside the index reads they use. The
/// view of each content is picked by type in <c>Views/Dashboard/DashboardPanelHost</c>.
/// </summary>
public static class DashboardPanelRegistry
{
    private static readonly IReadOnlyDictionary<string, Func<IDashboardPanelContent>> Factories =
        new Dictionary<string, Func<IDashboardPanelContent>>(StringComparer.Ordinal)
        {
            [DashboardPanelCatalog.RisksOverTime] = () => new RisksOverTimePanelViewModel(),
            [DashboardPanelCatalog.VulnerabilitiesStats] = () => new VulnerabilitiesStatsPanelViewModel(),
            [DashboardPanelCatalog.RisksPanel] = () => new RisksStatsPanelViewModel(),
            [DashboardPanelCatalog.VulnerabilitiesSla] = () => new SlaCompliancePanelViewModel()
        }
        .Concat(IcrPanelFactories.All)
        .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);

    public static bool CanRender(string type) => Factories.ContainsKey(type);

    public static IDashboardPanelContent? Create(DashboardPanel panel, DashboardPanelDescriptor descriptor) =>
        Factories.TryGetValue(descriptor.Key, out var create) ? create() : null;
}
