using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// Review finding 8: the approval dialogs come forward on their own while the user may be typing elsewhere, so a stray
/// Space or Enter must not approve. Each dialog focuses Deny when it opens, and its approving command stays disabled
/// until the dialog has been on screen for <c>AgentApprovalTiming.ArmDelay</c>. Scanned as text because this project
/// does not load Avalonia views (see the csproj).
/// </summary>
public class AgentApprovalDialogSafetyTest
{
    [Theory]
    [InlineData("AgentRegistrationDialog", "AgentRegistrationDialogViewModel", "BtApproveClicked")]
    [InlineData("AgentAccessDialog", "AgentAccessDialogViewModel", "BtGrantClicked")]
    [InlineData("AgentWriteDialog", "AgentWriteDialogViewModel", "BtApproveClicked")] // T357
    public void TestDenyHasTheFocusAndApprovingWaitsUntilTheDialogIsArmed(string view, string viewModel, string command)
    {
        var markup = Read("Views", "Agents", view + ".axaml");
        var codeBehind = Read("Views", "Agents", view + ".axaml.cs");
        var model = Read("ViewModels", "Agents", viewModel + ".cs");

        Assert.Contains("Name=\"BtDeny\"", markup);
        Assert.DoesNotContain("IsDefault=\"True\"", markup);
        Assert.Matches(new Regex(@"FindControl<Button>\(""BtDeny""\)\?\.Focus\("), codeBehind);
        Assert.Contains("StartArming(AgentApprovalTiming.ArmDelay)", codeBehind);
        Assert.Matches(new Regex(command + @"\s*=\s*ReactiveCommand\.Create\([^;]*WhenAnyValue\(x => x\.IsDecisionArmed\)"),
            model);
    }

    [Theory]
    [InlineData(false, 0, 0, false)] // the arm delay is not over
    [InlineData(true, 0, 0, true)]   // nothing to acknowledge: as before M72
    [InlineData(false, 2, 2, false)] // every box ticked, the delay still running
    [InlineData(true, 0, 1, false)]
    [InlineData(true, 1, 2, false)]
    [InlineData(true, 2, 2, true)]
    [InlineData(true, 3, 2, false)]  // counts that cannot happen are a refusal, never an approval
    [InlineData(true, -1, 0, false)]
    [InlineData(true, 0, -1, false)]
    public void TestApproveStaysDisarmedUntilEveryAcknowledgementIsTicked(bool armed, int ticked, int required, bool expected)
    {
        // M72 D4: Approve arms only after the ArmDelay and with every required box ticked.
        Assert.Equal(expected, GUIClient.Agents.AgentWriteApproval.CanApprove(armed, ticked, required));
    }

    [Fact]
    public void TestTheWriteDialogArmsApproveThroughTheAcknowledgementRule()
    {
        var markup = Read("Views", "Agents", "AgentWriteDialog.axaml");
        var model = Read("ViewModels", "Agents", "AgentWriteDialogViewModel.cs");

        // Approve's command is enabled by the pure rule over the arm delay and the ticked boxes, not by the delay alone.
        Assert.Matches(new Regex(@"BtApproveClicked\s*=\s*ReactiveCommand\.Create\([^;]*AgentWriteApproval\.CanApprove\("), model);
        Assert.Contains("prompt.Acknowledgements", model);
        // One box per acknowledgement, bound to the row the rule counts, shown only when there is one.
        Assert.Contains("ItemsSource=\"{Binding Acknowledgements}\"", markup);
        Assert.Matches(new Regex(@"<CheckBox[^>]*IsChecked=""\{Binding IsTicked\}"""), markup);
        Assert.Contains("IsVisible=\"{Binding HasAcknowledgements}\"", markup);
    }

    [Fact]
    public async Task TestTheReviewDiffNamesPlansCategoriesAndTechniquesCleaned()
    {
        // M72 D4: the review dialog shows names, never bare ids, and the names are item text anyone may have written — so
        // they reach the dialog through AgentWriteDisplay, with no invisible or bidirectional character left, technique
        // names (third-party text) included.
        var f = new AgentEditFixtures();
        f.Risk.Category = 1;
        f.Risk.IncidentResponsePlanId = 1;
        f.Risks.GetRiskCategoriesAsync().Returns(_ => Task.FromResult(new System.Collections.Generic.List<DAL.Entities.Category>
        {
            new() { Value = 1, Name = "Access" }, new() { Value = 2, Name = "Moni\u200Btoring\u202E" }
        }));
        f.Assignees[1].Name = "Bruno\u2066 Reis";
        f.PlansList[1].Name = "Payroll\u200D fraud\u202E playbook";
        // Technique names are third-party text (the MITRE catalogue) and reach the dialog the same way.
        f.Catalogue["T1059.001"].Name = "Power​Shell‮";
        f.Catalogue["T1566"].Name = "Phish⁦ing‏";
        f.Catalogue["T1003"].Name = "OS Credential​ Dumping";
        var prompter = new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) };
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        await rig.CallAsync("update_risk_classification",
            new JsonObject { ["risk_id"] = 1, ["version"] = f.RiskVersion(f.Risk), ["category_id"] = 2, ["owner_id"] = 5 });
        await rig.CallAsync("set_risk_response_plan",
            new JsonObject { ["risk_id"] = 1, ["version"] = f.RiskVersion(f.Risk), ["plan_id"] = 2 });

        Assert.Equal(2, prompter.WritePrompts.Count);
        var classification = prompter.WritePrompts[0].Changes;
        Assert.Equal(("Access", "Monitoring"), (classification.Single(c => c.Field == "category").Before,
            classification.Single(c => c.Field == "category").After));
        Assert.Equal("Bruno Reis", classification.Single(c => c.Field == "owner").After);
        var plan = Assert.Single(prompter.WritePrompts[1].Changes);
        Assert.Equal(("response_plan", "Ransomware playbook (#1)", "Payroll fraud playbook (#2)"), (plan.Field, plan.Before, plan.After));

        // The technique lines: "added" and "removed", each "T####[.###] Name (catalogue vX)", cleaned.
        await rig.CallAsync("add_risk_techniques", new JsonObject
        {
            ["risk_id"] = 1, ["techniques_version"] = f.TechniquesVersion(), ["technique_ids"] = new JsonArray("T1059.001", "T1003")
        });
        await rig.CallAsync("unlink_risk_techniques", new JsonObject
        {
            ["risk_id"] = 1, ["techniques_version"] = f.TechniquesVersion(), ["technique_ids"] = new JsonArray("T1566")
        });

        Assert.Equal(4, prompter.WritePrompts.Count);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("added T1059.001", null, "T1059.001 PowerShell (catalogue v17.1)"),
            ("added T1003", null, "T1003 OS Credential Dumping (catalogue v17.1, deprecated)")
        }, prompter.WritePrompts[2].Changes.Select(c => (c.Field, c.Before, c.After)));
        var removed = Assert.Single(prompter.WritePrompts[3].Changes);
        Assert.Equal(("removed T1566", "T1566 Phishing (catalogue v17.1)", (string?)null), (removed.Field, removed.Before, removed.After));
        // Nothing hidden survives in any line of any of the dialogs.
        foreach (var change in prompter.WritePrompts.SelectMany(p => p.Changes))
        foreach (var text in new[] { change.Field, change.Before ?? "", change.After ?? "" })
            Assert.DoesNotContain(text, c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) ==
                                             System.Globalization.UnicodeCategory.Format);
    }

    private static string Read(params string[] parts)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var project = Path.Combine(directory.FullName, "GUIClient", "GUIClient.csproj");
            if (File.Exists(project))
                return File.ReadAllText(Path.Combine(Path.GetDirectoryName(project)!, Path.Combine(parts)));
        }
        throw new InvalidOperationException("Could not find GUIClient/GUIClient.csproj from " + AppContext.BaseDirectory);
    }
}
