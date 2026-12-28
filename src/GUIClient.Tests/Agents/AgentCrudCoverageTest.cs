using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using GUIClient.Agents;
using JetBrains.Annotations;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// T626 (S80 D6): "full CRUD on every item" is a test, not a table in a document. Every item kind is checked against
/// create, read, update and delete in the tool catalogue; a cell with no tool fails unless it is on <see cref="Exclusions"/>
/// with a reason, and an exclusion whose cell a tool now fills fails too, so each milestone removes its own cells. Every
/// catalogue tool is placed — in a cell or outside the matrix with a reason — so a new tool cannot dodge its cell.
/// </summary>
[TestSubject(typeof(AgentToolInventory))]
public class AgentCrudCoverageTest
{
    public enum Crud { Create, Read, Update, Delete }

    private const Crud C = Crud.Create, R = Crud.Read, U = Crud.Update, D = Crud.Delete;

    /// <summary>The finding notes, which the findings work already under way owns (S80, M108 note): reconciled with it.</summary>
    private const string FindingsInProgress = "findings work in progress, reconcile";

    /// <summary>A computed section of the Risk Governance workspace: read is the whole of its CRUD (T640 note).</summary>
    private const string ComputedView = "a computed view with no stored record: read-only by nature (S80, T640)";

    private const string HeldForProductOwner = "held for the product owner (S80 O5): a decision or the override of a control";

    /// <summary>T651: decided on the conservative side; only the product owner's word would open it.</summary>
    private const string SupplierEvidence =
        "a supplier's assurance evidence, kept to the Third parties section (T651, S80 O5): get_third_party gives its count and result";

    // ---- the item kinds: S80's table, its 17 Risk Governance sections, and the records D5 and O5 keep out -------------

    private static readonly string[] Kinds =
    {
        "entity", "host", "risk", "mitigation", "risk_review", "incident", "response_plan", "response_plan_task",
        "finding", "person", "assessment", "assessment_question", "assessment_option", "assessment_run",
        // M108 (T664): the sub-records of an item, each a row of its own; a risk's flags in two, since a gate's are never lowered.
        "assessment_evidence", "entity_document", "incident_timeline_entry", "risk_flag", "risk_gate_flag",
        // The six computed sections.
        "governance_top_risks", "governance_flagged_risks", "governance_treatment_portfolio",
        "governance_portfolio_exposure", "governance_methodology_metrics", "governance_supplier_concentration",
        // The eleven editable sections.
        "risk_correlation", "risk_indicator", "reassessment_event", "risk_archive", "incident_backtest", "risk_committee",
        "third_party", "data_catalogue_record", "legal_requirement", "impact_report", "ai_model",
        // Authority (D5) and the records held for the product owner (O5).
        "login_account", "role", "committee_vote", "impact_report_approval", "archive_review",
        "committee_decision", "third_party_assessment", "third_party_bill_of_materials", "ai_model_reading_override"
    };

    // ---- the cells a tool fills ---------------------------------------------------------------------------------------

    private static readonly Dictionary<(string Kind, Crud Verb), string[]> Matrix = new()
    {
        [("entity", C)] = ["create_entity", "create_entities"],
        [("entity", R)] = ["search_entities", "get_entity", "get_entity_relationships"],
        [("entity", U)] = ["update_entity_fields", "move_entity", "link_entity_applications", "unlink_entity_applications",
            "assign_entity_responsible", "unassign_entity_responsible"],
        [("entity", D)] = ["delete_entity"],

        [("host", C)] = ["create_host"],
        [("host", R)] = ["search_hosts", "get_host"],
        [("host", U)] = ["update_host", "update_host_fields"],
        [("host", D)] = ["delete_host"],

        [("risk", C)] = ["create_risk"],
        [("risk", R)] = ["search_risks", "get_risk", "get_risk_techniques"],
        [("risk", U)] = ["update_risk", "update_risk_classification", "close_risk", "set_risk_response_plan",
            "add_risk_techniques", "unlink_risk_techniques", "set_risk_entity", "unlink_risk_from_entity"],
        [("risk", D)] = ["delete_risk"],

        [("mitigation", C)] = ["plan_risk_mitigation"],
        [("mitigation", R)] = ["get_risk_mitigation"],
        [("mitigation", U)] = ["update_risk_mitigation"],
        // T628 (user decision, 2026-12-22): a task is cancelled, never deleted — no screen deletes one (S80 D8).
        [("mitigation", D)] = ["cancel_mitigation_task"],

        [("risk_review", C)] = ["request_risk_review"],
        [("risk_review", R)] = ["list_risk_reviews"],

        [("incident", C)] = ["create_incident"],
        [("incident", R)] = ["search_incidents", "get_incident"],
        [("incident", U)] = ["update_incident"],
        // M98 (T629): on the deletion contract; the plan links it removes are counted, the plans stay.
        [("incident", D)] = ["delete_incident"],

        [("response_plan", C)] = ["create_response_plan"],
        [("response_plan", R)] = ["search_response_plans", "get_response_plan"],
        [("response_plan", U)] = ["update_response_plan"],
        // M98 (T630): refused for a plan a risk points to or a running execution is on (ids only).
        [("response_plan", D)] = ["delete_response_plan"],

        [("response_plan_task", C)] = ["add_response_plan_task"],
        [("response_plan_task", R)] = ["list_response_plan_tasks"],
        [("response_plan_task", U)] = ["update_response_plan_task"],
        // M98 (T631): reached through its plan (the contract's parent id); its dependencies go with it.
        [("response_plan_task", D)] = ["delete_response_plan_task"],

        // M99 (T636, S80 O2 answered 2026-12-28): the Findings screen creates findings by hand, so the agent does too.
        [("finding", C)] = ["create_finding"],
        [("finding", R)] = ["search_findings", "get_finding", "get_finding_lifecycle"],
        [("finding", U)] = ["update_finding_fields", "update_finding_status", "update_finding_assignment", "update_findings_status",
            "update_findings_assignment", "link_risk_to_finding", "unlink_risk_from_finding", "link_risks_to_findings",
            "unlink_risks_from_findings"],
        // M99 (T635): on the deletion contract; refused for a finding an import keeps, its linked risks listed and kept.
        [("finding", D)] = ["delete_finding"],

        [("person", C)] = ["create_person"],
        // M99 (T632–T634): the name only out; name and contact fields in; deleted on the contract, never a login account.
        [("person", R)] = ["search_people", "get_person"],
        [("person", U)] = ["update_person"],
        [("person", D)] = ["delete_person"],

        // M100 (T637, T638): created by name, as the Assessments screen does; deleted on the contract with all it holds.
        [("assessment", C)] = ["create_assessment"],
        [("assessment", R)] = ["list_assessments", "get_assessment_structure"],
        [("assessment", U)] = ["update_assessment"],
        [("assessment", D)] = ["delete_assessment"],

        [("assessment_question", C)] = ["create_assessment_questions"],
        [("assessment_question", R)] = ["get_assessment_structure"],
        [("assessment_question", U)] = ["update_assessment_question", "arrange_assessment_questions"],
        [("assessment_question", D)] = ["delete_assessment_question"],

        [("assessment_option", C)] = ["add_assessment_options"],
        [("assessment_option", R)] = ["get_assessment_structure"],
        [("assessment_option", U)] = ["update_assessment_option"],
        [("assessment_option", D)] = ["delete_assessment_option"],

        [("assessment_run", C)] = ["create_assessment_run"],
        [("assessment_run", R)] = ["list_assessment_runs", "get_assessment_run_answers"],
        [("assessment_run", U)] = ["comment_assessment_run", "answer_assessment_question", "answer_assessment_questions", "submit_assessment_run",
            "link_risk_to_assessment_run", "unlink_risk_from_assessment_run", "link_risk_to_assessment_answer",
            "unlink_risk_from_assessment_answer"],
        // M100 (T639): deleted on the contract, with its answers, evidence files and risk links.
        [("assessment_run", D)] = ["delete_assessment_run"],

        // M108 (T660–T664): the sub-records. A file is attached, listed by name and deleted, never edited (the U exclusions).
        [("assessment_evidence", C)] = ["attach_assessment_evidence"],
        [("assessment_evidence", R)] = ["list_assessment_evidence"],
        [("assessment_evidence", D)] = ["delete_assessment_evidence"],
        [("entity_document", C)] = ["attach_entity_document"],
        [("entity_document", R)] = ["list_entity_documents"],
        [("entity_document", D)] = ["delete_entity_document"],
        // An entry is read with its incident; only its author changes or deletes it, in the server too.
        [("incident_timeline_entry", C)] = ["add_incident_timeline_entry"],
        [("incident_timeline_entry", R)] = ["get_incident"],
        [("incident_timeline_entry", U)] = ["update_incident_timeline_entry"],
        [("incident_timeline_entry", D)] = ["delete_incident_timeline_entry"],
        // T663: a declaration is taken back only where no gate rests on it (flags 4 and 6 to 11); taking it back is the delete
        // cell, though the flag's row stays with the reason. The other five are risk_gate_flag, whose D is an exclusion.
        [("risk_flag", C)] = ["declare_risk_flag"],
        [("risk_flag", R)] = ["get_risk_flags"],
        [("risk_flag", D)] = ["retract_risk_flag"],
        [("risk_gate_flag", C)] = ["declare_risk_flag"],
        [("risk_gate_flag", R)] = ["get_risk_flags"],

        // M101 (T640): one read tool per computed section of the Risk Governance workspace.
        [("governance_top_risks", R)] = ["get_top_risks"],
        [("governance_flagged_risks", R)] = ["list_flagged_risks"],
        [("governance_treatment_portfolio", R)] = ["get_treatment_portfolio"],
        [("governance_portfolio_exposure", R)] = ["get_portfolio_exposure"],
        [("governance_methodology_metrics", R)] = ["get_methodology_metrics"],
        [("governance_supplier_concentration", R)] = ["get_supplier_concentration"],
        // M101 (T641): the records of the eleven editable sections, with the version their M102–M106 writes take.
        // M102 (T642): one save both declares a pair and changes it, as the section's form does; deleted on the contract.
        [("risk_correlation", C)] = ["save_risk_correlation"],
        [("risk_correlation", R)] = ["list_risk_correlations"],
        [("risk_correlation", U)] = ["save_risk_correlation"],
        [("risk_correlation", D)] = ["delete_risk_correlation"],
        // M102 (T643, T644): the definition is an administrator's; its readings and links are part of the indicator, and the
        // section has no deletion, so retiring is the delete cell (S80 D8).
        [("risk_indicator", C)] = ["create_kri"],
        [("risk_indicator", R)] = ["list_kris", "get_kri"],
        [("risk_indicator", U)] = ["update_kri", "record_kri_reading", "void_kri_reading", "link_kri_risk", "unlink_kri_risk"],
        [("risk_indicator", D)] = ["retire_kri"],
        // M102 (T645): an event is declared, and applied to more risks; the event itself never changes (the U and D exclusions).
        [("reassessment_event", C)] = ["declare_reassessment_event", "add_reassessment_event_risks"],
        [("reassessment_event", R)] = ["list_reassessment_events", "list_reassessment_triggers"],
        // M102 (T659, S80 D9): archiving makes the entry and the reopening ends it; the entry stays as history either way.
        [("risk_archive", C)] = ["archive_risk"],
        [("risk_archive", R)] = ["list_risk_archives"],
        [("risk_archive", D)] = ["reopen_risk_archive"],
        // M102 (T646): the answer on an existing incident; giving another replaces it.
        [("incident_backtest", R)] = ["list_incident_backtests", "get_incident_backtest"],
        [("incident_backtest", U)] = ["assess_incident_backtest"],
        // M103 (T647, T648): an administrator's; its members are part of the committee, and the section has no deletion, so
        // retiring is the delete cell (S80 D8). Its votes and decisions are the exclusions below.
        [("risk_committee", C)] = ["create_committee"],
        [("risk_committee", R)] = ["list_committees", "get_committee"],
        [("risk_committee", U)] = ["update_committee", "add_committee_member", "remove_committee_member"],
        [("risk_committee", D)] = ["retire_committee"],
        // A committee's decisions are read with it: their tallies, never the votes (S80 D5).
        [("committee_decision", R)] = ["get_committee"],
        // M104 (T649, T650): what it supplies is part of the record; its assessments and bills of materials are exclusions below.
        [("third_party", C)] = ["create_third_party"],
        [("third_party", R)] = ["list_third_parties", "get_third_party"],
        [("third_party", U)] = ["update_third_party", "link_third_party", "unlink_third_party"],
        [("third_party", D)] = ["delete_third_party"],
        // M105 (T652–T654): a record's first cataloguing and its deletion are exclusions below; retiring a report is its delete
        // cell (S80 D8), and approving one is impact_report_approval.
        [("data_catalogue_record", R)] = ["list_data_records", "get_data_record"],
        [("data_catalogue_record", U)] = ["save_data_catalogue_record"],
        [("legal_requirement", C)] = ["create_legal_requirement"],
        [("legal_requirement", R)] = ["list_legal_requirements"],
        [("legal_requirement", U)] = ["update_legal_requirement"],
        [("legal_requirement", D)] = ["delete_legal_requirement"],
        [("impact_report", C)] = ["create_dpia"],
        [("impact_report", R)] = ["list_dpias", "get_dpia"],
        [("impact_report", U)] = ["update_dpia", "link_dpia", "unlink_dpia"],
        [("impact_report", D)] = ["retire_dpia"],
        [("ai_model", C)] = ["create_ai_model"],
        [("ai_model", R)] = ["list_ai_models", "get_ai_model"],
        [("ai_model", U)] =
        [
            "update_ai_model", "set_ai_model_data", "record_ai_model_reading", "void_ai_model_reading", "link_ai_model_risk",
            "unlink_ai_model_risk"
        ],
        [("ai_model", D)] = ["retire_ai_model"]
    };

    // ---- the recorded exclusions: a cell no tool fills, and why. A milestone that fills one removes it. ----------------

    private static readonly Dictionary<(string Kind, Crud Verb), string> Exclusions = new()
    {
        [("risk_review", U)] = "a risk review is an audit record: requested, then answered by the reviewer, never edited (S80 D7)",
        [("risk_review", D)] = "a risk review is an audit record no service deletes; the agent will not be the first caller (S80 D7)",

        // M108 (T664): the cells of the sub-records no tool fills.
        [("assessment_evidence", U)] = "a file is never edited: another is attached, and the wrong one deleted (S80 D4, T661)",
        [("entity_document", U)] = "a file is never edited: another is attached, and the wrong one deleted (S80 D4, T660)",
        [("risk_flag", U)] = "a declaration is not edited: it is taken back with a reason and declared again (T663)",
        [("risk_gate_flag", U)] = GateFlags,
        [("risk_gate_flag", D)] = GateFlags,

        // The six computed sections: read by T640, nothing else by nature.
        [("governance_top_risks", C)] = ComputedView, [("governance_top_risks", U)] = ComputedView,
        [("governance_top_risks", D)] = ComputedView,
        [("governance_flagged_risks", C)] = ComputedView, [("governance_flagged_risks", U)] = ComputedView,
        [("governance_flagged_risks", D)] = ComputedView,
        [("governance_treatment_portfolio", C)] = ComputedView, [("governance_treatment_portfolio", U)] = ComputedView,
        [("governance_treatment_portfolio", D)] = ComputedView,
        [("governance_portfolio_exposure", C)] = ComputedView, [("governance_portfolio_exposure", U)] = ComputedView,
        [("governance_portfolio_exposure", D)] = ComputedView,
        [("governance_methodology_metrics", C)] = ComputedView, [("governance_methodology_metrics", U)] = ComputedView,
        [("governance_methodology_metrics", D)] = ComputedView,
        [("governance_supplier_concentration", C)] = ComputedView, [("governance_supplier_concentration", U)] = ComputedView,
        [("governance_supplier_concentration", D)] = ComputedView,

        // The eleven editable sections: read by T641, written by M102–M106; a retire is the deletion (D8).
        [("reassessment_event", U)] = "the screen offers none: an event never changes, it is only applied to more risks (S80, T645)",
        [("reassessment_event", D)] = "the screen offers none: an event declared is kept (S80, T645)",
        [("risk_archive", U)] = "an archive entry changes only by its review, a sign-off that is never a tool (S80 D5, D9)",
        [("incident_backtest", C)] = "the section assesses an existing incident and creates no record (S80: update only)",
        [("incident_backtest", D)] = "the section offers no deletion of an assessment (S80: update only)",
        [("data_catalogue_record", C)] =
            "a record not catalogued yet is withheld from every agent (S52 D4), so its first cataloguing stays with the user (T652)",
        [("data_catalogue_record", D)] = "the section saves a record (an upsert) and offers no deletion (S80, T652)",

        // D5: authority stays out — no tool creates, lists, changes or removes any of these.
        [("login_account", C)] = LoginAccounts, [("login_account", R)] = LoginAccounts,
        [("login_account", U)] = LoginAccounts, [("login_account", D)] = LoginAccounts,
        [("role", C)] = Roles, [("role", R)] = Roles, [("role", U)] = Roles, [("role", D)] = Roles,
        [("committee_vote", C)] = Votes, [("committee_vote", R)] = Votes, [("committee_vote", U)] = Votes,
        [("committee_vote", D)] = Votes,
        [("impact_report_approval", C)] = ImpactApprovals, [("impact_report_approval", R)] = ImpactApprovals,
        [("impact_report_approval", U)] = ImpactApprovals, [("impact_report_approval", D)] = ImpactApprovals,
        [("archive_review", C)] = ArchiveReviews, [("archive_review", R)] = ArchiveReviews,
        [("archive_review", U)] = ArchiveReviews, [("archive_review", D)] = ArchiveReviews,

        // O5: held for the product owner until it decides, or decided to stay out (T651); on the list meanwhile (S80 "Not covered").
        [("committee_decision", C)] = HeldForProductOwner + " — opening a decision",
        [("committee_decision", U)] = HeldForProductOwner,
        [("committee_decision", D)] = HeldForProductOwner + " — withdrawing a decision",
        [("third_party_assessment", C)] = SupplierEvidence,
        [("third_party_assessment", R)] = SupplierEvidence,
        [("third_party_assessment", U)] = SupplierEvidence,
        [("third_party_assessment", D)] = SupplierEvidence,
        [("third_party_bill_of_materials", C)] = SupplierEvidence,
        [("third_party_bill_of_materials", R)] = SupplierEvidence,
        [("third_party_bill_of_materials", U)] = SupplierEvidence,
        [("third_party_bill_of_materials", D)] = SupplierEvidence,
        [("ai_model_reading_override", C)] = HeldForProductOwner + " (T656 note)",
        [("ai_model_reading_override", R)] = HeldForProductOwner + " (T656 note)",
        [("ai_model_reading_override", U)] = HeldForProductOwner + " (T656 note)",
        [("ai_model_reading_override", D)] = HeldForProductOwner + " (T656 note)"
    };

    /// <summary>T663: flags 1, 2, 3 and 12 are the Gate A conditions; 5 is what the classification policy withholds by.</summary>
    private const string GateFlags =
        "an agent raises a Gate A condition and never lowers one, nor clears the sensitive-data flag that withholds a risk from it " +
        "(S67, S80 D5, T663): the user withdraws it on the risk's flags";

    private const string LoginAccounts =
        "login accounts are never tools (S80 D5); 'person' is the record create_person makes, not a login";

    private const string Roles = "role and permission administration is never a tool (S80 D5)";
    private const string Votes = "a committee vote is an approval, never a tool (S80 D5)";
    private const string ImpactApprovals = "approving an impact report is a sign-off, never a tool (S80 D5)";
    private const string ArchiveReviews = "reviewing an archive entry is a sign-off, never a tool (S80 D5, D9)";

    // ---- the tools that are not a cell of any kind, and why ------------------------------------------------------------

    private static readonly Dictionary<string, string> OutsideTheMatrix = new(StringComparer.Ordinal)
    {
        ["whoami"] = "the signed-in user, not an item",
        ["list_risk_categories_and_sources"] = "a lookup the risk tools take their values from",
        ["list_risk_review_options"] = "a lookup the review tools take their values from",
        ["list_risk_assignees"] = "a lookup of the people a risk may be assigned to",
        ["list_risk_mitigation_options"] = "a lookup the mitigation tools take their values from",
        ["search_attack_techniques"] = "the ATT&CK catalogue the technique tools take their ids from",
        ["get_risk_overview"] = "the Risk Index overview, computed over risks with no record of its own (outside S80, O3)",
        ["list_risk_overview_children"] = "the Risk Index overview, computed over risks with no record of its own (outside S80, O3)",
        ["start_response_plan_execution"] = "starts a run of a response plan, an execution S80 does not list as an item kind",
        ["add_finding_note"] = FindingsInProgress + " (finding notes, S80 M108)",
        ["add_findings_note"] = FindingsInProgress + " (finding notes, S80 M108)"
    };

    private static IReadOnlyList<IAgentTool> Catalog() => AgentAllTools.Catalog();

    private static IEnumerable<(string Kind, Crud Verb)> Cells() =>
        Kinds.SelectMany(kind => Enum.GetValues<Crud>().Select(verb => (kind, verb)));

    private static string Name((string Kind, Crud Verb) cell) => cell.Kind + "." + cell.Verb.ToString().ToLowerInvariant();

    [Fact]
    public void TestEveryItemKindHasACreateReadUpdateAndDeleteToolOrARecordedReason()
    {
        var missing = Cells().Where(c => !Matrix.ContainsKey(c) && !Exclusions.ContainsKey(c)).Select(Name).ToList();
        Assert.True(missing.Count == 0,
            "No tool and no recorded reason for: " + string.Join(", ", missing) +
            ". Add the tool, or put the cell on Exclusions with the reason it stays empty.");
    }

    [Fact]
    public void TestNoExclusionOutlivesTheToolThatFillsItsCell()
    {
        var stale = Exclusions.Keys.Where(Matrix.ContainsKey).Select(Name).ToList();
        Assert.True(stale.Count == 0,
            "A tool fills these cells, so their exclusion must go: " + string.Join(", ", stale) + ".");
    }

    [Fact]
    public void TestTheMatrixAndTheExclusionsNameOnlyKnownKinds()
    {
        Assert.Equal(Kinds.Length, Kinds.Distinct(StringComparer.Ordinal).Count());
        Assert.All(Matrix.Keys.Concat(Exclusions.Keys), cell => Assert.Contains(cell.Kind, Kinds));
        Assert.All(Matrix, cell => Assert.NotEmpty(cell.Value));
    }

    [Fact]
    public void TestEveryCatalogueToolIsPlacedInACellOrOutsideTheMatrixWithAReason()
    {
        var catalogue = Catalog().Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        var inCells = Matrix.Values.SelectMany(t => t).ToHashSet(StringComparer.Ordinal);

        Assert.Equal(AgentToolInventory.Reviewed.Keys.OrderBy(n => n, StringComparer.Ordinal),
            catalogue.OrderBy(n => n, StringComparer.Ordinal));
        var unplaced = catalogue.Where(n => !inCells.Contains(n) && !OutsideTheMatrix.ContainsKey(n)).OrderBy(n => n).ToList();
        Assert.True(unplaced.Count == 0,
            "Place these tools in the cell they fill (removing its exclusion) or outside the matrix with a reason: " +
            string.Join(", ", unplaced));
        Assert.Empty(inCells.Where(n => !catalogue.Contains(n)));
        Assert.Empty(OutsideTheMatrix.Keys.Where(n => !catalogue.Contains(n)));
        Assert.Empty(OutsideTheMatrix.Keys.Where(inCells.Contains));
    }

    [Fact]
    public void TestEveryToolDoesWhatItsCellSays()
    {
        var byName = Catalog().ToDictionary(t => t.Name, StringComparer.Ordinal);
        foreach (var ((kind, verb), tools) in Matrix)
        foreach (var name in tools)
        {
            var tool = byName[name];
            if (verb == R)
            {
                Assert.False(tool.RequiresEdit, $"{name} reads {kind} but is an edit tool");
                continue;
            }
            var edit = Assert.IsAssignableFrom<IAgentEditTool>(tool);
            Assert.True(edit.RequiresEdit, name);
            if (verb != D) continue;
            // S80 D1 and "Security": every deletion is shown every time and spends no budget, whatever the lease.
            Assert.True(edit.AlwaysConfirms && AgentToolInventory.Reviewed[name].AlwaysConfirms, $"{name} must always confirm");
            Assert.False(edit.CreatesItems, name);
            Assert.False(edit.CountsTowardsWriteBudget, $"{name} must be outside the write budget");
        }
    }

    [Fact]
    public void TestAToolNamedForAVerbFillsACellOfThatVerb()
    {
        // A tool cannot be parked outside the matrix (or in another column) to leave a cell looking excluded.
        var cellsOf = Matrix.SelectMany(cell => cell.Value.Select(tool => (Tool: tool, cell.Key.Verb)))
            .ToLookup(x => x.Tool, x => x.Verb, StringComparer.Ordinal);
        foreach (var name in Catalog().Select(t => t.Name))
        {
            if (name.StartsWith("delete_", StringComparison.Ordinal) || name.StartsWith("retire_", StringComparison.Ordinal)
                || name.StartsWith("cancel_", StringComparison.Ordinal) || name.StartsWith("reopen_", StringComparison.Ordinal)
                || name.StartsWith("retract_", StringComparison.Ordinal))
                Assert.True(cellsOf[name].Contains(D),
                    $"{name} deletes (S80 D8, D9: a retire, a cancellation, a retraction or an archive's reopening is the deletion) and " +
                    "fills no delete cell");
            if (name.StartsWith("create_", StringComparison.Ordinal))
                Assert.True(cellsOf[name].Contains(C), $"{name} creates and fills no create cell");
        }
    }

    [Fact]
    public void TestEverySubRecordKindIsARowOfTheMatrixAndOnlyTheFindingNotesStayOutsideIt()
    {
        // T664: the sub-records S80 lists under M108 are checked verb by verb like any item, so none of their tools is parked
        // outside; the finding notes are the findings work's (S80, M108 note).
        foreach (var kind in new[] { "assessment_evidence", "entity_document", "incident_timeline_entry", "risk_flag" })
        {
            Assert.Contains(kind, Kinds);
            foreach (var verb in new[] { C, R, D }) Assert.True(Matrix.ContainsKey((kind, verb)), Name((kind, verb)));
        }
        Assert.True(Matrix.ContainsKey(("incident_timeline_entry", U)));
        Assert.Equal(new[] { "add_finding_note", "add_findings_note" }, OutsideTheMatrix
            .Where(t => t.Value.StartsWith(FindingsInProgress, StringComparison.Ordinal)).Select(t => t.Key).OrderBy(n => n));
        // T663: no tool may take the place of the exclusion that keeps a gate from being lowered.
        Assert.DoesNotContain("retract_risk_flag", Matrix.Where(c => c.Key.Kind == "risk_gate_flag").SelectMany(c => c.Value));
        Assert.Equal(GateFlags, Exclusions[("risk_gate_flag", D)]);
    }

    [Fact]
    public void TestEveryExclusionGivesAReasonAndEveryPendingOneNamesTheMilestoneThatFillsIt()
    {
        // A pending cell names a milestone of S80 (M97–M108) and a task, so it can be found and closed.
        var pending = new Regex(@"^pending M(9[7-9]|10[0-8]) \(T\d+", RegexOptions.CultureInvariant);
        foreach (var (cell, reason) in Exclusions)
        {
            Assert.False(string.IsNullOrWhiteSpace(reason), Name(cell));
            if (reason.StartsWith("pending", StringComparison.Ordinal))
                Assert.True(pending.IsMatch(reason), $"{Name(cell)}: '{reason}' names no milestone M97–M108 and task");
        }
        Assert.All(OutsideTheMatrix.Values, reason => Assert.False(string.IsNullOrWhiteSpace(reason)));
        // M99 (T636): a finding has all four verbs, so no cell of its row may be excluded again.
        Assert.DoesNotContain(Exclusions.Keys, cell => cell.Kind == "finding");
    }

    [Fact]
    public void TestTheDeleteCellsAreFilledByTheAllowedDeletersAlone()
    {
        // S80 "Security": the deleters TestOnlyTheUnlinkToolsDeleteAnyRow names are the delete column; a retire, a
        // cancellation (D8; T628), a flag's retraction (T663) or an archive's reopening (D9; T659) is counted here by the matrix,
        // and there only if its call deletes a row.
        var deleteColumn = Matrix.Where(c => c.Key.Verb == D).SelectMany(c => c.Value)
            .Where(n => !n.StartsWith("retire_", StringComparison.Ordinal) && !n.StartsWith("cancel_", StringComparison.Ordinal)
                        && !n.StartsWith("reopen_", StringComparison.Ordinal) && !n.StartsWith("retract_", StringComparison.Ordinal))
            .Distinct().OrderBy(n => n, StringComparer.Ordinal);

        Assert.Equal(AgentToolInventoryTest.AllowedDeleters.Keys.OrderBy(n => n, StringComparer.Ordinal), deleteColumn);
    }
}
