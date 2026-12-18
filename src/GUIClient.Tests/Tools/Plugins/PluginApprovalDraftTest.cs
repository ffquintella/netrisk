using System.Collections.Generic;
using System.Linq;
using DAL.Enums;
using GUIClient.Tools.Plugins;
using JetBrains.Annotations;
using Model.Plugins;
using Xunit;

namespace GUIClient.Tests.Tools.Plugins;

/// <summary>
/// T608 (S79 D2.3, D2.4): what the approval dialog lets an administrator send. A grant only narrows what was requested,
/// a denied required capability blocks Approve (Reject is the way to refuse the package), and the two
/// acknowledgements are asked for exactly when the server will require them.
/// </summary>
[TestSubject(typeof(PluginApprovalDraft))]
public class PluginApprovalDraftTest
{
    private static PluginCapabilityRequestView Capability(string id, bool required, PluginCapabilityParameters? requested,
        PluginCapabilityDelta delta = PluginCapabilityDelta.FirstReview, bool known = true) => new()
    {
        Capability = id, Known = known, Required = required, Requested = requested, Delta = delta,
        NeedsDecision = known && delta != PluginCapabilityDelta.Unchanged, Decision = PluginCapabilityDecision.Pending
    };

    private static PluginApprovalRequestView Request(bool trusted = true, params PluginCapabilityRequestView[] capabilities) => new()
    {
        InstallationId = 7, ManifestSha256 = "ABCDEF0123", PluginName = "ExampleBoardPlugin", CanBeApproved = true,
        RequiresUnsignedAcknowledgement = !trusted, Capabilities = capabilities.ToList()
    };

    private static PluginApprovalRequestView Board(bool trusted = true) => Request(trusted,
        Capability(PluginCapabilityIds.UiNavigation, true, new PluginCapabilityParameters { Items = ["board", "detail"] }),
        Capability(PluginCapabilityIds.RisksRead, false, new PluginCapabilityParameters { FieldSet = "detail", MaxRows = 200 }),
        Capability(PluginCapabilityIds.NetOutbound, false, new PluginCapabilityParameters { Hosts = ["api.example.com"] }));

    private static PluginApprovalDraft.Item Item(PluginApprovalDraft draft, string capability) =>
        draft.Items.Single(i => i.Capability == capability);

    [Fact]
    public void EverythingIsGrantedAsRequestedUntilTheAdministratorNarrowsIt()
    {
        var draft = new PluginApprovalDraft(Board());
        draft.AcknowledgeHighRisk = true;

        var decision = draft.ToDecision(enableNow: true);

        Assert.True(draft.CanApprove);
        Assert.Equal("ABCDEF0123", decision.ManifestSha256);
        Assert.True(decision.EnableNow);
        Assert.All(decision.Decisions, d => Assert.True(d.Grant));
        Assert.Equal(["board", "detail"], decision.Decisions.Single(d => d.Capability == PluginCapabilityIds.UiNavigation).Parameters!.Items);
        Assert.Equal(200, decision.Decisions.Single(d => d.Capability == PluginCapabilityIds.RisksRead).Parameters!.MaxRows);
    }

    [Fact]
    public void AListCanOnlyLoseValuesItWasAskedFor()
    {
        var navigation = Item(new PluginApprovalDraft(Board()), PluginCapabilityIds.UiNavigation);

        navigation.SetSelected(PluginApprovalDraft.ListKind.Items, "detail", false);
        navigation.SetSelected(PluginApprovalDraft.ListKind.Items, "admin-console", true);

        Assert.Equal(["board"], navigation.Selected(PluginApprovalDraft.ListKind.Items));
        Assert.Equal(["board", "detail"], navigation.Choices(PluginApprovalDraft.ListKind.Items));
    }

    [Fact]
    public void UntickingAValueChangesOnlyTheListItWasUntickedIn()
    {
        var windows = Item(new PluginApprovalDraft(Request(true, Capability(PluginCapabilityIds.UiWindows, false,
            new PluginCapabilityParameters { Windows = ["docs.example.com", "board"], LinkHosts = ["docs.example.com"] }))),
            PluginCapabilityIds.UiWindows);

        windows.SetSelected(PluginApprovalDraft.ListKind.Windows, "docs.example.com", false);

        Assert.Equal(["board"], windows.Selected(PluginApprovalDraft.ListKind.Windows));
        Assert.Equal(["docs.example.com"], windows.Selected(PluginApprovalDraft.ListKind.LinkHosts));
    }

    [Theory]
    [InlineData(500, 200)]
    [InlineData(50, 50)]
    [InlineData(0, 1)]
    public void MaxRowsIsBoundedByTheRequest(int typed, int kept)
    {
        var risks = Item(new PluginApprovalDraft(Board()), PluginCapabilityIds.RisksRead);

        risks.MaxRows = typed;

        Assert.Equal(kept, risks.MaxRows);
        Assert.Equal(200, risks.MaxRowsLimit);
    }

    [Fact]
    public void AFieldSetCanNarrowToSummaryButNeverWidenToDetail()
    {
        var draft = new PluginApprovalDraft(Request(true,
            Capability(PluginCapabilityIds.RisksRead, false, new PluginCapabilityParameters { FieldSet = "detail", MaxRows = 10 }),
            Capability(PluginCapabilityIds.IncidentsRead, false, new PluginCapabilityParameters { FieldSet = "summary", MaxRows = 10 })));
        var risks = Item(draft, PluginCapabilityIds.RisksRead);
        var incidents = Item(draft, PluginCapabilityIds.IncidentsRead);

        risks.FieldSet = "summary";
        incidents.FieldSet = "detail";

        Assert.Equal("summary", risks.FieldSet);
        Assert.Equal(["summary", "detail"], risks.FieldSetChoices);
        Assert.Equal("summary", incidents.FieldSet);
        Assert.Equal(["summary"], incidents.FieldSetChoices);
    }

    [Fact]
    public void DenyingARequiredCapabilityBlocksApprove()
    {
        var draft = new PluginApprovalDraft(Board());
        draft.AcknowledgeHighRisk = true;

        Item(draft, PluginCapabilityIds.UiNavigation).Granted = false;

        Assert.False(draft.CanApprove);
        Assert.Contains(PluginApprovalDraft.Blocker.RequiredDenied, draft.Blockers);
    }

    [Fact]
    public void DenyingAnOptionalCapabilityIsAllowedAndSentAsADenial()
    {
        var draft = new PluginApprovalDraft(Board());
        Item(draft, PluginCapabilityIds.NetOutbound).Granted = false;

        Assert.True(draft.CanApprove);
        Assert.False(draft.ToDecision(false).Decisions.Single(d => d.Capability == PluginCapabilityIds.NetOutbound).Grant);
        Assert.Null(draft.ToDecision(false).Decisions.Single(d => d.Capability == PluginCapabilityIds.NetOutbound).Parameters);
    }

    [Fact]
    public void AGrantedListWithNothingSelectedBlocksApprove()
    {
        var draft = new PluginApprovalDraft(Board());
        draft.AcknowledgeHighRisk = true;
        var navigation = Item(draft, PluginCapabilityIds.UiNavigation);

        navigation.SetSelected(PluginApprovalDraft.ListKind.Items, "board", false);
        navigation.SetSelected(PluginApprovalDraft.ListKind.Items, "detail", false);

        Assert.Contains(PluginApprovalDraft.Blocker.EmptySelection, draft.Blockers);
    }

    [Fact]
    public void AnUnsignedPackageNeedsItsAcknowledgement()
    {
        var draft = new PluginApprovalDraft(Board(trusted: false));
        draft.AcknowledgeHighRisk = true;

        Assert.True(draft.NeedsUnsignedAcknowledgement);
        Assert.Contains(PluginApprovalDraft.Blocker.UnsignedNotAcknowledged, draft.Blockers);

        draft.AcknowledgeUnsigned = true;

        Assert.True(draft.CanApprove);
        Assert.True(draft.ToDecision(false).AcknowledgeUnsigned);
    }

    [Fact]
    public void TheHighRiskAcknowledgementFollowsTheGrantsNotTheRequest()
    {
        var draft = new PluginApprovalDraft(Board());

        Assert.True(draft.NeedsHighRiskAcknowledgement);
        Assert.Contains(PluginApprovalDraft.Blocker.HighRiskNotAcknowledged, draft.Blockers);

        Item(draft, PluginCapabilityIds.NetOutbound).Granted = false;

        Assert.False(draft.NeedsHighRiskAcknowledgement);
        Assert.True(draft.CanApprove);
        Assert.False(draft.ToDecision(false).AcknowledgeHighRisk);
    }

    [Fact]
    public void ACarriedOverGrantCountsTowardsTheHighRiskCombinationAndIsNotSent()
    {
        var carried = Capability(PluginCapabilityIds.RisksRead, false,
            new PluginCapabilityParameters { FieldSet = "summary", MaxRows = 10 }, PluginCapabilityDelta.Unchanged);
        carried.Granted = new PluginCapabilityParameters { FieldSet = "summary", MaxRows = 10 };
        var draft = new PluginApprovalDraft(Request(true, carried,
            Capability(PluginCapabilityIds.NetOutbound, false, new PluginCapabilityParameters { Hosts = ["api.example.com"] },
                PluginCapabilityDelta.New)));

        Assert.True(draft.NeedsHighRiskAcknowledgement);
        Assert.Equal([PluginCapabilityIds.NetOutbound], draft.ToDecision(false).Decisions.Select(d => d.Capability));
    }

    [Fact]
    public void AnUnsupportedCapabilityIsNeverGrantedOrSent()
    {
        var draft = new PluginApprovalDraft(Request(true,
            Capability(PluginCapabilityIds.UiNavigation, true, new PluginCapabilityParameters { Items = ["board"] }),
            Capability("data.payroll.read", false, null, known: false)));
        var unknown = Item(draft, "data.payroll.read");

        unknown.Granted = true;

        Assert.False(unknown.Granted);
        Assert.False(unknown.CanBeDecided);
        Assert.Equal([PluginCapabilityIds.UiNavigation], draft.ToDecision(false).Decisions.Select(d => d.Capability));
    }

    [Fact]
    public void APackageTheHostCannotApproveIsBlocked()
    {
        var request = Board();
        request.CanBeApproved = false;

        Assert.Contains(PluginApprovalDraft.Blocker.CannotBeApproved, new PluginApprovalDraft(request).Blockers);
    }
}
