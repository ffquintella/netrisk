using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ClientServices.Interfaces;
using GUIClient.Models.Dashboard;
using GUIClient.Tools.Dashboard;
using GUIClient.ViewModels.Dashboard.Panels;
using GUIClient.ViewModels.Dashboard.RiskIndex;
using Microsoft.Extensions.DependencyInjection;

namespace GUIClient.ViewModels.Dashboard;

/// <summary>
/// The view-model factories of the panel types this version can show (S61 §6.3, §9.1: "a fábrica do view-model fica num
/// registro separado"), kept apart from the Avalonia-free catalogue. A type the catalogue declares and this registry does
/// not know is left out of a default layout and shown as unavailable in a saved one; since T459 every v1 type is here.
/// The ICR (T457) and vendor (T459) panels come from <see cref="IcrPanelFactories"/> and <see cref="VendorPanelFactories"/>,
/// beside the index reads they use. The view of each content is picked by type in <c>Views/Dashboard/DashboardPanelHost</c>.
/// </summary>
public static class DashboardPanelRegistry
{
    private static readonly IReadOnlyDictionary<string, Func<IDashboardPanelContent>> Factories =
        new Dictionary<string, Func<IDashboardPanelContent>>(StringComparer.Ordinal)
        {
            [DashboardPanelCatalog.RisksOverTime] = () => new RisksOverTimePanelViewModel(),
            [DashboardPanelCatalog.VulnerabilitiesStats] = () => new VulnerabilitiesStatsPanelViewModel(),
            [DashboardPanelCatalog.RisksPanel] = () => new RisksStatsPanelViewModel(),
            [DashboardPanelCatalog.VulnerabilitiesSla] = () => new SlaCompliancePanelViewModel(),
            [DashboardPanelCatalog.ControlsSecurity] = () =>
                new SecurityControlsPanelViewModel(Program.ServiceProvider.GetRequiredService<IStatisticsService>(), Text,
                    CultureInfo.CurrentCulture)
        }
        .Concat(IcrPanelFactories.All)
        .Concat(VendorPanelFactories.All)
        .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);

    public static bool CanRender(string type) => Factories.ContainsKey(type);

    public static IDashboardPanelContent? Create(DashboardPanel panel, DashboardPanelDescriptor descriptor) =>
        Factories.TryGetValue(descriptor.Key, out var create) ? create() : null;

    private static string? Text(string key)
    {
        var localized = ViewModelBase.Localizer[key];
        return localized.ResourceNotFound ? null : localized.Value;
    }
}
