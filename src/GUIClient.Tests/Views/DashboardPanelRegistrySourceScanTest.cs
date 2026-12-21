using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using GUIClient.Tests.Tools.RiskIndex;
using GUIClient.Tools.Dashboard;
using Xunit;

namespace GUIClient.Tests.Views;

/// <summary>
/// S61 §9.1 (T457, T459): every panel type the catalogue offers is drawn in this version — it has a factory in the
/// registry, so <c>DashboardPanelRegistry.CanRender</c> is true, and the view-model the factory builds has a template in
/// the panel frame. A type missing either would show the "not available in this version" card. Source scans, because
/// this project does not load Avalonia.
/// </summary>
public class DashboardPanelRegistrySourceScanTest
{
    private static readonly string[] RegistryFiles =
    [
        "ViewModels/Dashboard/DashboardPanelRegistry.cs",
        "ViewModels/Dashboard/RiskIndex/IcrPanelViewModels.cs",
        "ViewModels/Dashboard/RiskIndex/VendorPanelFactories.cs"
    ];

    private static readonly Regex Factory = new(@"\[DashboardPanelCatalog\.(?<type>\w+)\]\s*=\s*\(\)\s*=>\s*new\s+(?<vm>\w+)\(",
        RegexOptions.Compiled);

    private static (string Type, string ViewModel)[] Factories()
    {
        var client = RiskIndexTestText.ClientDirectory();
        return RegistryFiles
            .SelectMany(file => Factory.Matches(File.ReadAllText(Path.Combine(client, file))))
            .Select(m => (m.Groups["type"].Value, m.Groups["vm"].Value))
            .ToArray();
    }

    [Fact]
    public void TestEveryCatalogueTypeHasAFactory()
    {
        var keys = DashboardPanelCatalog.All.Select(d => d.Key).ToHashSet(StringComparer.Ordinal);
        var catalogueNames = typeof(DashboardPanelCatalog).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f is { IsLiteral: true } && f.FieldType == typeof(string) && keys.Contains((string)f.GetRawConstantValue()!))
            .Select(f => f.Name)
            .ToList();
        var registered = Factories().Select(f => f.Type).ToList();

        Assert.Equal(keys.Count, catalogueNames.Count);
        Assert.Empty(catalogueNames.Except(registered));
        Assert.Equal(registered.Count, registered.Distinct().Count());
    }

    [Fact]
    public void TestEveryFactorysViewModelHasATemplateInThePanelFrame()
    {
        var host = File.ReadAllText(Path.Combine(RiskIndexTestText.ClientDirectory(), "Views", "Dashboard", "DashboardPanelHost.axaml"));

        var missing = Factories()
            .Where(f => !Regex.IsMatch(host, $@"<DataTemplate\s+DataType=""\w+:{f.ViewModel}"""))
            .Select(f => f.ViewModel)
            .ToList();

        Assert.NotEmpty(Factories());
        Assert.Empty(missing);
    }
}
