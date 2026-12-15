using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using GUIClient.Tools.Filtering;
using JetBrains.Annotations;
using Model.Exceptions;
using Model.Findings;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;
using static GUIClient.Tests.Tools.Filtering.FilterHelperFixture;

namespace GUIClient.Tests.Tools.Filtering;

/// <summary>
/// M81, T528 (S69): saved views from the desktop. The shared option is offered only to a holder of
/// <c>vulnerabilities_share_views</c> (or the Admin claim), the third line cannot save at all, and both gates fail closed
/// through <c>PermissionGate</c>. The server decides regardless: its refusal is a message, never an exception.
/// </summary>
[TestSubject(typeof(FilterHelperViewModel))]
public class FilterHelperSavedViewsTest
{
    private readonly InMemoryConfiguration _configuration = new();
    private readonly IFilterHelperBackend _backend = EmptyBackend();
    private readonly List<string> _applied = [];

    private async Task<FilterHelperViewModel> HelperFor(Model.Authentication.AuthenticatedUserInfo? user)
    {
        var helper = Create(_backend, _configuration);
        helper.FilterApplied += (_, filter) => _applied.Add(filter);
        await helper.InitializeAsync(user);
        return helper;
    }

    private void ViewsAre(params FindingFilterViewDto[] views) =>
        _backend.GetViewsAsync().Returns(Task.FromResult<List<FindingFilterViewDto>?>(views.ToList()));

    #region Permission gating

    public static IEnumerable<object?[]> Users() =>
    [
        ["analyst", Analyst(), true, false],
        ["analyst who may share", Analyst(FindingFilterViewRules.SharePermission), true, true],
        ["administrator (Admin claim)", Administrator(), true, true],
        ["third line, even holding the share permission", ThirdLineWithShare(), false, false],
        ["nobody signed in", null, false, false]
    ];

    private static Model.Authentication.AuthenticatedUserInfo ThirdLineWithShare()
    {
        var user = ThirdLine();
        user.UserPermissions!.Add(FindingFilterViewRules.SharePermission);
        return user;
    }

    [Theory]
    [MemberData(nameof(Users))]
    public async Task TestWhoMaySaveAndWhoMayShare(string who, Model.Authentication.AuthenticatedUserInfo? user,
        bool maySave, bool mayShare)
    {
        var helper = await HelperFor(user);

        Assert.True(maySave == helper.CanSaveViews, who);
        Assert.True(mayShare == helper.CanShareViews, who);
        Assert.True(maySave != helper.HasSaveDisabledReason, who);
        Assert.Equal(maySave && !mayShare, helper.ShowShareHint);
    }

    [Fact]
    public async Task TestWithoutTheSharePermissionAViewIsSavedPersonalWhateverTheForm()
    {
        var helper = await HelperFor(Analyst());
        helper.Load("impact==4");
        helper.ViewName = "Mine";

        helper.ViewIsShared = true;
        await helper.SaveViewAsync();

        Assert.False(helper.ViewIsShared);
        await _backend.Received(1).CreateViewAsync(Arg.Is<FindingFilterViewRequest>(r => !r.IsShared));
    }

    [Fact]
    public async Task TestWithTheSharePermissionAViewCanBeShared()
    {
        var helper = await HelperFor(Analyst(FindingFilterViewRules.SharePermission));
        helper.Load("impact==4");
        helper.ViewName = "Team triage";
        helper.ViewIsShared = true;

        await helper.SaveViewAsync();

        await _backend.Received(1).CreateViewAsync(Arg.Is<FindingFilterViewRequest>(r => r.IsShared));
    }

    /// <summary>The third line is told why, and nothing is sent: the server would refuse the write anyway (S50).</summary>
    [Fact]
    public async Task TestTheThirdLineCannotSaveAndIsToldWhy()
    {
        var helper = await HelperFor(ThirdLine());
        helper.ViewName = "Audit";

        await helper.SaveViewAsync();

        Assert.Equal("Your access is read-only: you can open saved views but not save them.", helper.ViewsMessage);
        Assert.Equal(helper.ViewsMessage, helper.StrSaveDisabledReason);
        await _backend.DidNotReceive().CreateViewAsync(Arg.Any<FindingFilterViewRequest>());
    }

    #endregion

    #region Save, rename, delete, open

    [Fact]
    public async Task TestSavingStoresTheChipsAndTheSearchNotTheInertTerms()
    {
        _configuration.Values[StateKey] = "title$ssl,impact==4,(title|cve|hostname)@=*openssl";
        var helper = await HelperFor(Analyst());
        helper.ViewName = "  Critical openssl  ";
        helper.ViewIsDefault = true;
        ViewsAre(new FindingFilterViewDto { Id = 5, Name = "Critical openssl", Filter = "impact==4", IsOwner = true });

        await helper.SaveViewAsync();

        await _backend.Received(1).CreateViewAsync(Arg.Is<FindingFilterViewRequest>(r =>
            r.Name == "Critical openssl" && r.Filter == "impact==4" && r.SearchText == "openssl" && r.IsDefault));
        Assert.Equal("View saved.", helper.ViewsMessage);
        Assert.Single(helper.SavedViews);
        Assert.Equal(string.Empty, helper.ViewName);
    }

    [Fact]
    public async Task TestAViewNeedsAName()
    {
        var helper = await HelperFor(Analyst());
        helper.ViewName = "   ";

        await helper.SaveViewAsync();

        Assert.Equal("Give the view a name.", helper.ViewsMessage);
        await _backend.DidNotReceive().CreateViewAsync(Arg.Any<FindingFilterViewRequest>());
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "You are not allowed to change this view.")]
    [InlineData(HttpStatusCode.BadRequest, "The view was not saved: check its name and filter.")]
    public async Task TestARefusalIsAMessageNotACrash(HttpStatusCode status, string expected)
    {
        _backend.CreateViewAsync(Arg.Any<FindingFilterViewRequest>())
            .ThrowsAsync(new InvalidHttpRequestException("refused", "/Vulnerabilities/FilterViews", "POST") { StatusCode = status });
        var helper = await HelperFor(Analyst());
        helper.ViewName = "Mine";

        await helper.SaveViewAsync();

        Assert.Equal(expected, helper.ViewsMessage);
        Assert.Equal("Mine", helper.ViewName);
    }

    [Fact]
    public async Task TestRenamingKeepsTheViewsFilterAndSearch()
    {
        ViewsAre(new FindingFilterViewDto
            { Id = 8, Name = "Old", Filter = "Score>=9", SearchText = "tls", IsShared = false, IsOwner = true });
        var helper = await HelperFor(Analyst());
        helper.Load("impact==0");

        helper.SavedViews.Single().BtRenameClicked.Execute().Subscribe();
        Assert.True(helper.IsRenaming);
        Assert.Equal("Old", helper.ViewName);
        helper.ViewName = "New";
        await helper.SaveViewAsync();

        await _backend.Received(1).UpdateViewAsync(8, Arg.Is<FindingFilterViewRequest>(r =>
            r.Name == "New" && r.Filter == "Score>=9" && r.SearchText == "tls"));
        Assert.False(helper.IsRenaming);
    }

    [Fact]
    public async Task TestAnotherUsersSharedViewCannotBeRenamedOrDeleted()
    {
        ViewsAre(new FindingFilterViewDto { Id = 3, Name = "Team", Filter = "Score>=9", IsShared = true, IsOwner = false });
        var helper = await HelperFor(Analyst(FindingFilterViewRules.SharePermission));
        helper.ConfirmAsync = _ => Task.FromResult(true);
        var item = helper.SavedViews.Single();

        helper.StartRename(item);
        await helper.DeleteViewAsync(item);

        Assert.False(helper.IsRenaming);
        await _backend.DidNotReceive().DeleteViewAsync(Arg.Any<int>());
    }

    [Fact]
    public async Task TestDeletingAsksFirstAndDeletesOnlyOnYes()
    {
        ViewsAre(new FindingFilterViewDto { Id = 4, Name = "Mine", Filter = "impact==4", IsOwner = true });
        var helper = await HelperFor(Analyst());
        string? asked = null;
        helper.ConfirmAsync = question =>
        {
            asked = question;
            return Task.FromResult(false);
        };

        await helper.DeleteViewAsync(helper.SavedViews.Single());
        Assert.Equal("Delete the view \"Mine\"? This cannot be undone.", asked);
        await _backend.DidNotReceive().DeleteViewAsync(Arg.Any<int>());

        helper.ConfirmAsync = _ => Task.FromResult(true);
        ViewsAre();
        await helper.DeleteViewAsync(helper.SavedViews.Single());

        await _backend.Received(1).DeleteViewAsync(4);
        Assert.Equal("View deleted.", helper.ViewsMessage);
        Assert.Empty(helper.SavedViews);
    }

    [Fact]
    public async Task TestDeletingWithoutAConfirmerDeletesNothing()
    {
        ViewsAre(new FindingFilterViewDto { Id = 4, Name = "Mine", Filter = "impact==4", IsOwner = true });
        var helper = await HelperFor(Analyst());

        await helper.DeleteViewAsync(helper.SavedViews.Single());

        await _backend.DidNotReceive().DeleteViewAsync(Arg.Any<int>());
    }

    [Fact]
    public async Task TestAViewDeletedMeanwhileIsReportedAsGone()
    {
        ViewsAre(new FindingFilterViewDto { Id = 4, Name = "Mine", Filter = "impact==4", IsOwner = true });
        _backend.DeleteViewAsync(4).ThrowsAsync(new DataNotFoundException("vulnerability_filter_views", "4"));
        var helper = await HelperFor(Analyst());
        helper.ConfirmAsync = _ => Task.FromResult(true);

        await helper.DeleteViewAsync(helper.SavedViews.Single());

        Assert.Equal("That view no longer exists.", helper.ViewsMessage);
    }

    [Fact]
    public async Task TestOpeningAViewAppliesItsFilterAndSearch()
    {
        ViewsAre(new FindingFilterViewDto
            { Id = 3, Name = "Team", Filter = "lifecycle==Active", SearchText = "ssl", IsShared = true });
        var helper = await HelperFor(Analyst());
        var opened = false;
        helper.ViewOpened += (_, _) => opened = true;

        helper.SavedViews.Single().BtOpenClicked.Execute().Subscribe();

        Assert.Equal(["lifecycle==Active,(title|cve|hostname)@=*ssl"], _applied);
        Assert.Equal("ssl", helper.SearchText);
        Assert.True(opened);
    }

    #endregion
}
