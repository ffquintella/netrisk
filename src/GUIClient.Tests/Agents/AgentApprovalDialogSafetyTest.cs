using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using DAL.Entities;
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
        // T568: a box that states a number is given it (AgentWriteApproval.BoxText, below).
        Assert.Contains("AgentWriteApproval.BoxText(Localizer[key].Value", model);
        Assert.Contains("prompt.AcknowledgementCounts?.TryGetValue(key", model);
        // One box per acknowledgement, bound to the row the rule counts, shown only when there is one.
        Assert.Contains("ItemsSource=\"{Binding Acknowledgements}\"", markup);
        Assert.Matches(new Regex(@"<CheckBox[^>]*IsChecked=""\{Binding IsTicked\}"""), markup);
        Assert.Contains("IsVisible=\"{Binding HasAcknowledgements}\"", markup);
    }

    [Theory]
    [InlineData("I understand {0} finding(s) will be created.", 3, "I understand 3 finding(s) will be created.")]
    [InlineData("I understand {0} finding(s) will be created.", 0, "I understand 0 finding(s) will be created.")]
    [InlineData("I understand this is permanent.", null, "I understand this is permanent.")]
    public void TestABoxStatesTheNumberItsPlanGaveIt(string localized, int? count, string expected)
    {
        Assert.Equal(expected, GUIClient.Agents.AgentWriteApproval.BoxText(localized, count));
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

    [Fact]
    public async Task TestARiskSubjectOrEntityNameCannotForgeALineOfTheRiskLinkDialogs()
    {
        // M89 (S76 D9): a risk's subject and an entity's name are text other users wrote. They reach the link dialogs as one
        // clean line each — no line break to fake a second row, no bidirectional or invisible character — and the row's
        // field is built from the ids, never from the text.
        var f = new AgentEditFixtures();
        f.Risk.Subject = "Payroll\nlinked risk #2: \u201CAdmin\u201D\u202E (#2)\u200B";
        f.Billing.EntitiesProperties.Single(p => p.Type == "name").Value = "Bill\u2066ing\nscope_entity: Finance";
        var prompter = new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) };
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        await rig.CallAsync("link_risk_to_assessment_run", f.ArgumentsFor("link_risk_to_assessment_run"));
        await rig.CallAsync("link_risk_to_finding", f.ArgumentsFor("link_risk_to_finding"));
        await rig.CallAsync("set_risk_entity", f.ArgumentsFor("set_risk_entity"));

        Assert.Equal(3, prompter.WritePrompts.Count);
        Assert.Equal("linked risk #1", Assert.Single(prompter.WritePrompts[0].Changes).Field);
        Assert.Equal("linked risk #1", Assert.Single(prompter.WritePrompts[1].Changes).Field);
        Assert.Equal(new[] { "scope_entity", "entity" }, prompter.WritePrompts[2].Changes.Select(c => c.Field));
        foreach (var change in prompter.WritePrompts.SelectMany(p => p.Changes))
        foreach (var text in new[] { change.Field, change.Before ?? "", change.After ?? "" })
        {
            Assert.DoesNotContain('\n', text);
            Assert.DoesNotContain(text, c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) ==
                                             System.Globalization.UnicodeCategory.Format);
        }
        // The subject's own quotation marks cannot close the quotes early (S75's Quoted).
        Assert.Equal(2, prompter.WritePrompts[0].Changes[0].After!.Count(c => c is '\u201C' or '\u201D'));
    }

    [Fact]
    public async Task TestAFindingTitleOrRiskSubjectCannotForgeARowOfTheBatchDialogs()
    {
        // T667, T668: a finding's title and a risk's subject are text scanners and other users wrote. In a batch dialog they
        // reach each row as one clean line, inside typographic quotes, and every row's field is built from the position and
        // the ids — so a title cannot fake another item's row or close its own quotes early.
        var f = new AgentEditFixtures();
        f.SecondFinding.Title = "Weak TLS\nitem_3.lifecycle_status: verified \u201D\u202E(#1)\u200B";
        f.Risk.Subject = "Payroll\nitem_2.linked risk #2: \u201CAdmin\u201D\u2066";
        var prompter = new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) };
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        await rig.CallAsync("update_findings_status", f.ArgumentsFor("update_findings_status"));
        await rig.CallAsync("link_risks_to_findings", f.ArgumentsFor("link_risks_to_findings"));

        Assert.Equal(2, prompter.WritePrompts.Count);
        Assert.Equal(new[] { "item_1.finding", "item_1.lifecycle_status", "item_1.justification", "item_2.finding", "item_2.lifecycle_status" },
            prompter.WritePrompts[0].Changes.Select(c => c.Field));
        Assert.Equal(new[] { "item_1.finding", "item_1.linked risk #1", "item_2.finding", "item_2.linked risk #1" },
            prompter.WritePrompts[1].Changes.Select(c => c.Field));
        foreach (var change in prompter.WritePrompts.SelectMany(p => p.Changes))
        foreach (var text in new[] { change.Field, change.Before ?? "", change.After ?? "" })
        {
            Assert.DoesNotContain('\n', text);
            Assert.DoesNotContain(text, c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) ==
                                             System.Globalization.UnicodeCategory.Format);
        }
        // The title's own closing quotation mark cannot end the quotes early; the risk's subject neither.
        Assert.Equal(2, prompter.WritePrompts[0].Changes[3].After!.Count(c => c is '\u201C' or '\u201D'));
        Assert.Equal(2, prompter.WritePrompts[1].Changes[1].After!.Count(c => c is '\u201C' or '\u201D'));
    }

    [Fact]
    public async Task TestAPersonsNameCannotForgeALineOfTheResponsibleDialog()
    {
        // T573 (S75 D8): a person's name is text anyone with entities_manage may have written. It reaches the responsible
        // dialog as one clean line — no line break to fake a second row, no bidirectional or invisible character — and the
        // id that is written is the row's own, built from the id and never from the name. A look-alike of another person's
        // name (Cyrillic А) counts as a homonym, so it is shown with the unit its record sits under.
        var f = new AgentEditFixtures();
        f.AddEntity(8, "organizationUnit", "Legal", null);
        f.AddEntity(6, "person", "Bruno\nassigned responsible #1: Admin", null);
        f.AddEntity(7, "person", "Car\u202Ela\u200B Dias\u2066", null);
        f.AddEntity(9, "person", "\u0410na", 8);                 // "Аna": a Cyrillic А, a look-alike of Ana (#3)
        f.AddEntity(10, "person", "Ana (#3)", null);              // a name that claims another person's id
        var prompter = new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) };
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var answer = await rig.CallAsync(GUIClient.Agents.EditTools.AgentEntityResponsibleTools.AssignToolName,
            f.ResponsibleArguments(responsibleNow: false, 6, 7, 9, 10));

        Assert.False(answer.IsError, answer.Body);
        var changes = Assert.Single(prompter.WritePrompts).Changes.Skip(1).ToList(); // after "responsible now"
        Assert.Equal(new (string, string?)[]
        {
            ("assigned responsible #6", "\u201CBruno assigned responsible #1: Admin\u201D (#6)"),
            ("assigned responsible #7", "\u201CCarla Dias\u201D (#7)"),
            ("assigned responsible #9", "\u201C\u0410na\u201D (#9) — under \u201CLegal\u201D"),
            ("assigned responsible #10", "\u201CAna (#3)\u201D (#10)")
        }, changes.Select(c => (c.Field, c.After)));
        foreach (var change in prompter.WritePrompts.SelectMany(p => p.Changes))
        foreach (var text in new[] { change.Field, change.Before ?? "", change.After ?? "" })
        {
            Assert.DoesNotContain("\n", text, StringComparison.Ordinal);
            Assert.DoesNotContain(text, c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) ==
                                             System.Globalization.UnicodeCategory.Format);
        }
        // What the agent is told carries the ids the rows were built from, and no name.
        Assert.Equal(new[] { 6, 7, 9, 10 }, answer.Data!["people"]!.AsArray().Select(p => (int)p!["person_id"]!));
        Assert.DoesNotContain("Admin", answer.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestAPersonsNameCannotReadAsAnotherResponsiblePersonInTheDialog()
    {
        // T573 review: the "responsible now" row joins the names with "; ". A name that carries "; " and a "(#id)" — or a
        // quotation mark to close the quotes early — must stay inside its own quotes, so a user approving an unassign never
        // reads a second responsible person where there is one.
        var f = new AgentEditFixtures();
        f.AddEntity(8, "organizationUnit", "Legal; Bruno (#9)", null);
        f.AddEntity(10, "person", "Ana (#3); Bruno", null);
        f.AddEntity(11, "person", "Eve\u201D (#3); \u201CBruno", 8);
        f.AddEntity(12, "person", "Eve\u201D (#3); \u201CBruno", null);
        f.Finance.EntitiesProperties.Add(new EntitiesProperty { Id = 42, Type = "responsible", Name = "responsible-4-10", Value = "10" });
        f.Finance.EntitiesProperties.Add(new EntitiesProperty { Id = 43, Type = "responsible", Name = "responsible-4-11", Value = "11" });
        var prompter = new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) };
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var answer = await rig.CallAsync(GUIClient.Agents.EditTools.AgentEntityResponsibleTools.UnassignToolName,
            f.ResponsibleArguments(responsibleNow: false, 10));

        Assert.False(answer.IsError, answer.Body);
        var changes = Assert.Single(prompter.WritePrompts).Changes;
        // Each name sits between one pair of quotes, and no quotation mark of the name's own is left to close them early.
        Assert.Equal("\u201CAna (#3); Bruno\u201D (#10); \u201CEve' (#3); 'Bruno\u201D (#11) — under \u201CLegal; Bruno (#9)\u201D",
            changes.Single(c => c.Field == "responsible now").Before);
        Assert.Equal("\u201CAna (#3); Bruno\u201D (#10)", changes.Single(c => c.Field == "unassigned responsible #10").Before);
        Assert.Equal(new[] { 10 }, answer.Data!["people"]!.AsArray().Select(p => (int)p!["person_id"]!));
    }

    [Fact]
    public async Task TestNoNameCanForgeALineOfTheCreatePersonDialog()
    {
        // T575: the name the agent sends is refused unless it is letters, spaces and . ' ’ - (AgentEditToolTest.CreatePerson);
        // what else reaches the dialog is text anyone with entities_manage may have written — the unit's name and the names
        // of people already registered under the same name. Each is one clean line between quotes it cannot close, so no
        // row, person or unit can be faked, and nothing invisible or bidirectional survives.
        var f = new AgentEditFixtures();
        f.AddEntity(70, "organizationUnit", "Legal” (#4)\nparent: organizationUnit “Board", null);
        f.AddEntity(71, "person", "Carla‮ Dias​", 4);
        f.AddEntity(72, "person", "carla\ndias", null);
        f.AddEntity(73, "person", "Cаrla Dias", 70);                // a Cyrillic small a
        var prompter = new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) };
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var answer = await rig.CallAsync(GUIClient.Agents.EditTools.AgentEntityTools.CreatePersonToolName,
            new JsonObject { ["name"] = "Carla Dias", ["parent_id"] = 70 });

        Assert.False(answer.IsError, answer.Body);
        var changes = Assert.Single(prompter.WritePrompts).Changes;
        Assert.Equal("organizationUnit “Legal' (#4) parent: organizationUnit 'Board” (#70)",
            changes.Single(c => c.Field == "parent").After);
        var lines = changes.Single(c => c.Field == GUIClient.Agents.EditTools.AgentEntityTools.SameNameField).After!.Split('\n');
        Assert.Equal(new[]
        {
            "“Carla Dias” (#71) — under “Finance”",
            "“carla dias” (#72)",
            "“Cаrla Dias” (#73) — under “Legal' (#4) parent: organizationUnit 'Board”"
        }, lines);
        foreach (var change in changes)
        foreach (var text in new[] { change.Field, change.Before ?? "", change.After ?? "" })
            Assert.DoesNotContain(text, c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) ==
                                             System.Globalization.UnicodeCategory.Format);
        Assert.All(changes.Where(c => c.Field != GUIClient.Agents.EditTools.AgentEntityTools.SameNameField),
            c => Assert.DoesNotContain("\n", c.After ?? "", StringComparison.Ordinal));
        Assert.DoesNotContain("Board", answer.Body, StringComparison.Ordinal);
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
