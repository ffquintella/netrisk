using System;
using System.IO;
using System.Linq;
using GUIClient.Models;
using GUIClient.Tests.Tools.RiskIndex;
using GUIClient.Tools.Navigation;
using JetBrains.Annotations;
using Model.Authentication;
using Model.RiskIndex;
using Xunit;

namespace GUIClient.Tests.Tools.Navigation;

/// <summary>
/// T610 (S79 D3.1): the module-to-permission table is one table in <c>Model</c>. The desktop enables a module by it and
/// the server's plugin data reader decides a read by it, so a plugin can never reach what the same user cannot open.
/// </summary>
[TestSubject(typeof(ModulePermissions))]
public class ModulePermissionsTest
{
    [Fact]
    public void TheServerAndTheDesktopAgree()
    {
        // Every module of the table is the module of exactly one view, and that view's button asks the table's permission.
        var views = Enum.GetValues<AvaliableViews>()
            .Where(v => ModuleAccess.ModuleOf(v) is not null)
            .ToDictionary(v => ModuleAccess.ModuleOf(v)!.Value);

        Assert.Equal(Enum.GetValues<ApplicationModule>().Order(), views.Keys.Order());
        foreach (var (module, view) in views)
            Assert.Equal(ModulePermissions.For(module), ModuleAccess.RequiredPermission(view));
    }

    [Fact]
    public void EveryModuleDeclaresItsPermissionAndNoneIsSharedOrDefaulted()
    {
        Assert.Equal(Enum.GetValues<ApplicationModule>().Order(), ModulePermissions.All.Keys.Order());
        Assert.Equal(ModulePermissions.All.Count, ModulePermissions.All.Values.Distinct(StringComparer.Ordinal).Count());
        Assert.DoesNotContain(ModulePermissions.All.Values, string.IsNullOrWhiteSpace);

        // A value the table does not know is a defect, never "no permission needed".
        Assert.Throws<ArgumentOutOfRangeException>(() => ModulePermissions.For((ApplicationModule)99));
        Assert.Throws<ArgumentOutOfRangeException>(() => ModulePermissions.For(default));
    }

    [Theory]
    [InlineData(ApplicationModule.Hosts, "hosts")]
    [InlineData(ApplicationModule.Assessments, "assessments")]
    [InlineData(ApplicationModule.Risks, "riskmanagement")]
    [InlineData(ApplicationModule.Entities, "asset")]
    [InlineData(ApplicationModule.Vulnerabilities, "vulnerabilities")]
    [InlineData(ApplicationModule.Incidents, "incident_management")]
    [InlineData(ApplicationModule.RiskOverview, "risk_index_view")]
    public void TheKeysAreTheOnesTheDatabaseGrants(ApplicationModule module, string permission) =>
        Assert.Equal(permission, ModulePermissions.For(module));

    [Fact]
    public void TheRiskIndexRedactionReadsTheSameKeys()
    {
        Assert.Equal(ModulePermissions.Risks, RiskIndexModulePermissions.RiskManagement);
        Assert.Equal(ModulePermissions.Hosts, RiskIndexModulePermissions.Hosts);
        Assert.Equal(ModulePermissions.Vulnerabilities, RiskIndexModulePermissions.Vulnerabilities);
        Assert.Equal(ModulePermissions.Incidents, RiskIndexModulePermissions.Incidents);
        Assert.Equal(ModulePermissions.Assessments, RiskIndexModulePermissions.Assessments);
    }

    /// <summary>The desktop keeps no copy of a key: the file maps views to modules and nothing else.</summary>
    [Fact]
    public void TheDesktopRuleSpellsNoPermissionKey()
    {
        var source = File.ReadAllText(Path.Combine(RiskIndexTestText.ClientDirectory(), "Tools", "Navigation", "ModuleAccess.cs"));

        Assert.All(ModulePermissions.All.Values, key => Assert.DoesNotContain($"\"{key}\"", source));
    }
}
