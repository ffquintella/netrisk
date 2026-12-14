using System.Collections.Generic;
using GUIClient.Tools.RiskIndex;
using Model.Authentication;
using Xunit;

namespace GUIClient.Tests.Tools.RiskIndex;

/// <summary>
/// M55 (S40 §6.0, §12.4): who opens the Administration window and which Risk index tab each permission opens, reads only
/// or closes — the table of §6.0, including that every tab reading profiles also needs <c>risk_index_view</c>.
/// </summary>
public class RiskIndexAdminAccessTest
{
    private static RiskIndexAdminRights Rights(params string[] permissions) =>
        RiskIndexAdminRights.From(new AuthenticatedUserInfo { UserName = "u", UserPermissions = new List<string>(permissions) });

    [Fact]
    public void TestNoUserAndNoPermissionOpenNothing()
    {
        Assert.False(RiskIndexAdminRights.From(null).CanOpenRiskIndex);
        Assert.False(RiskIndexAdminAccess.CanOpenAdministration(Rights("riskmanagement")));
        Assert.False(RiskIndexAdminAccess.For(RiskIndexAdminTab.Profiles, Rights()).Enabled);
    }

    [Theory]
    [InlineData("risk_index_configure")]
    [InlineData("risk_index_approve")]
    [InlineData("entity_risk_context")]
    public void TestEachIndexPermissionOpensTheWindowWithoutAdmin(string permission)
    {
        Assert.True(RiskIndexAdminAccess.CanOpenAdministration(Rights(permission)));
    }

    [Fact]
    public void TestTheAdminRoleClaimOpensEveryTab()
    {
        var admin = RiskIndexAdminRights.From(new AuthenticatedUserInfo { UserName = "a", IsAdmin = true, UserPermissions = [] });
        foreach (var tab in System.Enum.GetValues<RiskIndexAdminTab>())
        {
            var access = RiskIndexAdminAccess.For(tab, admin);
            Assert.True(access.Enabled, tab.ToString());
            Assert.False(access.ReadOnly, tab.ToString());
        }
    }

    [Fact]
    public void TestConfigureWithViewEditsDraftsAndReadsTheApproval()
    {
        var rights = Rights("risk_index_view", "risk_index_configure");

        Assert.Equal(new RiskIndexTabAccess(true, false, null), RiskIndexAdminAccess.For(RiskIndexAdminTab.Profiles, rights));
        Assert.Equal(new RiskIndexTabAccess(true, false, null), RiskIndexAdminAccess.For(RiskIndexAdminTab.Draft, rights));
        Assert.Equal(new RiskIndexTabAccess(true, false, null), RiskIndexAdminAccess.For(RiskIndexAdminTab.Preview, rights));
        Assert.Equal(new RiskIndexTabAccess(true, true, null), RiskIndexAdminAccess.For(RiskIndexAdminTab.Approval, rights));
        Assert.Equal(new RiskIndexTabAccess(true, false, null), RiskIndexAdminAccess.For(RiskIndexAdminTab.Sources, rights));
        Assert.Equal(new RiskIndexTabAccess(true, true, null), RiskIndexAdminAccess.For(RiskIndexAdminTab.RiskContext, rights));
        Assert.Equal(RiskIndexAdminTab.Profiles, RiskIndexAdminAccess.FirstOpen(rights));
    }

    [Fact]
    public void TestApproveWithViewApprovesAndReadsTheDraft()
    {
        var rights = Rights("risk_index_view", "risk_index_approve");

        Assert.True(RiskIndexAdminAccess.For(RiskIndexAdminTab.Draft, rights).ReadOnly);
        Assert.True(RiskIndexAdminAccess.For(RiskIndexAdminTab.Preview, rights).ReadOnly);
        Assert.Equal(new RiskIndexTabAccess(true, false, null), RiskIndexAdminAccess.For(RiskIndexAdminTab.Approval, rights));
        Assert.True(RiskIndexAdminAccess.For(RiskIndexAdminTab.Sources, rights).ReadOnly);
    }

    [Fact]
    public void TestWithoutViewTheProfileTabsCloseWithTheReason()
    {
        var rights = Rights("risk_index_configure", "risk_index_approve");

        foreach (var tab in new[] { RiskIndexAdminTab.Profiles, RiskIndexAdminTab.Draft, RiskIndexAdminTab.Preview,
                     RiskIndexAdminTab.Approval, RiskIndexAdminTab.Sources })
            Assert.Equal(new RiskIndexTabAccess(false, true, RiskIndexAdminAccess.RequiresView), RiskIndexAdminAccess.For(tab, rights));

        // The context tab reads only /Entities (§6.0 table).
        Assert.True(RiskIndexAdminAccess.For(RiskIndexAdminTab.RiskContext, rights).Enabled);
        Assert.Equal(RiskIndexAdminTab.RiskContext, RiskIndexAdminAccess.FirstOpen(rights));
    }

    [Fact]
    public void TestRiskContextAloneEditsOnlyTheContextAndReadsTheProfilesWithView()
    {
        var alone = Rights("entity_risk_context");
        Assert.Equal(new RiskIndexTabAccess(true, false, null), RiskIndexAdminAccess.For(RiskIndexAdminTab.RiskContext, alone));
        Assert.False(RiskIndexAdminAccess.For(RiskIndexAdminTab.Profiles, alone).Enabled);

        var withView = Rights("entity_risk_context", "risk_index_view");
        Assert.Equal(new RiskIndexTabAccess(true, true, null), RiskIndexAdminAccess.For(RiskIndexAdminTab.Profiles, withView));
        Assert.False(RiskIndexAdminAccess.For(RiskIndexAdminTab.Draft, withView).Enabled);
        Assert.Equal(RiskIndexAdminAccess.RequiresConfigure, RiskIndexAdminAccess.For(RiskIndexAdminTab.Draft, withView).DisabledReasonKey);
        Assert.Equal(RiskIndexAdminAccess.RequiresApprove, RiskIndexAdminAccess.For(RiskIndexAdminTab.Approval, withView).DisabledReasonKey);
    }

    [Fact]
    public void TestRightsCarryEntitiesManageForNewActivities()
    {
        Assert.True(Rights("entities_manage", "entity_risk_context").EntitiesManage);
        Assert.False(Rights("entity_risk_context").EntitiesManage);
    }

    /// <summary>
    /// T463 (S40 §11.4.1): the exceptional key with the index's read opens the window and a usable Approval tab, without
    /// risk_index_approve; the Admin role never implies the key; without risk_index_view the tab still needs it.
    /// </summary>
    [Fact]
    public void TestTheExceptionalKeyOpensAUsableApprovalTab()
    {
        var holder = Rights("risk_index_view", "risk_index_exceptional_publish");
        var admin = RiskIndexAdminRights.From(new AuthenticatedUserInfo { UserName = "a", IsAdmin = true, UserPermissions = [] });

        Assert.True(holder.ExceptionalPublish);
        Assert.True(holder.MayAskExceptionalRegime);
        Assert.True(RiskIndexAdminAccess.CanOpenAdministration(holder));
        Assert.Equal(new RiskIndexTabAccess(true, false, null), RiskIndexAdminAccess.For(RiskIndexAdminTab.Approval, holder));
        Assert.Equal(new RiskIndexTabAccess(false, true, RiskIndexAdminAccess.RequiresConfigure),
            RiskIndexAdminAccess.For(RiskIndexAdminTab.Draft, holder));
        Assert.False(admin.ExceptionalPublish);
        Assert.True(admin.MayAskExceptionalRegime);
        Assert.Equal(new RiskIndexTabAccess(false, true, RiskIndexAdminAccess.RequiresView),
            RiskIndexAdminAccess.For(RiskIndexAdminTab.Approval, Rights("risk_index_exceptional_publish")));
        Assert.False(Rights("risk_index_view").MayAskExceptionalRegime);
    }

    /// <summary>T517: the Risk context tab's "New activity" goes under a process or a sub-process, nothing else.</summary>
    [Theory]
    [InlineData("businessProcess", true)]
    [InlineData("subProcess", true)]
    [InlineData("activity", false)]
    [InlineData("organizationUnit", false)]
    [InlineData("application", false)]
    [InlineData(null, false)]
    public void TestNewActivityGoesUnderAProcessOrASubProcess(string? definition, bool takes)
    {
        Assert.Equal(takes, RiskIndexAdminAccess.TakesNewActivity(definition));
    }

    /// <summary>The rule is the configuration's: exactly the types whose <c>allowedChildren</c> list <c>activity</c>.</summary>
    [Fact]
    public void TestNewActivityFollowsTheTypesTheConfigurationLetsHoldAnActivity()
    {
        var schemaHelper = System.IO.Path.Combine(
            new System.IO.FileInfo(ThisFile()).Directory!.Parent!.Parent!.FullName, "Resources", "EntityConfigurationSchema.cs");
        var definitions = GUIClient.Tests.Resources.EntityConfigurationSchema.Load(schemaHelper).Definitions;

        Assert.All(definitions, d => Assert.Equal(d.Value.AllowedChildren?.Contains("activity") == true,
            RiskIndexAdminAccess.TakesNewActivity(d.Key)));
    }

    private static string ThisFile([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;
}
