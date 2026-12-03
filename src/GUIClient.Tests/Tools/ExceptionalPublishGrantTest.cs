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
/// T463 (S40 §11.4.1): the user editor grants <c>risk_index_exceptional_publish</c> through its own switch — found in the
/// list the server returns, sent with the user's save — and no bulk selection, nor any role save, carries it. The
/// composition is the one <c>UsersViewModel</c> runs: the third-line marker's, global scope's, then this one's.
/// </summary>
[TestSubject(typeof(ExceptionalPublishGrant))]
public class ExceptionalPublishGrantTest
{
    private static readonly Permission Key = Perm(70, ExceptionalPublishPermission.PermissionKey);
    private static readonly Permission Global = Perm(60, GlobalScopePermission.PermissionKey);
    private static readonly Permission Marker = Perm(40, ThirdLineAssurance.PermissionKey);

    private static Permission Perm(int id, string key) => new() { Id = id, Key = key, Name = key, Description = "" };

    /// <summary>What <c>GET /Users/permissions</c> returns on a server at version 122.</summary>
    private static List<Permission> All() =>
        [Perm(1, "riskmanagement"), Key, Global, Perm(2, "risk_index_approve"), Marker, Perm(3, "risk_index_view")];

    /// <summary>The list both editors show, as <c>UsersViewModel.Initialize</c> builds it.</summary>
    private static List<Permission> Listed() =>
        ExceptionalPublishGrant.Selectable(GlobalScopeGrant.Selectable(Track9ThirdLineMarker.Selectable(All())));

    private static List<Permission?> UserSave(IEnumerable<Permission?> selected, bool granted) =>
        ExceptionalPublishGrant.Compose(GlobalScopeGrant.Compose(Track9ThirdLineMarker.Compose(selected, Marker, granted: false),
            Global, granted: false), ExceptionalPublishGrant.Find(All()), granted);

    [Fact]
    public void TestTheListNeverShowsTheKeySoSelectAllCannotGrantIt()
    {
        var listed = Listed();

        Assert.DoesNotContain(listed, p => p.Key == ExceptionalPublishPermission.PermissionKey);
        Assert.Equal(new[] { "riskmanagement", "risk_index_approve", "risk_index_view" }, listed.Select(p => p.Key));
        Assert.DoesNotContain(UserSave(listed, granted: false), p => p!.Key == ExceptionalPublishPermission.PermissionKey);
    }

    [Fact]
    public void TestTheSwitchAloneGrantsItToTheUser()
    {
        var saved = UserSave([Listed()[0]], granted: true);

        Assert.Equal(new[] { "riskmanagement", ExceptionalPublishPermission.PermissionKey }, saved.Select(p => p!.Key));
        Assert.Same(Key, ExceptionalPublishGrant.Find(All()));
    }

    /// <summary>A selection that somehow carries the key does not grant it when the switch is off.</summary>
    [Fact]
    public void TestTheListCannotSmuggleTheKeyPastAnOffSwitch() =>
        Assert.Equal(new[] { "riskmanagement" }, UserSave([Listed()[0], Key], granted: false).Select(p => p!.Key));

    [Fact]
    public void TestTheSwitchShowsTheStoredGrant()
    {
        Assert.True(ExceptionalPublishGrant.IsGranted(["risk_index_view", ExceptionalPublishPermission.PermissionKey]));
        Assert.False(ExceptionalPublishGrant.IsGranted(["risk_index_view", "risk_index_approve"]));
        Assert.False(ExceptionalPublishGrant.IsGranted(null));
    }

    /// <summary>A server that has not seeded it: no switch, and switching it on sends nothing extra.</summary>
    [Fact]
    public void TestAnUnseededServerHasNoSwitch()
    {
        List<Permission> old = [Perm(1, "riskmanagement")];

        Assert.Null(ExceptionalPublishGrant.Find(old));
        Assert.Equal(new[] { "riskmanagement" },
            ExceptionalPublishGrant.Compose(old, ExceptionalPublishGrant.Find(old), granted: true).Select(p => p!.Key));
    }

    /// <summary>A role save never carries the key: a role's grant would not count on the server.</summary>
    [Fact]
    public void TestARoleSaveDropsTheKey() =>
        Assert.Equal(new[] { "riskmanagement", GlobalScopePermission.PermissionKey },
            ExceptionalPublishGrant.ForRole(["riskmanagement", ExceptionalPublishPermission.PermissionKey,
                GlobalScopePermission.PermissionKey]));
}
