using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using GUIClient.Models.Dashboard;
using GUIClient.Tests.Tools.RiskIndex;
using GUIClient.Tools.Dashboard;
using JetBrains.Annotations;
using Model.Authentication;
using Xunit;
using static GUIClient.Tests.Tools.Dashboard.DashboardTestSupport;
using A = GUIClient.Tools.Dashboard.DashboardPanelAvailability;
using C = GUIClient.Tools.Dashboard.DashboardPanelCatalog;

namespace GUIClient.Tests.Tools.Dashboard;

/// <summary>
/// T453 (S61 §6.2, §4.1): who reads which panel type — every permission it lists, or the Admin role claim, failing
/// closed — and the [Add panel] catalogue, which lists every type, disabled with the reason, never hidden.
/// </summary>
[TestSubject(typeof(DashboardPanelPicker))]
public class DashboardPanelPickerTest
{
    private static readonly CultureInfo Portuguese = CultureInfo.GetCultureInfo("pt-BR");

    private static DashboardPanelDescriptor Type(string key) => C.Find(key)!;

    [Fact]
    public void TestATypeNeedsEveryPermissionItLists()
    {
        Assert.True(DashboardPanelAccess.CanRead(Type(C.IcrTopRisks), Everything()));
        Assert.False(DashboardPanelAccess.CanRead(Type(C.IcrTopRisks), User(IndexView)));
        Assert.False(DashboardPanelAccess.CanRead(Type(C.IcrTopRisks), User(RiskManagement)));
        Assert.Equal([RiskManagement], DashboardPanelAccess.MissingPermissions(Type(C.IcrTopRisks), User(IndexView)));
        Assert.Equal([IndexView, RiskManagement], DashboardPanelAccess.MissingPermissions(Type(C.IcrTopRisks), null));
    }

    [Fact]
    public void TestTheAdminRoleClaimReadsEveryTypeIncludingTheOneWhosePermissionIsPending()
    {
        var namedAdmin = new AuthenticatedUserInfo { UserRole = "Admin", UserPermissions = [] };

        Assert.All(C.All, d => Assert.True(DashboardPanelAccess.CanRead(d, Admin())));
        Assert.All(C.All, d => Assert.True(DashboardPanelAccess.CanRead(d, namedAdmin)));
        Assert.Empty(DashboardPanelAccess.MissingPermissions(Type(C.IcrTopRisks), Admin()));
    }

    [Fact]
    public void TestReadingFailsClosed()
    {
        var everyPermission = User(C.All.SelectMany(d => d.RequiredPermissions).Distinct().ToArray());
        var openLooking = Type(C.RisksPanel) with { RequiredPermissions = [] };

        Assert.True(DashboardPanelAccess.CanRead(Type(C.ControlsSecurity), everyPermission));
        Assert.False(DashboardPanelAccess.CanRead(Type(C.ControlsSecurity), User(C.GovernancePermission)));
        Assert.False(DashboardPanelAccess.CanRead(openLooking, everyPermission));
        Assert.False(DashboardPanelAccess.CanRead(Type(C.RisksPanel), null));
        Assert.False(DashboardPanelAccess.CanRead(Type(C.RisksPanel), new AuthenticatedUserInfo { UserPermissions = null }));
        Assert.False(DashboardPanelAccess.CanRead(Type(C.RisksPanel), User("RiskManagement")));
    }

    [Fact]
    public void TestTheThirdLineReadsWhatItsPermissionsAllow()
    {
        Assert.True(DashboardPanelAccess.CanRead(Type(C.IcrHeadline), ThirdLine()));
        Assert.True(DashboardPanelAccess.CanRead(Type(C.VulnerabilitiesStats), ThirdLine()));
    }

    [Theory]
    [InlineData("risk_index_view", "NavRiskOverview")]
    [InlineData("riskmanagement", "Risks")]
    [InlineData("vulnerabilities", "Vulnerabilities")]
    [InlineData("governance", "Governance")]
    [InlineData("reports", null)]
    public void TestAPermissionIsNamedByTheModuleItOpens(string permission, string? nameKey)
    {
        Assert.Equal(nameKey, DashboardPanelAccess.PermissionNameKey(permission));
    }

    [Fact]
    public void TestEveryTypeIsListedInCategoryOrderEvenForAUserWhoCanReadNone()
    {
        var groups = DashboardPanelPicker.Groups(DashboardLayout.Empty, User());

        Assert.Equal([DashboardPanelCategory.RiskIndex, DashboardPanelCategory.Vendors, DashboardPanelCategory.Risks,
            DashboardPanelCategory.Vulnerabilities, DashboardPanelCategory.GovernanceAndControls], groups.Select(g => g.Category));
        Assert.Equal(C.All.Select(d => d.Key), groups.SelectMany(g => g.Choices).Select(c => c.Descriptor.Key));
        Assert.All(groups.SelectMany(g => g.Choices), c => Assert.False(c.IsEnabled));
        Assert.Equal(A.PermissionMissing, groups[^1].Choices.Single().Availability);
        Assert.Equal("DashboardPanelCategory_RiskIndex", groups[0].NameKey);
    }

    [Fact]
    public void TestASingleInstanceTypeOnTheDashboardIsMarkedAndDisabled()
    {
        var layout = DefaultDashboardLayout.Factory(Global(Everything()));

        var choices = DashboardPanelPicker.Groups(layout, Everything()).SelectMany(g => g.Choices).ToDictionary(c => c.Descriptor.Key);

        Assert.Equal((A.AlreadyPresent, true), (choices[C.RisksPanel].Availability, choices[C.RisksPanel].IsPresent));
        Assert.Equal((A.Available, true, 1), (choices[C.IcrHeadline].Availability, choices[C.IcrHeadline].IsPresent,
            choices[C.IcrHeadline].InstanceCount));
        Assert.Equal((A.Available, false), (choices[C.IcrMonthly].Availability, choices[C.IcrMonthly].IsPresent));
    }

    [Fact]
    public void TestTheReasonNamesTheMissingPermissionByItsModule()
    {
        var choices = DashboardPanelPicker.Groups(DashboardLayout.Empty, User(IndexView)).SelectMany(g => g.Choices)
            .ToDictionary(c => c.Descriptor.Key);

        Assert.Equal("Requer a permissão Vulnerabilidades",
            DashboardEditMessages.Text(choices[C.VulnerabilitiesSla], User(IndexView), RiskIndexTestText.Portuguese, Portuguese));
        Assert.Equal("Requires the Risks permission",
            DashboardEditMessages.Text(choices[C.IcrTopRisks], User(IndexView), RiskIndexTestText.English, CultureInfo.InvariantCulture));
        Assert.Null(DashboardEditMessages.Text(choices[C.IcrHeadline], User(IndexView), RiskIndexTestText.Portuguese, Portuguese));
    }

    [Fact]
    public void TestTwoMissingPermissionsReadInThePlural()
    {
        var choice = DashboardPanelPicker.Groups(DashboardLayout.Empty, User()).SelectMany(g => g.Choices)
            .Single(c => c.Descriptor.Key == C.IcrTopRisks);

        Assert.Equal("Requer as permissões Visão Geral de Risco Cibernético, Riscos",
            DashboardEditMessages.Text(choice, User(), RiskIndexTestText.Portuguese, Portuguese));
    }

    [Theory]
    [InlineData(DashboardEditOutcome.InstanceLimit, "No máximo 4 painéis deste tipo")]
    [InlineData(DashboardEditOutcome.LayoutFull, "O painel principal comporta no máximo 24 painéis")]
    [InlineData(DashboardEditOutcome.AlreadyPresent, "Já está no painel principal")]
    [InlineData(DashboardEditOutcome.ConnectionInUse, "Esta conexão já tem um painel")]
    [InlineData(DashboardEditOutcome.UnknownType, "Painel indisponível nesta versão")]
    [InlineData(DashboardEditOutcome.SizeNotAllowed, "Esta alteração não pode ser feita neste painel")]
    [InlineData(DashboardEditOutcome.InvalidPosition, "Esta alteração não pode ser feita neste painel")]
    public void TestEachRefusalReadsAsASentenceInPortuguese(DashboardEditOutcome outcome, string expected)
    {
        Assert.Equal(expected, DashboardEditMessages.Text(outcome, Type(C.IcrHeadline), Everything(), RiskIndexTestText.Portuguese, Portuguese));
    }

    [Fact]
    public void TestAChangeSaysNothingAndAMissingResourceReadsAsItsKey()
    {
        Assert.Null(DashboardEditMessages.Text(DashboardEditOutcome.Changed, null, null, RiskIndexTestText.English, CultureInfo.InvariantCulture));
        Assert.Null(DashboardEditMessages.Key(DashboardEditOutcome.Unchanged));
        Assert.Equal("DashboardPanelAlreadyPresent",
            DashboardEditMessages.Text(DashboardEditOutcome.AlreadyPresent, null, null, _ => null, CultureInfo.InvariantCulture));
        Assert.Equal("This change cannot be made to this panel",
            DashboardEditMessages.Text(DashboardEditOutcome.PermissionMissing, null, null, RiskIndexTestText.English, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void TestTheEditorRefusesExactlyWhatThePickerDisables()
    {
        var layouts = new List<DashboardLayout> { DashboardLayout.Empty, DefaultDashboardLayout.Factory(Global(Admin(), "1")) };
        var users = new AuthenticatedUserInfo?[] { null, User(), ModulesOnly(), User(IndexView), Everything(), Admin() };

        foreach (var layout in layouts)
        foreach (var user in users)
        foreach (var choice in DashboardPanelPicker.Groups(layout, user).SelectMany(g => g.Choices))
        {
            var settings = DashboardPanelSettings.Initial(choice.Descriptor, "org", "99");
            var result = DashboardLayoutEditor.Add(layout, choice.Descriptor.Key, user, settings);
            Assert.Equal(choice.IsEnabled, result.IsChanged);
            if (!choice.IsEnabled) Assert.Equal(DashboardLayoutEditor.Outcome(choice.Availability), result.Outcome);
        }
    }
}
