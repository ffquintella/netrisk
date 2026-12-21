using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using GUIClient.Models.Dashboard;
using GUIClient.Tools.Dashboard;
using JetBrains.Annotations;
using Model.Authentication;
using Model.DecisionCycle;
using Model.Exceptions;
using Model.Layouts;
using NSubstitute;
using Xunit;
using static GUIClient.Tests.Tools.Dashboard.CustomisationFixture;
using static GUIClient.Tests.Tools.Dashboard.DashboardTestSupport;
using C = GUIClient.Tools.Dashboard.DashboardPanelCatalog;
using LayoutCodes = Model.Layouts.DashboardLayoutRules;
using T = GUIClient.Tools.Dashboard.DashboardCustomiseTexts;

namespace GUIClient.Tests.Tools.Dashboard;

/// <summary>
/// T460 (S61 §6.2, §6.5, §8.1, decision P-4): the organisation default in customise mode — what a user without a layout
/// of their own sees, what [Restore default] says it returns to, who is offered [Set as organisation default] and
/// [Remove organisation default], the reach in their confirmation, what is stored, and every refusal as a sentence.
/// </summary>
[TestSubject(typeof(DashboardCustomisation))]
public class DashboardCustomisationOrganisationDefaultTest
{
    private const string Configuration = DashboardOrganisationDefault.ConfigurationPermission;

    private static readonly string[] TodaysFourIds = ["p1", "p2", "p3", "p4"];

    /// <summary>Both modules and <c>configuration</c>, no index: the factory default is today's four, p1 to p4.</summary>
    private static AuthenticatedUserInfo Manager() => User(Configuration, RiskManagement, Vulnerabilities);

    private static string Reached(string key, int users) => string.Format(CultureInfo.InvariantCulture, E(key), users);

    // --- What a user without a layout of their own sees -----------------------------------------------------------------

    [Fact]
    public async Task TestAUserWithoutALayoutSeesTheOrganisationDefaultFilteredByWhatTheyMayRead()
    {
        using var f = new CustomisationFixture();
        f.OrganisationDefault(3,
            Panel("x1", C.RisksPanel, 12, 2), Panel("x2", C.VulnerabilitiesSla, 6, 2), Panel("x3", C.RisksOverTime, 6, 2));

        await f.Customisation.StartAsync(User(RiskManagement));

        Assert.Equal(["x1", "x3"], f.Ids());
        Assert.Equal(new DashboardPanelSize(12, 2), f.Host.Layout.Find("x1")!.Size);
        Assert.True(f.Customisation.HasOrganisationDefault);
        Assert.Equal(3, f.Customisation.OrganisationDefaultRevision);
        Assert.False(f.Customisation.HasOwnLayout);
    }

    [Fact]
    public async Task TestAUserWithALayoutOfTheirOwnIsNotTouchedByTheOrganisationDefault()
    {
        using var f = new CustomisationFixture();
        f.Saved(4, Panel("p9", C.VulnerabilitiesStats, 6, 2));
        f.OrganisationDefault(3, Panel("x1", C.RisksPanel, 12, 2));

        await f.Customisation.StartAsync(ModulesOnly());

        Assert.Equal(["p9"], f.Ids());
        Assert.True(f.Customisation.HasOwnLayout);
        Assert.True(f.Customisation.HasOrganisationDefault);
    }

    [Fact]
    public async Task TestADefaultThisVersionCannotReadShowsTheFactoryDefaultButKeepsItsRevision()
    {
        using var f = new CustomisationFixture();
        f.OrganisationDefault(6, Panel("x1", C.RisksPanel, 12, 2), Panel("x1", C.VulnerabilitiesSla, 6, 2));

        await f.StartEditingAsync(Manager());

        Assert.Equal(TodaysFourIds, f.Ids());
        Assert.Null(f.Customisation.OrganisationDefault);
        Assert.Equal(6, f.Customisation.OrganisationDefaultRevision);
        Assert.True(f.Customisation.IsRemoveOrganisationDefaultEnabled);
    }

    [Fact]
    public async Task TestAnUnreadableDefaultReadsAsNoneAndIsReported()
    {
        using var f = new CustomisationFixture();
        f.Layouts.GetDefaultAsync(Arg.Any<string>()).Returns(Task.FromException<DashboardLayoutLookup>(new HttpRequestException("down")));

        await f.Customisation.StartAsync(ModulesOnly());

        Assert.Equal(TodaysFourIds, f.Ids());
        Assert.False(f.Customisation.HasOrganisationDefault);
        Assert.Contains(f.Failures, x => x.What == "GET /DashboardLayouts/main/Default");
    }

    // --- [Restore default] -----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(true, T.RestoreOrganisationDefaultConfirm)]
    [InlineData(false, T.RestoreDefaultConfirm)]
    public async Task TestRestoreDefaultSaysWhichDefaultComesBackAndShowsIt(bool organisation, string expectedQuestion)
    {
        using var f = new CustomisationFixture();
        f.Saved(4, Panel("p9", C.VulnerabilitiesStats, 6, 2));
        if (organisation) f.OrganisationDefault(3, Panel("x1", C.RisksPanel, 12, 2));
        await f.StartEditingAsync(ModulesOnly());

        await f.Customisation.RestoreDefaultAsync();

        Assert.Equal((E(T.ConfirmTitle), E(expectedQuestion)), f.Questions.Single());
        await f.Layouts.Received(1).ResetAsync(Arg.Any<string>());
        Assert.Equal(organisation ? new[] { "x1" } : TodaysFourIds, f.Ids());
        Assert.False(f.Customisation.IsEditing);
    }

    // --- Who is offered the actions ----------------------------------------------------------------------------------------

    [Fact]
    public async Task TestTheActionsShowOnlyInCustomiseModeForAManager()
    {
        using var f = new CustomisationFixture();

        await f.Customisation.StartAsync(Manager());
        Assert.False(f.Customisation.IsOrganisationDefaultVisible);

        await f.Customisation.BeginEditAsync();
        Assert.True(f.Customisation.IsOrganisationDefaultVisible);
        Assert.True(f.Customisation.IsSetOrganisationDefaultEnabled);
        Assert.False(f.Customisation.IsRemoveOrganisationDefaultEnabled);
        Assert.Equal(E(T.NoOrganisationDefault), f.Customisation.RemoveOrganisationDefaultToolTip);
        Assert.Equal(E(T.SetOrganisationDefaultHint), f.Customisation.SetOrganisationDefaultToolTip);
        Assert.Equal(E(T.SetOrganisationDefault), f.Customisation.StrSetOrganisationDefault);
        Assert.Equal(E(T.RemoveOrganisationDefault), f.Customisation.StrRemoveOrganisationDefault);

        await f.Customisation.CancelAsync();
        Assert.False(f.Customisation.IsOrganisationDefaultVisible);
    }

    public static TheoryData<string, AuthenticatedUserInfo> NotManagers() => new()
    {
        { "every module, no configuration", Everything() },
        { "third line with configuration", User(Configuration, IndexView, RiskManagement, Vulnerabilities, ThirdLineAssurance.PermissionKey) }
    };

    [Theory]
    [MemberData(nameof(NotManagers))]
    public async Task TestAUserWithoutConfigurationOrOnTheThirdLineIsNeverOfferedNorAbleToSetIt(string who, AuthenticatedUserInfo user)
    {
        using var f = new CustomisationFixture();
        f.OrganisationDefault(3, Panel("x1", C.RisksPanel, 12, 2));
        await f.StartEditingAsync(user);

        await f.Customisation.SetOrganisationDefaultAsync();
        await f.Customisation.RemoveOrganisationDefaultAsync();

        Assert.False(f.Customisation.IsOrganisationDefaultVisible, who);
        Assert.Empty(f.Questions);
        Assert.Empty(f.DefaultSaves);
        await f.Layouts.DidNotReceive().ResetDefaultAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task TestAnAdministratorIsOfferedTheActions()
    {
        using var f = new CustomisationFixture();

        await f.StartEditingAsync(Admin());

        Assert.True(f.Customisation.IsOrganisationDefaultVisible);
    }

    [Fact]
    public async Task TestAServerWithoutTheDefaultRouteHidesTheActions()
    {
        using var f = new CustomisationFixture();
        f.Layouts.GetDefaultAsync(Arg.Any<string>()).Returns(Task.FromResult(DashboardLayoutLookup.Unsupported));

        await f.StartEditingAsync(Manager());

        Assert.False(f.Customisation.IsOrganisationDefaultVisible);
        Assert.Equal(TodaysFourIds, f.Ids());
    }

    // --- [Set as organisation default] -------------------------------------------------------------------------------------

    [Fact]
    public async Task TestSettingAsksWithTheReachThenStoresTheArrangementWithNoUnitAndNoConnection()
    {
        using var f = new CustomisationFixture();
        f.Saved(2,
            Panel("p1", C.RisksOverTime, 6, 2, ("windowDays", "365")),
            Panel("q1", C.IcrQuality, 4, 1, ("node", "e:5")),
            Panel("v1", C.VendorV1Cri, 4, 1, ("connection", "5"), ("windowDays", "30")));
        f.Reach(12);
        await f.StartEditingAsync(User(Configuration, IndexView, RiskManagement, Vulnerabilities));

        await f.Customisation.SetOrganisationDefaultAsync();

        Assert.Equal((E(T.ConfirmTitle), Reached(T.SetOrganisationDefaultConfirmReach, 12)), f.Questions.Single());
        var request = Assert.Single(f.DefaultSaves);
        Assert.Null(request.Revision);
        Assert.Equal(["p1", "q1", "v1"], request.Panels.Select(p => p.Id));
        Assert.Equal("365", request.Panels[0].Settings["windowDays"]);
        Assert.False(request.Panels[0].Settings.ContainsKey("node"));
        Assert.Equal("org", request.Panels[1].Settings["node"]);
        Assert.False(request.Panels[2].Settings.ContainsKey("connection"));
        Assert.Equal("30", request.Panels[2].Settings["windowDays"]);

        Assert.Equal(E(T.OrganisationDefaultSaved), f.Customisation.OrganisationDefaultMessage);
        Assert.True(f.Customisation.IsEditing);
        Assert.True(f.Customisation.HasOrganisationDefault);
        Assert.Equal(1, f.Customisation.OrganisationDefaultRevision);
        Assert.Empty(f.Saves);
        Assert.Equal(2, f.Customisation.Revision);
    }

    [Fact]
    public async Task TestSettingAgainNamesTheRevisionItReplaces()
    {
        using var f = new CustomisationFixture();
        f.OrganisationDefault(5, Panel("x1", C.RisksPanel, 12, 2));
        f.SavesDefaultAs(6);
        await f.StartEditingAsync(Manager());

        await f.Customisation.SetOrganisationDefaultAsync();
        await f.Customisation.SetOrganisationDefaultAsync();

        Assert.Equal(new int?[] { 5, 6 }, f.DefaultSaves.Select(r => r.Revision));
    }

    [Fact]
    public async Task TestAnsweringNoStoresNothing()
    {
        using var f = new CustomisationFixture();
        await f.StartEditingAsync(Manager());
        f.Answer = false;

        await f.Customisation.SetOrganisationDefaultAsync();

        Assert.Single(f.Questions);
        Assert.Empty(f.DefaultSaves);
        Assert.Null(f.Customisation.OrganisationDefaultMessage);
    }

    [Fact]
    public async Task TestWhenTheReachCannotBeReadThePlainQuestionIsAskedAndTheFailureReported()
    {
        using var f = new CustomisationFixture();
        f.Layouts.GetDefaultReachAsync(Arg.Any<string>())
            .Returns(Task.FromException<DashboardDefaultLayoutReach>(new HttpRequestException("down")));
        await f.StartEditingAsync(Manager());

        await f.Customisation.SetOrganisationDefaultAsync();

        Assert.Equal(E(T.SetOrganisationDefaultConfirm), f.Questions.Single().Message);
        Assert.Contains(f.Failures, x => x.What == "GET /DashboardLayouts/main/Default/Reach");
        Assert.Single(f.DefaultSaves);
    }

    [Fact]
    public async Task TestCancelAfterSettingShowsTheNewDefaultToAUserWithoutALayout()
    {
        using var f = new CustomisationFixture();
        await f.StartEditingAsync(Manager());
        f.Customisation.Remove("p4");

        await f.Customisation.SetOrganisationDefaultAsync();
        await f.Customisation.CancelAsync();

        Assert.Equal(["p1", "p2", "p3"], f.Ids());
        Assert.Empty(f.Saves);
    }

    [Fact]
    public async Task TestCancelAfterSettingKeepsTheOwnLayoutOfAUserWhoHasOne()
    {
        using var f = new CustomisationFixture();
        f.Saved(2, Panel("p9", C.VulnerabilitiesStats, 6, 2), Panel("p8", C.RisksPanel, 6, 2));
        await f.StartEditingAsync(Manager());
        f.Customisation.Remove("p8");

        await f.Customisation.SetOrganisationDefaultAsync();
        await f.Customisation.CancelAsync();

        Assert.Equal(["p9", "p8"], f.Ids());
    }

    // --- Refusals --------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestAStaleSetReadsTheDefaultAgainSoTheNextSetNamesItsRevision()
    {
        using var f = new CustomisationFixture();
        await f.StartEditingAsync(Manager());
        f.DefaultSavesFail(new DashboardLayoutRefusedException(LayoutCodes.LayoutStale, "stale"));
        f.OrganisationDefault(7, Panel("x1", C.RisksPanel, 12, 2));

        await f.Customisation.SetOrganisationDefaultAsync();

        Assert.Equal(E(T.OrganisationDefaultStale), f.Customisation.OrganisationDefaultMessage);
        Assert.Equal(7, f.Customisation.OrganisationDefaultRevision);
        Assert.True(f.Customisation.IsEditing);
        Assert.True(f.Customisation.IsSetOrganisationDefaultEnabled);
    }

    [Fact]
    public async Task TestADefaultThatNamesAUnitIsRefusedWithItsOwnSentence()
    {
        using var f = new CustomisationFixture();
        await f.StartEditingAsync(Manager());
        f.DefaultSavesFail(new DashboardLayoutRefusedException(LayoutCodes.DefaultLayoutNodeNotAllowed, "refused"));

        await f.Customisation.SetOrganisationDefaultAsync();

        Assert.Equal(E(T.RefusalKey(LayoutCodes.DefaultLayoutNodeNotAllowed, T.OrganisationDefaultSaveFailed)),
            f.Customisation.OrganisationDefaultMessage);
        Assert.NotEqual(E(T.OrganisationDefaultSaveFailed), f.Customisation.OrganisationDefaultMessage);
        Assert.False(f.Customisation.HasOrganisationDefault);
    }

    [Fact]
    public async Task TestAForbiddenSetHidesTheActionsButNotTheUsersOwnSave()
    {
        using var f = new CustomisationFixture();
        await f.StartEditingAsync(Manager());
        f.DefaultSavesFail(new RestComunicationException("x",
            new InvalidHttpRequestException("forbidden", "/DashboardLayouts/main/Default", "PUT") { StatusCode = HttpStatusCode.Forbidden }));

        await f.Customisation.SetOrganisationDefaultAsync();

        Assert.Equal(E(T.OrganisationDefaultForbidden), f.Customisation.OrganisationDefaultMessage);
        Assert.False(f.Customisation.IsOrganisationDefaultVisible);
        Assert.False(f.Customisation.RoleCannotSave);
        Assert.True(f.Customisation.IsEditing);
    }

    [Fact]
    public async Task TestAnyOtherFailureIsReportedAndSaidGenerically()
    {
        using var f = new CustomisationFixture();
        await f.StartEditingAsync(Manager());
        f.DefaultSavesFail(new RestComunicationException("x", new HttpRequestException("down", null, HttpStatusCode.InternalServerError)));

        await f.Customisation.SetOrganisationDefaultAsync();

        Assert.Equal(E(T.OrganisationDefaultSaveFailed), f.Customisation.OrganisationDefaultMessage);
        Assert.Contains(f.Failures, x => x.What == "PUT/DELETE /DashboardLayouts/main/Default");
        Assert.True(f.Customisation.IsOrganisationDefaultVisible);
        Assert.False(f.Customisation.IsSaving);
    }

    // --- [Remove organisation default] -------------------------------------------------------------------------------------

    [Fact]
    public async Task TestWithoutADefaultRemoveDoesNothing()
    {
        using var f = new CustomisationFixture();
        await f.StartEditingAsync(Manager());

        await f.Customisation.RemoveOrganisationDefaultAsync();

        Assert.Empty(f.Questions);
        await f.Layouts.DidNotReceive().ResetDefaultAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task TestRemovingAsksWithTheReachDeletesItAndCancelShowsTheFactoryDefault()
    {
        using var f = new CustomisationFixture();
        f.OrganisationDefault(3, Panel("x1", C.RisksPanel, 12, 2));
        f.Reach(5);
        await f.StartEditingAsync(Manager());
        Assert.Equal(["x1"], f.Ids());

        await f.Customisation.RemoveOrganisationDefaultAsync();

        Assert.Equal((E(T.ConfirmTitle), Reached(T.RemoveOrganisationDefaultConfirmReach, 5)), f.Questions.Single());
        await f.Layouts.Received(1).ResetDefaultAsync(Arg.Any<string>());
        Assert.False(f.Customisation.HasOrganisationDefault);
        Assert.False(f.Customisation.IsRemoveOrganisationDefaultEnabled);
        Assert.Equal(E(T.OrganisationDefaultRemoved), f.Customisation.OrganisationDefaultMessage);

        await f.Customisation.CancelAsync();

        Assert.Equal(TodaysFourIds, f.Ids());
    }

    [Fact]
    public async Task TestAFailedRemoveKeepsTheDefaultAndSaysSo()
    {
        using var f = new CustomisationFixture();
        f.OrganisationDefault(3, Panel("x1", C.RisksPanel, 12, 2));
        f.Layouts.ResetDefaultAsync(Arg.Any<string>()).Returns(Task.FromException(new HttpRequestException("down")));
        await f.StartEditingAsync(Manager());

        await f.Customisation.RemoveOrganisationDefaultAsync();

        Assert.Equal(E(T.OrganisationDefaultRemoveFailed), f.Customisation.OrganisationDefaultMessage);
        Assert.True(f.Customisation.HasOrganisationDefault);
        Assert.Contains(f.Failures, x => x.What == "PUT/DELETE /DashboardLayouts/main/Default");
    }
}
