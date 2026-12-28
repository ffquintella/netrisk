using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using JetBrains.Annotations;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// T356, review M63 #7: no screen that saves a whole record can send a copy older than an agent's approved write. The
/// decision is <see cref="AgentSaveGuard"/>, tested here; that every such save path consults it before saving is checked
/// on the view-models' source, as this project does not load Avalonia (UI tests are on demand only, S54).
/// </summary>
[TestSubject(typeof(AgentSaveGuard))]
public class AgentScreenGuardTest
{
    // ---- the decision -----------------------------------------------------------------------------------------------

    [Fact]
    public void TestACopyReadBeforeAnAgentsWriteConflictsAndOneReadAfterDoesNot()
    {
        var presence = new AgentPresence();
        var item = new AgentItemRef(AgentItemKinds.Host, 3);
        var read = DateTimeOffset.UnixEpoch;
        var older = new AgentSaveGuard(presence, item, read);

        presence.RecordChange(item, "Claude", new[] { "comment" }, read.AddSeconds(5));
        var newer = new AgentSaveGuard(presence, item, read.AddSeconds(6));

        Assert.Equal(new[] { "comment" }, older.Conflict()!.Fields);
        Assert.Null(newer.Conflict());
        older.Reset(read.AddSeconds(7)); // the screen saved or reloaded: it holds the server's copy again
        Assert.Null(older.Conflict());
        Assert.Null(new AgentSaveGuard(null, item, read).Conflict()); // no agent runtime: nothing to guard against
    }

    [Fact]
    public void TestAnotherItemsChangeIsNoConflict()
    {
        var presence = new AgentPresence();
        var guard = new AgentSaveGuard(presence, new AgentItemRef(AgentItemKinds.Entity, 1), DateTimeOffset.UnixEpoch);

        presence.RecordChange(new AgentItemRef(AgentItemKinds.Entity, 2), "Claude", new[] { "name" }, DateTimeOffset.UnixEpoch.AddSeconds(1));
        presence.RecordChange(new AgentItemRef(AgentItemKinds.Host, 1), "Claude", new[] { "comment" }, DateTimeOffset.UnixEpoch.AddSeconds(1));

        Assert.Null(guard.Conflict());
    }

    // ---- every whole-record save path consults it before it saves ----------------------------------------------------

    /// <summary>(view-model file, item kind its guard is opened for, the save call the guard must precede).</summary>
    public static TheoryData<string, string, string> SavePaths() => new()
    {
        { "ViewModels/EditRiskViewModel.cs", "Risk", "_risksService.SaveRisk(Risk)" },
        { "ViewModels/EditIncidentViewModel.cs", "Incident", "IncidentsService.UpdateAsync(Incident)" },
        { "ViewModels/EditVulnerabilitiesDialogViewModel.cs", "Finding", "VulnerabilitiesService.UpdateAsync(Vulnerability)" },
        { "ViewModels/EditHostDialogViewModel.cs", "Host", "HostsService.UpdateHostAsync(Host)" },
        { "ViewModels/Entities/EntityFormViewModel.cs", "Entity", "_entitiesService.SaveEntityAsync(dto)" },
        { "ViewModels/EntitiesViewModel.cs", "Entity", "_entitiesService.SaveEntityAsync(updated)" },
        { "ViewModels/Assessments/AssessmentRunDialogViewModel.cs", "AssessmentRun", "AssessmentsService.UpdateAssessmentRun(assessRun)" }
    };

    [Theory]
    [MemberData(nameof(SavePaths))]
    public void TestTheSavePathRefusesACopyOlderThanAnAgentsWrite(string file, string kind, string save)
    {
        var source = Read(file);

        Assert.Matches(new Regex(@"AgentEditGuard\.For(Since)?\(GUIClient\.Agents\.AgentItemKinds\." + kind + @"\b"), source);
        var saves = Occurrences(source, save).ToList();
        Assert.NotEmpty(saves);
        foreach (var at in saves)
        {
            var body = source[MethodStart(source, at)..at];
            Assert.True(body.Contains("ConflictMessage()", StringComparison.Ordinal),
                $"{file}: '{save}' at {at} is not preceded by the agent guard in its method");
        }
    }

    /// <summary>The run viewer never edits the run's comments: it takes the agent's from the server before each save.</summary>
    [Fact]
    public void TestTheRunViewerMergesTheAgentsChangeBeforeEverySaveOfTheRun()
    {
        var source = Read("ViewModels/Assessments/AssessmentRunViewerViewModel.cs");

        Assert.Matches(new Regex(@"AgentEditGuard\.For\(GUIClient\.Agents\.AgentItemKinds\.AssessmentRun\b"), source);
        // One save, when the viewer closes: since T567 the submission is the server's and sends no copy of the run
        // (AssessmentRunViewerSubmitTest).
        var at = Assert.Single(Occurrences(source, "AssessmentsService.UpdateAssessmentRun(").ToList());
        Assert.Contains("await MergeAgentChangesAsync();", source[MethodStart(source, at)..at]);
        Assert.Contains("_run.Comments = fresh.Comments;", source);
    }

    /// <summary>The screens that list these items refresh the one an agent changed and show the presence notice.</summary>
    [Theory]
    [InlineData("ViewModels/RiskViewModel.cs", "Views/RiskView.axaml", "Risk")]
    [InlineData("ViewModels/IncidentsViewModel.cs", "Views/IncidentsView.axaml", "Incident")]
    [InlineData("ViewModels/VulnerabilitiesViewModel.cs", "Views/VulnerabilitiesView.axaml", "Finding")]
    [InlineData("ViewModels/HostsViewModel.cs", "Views/HostsView.axaml", "Host")]
    [InlineData("ViewModels/Entities/EntityFormViewModel.cs", "Views/EntityForm.axaml", "Entity")]
    [InlineData("ViewModels/Assessments/AssessmentBuilderViewModel.cs", "Views/Assessments/AssessmentBuilderView.axaml", "Assessment")]
    public void TestTheScreenWatchesAgentPresenceAndShowsTheNotice(string viewModel, string view, string kind)
    {
        Assert.Matches(new Regex(@"new GUIClient\.ViewModels\.Agents\.AgentItemWatcher\(GUIClient\.Agents\.AgentItemKinds\." + kind + @"\b"),
            Read(viewModel));
        var markup = Read(view);
        Assert.Contains("AgentWatch.HasNotice", markup);
        Assert.Contains("{Binding AgentWatch.Notice}", markup);
    }

    // ---- T356 remainder: each changed control is highlighted until the user marks it as seen or edits the item -------

    private static readonly AgentItemRef RiskOne = new(AgentItemKinds.Risk, 1);

    [Fact]
    public void TestAnAgentsChangesAccumulateAndStayUntilTheUserMarksThemAsSeen()
    {
        var presence = new AgentPresence();
        var t = DateTimeOffset.UnixEpoch;

        presence.RecordChange(RiskOne, "Claude", new[] { "notes" }, t);
        presence.RecordChange(RiskOne, "Claude", new[] { "subject", "notes" }, t.AddMinutes(30)); // long after the 2-min window

        Assert.Equal(new[] { "notes", "subject" }, presence.Unacknowledged(RiskOne)!.Fields);
        Assert.Null(presence.Unacknowledged(new AgentItemRef(AgentItemKinds.Risk, 2)));
        Assert.Null(presence.Unacknowledged(new AgentItemRef(AgentItemKinds.Incident, 1)));

        presence.Acknowledge(RiskOne);
        Assert.Null(presence.Unacknowledged(RiskOne));
        Assert.NotNull(presence.ChangedSince(RiskOne, t)); // the save guard is unaffected by acknowledging
    }

    [Fact]
    public void TestEditingAFieldEndsItsHighlightAndSavingTheItemEndsEveryOne()
    {
        var presence = new AgentPresence();
        var raised = 0;
        presence.RecordChange(RiskOne, "Claude", new[] { "notes", "subject" }, DateTimeOffset.UnixEpoch);
        presence.Changed += () => raised++;

        presence.UserEdited(RiskOne, new[] { "notes" });
        Assert.Equal(new[] { "subject" }, presence.Unacknowledged(RiskOne)!.Fields);
        presence.UserEdited(RiskOne, new[] { "status" }); // a field the agent did not change: nothing to end
        presence.UserEdited(RiskOne);                       // the user saved the whole item
        Assert.Null(presence.Unacknowledged(RiskOne));
        Assert.Equal(2, raised);

        presence.RecordChange(RiskOne, "Claude", new[] { "notes" }, DateTimeOffset.UnixEpoch);
        presence.Clear();                                   // sign-out, server stopped
        Assert.Null(presence.Unacknowledged(RiskOne));
    }

    [Fact]
    public void TestAScreenLightsTheControlsOfTheChangedFieldsAndNamesTheOthers()
    {
        var change = new AgentItemChange(new AgentItemRef(AgentItemKinds.Incident, 4), "Claude", DateTimeOffset.UnixEpoch,
            new[] { "description", "timeline_entry", "mystery_field" });

        var lit = AgentHighlightScreens.Incidents.StateFor(change, "Changed by Claude");

        Assert.Equal(new[] { "Description" }, lit.Controls);
        Assert.True(lit.IsLit("Description"));
        Assert.False(lit.IsLit("Notes"));
        Assert.Equal("Changed by Claude", lit.TipFor("Description"));
        Assert.Null(lit.TipFor("Notes"));                       // no tooltip on a control that is not highlighted
        // A field the screen has no control for is named, never dropped — an unknown one included (fail visible).
        Assert.Equal(new[] { "timeline_entry", "mystery_field" }, lit.NotShown);
        Assert.Equal(new[] { "description", "timeline_entry", "mystery_field" }, lit.Fields);
        Assert.Same(AgentFieldHighlights.None, AgentHighlightScreens.Risks.StateFor(change, "x")); // another kind
        Assert.Same(AgentFieldHighlights.None, AgentHighlightScreens.Incidents.StateFor(null, null));
    }

    /// <summary>Every argument each edit tool can take, so its plan names every field it can write.</summary>
    private static JsonObject Everything(string tool, AgentEditFixtures f)
    {
        var arguments = f.ArgumentsFor(tool);
        string[] texts = tool switch
        {
            "update_risk" => new[] { "subject", "notes", "scenario_cause", "scenario_vulnerability", "scenario_central_event", "scenario_consequences" },
            "create_risk" => new[] { "notes", "scenario_cause", "scenario_vulnerability", "scenario_central_event", "scenario_consequences" },
            "update_incident" or "create_incident" => new[] { "description", "report", "impact", "cause", "solution", "recommendations", "notes" },
            "update_entity_fields" => new[] { "name", "description", "objective", "technology" },
            "create_entity" => new[] { "description", "objective" },
            "update_host_fields" => new[] { "comment", "os" },
            // M91 (T597): the free texts a new host may carry; its name, addresses, status, team and entity are set already.
            "create_host" => new[] { "comment", "os" },
            _ => Array.Empty<string>()
        };
        foreach (var name in texts) arguments[name] = "Agent text for " + name;
        if (tool == "update_host")
        {
            // M91 (T598): every field update_host can write — a name, an FQDN, a team and an entity beyond the fixture's.
            arguments["host_name"] = "app-01-renamed";
            arguments["fqdn"] = "app-01.example.org";
            arguments["team_id"] = 3;
            arguments["entity_id"] = 2;
        }
        if (tool is "create_finding" or "update_finding_fields")
        {
            // M99 (T636): every field a finding tool can write.
            (arguments["title"], arguments["description"], arguments["solution"]) = ("Agent title", "Agent description", "Agent solution");
            (arguments["comments"], arguments["severity"], arguments["score"]) = ("Agent comments", "critical", 9.5);
            (arguments["technology"], arguments["source_type"]) = ("Web", "server");
            (arguments["host_id"], arguments["entity_id"]) = (2, 1);
        }
        if (tool == "update_person")
        {
            // M99 (T633): every field update_person can write — the contact fields beside the fixture's new name.
            arguments["email"] = "ana.ribeiro@example.org";
            arguments["phone_number"] = "+1 555 0100";
        }
        if (tool is "create_kri" or "update_kri")
        {
            // M102 (T643): the whole of an indicator's definition, the parts the fixtures leave out included.
            foreach (var (name, value) in new (string, JsonNode)[]
                     {
                         ("name", "Phishing clicks, monthly"), ("description", "Agent text for description"), ("category", "data_loss"),
                         ("source", "Awareness platform, new report"), ("unit", "clicks"), ("direction", "higher_is_worse"),
                         ("tolerance_threshold", 9), ("warning_threshold", 6), ("tolerance_rationale", "Reviewed this quarter"),
                         ("max_reading_age_days", 45), ("owner_id", 5), ("entity_id", 1)
                     })
                arguments[name] = value;
            f.Risk.EntityId = 1; // an indicator of an entity governs only that entity's risks
        }
        if (tool is "create_committee" or "update_committee")
        {
            // M103 (T647): the whole of a committee's definition.
            (arguments["name"], arguments["mandate"]) = ("Payroll and suppliers committee", "Agent text for mandate");
            (arguments["required_approvals"], arguments["entity_id"]) = (4, 1);
        }
        if (tool is "create_third_party" or "update_third_party")
        {
            // M104 (T649): the whole of a third party's record; update_third_party resumes a terminated one, whose date goes.
            foreach (var (name, value) in new (string, JsonNode)[]
                     {
                         ("name", "Supplier E"), ("legal_name", "Supplier E Ltd"), ("country", "ES"), ("description", "Agent text for description"),
                         ("website", "https://supplier-e.example.com"), ("status", "exiting"), ("entity_id", 2), ("owner_id", 5),
                         ("is_cloud_provider", tool == "create_third_party"), ("is_identity_provider", true), ("processes_personal_data", false),
                         ("contract_reference", "Contract E"), ("contract_start", "2026-01-10"), ("contract_end", "2027-01-10"),
                         ("sla_availability_percent", 99.5), ("contracted_rto_minutes", 30), ("contracted_rpo_minutes", 15),
                         ("vulnerability_fix_days", 20), ("right_to_audit", false), ("audit_clause_reference", "Clause 8"),
                         ("exit_plan", "Agent text for exit_plan"), ("exit_plan_reviewed_at", "2026-01-11"),
                         ("exit_plan_tested_at", "2026-01-12"), ("data_portability", "Agent text for data_portability")
                     })
                arguments[name] = value;
            if (tool == "update_third_party")
            {
                var party = f.Register.PartyOf(1);
                (party.Status, party.TerminatedAt) = (DAL.Enums.ThirdPartyStatus.Terminated, AgentRegisterFake.Day(20));
                arguments["version"] = f.Register.ThirdPartyVersion();
            }
        }
        if (tool == "link_third_party") arguments["description"] = "Agent text for description";
        if (tool == "save_data_catalogue_record")
        {
            // M105 (T652): the whole of a record, one purpose and one place kept, one of each new, the second purpose removed.
            foreach (var (name, value) in new (string, JsonNode)[]
                     {
                         ("personal_data", "sensitive_personal"), ("involves_minors", true), ("large_volume", true), ("strategic_research", true),
                         ("data_subjects", "Employees and their children"), ("data_categories", "Name, salary and health"),
                         ("retention_period_months", 72), ("retention_trigger", "Agent text for retention_trigger"),
                         ("retention_basis", "Agent text for retention_basis"), ("retention_requirement_id", 2),
                         ("retention_review_due_at", "2027-01-10"), ("retention_reviewed_at", "2026-01-10"), ("international_transfer", true),
                         ("transfer_mechanism", "standard_contractual_clauses"), ("notes", "Agent text for notes"),
                         ("purposes", new JsonArray(new JsonObject { ["purpose"] = "Pay salaries", ["basis_reference"] = "Clause 5" },
                             new JsonObject { ["purpose"] = "Report to the authority", ["legal_basis"] = "art7_legal_obligation" })),
                         ("locations", new JsonArray(new JsonObject { ["country"] = "BR", ["purpose"] = "storage", ["region"] = "Data centre 2" },
                             new JsonObject { ["country"] = "PT", ["purpose"] = "backup" }))
                     })
                arguments[name] = value;
        }
        if (tool is "create_legal_requirement" or "update_legal_requirement")
        {
            // M105 (T653): the whole of a requirement, here a contract with its counterparty.
            foreach (var (name, value) in new (string, JsonNode)[]
                     {
                         ("code", "CON-9"), ("title", "Mail hosting contract"), ("kind", "contract"), ("description", "Agent text for description"),
                         ("reference", "Clause 11"), ("third_party_id", 2)
                     })
                arguments[name] = value;
        }
        if (tool is "create_dpia" or "update_dpia")
        {
            // M105 (T654): the whole of a draft.
            foreach (var (name, value) in new (string, JsonNode)[]
                     {
                         ("title", "Mail and calendar impact report"), ("summary", "Agent text for summary"), ("document_reference", "Document 14"),
                         ("residual_risk", "high"), ("performed_at", "2026-01-12"), ("next_review_due_at", "2027-01-12")
                     })
                arguments[name] = value;
        }
        if (tool is "create_ai_model" or "update_ai_model")
        {
            // M106 (T655): the whole of a model's record, its vendor, its owner and its entity included.
            foreach (var (name, value) in new (string, JsonNode)[]
                     {
                         ("name", "Payment screening, next"), ("purpose", "Agent text for purpose"), ("kind", "anomaly_detection"),
                         ("source", "vendor"), ("third_party_id", 2), ("model_version", "3.0"), ("model_version_since", "2026-01-20"),
                         ("status", "pilot"), ("risk_tier", "limited"), ("human_oversight", "every_output"), ("owner_id", 5), ("entity_id", 2),
                         ("max_evaluation_age_days", 120), ("notes", "Agent text for notes")
                     })
                arguments[name] = value;
        }
        if (tool == "set_ai_model_data")
        {
            // M106 (T655): the first declaration, which has a row of its own.
            f.Register.ModelOf(1).DataDeclaredAt = null;
            arguments["version"] = f.Register.AiModelVersion();
        }
        if (tool == "record_ai_model_reading") (arguments["period_start"], arguments["period_end"]) = ("2026-01-10", "2026-01-24");
        // M103 (T648): a member change while a decision is open names the decision too.
        if (tool is "add_committee_member" or "remove_committee_member") f.Register.OpenDecision(94, 1);
        return arguments;
    }

    [Theory]
    [MemberData(nameof(EditTools))]
    public async Task TestEveryFieldAnEditToolWritesIsShownOrNamedOnTheScreenOfItsKind(string tool)
    {
        var f = new AgentEditFixtures();
        f.Run.AnalystId = 5; // so comment_assessment_run also names the analyst line the server writes
        var prompter = new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) };
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var answer = await rig.CallAsync(tool, Everything(tool, f));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        var screen = AgentHighlightScreens.ForKind(prompt.Item.Kind);
        Assert.NotNull(screen);
        var uncovered = prompt.Changes.Select(c => c.Field).Where(field => !screen!.Covers(field)).ToList();
        Assert.True(uncovered.Count == 0, $"{tool} writes {string.Join(", ", uncovered)}, which screen '{screen!.Name}' neither shows nor names");
        // And what landed is what the screen will highlight (T356 reads presence).
        if (prompt.Item.Kind == AgentItemKinds.Assessment)
        {
            // M87: every structure write — a batch included — lands on the assessment itself, each row it wrote named there;
            // M100 (T637): a new assessment lands on the id the server gave it.
            var assessment = prompt.Item.Id == 0 ? prompt.Item with { Id = (int)answer.Data!["item_id"]! } : prompt.Item;
            Assert.Equal(prompt.Changes.Select(c => c.Field), rig.Rig.Presence.Unacknowledged(assessment)!.Fields);
            return;
        }
        if (tool == "answer_assessment_questions")
        {
            // M88 (T564): a batch of answers lands on the run; presence names the rows of every item written.
            Assert.Equal(prompt.Changes.Select(c => c.Field).Where(c => c.StartsWith(AgentAssessmentRunTools.ItemFieldPrefix, StringComparison.Ordinal)),
                rig.Rig.Presence.Unacknowledged(prompt.Item)!.Fields);
            return;
        }
        if (tool == AgentAssessmentRunTools.SubmitToolName)
        {
            // M88 (T568): the run's status and analyst are written; the other rows show the run and what follows.
            Assert.Equal(new[] { AgentAssessmentRunTools.StatusField, AgentAssessmentRunTools.AnalystField },
                rig.Rig.Presence.Unacknowledged(prompt.Item)!.Fields);
            return;
        }
        if (tool is AgentEntityResponsibleTools.AssignToolName or AgentEntityResponsibleTools.UnassignToolName)
        {
            // T573: the first row only shows who is responsible before the change; presence names the rows written.
            Assert.Equal(AgentEntityResponsibleTools.CurrentField, prompt.Changes[0].Field);
            Assert.Equal(prompt.Changes.Skip(1).Select(c => c.Field), rig.Rig.Presence.Unacknowledged(prompt.Item)!.Fields);
            return;
        }
        if (tool == AgentReassessmentTools.DeclareToolName)
        {
            // M102 (T645): the event's own rows land on the event; each risk it asks to be reassessed is named on that risk.
            var declared = rig.Rig.Presence.Unacknowledged(new AgentItemRef(AgentItemKinds.ReassessmentEvent, (int)answer.Data!["event_id"]!));
            Assert.Equal(prompt.Changes.Select(c => c.Field).Where(AgentReassessmentTools.Fields.Contains), declared!.Fields);
            foreach (var riskId in new[] { 1, 2 })
            {
                var fields = rig.Rig.Presence.Unacknowledged(new AgentItemRef(AgentItemKinds.Risk, riskId))!.Fields;
                Assert.NotEmpty(fields);
                Assert.All(fields, field => Assert.True(AgentHighlightScreens.ForKind(AgentItemKinds.Risk)!.Covers(field), field));
            }
            return;
        }
        if (tool == AgentRiskArchiveTools.ArchiveToolName)
        {
            // M102 (T659): the last rows only say what the archive keeps; presence names the rows written.
            var written = prompt.Changes.Select(c => c.Field).Where(c => !c.StartsWith("archive keeps ", StringComparison.Ordinal)).ToList();
            Assert.NotEqual(prompt.Changes.Count, written.Count);
            Assert.Equal(written, rig.Rig.Presence.Unacknowledged(prompt.Item)!.Fields);
            return;
        }
        if (tool is AgentCommitteeTools.AddMemberToolName or AgentCommitteeTools.RemoveMemberToolName)
        {
            // M103 (T648): the last row only names the decision open now, which the change does not touch; presence names the
            // member and the committee's count.
            Assert.Equal("open decision #94", prompt.Changes[^1].Field);
            Assert.Equal(prompt.Changes.SkipLast(1).Select(c => c.Field), rig.Rig.Presence.Unacknowledged(prompt.Item)!.Fields);
            return;
        }
        if (tool is AgentThirdPartyTools.LinkToolName or AgentThirdPartyTools.UnlinkToolName)
        {
            // M104 (T650): the kind and the description describe the link; presence names the link itself.
            Assert.Equal(new[] { prompt.Changes[0].Field }, rig.Rig.Presence.Unacknowledged(prompt.Item)!.Fields);
            Assert.Equal(3, prompt.Changes.Count);
            return;
        }
        if (tool is AgentDpiaTools.LinkToolName or AgentDpiaTools.UnlinkToolName)
        {
            // M105 (T654): the kind describes the link; presence names the link itself.
            Assert.Equal(new[] { prompt.Changes[0].Field }, rig.Rig.Presence.Unacknowledged(prompt.Item)!.Fields);
            Assert.Equal(2, prompt.Changes.Count);
            return;
        }
        if (tool is AgentAiModelTools.LinkToolName or AgentAiModelTools.UnlinkToolName)
        {
            // M106 (T656): the note describes the link; presence names the link itself.
            Assert.Equal(new[] { prompt.Changes[0].Field }, rig.Rig.Presence.Unacknowledged(prompt.Item)!.Fields);
            Assert.Equal(AgentAiModelTools.LinkNoteField, Assert.Single(prompt.Changes.Skip(1)).Field);
            return;
        }
        if (AgentFindingBatchTools.ToolNames.Contains(tool) || AgentRiskLinkTools.BatchToolNames.Contains(tool))
        {
            // T667, T668: a finding batch lands on each finding it wrote, under that finding's own field names — never the
            // dialog's item_n rows — and the findings screen shows or names every one of them.
            var written = answer.Data!["items"]!.AsArray().Where(i => (string?)i!["status"] is "updated" or "created" or "linked" or "unlinked")
                .GroupBy(i => (int)i!["finding_id"]!).ToList();
            Assert.Equal(2, written.Count);
            foreach (var finding in written)
            {
                var fields = rig.Rig.Presence.Unacknowledged(new AgentItemRef(AgentItemKinds.Finding, finding.Key))!.Fields;
                Assert.NotEmpty(fields);
                Assert.All(fields, field => Assert.True(screen!.Covers(field), field));
                Assert.DoesNotContain(fields, field => field.StartsWith(AgentFindingBatchTools.ItemFieldPrefix, StringComparison.Ordinal));
            }
            return;
        }
        if (answer.Data!["items"] is System.Text.Json.Nodes.JsonArray batch)
        {
            // M79 (T506): a batch has no single item; each entity it created is named as created on its own form.
            var createdIds = batch.Where(i => (string?)i!["status"] == "created").Select(i => (int)i!["entity_id"]!).ToList();
            Assert.NotEmpty(createdIds);
            foreach (var id in createdIds)
                Assert.Equal(new[] { McpDispatcher.BatchCreatedField },
                    rig.Rig.Presence.Unacknowledged(new AgentItemRef(prompt.Item.Kind, id))!.Fields);
            Assert.True(screen!.Covers(McpDispatcher.BatchCreatedField));
            return;
        }
        var item = prompt.Item.Id == 0 ? prompt.Item with { Id = (int)answer.Data!["item_id"]! } : prompt.Item;
        Assert.Equal(prompt.Changes.Select(c => c.Field), rig.Rig.Presence.Unacknowledged(item)!.Fields);
    }

    public static TheoryData<string> EditTools() => AgentEditFixtures.AllTools();

    /// <summary>(screen, view) for the list screens whose detail panel binds the watcher's highlights by control id.</summary>
    public static TheoryData<string, string> HighlightedViews() => new()
    {
        { "risks", "Views/RiskView.axaml" },
        { "incidents", "Views/IncidentsView.axaml" },
        { "findings", "Views/VulnerabilitiesView.axaml" },
        { "hosts", "Views/HostsView.axaml" }
    };

    [Theory]
    [MemberData(nameof(HighlightedViews))]
    public void TestEveryMappedControlIsHighlightedWithATooltipAndTheNoticeOffersMarkAsSeen(string screenName, string view)
    {
        var screen = AgentHighlightScreens.All.Single(x => x.Name == screenName);
        var markup = Read(view);

        foreach (var control in screen.Controls.Values.Distinct())
        {
            Assert.Matches(new Regex(@"Classes\.agentChanged=""\{Binding AgentWatch\.Highlights, Converter=\{x:Static \w+:AgentHighlightConverter\.IsLit\}, ConverterParameter=" + control + @","), markup);
            Assert.Matches(new Regex(@"ToolTip\.Tip=""\{Binding AgentWatch\.Highlights, Converter=\{x:Static \w+:AgentHighlightConverter\.Tip\}, ConverterParameter=" + control + @"\}"), markup);
        }
        Assert.Contains("{Binding AgentWatch.BtAcknowledgeClicked}", markup);
        Assert.Contains("{Binding AgentWatch.HasHighlights, FallbackValue=False}", markup);
        Assert.Contains("{Binding AgentWatch.StrAcknowledge}", markup);
    }

    [Fact]
    public void TestTheEntityFormAndTheRunDialogHighlightTheirFieldsAndEndItWhenTheUserEdits()
    {
        // The entity form lights a field by its property key — the map is the identity.
        Assert.All(AgentHighlightScreens.EntityForm.Controls, p => Assert.Equal(p.Key, p.Value));
        Assert.Contains(@"Classes.agentChanged=""{Binding IsAgentChanged}"" ToolTip.Tip=""{Binding AgentChangedTip}""", Read("Views/EntityForm.axaml"));
        var form = Read("ViewModels/Entities/EntityFormViewModel.cs");
        Assert.Contains("field.IsAgentChanged = highlights.IsLit(field.PropertyKey);", form);
        Assert.Contains("AgentWatch?.UserEdited(edited.PropertyKey);", form);
        Assert.Contains("if (edited) UserEdited?.Invoke(this);", Read("ViewModels/Entities/EntityFieldViewModel.cs"));

        var dialog = Read("ViewModels/Assessments/AssessmentRunDialogViewModel.cs");
        Assert.Contains("AgentHighlightScreens.AssessmentRunDialog.StateFor(", dialog);
        Assert.Contains(@"CommentsAgentChanged = highlights.IsLit(""Comments"");", dialog);
        Assert.Contains(@"_agentGuard?.UserEdited(""comments"");", dialog);
        Assert.Contains(@"Classes.agentChanged=""{Binding CommentsAgentChanged}""", Read("Views/Assessments/AssessmentRunDialog.axaml"));
        Assert.Equal("Comments", AgentHighlightScreens.AssessmentRunDialog.Controls["comments"]);
    }

    // ---- M87 (T554): the assessment builder ----------------------------------------------------------------------

    /// <summary>The builder's calls that write the structure; each may run only behind the agent guard.</summary>
    private static readonly string[] BuilderWrites =
    {
        "AssessmentsService.CreateQuestion(", "AssessmentsService.UpdateQuestion(", "AssessmentsService.DeleteQuestion(",
        "AssessmentsService.CreateAnswers(", "AssessmentsService.UpdateAnswers(", "AssessmentsService.DeleteAnswers("
    };

    /// <summary>The builder's own write methods: entered only from inside <c>_cowork.SaveAsync(</c>, or from each other.</summary>
    private static readonly string[] BuilderPersistMethods = { "PersistCard", "PersistOptions", "PersistPositions" };

    [Fact]
    public void TestTheBuilderSendsACardAReorderOrADeletionOnlyBehindTheAgentGuard()
    {
        var source = Read("ViewModels/Assessments/AssessmentBuilderViewModel.cs");
        var lines = source.Split('\n');

        // Every structure write is inside one of the builder's write methods, or on the guard's own line.
        foreach (var write in BuilderWrites)
            foreach (var at in Occurrences(source, write))
            {
                var method = MethodName(source, at);
                var line = LineAt(source, at);
                Assert.True(BuilderPersistMethods.Contains(method) || line.Contains("_cowork.SaveAsync(", StringComparison.Ordinal),
                    $"'{write}' in {method} runs outside the agent guard: {line.Trim()}");
            }

        // Each write method is entered only from the guard's save, or from another write method (the card's options).
        foreach (var persist in BuilderPersistMethods)
        {
            var calls = Occurrences(source, persist + "(").Where(at => !IsDeclaration(source, at)).ToList();
            Assert.NotEmpty(calls);
            foreach (var at in calls)
            {
                var line = LineAt(source, at);
                Assert.True(line.Contains("_cowork.SaveAsync(", StringComparison.Ordinal) ||
                            BuilderPersistMethods.Contains(MethodName(source, at)),
                    $"{persist} is entered outside the agent guard: {line.Trim()}");
            }
        }

        // The card's save, the reorder and the deletion each go through it, with the cards' copies — their load time and,
        // review #1, the change that made a card stale, which still refuses after presence is cleared.
        var guarded = Occurrences(source, "await _cowork.SaveAsync(").Select(at => LineAt(source, at)).ToList();
        Assert.Equal(3, guarded.Count);
        Assert.All(guarded, line => Assert.True(line.Contains("CopiesOf(card)", StringComparison.Ordinal) ||
                                                line.Contains("moved.Select(c => c.Copy)", StringComparison.Ordinal), line.Trim()));
        Assert.Contains("card.Id > 0 ? new[] { card.Copy }", source);
        Assert.Contains("public AssessmentBuilderCopy Copy => new(CopyLoadedAt, AgentStaleBy);",
            Read("ViewModels/Assessments/AssessmentQuestionCardViewModel.cs"));
        // Review #2: a reorder the server took is no longer an unsaved edit of the moved cards.
        var move = source[source.IndexOf("private async Task MoveAsync(", StringComparison.Ordinal)..];
        move = move[..move.IndexOf("\n    }\n", StringComparison.Ordinal)];
        Assert.Contains("foreach (var c in moved) c.AcceptRowAsSaved();", move);
        // Review #4: the load and the refresh each drop a result a newer one superseded, before touching the cards.
        Assert.Equal(2, Occurrences(source, "var generation = _loads.Begin();").Count());
        Assert.Equal(2, Occurrences(source, "if (!_loads.IsCurrent(generation)) return;").Count());
        Assert.Contains("CopyLoadedAt", source);
        Assert.Contains("new AssessmentBuilderCowork(", source);
        Assert.DoesNotContain(lines, l => l.Contains("Task.Run(() => PersistCard(card))", StringComparison.Ordinal) &&
                                         !l.Contains("_cowork.SaveAsync(", StringComparison.Ordinal));
    }

    /// <summary>
    /// Review #3: the assessment's rename bar writes <c>assessments.name</c>, which <c>update_assessment</c> writes too. It
    /// reads the name when it opens and records that moment; its save runs only behind the agent guard.
    /// </summary>
    [Fact]
    public void TestTheRenameBarSendsTheNameOnlyBehindTheAgentGuard()
    {
        var source = Read("ViewModels/AssessmentViewModel.cs");

        var updates = Occurrences(source, "_assessmentsService.UpdateAsync(").ToList();
        var update = Assert.Single(updates);
        var line = LineAt(source, update);
        Assert.Contains("await cowork.SaveAsync(new[] { _renameCopy }", line);
        Assert.Contains("new AssessmentBuilderCowork(", source[MethodStart(source, update)..update]);

        var open = source[source.IndexOf("private async Task ExecuteEditAssessmentAsync(", StringComparison.Ordinal)..];
        open = open[..open.IndexOf("\n    }\n", StringComparison.Ordinal)];
        var openedAt = open.IndexOf("var openedAt = DateTimeOffset.UtcNow;", StringComparison.Ordinal);
        var read = open.IndexOf("await _assessmentsService.GetAssessmentsAsync()", StringComparison.Ordinal);
        Assert.True(openedAt >= 0 && read > openedAt, "the bar's moment must be taken before it reads the current name");
        Assert.Contains("_renameCopy = new AssessmentBuilderCopy(openedAt);", open);
        Assert.Contains("openedAt = _listLoadedAt;", open); // a name it could not re-read counts from the list's load
        Assert.Contains(@"""AssessmentRenameAgentConflictMSG""", source);
    }

    [Fact]
    public void TestTheBuilderLightsTheCardsAnAgentChangedAndOffersToReloadAStaleOne()
    {
        var view = Read("Views/Assessments/AssessmentBuilderView.axaml");
        // The summary and the editor of a card both carry the highlight, with the tooltip naming the agent.
        Assert.Equal(2, Occurrences(view, @"Classes.agentChanged=""{Binding IsAgentChanged}"" ToolTip.Tip=""{Binding AgentChangedTip}""").Count());
        Assert.Contains("IsVisible=\"{Binding IsAgentChanged}\"", view); // an icon too: colour is never the only signal
        Assert.Contains("IsVisible=\"{Binding IsAgentStale}\"", view);
        Assert.Contains("{Binding AgentStaleNotice}", view);
        Assert.Contains("Command=\"{Binding ReloadCommand}\"", view);
        Assert.Contains("{Binding AgentWatch.BtAcknowledgeClicked}", view);
        Assert.Contains("{Binding AgentWatch.HasHighlights, FallbackValue=False}", view);

        var builder = Read("ViewModels/Assessments/AssessmentBuilderViewModel.cs");
        Assert.Contains("AssessmentBuilderCowork.ChangedQuestions(", builder);
        Assert.Contains("AssessmentBuilderCowork.PlanRefresh(", builder);
        Assert.Contains("AgentWatch?.UserEdited(", builder); // a saved card ends its own highlight
        Assert.Contains(@"Localizer[""AgentChangedFieldTip""]", Read("ViewModels/Agents/AgentItemWatcher.cs"));
        // The screen that replaces the builder disposes the old one, so it stops reloading on agent changes.
        Assert.Contains("old.Dispose();", Read("ViewModels/AssessmentViewModel.cs"));
    }

    [Fact]
    public void TestTheHighlightIsAStyleClassOfThemeTokensAndNeverColourAlone()
    {
        var styles = Read("Styles/WindowStyles.axaml");
        foreach (var selector in new[] { "TextBlock.agentChanged", "TextBox.agentChanged" })
        {
            var at = styles.IndexOf($@"<Style Selector=""{selector}"">", StringComparison.Ordinal);
            Assert.True(at >= 0, selector + " is not defined in WindowStyles.axaml");
            var body = styles[at..styles.IndexOf("</Style>", at, StringComparison.Ordinal)];
            Assert.DoesNotMatch(new Regex("#[0-9A-Fa-f]{3,8}"), body);
            Assert.Contains("DynamicResource", body);
        }
        // Beyond the colour: an underline on a value, and the tooltip text the watcher builds from a localized string.
        Assert.Contains(@"<Setter Property=""TextDecorations"" Value=""Underline""/>", styles);
        var watcher = Read("ViewModels/Agents/AgentItemWatcher.cs");
        Assert.Contains(@"Localizer[""AgentChangedFieldTip""]", watcher);
        Assert.Contains(@"Localizer[""AgentHighlightedItemMSG""]", watcher);
        Assert.Contains(@"Localizer[""AgentAcknowledgeChanges""]", watcher);
    }

    /// <summary>(view-model file, the save call after which the user's save ends the agent highlights of the item).</summary>
    public static TheoryData<string, string> SavedPaths() => new()
    {
        { "ViewModels/EditRiskViewModel.cs", "_risksService.SaveRisk(Risk);" },
        { "ViewModels/EditIncidentViewModel.cs", "await IncidentsService.UpdateAsync(Incident);" },
        { "ViewModels/EditVulnerabilitiesDialogViewModel.cs", "await VulnerabilitiesService.UpdateAsync(Vulnerability);" },
        { "ViewModels/Entities/EntityFormViewModel.cs", "_entity = result;" }
    };

    [Theory]
    [MemberData(nameof(SavedPaths))]
    public void TestAUsersSaveOfTheItemEndsItsHighlights(string file, string save)
    {
        var source = Read(file);
        var at = source.IndexOf(save, StringComparison.Ordinal);
        Assert.True(at >= 0, $"{file}: '{save}' not found");
        Assert.Equal(at, source.LastIndexOf(save, StringComparison.Ordinal)); // the one save path of the item
        var following = source[(at + save.Length)..Math.Min(source.Length, at + save.Length + 160)];
        Assert.Contains("_agentGuard?.Saved();", following);
    }

    // ---- T356 review: appends never make a form's copy stale; a failed save never ends a highlight -----------------

    [Theory]
    [InlineData("add_incident_timeline_entry", AgentItemKinds.Incident)]
    [InlineData("update_incident_timeline_entry", AgentItemKinds.Incident)] // M108 (T662): nor does an entry of its own
    [InlineData("delete_incident_timeline_entry", AgentItemKinds.Incident)]
    [InlineData("add_finding_note", AgentItemKinds.Finding)]
    public async Task TestAnAppendIsShownButNeverMakesAnOpenFormsCopyStale(string tool, string kind)
    {
        // The form read its copy before the agent's append; the append leaves the record and its version untouched. The user
        // approves what asks: a change of an entry always does (M108).
        var rig = AgentReadRig.OverAllFixtures(edits: new AgentEditFixtures(),
            prompter: new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) });
        var item = new AgentItemRef(kind, 1);
        var guard = new AgentSaveGuard(rig.Rig.Presence, item, rig.Rig.Time.GetUtcNow().AddSeconds(-1));

        var answer = await rig.CallAsync(tool);

        Assert.False(answer.IsError, answer.Body);
        Assert.Null(guard.Conflict());                                       // the user's save goes through
        Assert.NotNull(rig.Rig.Presence.Unacknowledged(item));               // still named and highlighted
        Assert.True(rig.Rig.Presence.PresenceOf(item, rig.Rig.Time.GetUtcNow())!.Editing);
    }

    [Theory]
    [InlineData("update_incident", AgentItemKinds.Incident)]
    [InlineData("update_finding_assignment", AgentItemKinds.Finding)]
    public async Task TestAnEditOfTheRecordItselfStillMakesAnOpenFormsCopyStale(string tool, string kind)
    {
        var rig = AgentReadRig.OverAllFixtures(edits: new AgentEditFixtures());
        var item = new AgentItemRef(kind, 1);
        var guard = new AgentSaveGuard(rig.Rig.Presence, item, rig.Rig.Time.GetUtcNow().AddSeconds(-1));

        Assert.False((await rig.CallAsync(tool)).IsError);

        Assert.NotNull(guard.Conflict());
    }

    [Fact]
    public async Task TestAFailedSaveKeepsTheAgentsHighlightAndTheGuard()
    {
        var presence = new AgentPresence();
        var t = DateTimeOffset.UnixEpoch;
        presence.RecordChange(RiskOne, "Claude", new[] { "notes" }, t);
        var guard = new AgentSaveGuard(presence, RiskOne, t.AddSeconds(-1));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            guard.SaveAsync(() => throw new InvalidOperationException("refused by the server"), () => t.AddSeconds(5)));
        Assert.False(await guard.SaveAsync(() => Task.FromResult(false), () => t.AddSeconds(5)));
        Assert.False(guard.Save(() => false, () => t.AddSeconds(5)));
        Assert.Equal(new[] { "notes" }, presence.Unacknowledged(RiskOne)!.Fields);
        Assert.NotNull(guard.Conflict());

        Assert.True(guard.Save(() => true, () => t.AddSeconds(5)));
        Assert.Null(presence.Unacknowledged(RiskOne));
        Assert.Null(guard.Conflict());
    }

    [Fact]
    public void TestTheHostAndRunDialogsEndTheHighlightOnlyAfterAConfirmedSave()
    {
        // The host PUT is the awaited one (UpdateAsync is async void: its failure was never seen), inside the guard's save.
        var host = Read("ViewModels/EditHostDialogViewModel.cs");
        Assert.DoesNotContain("HostsService.UpdateAsync(Host)", host);
        Assert.Contains("await GUIClient.ViewModels.Agents.AgentEditGuard.SaveAsync(_agentGuard, async () =>", host);
        Assert.Contains("await HostsService.UpdateHostAsync(Host);", host);
        Assert.DoesNotContain("_agentGuard?.Saved()", host);

        // The run update now reports whether the server took it; the dialog stays open and says so when it did not.
        var run = Read("ViewModels/Assessments/AssessmentRunDialogViewModel.cs");
        Assert.Contains("if (!GUIClient.ViewModels.Agents.AgentEditGuard.Save(_agentGuard,", run);
        Assert.Contains("() => AssessmentsService.UpdateAssessmentRun(assessRun)))", run);
        Assert.Contains(@"Toasts.Error(Localizer[""ErrorSavingAssessmentRunMSG""]);", run);
        Assert.DoesNotContain("_agentGuard?.Saved()", run);
    }

    private static System.Collections.Generic.IEnumerable<int> Occurrences(string text, string value)
    {
        for (var at = text.IndexOf(value, StringComparison.Ordinal); at >= 0; at = text.IndexOf(value, at + 1, StringComparison.Ordinal))
            yield return at;
    }

    /// <summary>The name of the member declared at class-level indentation that encloses <paramref name="at"/>.</summary>
    private static string MethodName(string source, int at)
    {
        var start = MethodStart(source, at);
        var header = source[start..source.IndexOf('(', start)];
        return header[(header.LastIndexOf(' ') + 1)..];
    }

    /// <summary>Whether <paramref name="at"/> is the method's own declaration (a class-level member header).</summary>
    private static bool IsDeclaration(string source, int at) =>
        Regex.IsMatch(LineAt(source, at), @"^    (private|public|protected|internal)\b");

    private static string LineAt(string source, int at)
    {
        var start = source.LastIndexOf('\n', at) + 1;
        var end = source.IndexOf('\n', at);
        return source[start..(end < 0 ? source.Length : end)];
    }

    /// <summary>The start of the member declaration enclosing <paramref name="at"/> (class-level indentation).</summary>
    private static int MethodStart(string source, int at)
    {
        var declaration = new Regex(@"\n    (private|public|protected|internal)[^\n;=]*\(", RegexOptions.Compiled);
        var start = 0;
        foreach (Match m in declaration.Matches(source[..at])) start = m.Index;
        return start;
    }

    private static string Read(string relative)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var project = Path.Combine(directory.FullName, "GUIClient", "GUIClient.csproj");
            if (File.Exists(project))
                return File.ReadAllText(Path.Combine(Path.GetDirectoryName(project)!, relative));
        }
        throw new InvalidOperationException("Could not find GUIClient/GUIClient.csproj from " + AppContext.BaseDirectory);
    }
}
