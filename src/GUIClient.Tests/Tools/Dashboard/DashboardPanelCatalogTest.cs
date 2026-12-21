using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using GUIClient.Models.Dashboard;
using GUIClient.Tests.Tools.RiskIndex;
using GUIClient.Tools.Dashboard;
using JetBrains.Annotations;
using Xunit;
using C = GUIClient.Tools.Dashboard.DashboardPanelCatalog;
using I = GUIClient.Tools.Dashboard.DashboardPanelInstancing;

namespace GUIClient.Tests.Tools.Dashboard;

/// <summary>
/// T453 (S61 §6.3, §9.2, §11): the catalogue is the spec's table — unique keys in the server's type format, every name
/// and description in the three resource files, every permission a real one, sizes the server accepts — and no vendor
/// panel reads an index route, nor the other way round.
/// </summary>
[TestSubject(typeof(DashboardPanelCatalog))]
public class DashboardPanelCatalogTest
{
    /// <summary>S61 §6.3, row by row: key, permissions, instances and default size.</summary>
    private static readonly (string Key, string Permissions, I Instancing, int ColSpan, int RowSpan)[] Rows =
    [
        (C.IcrHeadline, "risk_index_view", I.Multiple, 3, 1),
        (C.IcrTrend, "risk_index_view", I.Multiple, 6, 1),
        (C.IcrCategories, "risk_index_view", I.Multiple, 6, 1),
        (C.IcrAssetClasses, "risk_index_view", I.Multiple, 6, 1),
        (C.IcrMonthly, "risk_index_view", I.Single, 6, 2),
        (C.IcrRiskFactors, "risk_index_view", I.Single, 6, 2),
        (C.IcrInventory, "risk_index_view", I.Single, 6, 1),
        (C.IcrQuality, "risk_index_view", I.Single, 4, 1),
        (C.IcrTopRisks, "risk_index_view+riskmanagement", I.Single, 6, 2),
        (C.IcrGovernance, "risk_index_view", I.Single, 12, 1),
        (C.VendorV1Cri, "risk_index_view", I.PerConnection, 4, 1),
        (C.VendorIndicators, "risk_index_view", I.Single, 6, 1),
        (C.RisksOverTime, "riskmanagement", I.Single, 6, 2),
        (C.RisksPanel, "riskmanagement", I.Single, 6, 2),
        (C.VulnerabilitiesStats, "vulnerabilities", I.Single, 6, 2),
        (C.VulnerabilitiesSla, "vulnerabilities", I.Single, 6, 2),
        (C.ControlsSecurity, "governance+riskmanagement", I.Single, 6, 2)
    ];

    public static TheoryData<string, string, I, int, int> SpecTable()
    {
        var data = new TheoryData<string, string, I, int, int>();
        foreach (var row in Rows) data.Add(row.Key, row.Permissions, row.Instancing, row.ColSpan, row.RowSpan);
        return data;
    }

    [Theory]
    [MemberData(nameof(SpecTable))]
    public void TestEachTypeIsTheSpecsRow(string key, string permissions, I instancing, int colSpan, int rowSpan)
    {
        var descriptor = C.Find(key)!;

        Assert.Equal(permissions, string.Join("+", descriptor.RequiredPermissions));
        Assert.Equal(instancing, descriptor.Instancing);
        Assert.Equal(new DashboardPanelSize(colSpan, rowSpan), descriptor.DefaultSize);
    }

    [Fact]
    public void TestTheCatalogueHoldsExactlyTheSpecsTypesUnderUniqueKeysInTheServersFormat()
    {
        var keys = C.All.Select(d => d.Key).ToList();

        Assert.Equal(Rows.Select(row => row.Key).Order(StringComparer.Ordinal), keys.Order(StringComparer.Ordinal));
        Assert.Equal(keys.Count, keys.Distinct(StringComparer.Ordinal).Count());
        Assert.All(keys, k => Assert.True(DashboardLayoutRules.IsValidType(k), k));
        Assert.Null(C.Find(DashboardTestSupport.FutureType));
        Assert.Null(C.Find(null));
    }

    /// <summary>T459 retired the "permission pending" state: every type now names the permissions its routes demand.</summary>
    [Fact]
    public void TestEveryTypeNamesThePermissionsItNeeds()
    {
        Assert.All(C.All, d => Assert.NotEmpty(d.RequiredPermissions));
        Assert.Equal(["/Statistics/SecurityControls"], C.Find(C.ControlsSecurity)!.Sources);
    }

    [Fact]
    public void TestEverySizeIsOneTheServerAcceptsListedInGrowingAreaWithTheDefaultAmongThem()
    {
        foreach (var descriptor in C.All)
        {
            Assert.All(descriptor.Sizes, s => Assert.True(DashboardLayoutRules.IsValidSize(s), $"{descriptor.Key} {s}"));
            Assert.Contains(descriptor.DefaultSize, descriptor.Sizes);
            Assert.Equal(descriptor.Sizes.Count, descriptor.Sizes.Distinct().Count());
            Assert.Equal(descriptor.Sizes.OrderBy(s => s.Area), descriptor.Sizes);
        }
    }

    /// <summary>The factory layout's spans (§6.5) must be sizes their types admit, or the editor would refuse them.</summary>
    [Fact]
    public void TestTheFactoryRowSizesAreAdmitted()
    {
        Assert.True(C.Find(C.IcrHeadline)!.Admits(new DashboardPanelSize(4, 1)));
        Assert.True(C.Find(C.IcrTrend)!.Admits(new DashboardPanelSize(8, 1)));
        Assert.True(C.Find(C.VendorV1Cri)!.Admits(new DashboardPanelSize(3, 1)));
    }

    [Fact]
    public void TestEverySettingIsAKeyTheServerAcceptsWithAClosedListOrAPicker()
    {
        foreach (var descriptor in C.All)
        {
            Assert.True(descriptor.Settings.Count <= DashboardLayoutRules.MaxSettings);
            Assert.Equal(descriptor.Settings.Count, descriptor.Settings.Select(s => s.Key).Distinct().Count());
            foreach (var setting in descriptor.Settings)
            {
                Assert.True(DashboardLayoutRules.IsValidSettingKey(setting.Key), setting.Key);
                if (setting.Kind == DashboardSettingKind.Choice)
                {
                    Assert.Contains(setting.Default!, setting.Choices);
                    Assert.All(setting.Choices, c => Assert.True(setting.Accepts(c)));
                }
                else
                {
                    Assert.Empty(setting.Choices);
                    Assert.Null(setting.Default);
                }
            }
        }

        Assert.Equal(["30", "90", "365"], C.WindowChoices);
        Assert.Equal(["icr", "reg", "exp", "ame", "ctl", "gov", "ter"], C.SeriesChoices);
        Assert.Equal(["all", "devices", "internetfacing", "identities", "applications", "clouds"], C.ClassChoices);
        Assert.Equal(["devices", "internetfacing", "identities", "applications", "clouds"], C.TabClassChoices);
    }

    /// <summary>
    /// T457: the server reads risk factors and inventory one class at a time (a tab is required, S40 §8.2), so those two
    /// panels offer the classes without "all" and start on the module's first tab; the monthly summary keeps "all".
    /// </summary>
    [Theory]
    [InlineData(C.IcrRiskFactors, "devices", false)]
    [InlineData(C.IcrInventory, "devices", false)]
    [InlineData(C.IcrMonthly, "all", true)]
    public void TestTheClassSettingOffersAllOnlyWhereTheRouteReadsIt(string key, string @default, bool offersAll)
    {
        var setting = C.Find(key)!.FindSetting("class")!;

        Assert.Equal(@default, setting.Default);
        Assert.Equal(offersAll, setting.Accepts("all"));
        Assert.True(setting.Accepts("clouds"));
    }

    [Theory]
    [InlineData(C.IcrTrend, "node,windowDays,series")]
    [InlineData(C.IcrMonthly, "node,class")]
    [InlineData(C.IcrRiskFactors, "node,class")]
    [InlineData(C.IcrInventory, "node,class")]
    [InlineData(C.VendorV1Cri, "connection,windowDays")]
    [InlineData(C.RisksOverTime, "windowDays")]
    [InlineData(C.RisksPanel, "")]
    [InlineData(C.VulnerabilitiesSla, "")]
    public void TestTheConfigurationIsTheSpecs(string key, string settings)
    {
        Assert.Equal(settings, string.Join(",", C.Find(key)!.Settings.Select(s => s.Key)));
    }

    /// <summary>
    /// T455: today's "Risks over time" reads 90 days (the client always sent <c>daysSpan=90</c>), so the default of its
    /// window is 90 — criterion 1, the default layout shows the same chart. T453 had assumed thirty.
    /// </summary>
    [Fact]
    public void TestTheIndexWindowAndTheRisksWindowDefaultToTodaysNinetyDays()
    {
        Assert.Equal("90", C.Find(C.IcrTrend)!.FindSetting("windowDays")!.Default);
        Assert.Equal("90", C.Find(C.RisksOverTime)!.FindSetting("windowDays")!.Default);
    }

    /// <summary>§6.3 and principle 3: no vendor panel draws the ICR series, and no index panel reads a vendor indicator.</summary>
    [Fact]
    public void TestVendorAndIndexPanelsNeverReadEachOthersRoutes()
    {
        foreach (var descriptor in C.All.Where(d => d.Category == DashboardPanelCategory.Vendors))
            Assert.All(descriptor.Sources, s => Assert.StartsWith("/RiskIndex/Indicators", s, StringComparison.Ordinal));
        foreach (var descriptor in C.All.Where(d => d.Category == DashboardPanelCategory.RiskIndex))
            Assert.All(descriptor.Sources, s => Assert.False(s.StartsWith("/RiskIndex/Indicators", StringComparison.Ordinal), s));
    }

    [Fact]
    public void TestEachTypeDeclaresTheCadenceOfItsSource()
    {
        foreach (var descriptor in C.All)
        {
            var expected = descriptor.Category switch
            {
                DashboardPanelCategory.RiskIndex => DashboardPanelRefresh.RiskIndex,
                DashboardPanelCategory.Vendors => DashboardPanelRefresh.Vendor,
                _ => DashboardPanelRefresh.Statistics
            };
            Assert.Equal(expected, descriptor.Refresh);
        }

        Assert.Equal((TimeSpan.FromMinutes(1), false), (DashboardPanelRefresh.Statistics.Interval, DashboardPanelRefresh.Statistics.GatedBySnapshotDate));
        Assert.Equal((TimeSpan.FromMinutes(15), true), (DashboardPanelRefresh.RiskIndex.Interval, DashboardPanelRefresh.RiskIndex.GatedBySnapshotDate));
        Assert.Equal(TimeSpan.FromMinutes(15), DashboardPanelRefresh.Vendor.Interval);
    }

    [Fact]
    public void TestEveryTypeHasANameAndADescriptionInTheThreeResourceFiles()
    {
        foreach (var file in RiskIndexTestText.ResourceFiles)
        {
            var texts = RiskIndexTestText.Load(file);
            foreach (var descriptor in C.All)
            {
                Assert.Equal($"DashboardPanel_{descriptor.Key}_Name", descriptor.NameKey);
                Assert.False(string.IsNullOrWhiteSpace(texts.GetValueOrDefault(descriptor.NameKey)), $"{file}: {descriptor.NameKey}");
                Assert.False(string.IsNullOrWhiteSpace(texts.GetValueOrDefault(descriptor.DescriptionKey)), $"{file}: {descriptor.DescriptionKey}");
            }
        }
    }

    [Fact]
    public void TestEveryCategoryAndEveryEditorMessageIsInTheThreeResourceFiles()
    {
        var keys = Enum.GetValues<DashboardPanelCategory>().Select(C.CategoryNameKey).Concat(DashboardEditMessages.AllKeys)
            .Concat(Enum.GetValues<DashboardEditOutcome>().Select(DashboardEditMessages.Key).OfType<string>())
            .Concat(C.All.SelectMany(d => d.RequiredPermissions).Distinct().Select(p => DashboardPanelAccess.PermissionNameKey(p)!))
            .ToList();

        foreach (var file in RiskIndexTestText.ResourceFiles)
        {
            var texts = RiskIndexTestText.Load(file);
            Assert.All(keys, k => Assert.False(string.IsNullOrWhiteSpace(texts.GetValueOrDefault(k)), $"{file}: {k}"));
        }

        Assert.Equal("Riscos", RiskIndexTestText.Portuguese("DashboardPanelCategory_Risks"));
        Assert.Equal("Vision One — CRI", RiskIndexTestText.Portuguese(C.Find(C.VendorV1Cri)!.NameKey));
    }

    /// <summary>A permission the catalogue cites that no seed creates would lock the panel for everyone but administrators.</summary>
    [Fact]
    public void TestEveryPermissionTheCatalogueCitesIsSeeded()
    {
        var data = Path.Combine(Path.GetDirectoryName(RiskIndexTestText.ClientDirectory())!, "ConsoleClient", "DB", "Data");
        var inserts = Directory.GetFiles(data, "*.sql")
            .SelectMany(f => File.ReadAllText(f).Split(';'))
            .Where(s => Regex.IsMatch(s, @"INSERT\s+(IGNORE\s+)?INTO\s+`?permissions`?\s*\(", RegexOptions.IgnoreCase))
            .ToList();

        Assert.NotEmpty(inserts);
        foreach (var permission in C.All.SelectMany(d => d.RequiredPermissions).Distinct())
            Assert.Contains(inserts, s => s.Contains($"'{permission}'", StringComparison.Ordinal));
    }

    /// <summary>The dashboard names no index contract itself (<c>RiskOverviewSourceScanTest</c>); it takes them from the module.</summary>
    [Fact]
    public void TestTheIndexFactsTheDashboardUsesAreTheModulesOwn()
    {
        Assert.Equal(Model.RiskIndex.RiskIndexPermissions.View, GUIClient.Tools.RiskIndex.RiskIndexAccess.ViewPermission);
        Assert.Equal(Model.RiskIndex.RiskIndexNodeKey.Organization, GUIClient.Tools.RiskIndex.NodeKeyRules.Organization);
        Assert.Equal(Model.RiskIndex.RiskIndexNodeKey.TabTerms.Keys.Order(StringComparer.Ordinal),
            GUIClient.Tools.RiskIndex.NodeKeyRules.TabTerms.Order(StringComparer.Ordinal));
        Assert.False(GUIClient.Tools.RiskIndex.NodeKeyRules.IsCanonicalText("e:1" + new string(' ', 130)));
        Assert.False(GUIClient.Tools.RiskIndex.NodeKeyRules.IsCanonicalText(null));
    }

    [Fact]
    public void TestTheTypesPermissionsAreTheModulesOwn()
    {
        Assert.Equal(GUIClient.Tools.Navigation.ModuleAccess.RequiredPermission(GUIClient.Models.AvaliableViews.Risk), C.RiskManagementPermission);
        Assert.Equal(GUIClient.Tools.Navigation.ModuleAccess.RequiredPermission(GUIClient.Models.AvaliableViews.Vulnerabilities),
            C.VulnerabilitiesPermission);
    }
}
