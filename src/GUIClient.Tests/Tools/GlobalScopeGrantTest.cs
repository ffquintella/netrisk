using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.Tools;
using GUIClient.Tools.Track9;
using JetBrains.Annotations;
using Model.DecisionCycle;
using Model.DTO;
using Model.Entities;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Tools;

/// <summary>
/// T410 (S58): the Users and Profiles tabs can grant <c>global_scope</c> — found in the list the server returns, shown in
/// its own check box, sent with the save — and no bulk selection can grant it. The composition is the one
/// <c>UsersViewModel</c> runs: the third-line marker's, then this one's.
/// </summary>
[TestSubject(typeof(GlobalScopeGrant))]
public class GlobalScopeGrantTest
{
    private static readonly Permission Global = Perm(60, GlobalScopePermission.PermissionKey);
    private static readonly Permission Marker = Perm(40, ThirdLineAssurance.PermissionKey);

    /// <summary>What <c>GET /Users/permissions</c> returns on a server at version 119.</summary>
    private static List<Permission> All() =>
        [Perm(1, "riskmanagement"), Global, Perm(2, "submit_risks"), Marker, Perm(3, "reports")];

    /// <summary>The list both editors show, as <c>UsersViewModel.Initialize</c> builds it.</summary>
    private static List<Permission> Listed() => GlobalScopeGrant.Selectable(Track9ThirdLineMarker.Selectable(All()));

    private static List<Permission?> UserSave(IEnumerable<Permission?> selected, bool global) =>
        GlobalScopeGrant.Compose(Track9ThirdLineMarker.Compose(selected, Marker, granted: false), GlobalScopeGrant.Find(All()),
            global);

    private static List<string> RoleSave(IEnumerable<string> selectedKeys, bool global) =>
        GlobalScopeGrant.Compose(Track9ThirdLineMarker.Compose(selectedKeys, Marker, granted: false),
            GlobalScopeGrant.Find(All()), global);

    [Fact]
    public void TestTheSeededPermissionIsFoundForItsCheckBoxAndKeptOutOfTheLists()
    {
        Assert.Same(Global, GlobalScopeGrant.Find(All()));
        Assert.Equal(new[] { "riskmanagement", "submit_risks", "reports" }, Listed().Select(p => p.Key));
    }

    [Fact]
    public void TestTickingTheBoxGrantsItOnTheUsersTabAndOnTheProfilesTab()
    {
        Assert.Equal(new[] { "riskmanagement", GlobalScopePermission.PermissionKey },
            UserSave([Perm(1, "riskmanagement")], global: true).Select(p => p!.Key));
        Assert.Equal(new[] { "riskmanagement", GlobalScopePermission.PermissionKey }, RoleSave(["riskmanagement"], global: true));
    }

    /// <summary>Everything listed selected ("select all", a range, every entry moved across) and saved: never global_scope.</summary>
    [Fact]
    public void TestSelectingEverythingListedAndSavingNeverGrantsIt()
    {
        Assert.DoesNotContain(UserSave(Listed().Cast<Permission?>(), global: false),
            p => p!.Key == GlobalScopePermission.PermissionKey);
        Assert.DoesNotContain(GlobalScopePermission.PermissionKey, RoleSave(Listed().Select(p => p.Key), global: false));
    }

    /// <summary>Unticking the box revokes it, even when a stale selection still carries it; ticked, it is sent once.</summary>
    [Fact]
    public void TestTheBoxAloneDecidesTheGrant()
    {
        Assert.Equal(new[] { "reports" }, UserSave([Perm(3, "reports"), Global, null], global: false).Select(p => p!.Key));
        Assert.Single(UserSave([Global], global: true));
        Assert.Equal(new[] { "reports" }, RoleSave(["reports", GlobalScopePermission.PermissionKey], global: false));
    }

    [Fact]
    public void TestLoadingTicksTheBoxOnlyForAHolder()
    {
        Assert.True(GlobalScopeGrant.IsGranted(["reports", GlobalScopePermission.PermissionKey]));
        Assert.False(GlobalScopeGrant.IsGranted(["reports", "global"]));
        Assert.False(GlobalScopeGrant.IsGranted(null));
    }

    [Fact]
    public void TestAServerWithoutItSavesWithoutIt()
    {
        var older = new List<Permission> { Perm(1, "riskmanagement") };

        Assert.Null(GlobalScopeGrant.Find(older));
        Assert.Single(GlobalScopeGrant.Compose(GlobalScopeGrant.Selectable(older).Cast<Permission?>(), null, granted: true));
    }

    /// <summary>The Users tab's save reaches the client service with the permission in it (<see cref="UserSaveSequence"/>).</summary>
    [Fact]
    public async Task TestTheUsersTabSaveSendsItToTheServer()
    {
        var users = Substitute.For<IUsersService>();
        var user = new UserDto { Id = 7, Name = "Ana" };

        await UserSaveSequence.RunAsync(users, Substitute.For<IFaceIDService>(), false, user,
            UserSave([Perm(1, "riskmanagement")], global: true), false);

        await users.Received(1).SaveUserWithPermissionsAsync(user,
            Arg.Is<List<Permission?>>(l => l.Any(p => p != null && p.Id == Global.Id)));
    }

    private static Permission Perm(int id, string key) => new() { Id = id, Key = key, Name = key, Description = key };
}
