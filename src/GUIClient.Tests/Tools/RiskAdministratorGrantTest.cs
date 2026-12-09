using System.Collections.Generic;
using System.Linq;
using DAL.Entities;
using GUIClient.Tools;
using GUIClient.Tools.Track9;
using JetBrains.Annotations;
using Model.DecisionCycle;
using Model.Entities;
using Xunit;

namespace GUIClient.Tests.Tools;

/// <summary>
/// T496 (S66): the user editor grants <c>risk_administrator</c> through its own switch, and no bulk selection, nor any role
/// save, carries it. The composition is the one <c>UsersViewModel</c> runs: the marker's, global scope's, the exceptional
/// publish's, then this one's.
/// </summary>
[TestSubject(typeof(RiskAdministratorGrant))]
public class RiskAdministratorGrantTest
{
    private static readonly Permission Key = Perm(80, RiskAdministratorPermission.PermissionKey);
    private static readonly Permission Exceptional = Perm(70, ExceptionalPublishPermission.PermissionKey);
    private static readonly Permission Global = Perm(60, GlobalScopePermission.PermissionKey);
    private static readonly Permission Marker = Perm(40, ThirdLineAssurance.PermissionKey);

    private static Permission Perm(int id, string key) => new() { Id = id, Key = key, Name = key, Description = "" };

    /// <summary>What <c>GET /Users/permissions</c> returns on a server at version 127.</summary>
    private static List<Permission> All() =>
        [Perm(1, "riskmanagement"), Key, Exceptional, Global, Perm(2, "close_risks"), Marker];

    private static List<Permission> Listed() =>
        RiskAdministratorGrant.Selectable(ExceptionalPublishGrant.Selectable(
            GlobalScopeGrant.Selectable(Track9ThirdLineMarker.Selectable(All()))));

    private static List<Permission?> UserSave(IEnumerable<Permission?> selected, bool granted) =>
        RiskAdministratorGrant.Compose(ExceptionalPublishGrant.Compose(GlobalScopeGrant.Compose(
                Track9ThirdLineMarker.Compose(selected, Marker, granted: false), Global, granted: false),
            Exceptional, granted: false), RiskAdministratorGrant.Find(All()), granted);

    [Fact]
    public void TestTheListNeverShowsTheKeySoSelectAllCannotGrantIt()
    {
        var listed = Listed();

        Assert.Equal(new[] { "riskmanagement", "close_risks" }, listed.Select(p => p.Key));
        Assert.DoesNotContain(UserSave(listed, granted: false), p => p!.Key == RiskAdministratorPermission.PermissionKey);
    }

    [Fact]
    public void TestTheSwitchAloneGrantsItToTheUser()
    {
        Assert.Equal(new[] { "riskmanagement", RiskAdministratorPermission.PermissionKey },
            UserSave([Listed()[0]], granted: true).Select(p => p!.Key));
        Assert.Same(Key, RiskAdministratorGrant.Find(All()));
    }

    [Fact]
    public void TestTheListCannotSmuggleTheKeyPastAnOffSwitch() =>
        Assert.Equal(new[] { "riskmanagement" }, UserSave([Listed()[0], Key], granted: false).Select(p => p!.Key));

    [Fact]
    public void TestTheSwitchShowsTheStoredGrant()
    {
        Assert.True(RiskAdministratorGrant.IsGranted(["close_risks", RiskAdministratorPermission.PermissionKey]));
        Assert.False(RiskAdministratorGrant.IsGranted(["close_risks", "risk-administrator", "Risk_Administrator"]));
        Assert.False(RiskAdministratorGrant.IsGranted(null));
    }

    [Fact]
    public void TestAnUnseededServerHasNoSwitch()
    {
        List<Permission> old = [Perm(1, "riskmanagement")];

        Assert.Null(RiskAdministratorGrant.Find(old));
        Assert.Equal(new[] { "riskmanagement" },
            RiskAdministratorGrant.Compose(old, RiskAdministratorGrant.Find(old), granted: true).Select(p => p!.Key));
    }

    /// <summary>A role save never carries the key: a role's grant would not count on the server.</summary>
    [Fact]
    public void TestARoleSaveDropsTheKey() =>
        Assert.Equal(new[] { "riskmanagement", "close_risks" },
            RiskAdministratorGrant.ForRole(["riskmanagement", RiskAdministratorPermission.PermissionKey, "close_risks"]));
}
