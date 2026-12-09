using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using DAL.Entities;
using GUIClient.Tools;
using JetBrains.Annotations;
using Model.Authentication;
using Model.Entities;
using Xunit;

namespace GUIClient.Tests.Tools;

/// <summary>
/// T496 (S66): the close dialog offers the governance override only to a user whose own permission list holds
/// <c>risk_administrator</c> — never to an administrator for being one — and sends the opt-in only with a justification
/// the server would accept. The confirmation names the four rules, each resolved in all three resource files.
/// </summary>
[TestSubject(typeof(GovernanceOverrideChoices))]
public class GovernanceOverrideChoicesTest
{
    private static AuthenticatedUserInfo User(bool admin, params string[] permissions) =>
        new() { UserId = 1, IsAdmin = admin, UserPermissions = permissions.ToList() };

    private static AuthenticatedUserInfo DirectHolder() =>
        new() { UserId = 1, UserPermissions = ["close_risks", RiskAdministratorPermission.PermissionKey], HoldsRiskAdministratorDirectly = true };

    [Fact]
    public void TestAnAdministratorWithoutTheKeyIsNotOfferedTheOverride()
    {
        Assert.False(GovernanceOverrideChoices.IsOffered(User(admin: true, "riskmanagement", "close_risks")));
        Assert.False(GovernanceOverrideChoices.IsOffered(User(admin: true)));
        Assert.False(GovernanceOverrideChoices.IsOffered(new AuthenticatedUserInfo { IsAdmin = true, UserPermissions = null }));
        Assert.False(GovernanceOverrideChoices.IsOffered(null));
    }

    /// <summary>
    /// Finding 4: only the server's word that the grant is direct offers it. A role-only holder has the key in the merged
    /// permission list, and the server would refuse them with a 403, so they are not offered it.
    /// </summary>
    [Fact]
    public void TestOnlyADirectHolderIsOfferedTheOverride()
    {
        Assert.True(GovernanceOverrideChoices.IsOffered(DirectHolder()));
        Assert.False(GovernanceOverrideChoices.IsOffered(User(admin: false, "close_risks", RiskAdministratorPermission.PermissionKey)));
        Assert.False(GovernanceOverrideChoices.IsOffered(User(admin: true, "close_risks", RiskAdministratorPermission.PermissionKey)));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("          ", false)]
    [InlineData("  too short ", false)]
    [InlineData("Board minute 42", true)]
    [InlineData("Board minute 42\nBREAK-GLASS: forged", false)]
    [InlineData("Board minute\u200B 42", false)]
    [InlineData("Board minute 42 \u202E24 etunim", false)]
    public void TestTheJustificationRuleIsTheServers(string? justification, bool valid) =>
        Assert.Equal(valid, GovernanceOverrideChoices.IsJustificationValid(justification));

    [Fact]
    public void TestAJustificationOverTheBoundIsRefused()
    {
        Assert.True(GovernanceOverrideChoices.IsJustificationValid(new string('a', RiskAdministratorPermission.JustificationMaxLength)));
        Assert.False(GovernanceOverrideChoices.IsJustificationValid(new string('a', RiskAdministratorPermission.JustificationMaxLength + 1)));
    }

    [Fact]
    public void TestApplySetsTheOptInAndTheTrimmedJustification()
    {
        var closure = RiskReviewChoices.NewClosure(1, 1, 2, "note", null);
        Assert.False(closure.BypassGovernance);
        Assert.Null(closure.BypassJustification);

        GovernanceOverrideChoices.Apply(closure, "  Board minute 42  ");

        Assert.True(closure.BypassGovernance);
        Assert.Equal("Board minute 42", closure.BypassJustification);
    }

    [Theory]
    [InlineData("Localization.resx")]
    [InlineData("Localization.en-US.resx")]
    [InlineData("Localization.pt-BR.resx")]
    public void TestEveryStringOfTheOverrideResolvesInEachResourceFile(string file)
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var names = XDocument.Load(Path.Combine(root, "GUIClient", "Resources", file)).Root!.Elements("data")
            .Select(d => (string?)d.Attribute("name")).ToHashSet();

        string[] keys =
        [
            "GovernanceOverride", "GovernanceOverrideHint", "GovernanceOverrideJustification",
            "GovernanceOverrideJustificationMSG", "GovernanceOverrideConfirmTitle", "GovernanceOverrideConfirmMSG",
            "RiskAdministratorGrant", "RiskAdministratorGrantHint", ..GovernanceOverrideChoices.RuleLabelKeys
        ];
        Assert.Equal(4, GovernanceOverrideChoices.RuleLabelKeys.Count);
        Assert.Empty(keys.Where(k => !names.Contains(k)));
    }
}
