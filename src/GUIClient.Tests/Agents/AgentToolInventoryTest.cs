using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Enums;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using GUIClient.Agents.ReadTools;
using GUIClient.Tools.RiskIndex;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// T353 (S55 "Never exposed"): the tool surface is the reviewed list in <see cref="AgentToolInventory"/>, which the registry
/// enforces — a tool not on it, or differing from its review, is refused wherever it was composed (M62 review finding 4).
/// Names saying delete, approve, sign, permission, secret, credential, key, token, setting or backup fail, and so does
/// any edit tool that could skip the per-write confirmation gate (M63). The GUI's composition is the DI factory tested here.
/// </summary>
[TestSubject(typeof(AgentToolInventory))]
public class AgentToolInventoryTest
{
    private static IReadOnlyList<IAgentTool> Catalog() => AgentAllTools.Catalog();

    [Fact]
    public void TestTheCatalogIsExactlyTheReviewedSurfaceWithItsReviewedRules()
    {
        var catalog = Catalog();

        Assert.Equal(AgentToolInventory.Reviewed.Keys.OrderBy(n => n), catalog.Select(t => t.Name).OrderBy(n => n));
        foreach (var tool in catalog)
        {
            var review = AgentToolInventory.Reviewed[tool.Name];
            Assert.True(review.Permission == tool.Permission.Description,
                $"{tool.Name} is gated on '{tool.Permission.Description}', reviewed as '{review.Permission}'.");
            Assert.Equal(review.RequiresEdit, tool.RequiresEdit);
        }
    }

    [Fact]
    public void TestTheDiFactoryTheGuiUsesComposesExactlyTheReviewedSurface()
    {
        // The same registrations GeneralServicesBootstrapper makes, over substitutes.
        var services = new ServiceCollection();
        foreach (var contract in new[]
                 {
                     typeof(IRisksService), typeof(IMitigationService), typeof(IVulnerabilitiesService), typeof(IIncidentsService),
                     typeof(IIncidentResponsePlansService), typeof(IAssessmentsService), typeof(IAssessmentEvidenceService),
                     typeof(IEntitiesService), typeof(IHostsService), typeof(IRiskIndexService), typeof(ITeamsService),
                     typeof(IUsersService), typeof(IRiskFlagsService), // M72: the people list and Gate A
                     typeof(IExploitationSignalsService),              // M72: the technique tools
                     typeof(IRiskGovernanceService),                   // M77: request_risk_review
                     typeof(IEntityDocumentsService),                  // T521: attach_entity_document
                     typeof(ITechnologiesService),                     // M99 (T636): the finding tools' technology list
                     // M101 (T640, T641): the Risk Governance workspace's read tools.
                     typeof(ITreatmentEconomicsService), typeof(ITailRiskService), typeof(IMonitoringService),
                     typeof(IDecisionCycleService), typeof(IThirdPartiesService), typeof(IDataCatalogueService),
                     typeof(IAiGovernanceService)
                 })
            services.AddSingleton(contract, Substitute.For(new[] { contract }, Array.Empty<object>()));
        services.AddSingleton<IAgentToolSource>(sp => new RiskOverviewAgentTools(sp.GetRequiredService<IRiskIndexService>()));

        var tools = GUIClient.Agents.EditTools.AgentToolCatalog.Create(services.BuildServiceProvider());
        var registry = new AgentToolRegistry(tools, McpDispatcher.BootstrapToolNames);

        Assert.Equal(AgentToolInventory.Reviewed.Keys.OrderBy(n => n), registry.Tools.Select(t => t.Name));
    }

    [Fact]
    public void TestTheRegistryRefusesAToolThatIsNotOnTheReviewedList()
    {
        var error = Assert.Throws<ArgumentException>(() =>
            new AgentToolRegistry(new IAgentTool[] { new StubTool("read_item", false) }, McpDispatcher.BootstrapToolNames));
        Assert.Contains("not on the reviewed tool list", error.Message);
    }

    [Fact]
    public void TestTheRegistryRefusesAToolThatDiffersFromItsReview()
    {
        // A reviewed name with a looser rule, and one that turned into an edit tool.
        var looser = new StubTool("search_risks", false, AgentToolPermission.SignedIn);
        var editing = new StubTool("get_risk", true, AgentToolPermission.RoleOrPermission("Administrator", "riskmanagement"));

        Assert.Throws<ArgumentException>(() => new AgentToolRegistry(new IAgentTool[] { looser }, McpDispatcher.BootstrapToolNames));
        Assert.Throws<ArgumentException>(() => new AgentToolRegistry(new IAgentTool[] { editing }, McpDispatcher.BootstrapToolNames));
    }

    [Fact]
    public void TestTheRuntimeRefusesToStartWithAnUnreviewedTool()
    {
        Assert.Throws<ArgumentException>(() => new AgentCoworkRuntime(new InMemoryAgentRegistrationStore(), new ScriptedPrompter(),
            new RecordingAuditSink(), new ManualTimeProvider(),
            new AgentCoworkOptions { Tools = Catalog().Append(new StubTool("export_everything", false)).ToList() }));
    }

    [Fact]
    public void TestEveryEditToolIsReviewedAsAnEditAndPreparesAPlanForTheGate()
    {
        var edits = Catalog().Where(t => t.RequiresEdit).ToList();

        Assert.Equal(AgentToolInventory.Reviewed.Values.Where(t => t.RequiresEdit).Select(t => t.Name).OrderBy(n => n),
            edits.Select(t => t.Name).OrderBy(n => n));
        // M72 (T464): 12 before, plus update_risk_classification, close_risk and set_risk_response_plan, plus
        // add_risk_techniques and unlink_risk_techniques. M77 (T498, T499): plus plan_risk_mitigation, update_risk_mitigation,
        // declare_risk_flag and request_risk_review. M78 (T501): plus create_response_plan, update_response_plan,
        // add_response_plan_task, update_response_plan_task and start_response_plan_execution. M79 (T506–T508): plus
        // create_entity, create_entities, move_entity and delete_entity. T521: plus attach_entity_document. M87 (T552, T553):
        // plus the eight assessment structure tools. T559: plus link_entity_applications and unlink_entity_applications.
        // M88: plus create_assessment_run (T563), answer_assessment_questions (T564), attach_assessment_evidence (T565) and
        // submit_assessment_run (T568).
        // T573: plus assign_entity_responsible and unassign_entity_responsible. T575: plus create_person. M89 (T576–T578):
        // plus set_risk_entity, unlink_risk_from_entity and the six run, answer and finding risk-link tools. M91 (T597–T599):
        // plus create_host, update_host and delete_host. T667, T668: plus update_findings_status, update_findings_assignment,
        // add_findings_note, link_risks_to_findings and unlink_risks_from_findings. M97 (T627, T628): plus delete_risk and
        // cancel_mitigation_task. M98 (T629–T631): plus delete_incident, delete_response_plan and delete_response_plan_task.
        // M99 (T633–T636): plus update_person, delete_person, delete_finding, create_finding and update_finding_fields. M100 (T637–T639): plus create_assessment,
        // delete_assessment and delete_assessment_run. M102 (T642–T646, T659): plus save_risk_correlation,
        // delete_risk_correlation, create_kri, update_kri, retire_kri, record_kri_reading, void_kri_reading, link_kri_risk,
        // unlink_kri_risk, declare_reassessment_event, add_reassessment_event_risks, assess_incident_backtest, archive_risk
        // and reopen_risk_archive. M103 (T647, T648): plus create_committee, update_committee, retire_committee,
        // add_committee_member and remove_committee_member. M104 (T649, T650): plus create_third_party, update_third_party,
        // delete_third_party, link_third_party and unlink_third_party. M105 (T652–T654): plus save_data_catalogue_record,
        // create_legal_requirement, update_legal_requirement, delete_legal_requirement, create_dpia, update_dpia, link_dpia,
        // unlink_dpia and retire_dpia. M106 (T655, T656): plus create_ai_model, update_ai_model, set_ai_model_data, retire_ai_model,
        // record_ai_model_reading, void_ai_model_reading, link_ai_model_risk and unlink_ai_model_risk. M108 (T660–T663): plus
        // delete_entity_document, delete_assessment_evidence, update_incident_timeline_entry, delete_incident_timeline_entry and
        // retract_risk_flag.
        Assert.Equal(123, edits.Count);
        Assert.All(edits, t => Assert.IsAssignableFrom<IAgentEditTool>(t));
        Assert.All(Catalog().Where(t => !t.RequiresEdit), t => Assert.False(t is IAgentEditTool, t.Name));
        // Every edit rule refuses the third line, as ThirdLineReadOnlyRequirement does on every API policy.
        Assert.All(edits, t => Assert.EndsWith(" and not the third line", t.Permission.Description));
    }

    [Fact]
    public void TestOnlyTheTwoCreateToolsCreateItemsAndNoReadToolDoes()
    {
        // T354: a creating tool's every write waits for the user (McpDispatcher), so the set is reviewed here by name.
        // M78 (T501): create_response_plan is the third. M79 (T506): create_entity and the batch create_entities. T521: a
        // process document is a new item too — always confirmed, and it spends the write budget.
        var creating = Catalog().OfType<IAgentEditTool>().Where(t => t.CreatesItems).Select(t => t.Name).OrderBy(n => n);

        // M87 (S73 D3): create_assessment_questions and add_assessment_options add rows to an assessment — always confirmed,
        // and each call spends the write budget once.
        // M88 (T563, S74 O3): create_assessment_run opens a run — always confirmed, and it spends the write budget once.
        // M88 (T565, S74 D9): attach_assessment_evidence adds a file — always confirmed, one write per attempt that reads one.
        // M88 (T568, S74 O1): submit_assessment_run creates the run's findings — always confirmed, and it spends the budget once.
        // T575 (S75 amendment): create_person registers a person's record by name — always confirmed, and it spends the budget.
        // M91 (T597, S78 D2): create_host registers a host — always confirmed, and it spends the budget.
        // M99 (T636, S80 O2): create_finding registers a finding — always confirmed, and it spends the budget.
        // M100 (T637): create_assessment creates an assessment by name — always confirmed, and it spends the budget.
        // M102 (T643, T645): create_kri and declare_reassessment_event — always confirmed, and each spends the budget.
        // M103 (T647): create_committee constitutes a committee — always confirmed, and it spends the budget.
        // M104 (T649): create_third_party registers a third party — always confirmed, and it spends the budget.
        // M105 (T653, T654): create_legal_requirement and create_dpia — always confirmed, and each spends the budget.
        // save_data_catalogue_record is not one: a record not catalogued yet is refused, so it only ever changes one (T652).
        // M106 (T655): create_ai_model registers a model — always confirmed, and it spends the budget. A reading is not a new item:
        // record_ai_model_reading writes on the model, as record_kri_reading does on its indicator.
        Assert.Equal(new[] { "add_assessment_options", "attach_assessment_evidence", "attach_entity_document",
            "create_ai_model", "create_assessment", "create_assessment_questions", "create_assessment_run", "create_committee", "create_dpia", "create_entities",
            "create_entity", "create_finding", "create_host", "create_incident", "create_kri", "create_legal_requirement", "create_person",
            "create_response_plan", "create_risk",
            "create_third_party", "declare_reassessment_event", "submit_assessment_run" }, creating);
        Assert.All(Catalog().Where(t => t.Name.StartsWith("create_", StringComparison.Ordinal)),
            t => Assert.True(((IAgentEditTool)t).CreatesItems, t.Name));
    }

    [Fact]
    public void TestTheRegistryRefusesAnEditToolThatCouldSkipTheConfirmationGate()
    {
        // An edit tool that writes from InvokeAsync would never reach the per-write dialog (T357).
        var direct = new StubTool("edit_direct", requiresEdit: true);
        var reviewed = AgentRig.ReviewedWithStandIns(new IAgentTool[] { direct });

        var error = Assert.Throws<ArgumentException>(() =>
            new AgentToolRegistry(new IAgentTool[] { direct }, McpDispatcher.BootstrapToolNames, reviewed));
        Assert.Contains("IAgentEditTool", error.Message);
    }

    // Arguments that would let an agent take a decision that carries segregation of duties, or name a credential.
    private static readonly string[] ForbiddenArgumentStems =
    {
        "status", "owner", "manager", "approv", "review", "accept", "close", "sign", "category", "score", "likelihood",
        "impact_id", "parent", "criticality", "internet", "classification", "assign", "analyst", "kind", "permission",
        "role", "delete", "password", "secret", "token", "key", "credential", "submitted", "date"
    };

    /// <summary>
    /// M72: one argument a stem forbids, allowed on one tool only — with its JSON type fixed, and only while the tool
    /// declares what makes it safe (every write confirmed, or a creation the user approves whole). The stems stay.
    /// </summary>
    private sealed record DecisionArgument(string Argument, string Type, bool AlwaysConfirms, bool CreatesItems = false,
        string[]? Enum = null);

    private static readonly IReadOnlyDictionary<string, DecisionArgument[]> DecisionArguments =
        new Dictionary<string, DecisionArgument[]>(StringComparer.Ordinal)
        {
            // The one status argument is the finding lifecycle's, limited to the two open-work states.
            ["update_finding_status"] = new[] { new DecisionArgument("status", "string", false, Enum: new[] { "active", "verified" }) },
            // T667: the same two open-work states for each finding of a batch, on a tool whose every write is shown and approved.
            ["update_findings_status"] = new[] { new DecisionArgument("items[].status", "string", true, Enum: new[] { "active", "verified" }) },
            // T354: a new risk must be filed under a category — the server requires one and the screen offers no default.
            // The agent proposes one from NetRisk's own list (an integer id, checked against that list), and a creating tool
            // is never written without the user approving the whole new item on screen.
            ["create_risk"] = new[] { new DecisionArgument("category_id", "integer", true, CreatesItems: true) },
            // M72 (T464): the review tools move a risk's classification, people and life-cycle — each an integer from one of
            // NetRisk's own lists (list_risk_categories_and_sources, list_risk_assignees, list_risk_review_options), checked
            // against it, and every write shown by name and approved on screen (AlwaysConfirms, outside the write budget).
            ["update_risk_classification"] = new[]
            {
                new DecisionArgument("category_id", "integer", true), new DecisionArgument("owner_id", "integer", true),
                new DecisionArgument("manager_id", "integer", true), new DecisionArgument("likelihood", "integer", true),
                new DecisionArgument("impact", "integer", true)
            },
            // The close reason is an id from NetRisk's list; accepting open work only asks the user to tick it on screen.
            ["close_risk"] = new[]
            {
                new DecisionArgument("close_reason_id", "integer", true), new DecisionArgument("accept_open_work", "boolean", true)
            },
            // The technique ids (an array of identifiers checked against the loaded catalogue) and their own version token;
            // pinned by type here although no stem forbids them, so neither can turn into free text or lose AlwaysConfirms.
            ["add_risk_techniques"] = new[]
            {
                new DecisionArgument("technique_ids", "array", true), new DecisionArgument("techniques_version", "string", true)
            },
            ["unlink_risk_techniques"] = new[]
            {
                new DecisionArgument("technique_ids", "array", true), new DecisionArgument("techniques_version", "string", true)
            },
            // M77 (T498): the plan's date is a calendar date written yyyy-MM-dd (a string, parsed strictly), on tools whose
            // every write is shown and approved; no owner, submitter or status argument exists on either.
            ["plan_risk_mitigation"] = new[] { new DecisionArgument("planning_date", "string", true) },
            ["update_risk_mitigation"] = new[] { new DecisionArgument("planning_date", "string", true) },
            // M77 (T499): the flag is a code from the catalogue (an integer from 1 to 12) with its own version token; pinned
            // by type although no stem forbids them, so neither can turn into free text or lose AlwaysConfirms.
            ["declare_risk_flag"] = new[]
            {
                new DecisionArgument("flag", "integer", true), new DecisionArgument("flags_version", "string", true)
            },
            // M108 (T663): the same two, on the tool that takes back a declaration no gate rests on.
            ["retract_risk_flag"] = new[]
            {
                new DecisionArgument("flag", "integer", true), new DecisionArgument("flags_version", "string", true)
            },
            // M78 (T501): a task's assignee — who a started plan e-mails its report link — is a person or team entity id the
            // tool checks against the entities the task screen offers, on tools whose every write is shown by name and approved.
            ["add_response_plan_task"] = new[] { new DecisionArgument("assigned_to_id", "integer", true) },
            ["update_response_plan_task"] = new[] { new DecisionArgument("assigned_to_id", "integer", true) },
            // M79 (T506, T507): where an entity sits — an integer id from the entity map, checked against the parent type's
            // allowed children and the classification policy, shown by name, the server re-checking scope and cycles; on a
            // creation the user approves whole, and on a move every write of which is shown and approved.
            ["create_entity"] = new[] { new DecisionArgument("parent_id", "integer", true, CreatesItems: true) },
            // The batch's items name their parent the same way, or by the ref of an earlier item of the same call.
            ["create_entities"] = new[]
            {
                new DecisionArgument("items[].parent_id", "integer", true, CreatesItems: true),
                new DecisionArgument("items[].parent_ref", "string", true, CreatesItems: true)
            },
            ["move_entity"] = new[] { new DecisionArgument("parent_id", "integer", true) },
            // M79 (T508): pinned although no stem forbids it, so the cascade flag stays a boolean on a tool that always asks.
            ["delete_entity"] = new[] { new DecisionArgument("cascade", "boolean", true) },
            // M87 (S73): an option's risk score — an integer 0 to 10, the builder's bounds — on tools whose every write is
            // shown and approved; on the two creating tools, as part of a new option the user approves whole.
            ["create_assessment_questions"] = new[]
            {
                new DecisionArgument("questions[].options[].risk_score", "integer", true, CreatesItems: true)
            },
            ["add_assessment_options"] = new[] { new DecisionArgument("options[].risk_score", "integer", true, CreatesItems: true) },
            ["update_assessment_option"] = new[] { new DecisionArgument("risk_score", "integer", true) },
            // T559: the applications to link or unlink — an array of entity ids checked against the entity map, the type and
            // the classification policy; pinned although no stem forbids it, so it can never turn into free text or lose
            // AlwaysConfirms (the regression guard for the approval gate of both tools).
            ["link_entity_applications"] = new[] { new DecisionArgument("application_ids", "array", true) },
            // M88 (T564, S71 D3): a date question's answer — the day the assessed fact happened, a string checked as
            // yyyy-MM-dd and shown before every write; not a decision's date (the "date" stem stays for every other tool).
            ["answer_assessment_questions"] = new[] { new DecisionArgument("answers[].date", "string", true) },
            ["unlink_entity_applications"] = new[] { new DecisionArgument("application_ids", "array", true) },
            // T573 (S75): the people named as, or removed from, an entity's responsible — an array of person ids checked
            // against the entity map, the type and the classification policy, each shown to the user by name; pinned
            // although no stem forbids it, so it can never turn into free text (a name) or lose AlwaysConfirms.
            ["assign_entity_responsible"] = new[] { new DecisionArgument("person_ids", "array", true) },
            ["unassign_entity_responsible"] = new[] { new DecisionArgument("person_ids", "array", true) },
            // T575 (S75 amendment): where a new person's record sits — an integer id from the entity map, checked against the
            // parent type's allowed children and the classification policy, shown by name; on a creation the user approves whole.
            ["create_person"] = new[] { new DecisionArgument("parent_id", "integer", true, CreatesItems: true) },
            // M91 (T597, T598, S78 D5): a host's status — one of the seven the Hosts screen's dialog offers (never Retired,
            // which the imports set), on a creation the user approves whole and on a change every write of which is shown.
            ["create_host"] = new[] { new DecisionArgument("status", "string", true, CreatesItems: true, Enum: HostStatuses) },
            ["update_host"] = new[] { new DecisionArgument("status", "string", true, Enum: HostStatuses) },
            // M99 (T636): a finding's score — a number 0 to 10, as the Findings screen's dialog takes it — on a creation the user
            // approves whole and on a change every write of which is shown. Its status and its analyst are not arguments.
            ["create_finding"] = new[] { new DecisionArgument("score", "number", true, CreatesItems: true) },
            ["update_finding_fields"] = new[] { new DecisionArgument("score", "number", true) },
            // M102 (T643, S80): an indicator's category — one of the section's four — and the person responsible for it, an
            // integer id checked against list_risk_assignees and shown by name; administrator only, every write approved.
            ["create_kri"] = new[]
            {
                new DecisionArgument("category", "string", true, CreatesItems: true, Enum: KriCategories),
                new DecisionArgument("owner_id", "integer", true, CreatesItems: true)
            },
            ["update_kri"] = new[]
            {
                new DecisionArgument("category", "string", true, Enum: KriCategories), new DecisionArgument("owner_id", "integer", true)
            },
            // M102 (T659, S80 D9): archiving closes the risk, so it takes close_risk's two arguments, held as they are there.
            ["archive_risk"] = new[]
            {
                new DecisionArgument("close_reason_id", "integer", true), new DecisionArgument("accept_open_work", "boolean", true)
            },
            // M103 (T647, S80 D8): how many members must approve for a committee to accept a risk — an integer 2 to 50, the
            // server's bounds: a number of the committee's definition, never an approval. Administrator only, every write approved.
            // The mandate is the text of the act that constituted it; only its letters hold the "date" stem.
            ["create_committee"] = new[]
            {
                new DecisionArgument("required_approvals", "integer", true, CreatesItems: true),
                new DecisionArgument("mandate", "string", true, CreatesItems: true)
            },
            ["update_committee"] = new[]
            {
                new DecisionArgument("required_approvals", "integer", true), new DecisionArgument("mandate", "string", true)
            },
            // M104 (T649): where the relationship with a third party stands — one of the section's four — the person who answers
            // for it, an integer id checked against list_risk_assignees and shown by name, and the day its exit plan was last
            // reviewed, a fact of the record checked as yyyy-MM-dd and never a sign-off; every write approved.
            ["create_third_party"] = new[]
            {
                new DecisionArgument("status", "string", true, CreatesItems: true, Enum: ThirdPartyStatuses),
                new DecisionArgument("owner_id", "integer", true, CreatesItems: true),
                new DecisionArgument("exit_plan_reviewed_at", "string", true, CreatesItems: true)
            },
            ["update_third_party"] = new[]
            {
                new DecisionArgument("status", "string", true, Enum: ThirdPartyStatuses), new DecisionArgument("owner_id", "integer", true),
                new DecisionArgument("exit_plan_reviewed_at", "string", true)
            },
            // M105 (T652): the day a record's retention was last reviewed and the day it is due again — facts of the record checked
            // as yyyy-MM-dd, as exit_plan_reviewed_at is, never a sign-off; every write approved.
            ["save_data_catalogue_record"] = new[]
            {
                new DecisionArgument("retention_reviewed_at", "string", true), new DecisionArgument("retention_review_due_at", "string", true)
            },
            // M105 (T653): what a requirement is — one of the section's four kinds.
            ["create_legal_requirement"] = new[]
            {
                new DecisionArgument("kind", "string", true, CreatesItems: true, Enum: LegalRequirementKinds)
            },
            ["update_legal_requirement"] = new[] { new DecisionArgument("kind", "string", true, Enum: LegalRequirementKinds) },
            // M105 (T654): when an impact report is due for its next review, a date of the draft; its approval has no argument.
            ["create_dpia"] = new[] { new DecisionArgument("next_review_due_at", "string", true, CreatesItems: true) },
            ["update_dpia"] = new[] { new DecisionArgument("next_review_due_at", "string", true) },
            // M106 (T655): what kind of model it is — one of the section's seven — where it stands — proposed, pilot or production,
            // never retired, which is retire_ai_model's alone — and the person who answers for it, an integer id checked against
            // list_risk_assignees and shown by name; every write approved.
            ["create_ai_model"] = new[]
            {
                new DecisionArgument("kind", "string", true, CreatesItems: true, Enum: AiModelKinds),
                new DecisionArgument("status", "string", true, CreatesItems: true, Enum: AiModelStatuses),
                new DecisionArgument("owner_id", "integer", true, CreatesItems: true)
            },
            ["update_ai_model"] = new[]
            {
                new DecisionArgument("kind", "string", true, Enum: AiModelKinds), new DecisionArgument("status", "string", true, Enum: AiModelStatuses),
                new DecisionArgument("owner_id", "integer", true)
            }
        };

    /// <summary>M106 (T655): the AI models section's kinds, and the statuses its record form takes, by the names the agent sends.</summary>
    private static readonly string[] AiModelKinds =
        { "classification", "forecasting", "generative", "recommendation", "anomaly_detection", "biometric", "other" };
    private static readonly string[] AiModelStatuses = { "proposed", "pilot", "production" };

    /// <summary>M105 (T653): the Legal requirements section's kinds, by the names the agent sends.</summary>
    private static readonly string[] LegalRequirementKinds = { "law", "regulation", "contract", "internal_norm" };

    /// <summary>M104 (T649): the Third parties section's statuses, by the names the agent sends.</summary>
    private static readonly string[] ThirdPartyStatuses = { "prospective", "active", "exiting", "terminated" };

    /// <summary>M102 (T643): the KRI form's categories, by the names the agent sends.</summary>
    private static readonly string[] KriCategories = { "unavailability", "data_loss", "data_subjects", "other" };

    /// <summary>M91 (S78 D5): EditHostDialogViewModel's statuses, by the names the agent sends.</summary>
    private static readonly string[] HostStatuses =
        { "active", "under_review", "new", "awaiting_fix", "awaiting_fix_verification", "needs_fix", "ok" };

    /// <summary>M72 D1: the risk-review tools, each always confirmed and outside the write budget (T464).</summary>
    private static readonly IReadOnlySet<string> RiskReviewTools = new HashSet<string>(StringComparer.Ordinal)
    {
        "update_risk_classification", "close_risk", "set_risk_response_plan", "add_risk_techniques", "unlink_risk_techniques",
        // M77 (T498, T499): the mitigation plan and the gate tools.
        "plan_risk_mitigation", "update_risk_mitigation", "declare_risk_flag", "request_risk_review",
        // M78 (T501): the response plan tools that change an existing plan, task or incident (create_response_plan creates).
        "update_response_plan", "add_response_plan_task", "update_response_plan_task", "start_response_plan_execution",
        // M79 (T507, T508): moving and deleting an entity — always confirmed, outside the budget, as every tool above.
        "move_entity", "delete_entity",
        // M87 (S73 D3): every assessment structure write that creates nothing.
        "update_assessment", "update_assessment_question", "arrange_assessment_questions", "delete_assessment_question",
        "update_assessment_option", "delete_assessment_option",
        // T559: an entity's application links, added or removed — always confirmed, outside the budget, as move_entity.
        "link_entity_applications", "unlink_entity_applications",
        // T573 (S75 D6): an entity's responsible people, added or removed — always confirmed, outside the budget.
        "assign_entity_responsible", "unassign_entity_responsible",
        // M88 (T562, T564, S74 D2): an answer is the assessment's record — always confirmed, outside the budget.
        "answer_assessment_question", "answer_assessment_questions",
        // M89 (T576–T578, S76 D9): a risk's entity and its links — always confirmed, outside the budget.
        "set_risk_entity", "unlink_risk_from_entity", "link_risk_to_assessment_run", "unlink_risk_from_assessment_run",
        "link_risk_to_assessment_answer", "unlink_risk_from_assessment_answer", "link_risk_to_finding", "unlink_risk_from_finding",
        // M91 (T598, T599, S78 D2): a host's change and its deletion — always confirmed, outside the budget.
        "update_host", "delete_host",
        // T667, T668 (S80): the finding batches and the risk-link batches — one approval per batch, outside the budget.
        "update_findings_status", "update_findings_assignment", "add_findings_note", "link_risks_to_findings",
        "unlink_risks_from_findings",
        // M97 (T627, T628, S80): a risk's deletion and a mitigation task's cancellation — always confirmed, outside the budget.
        "delete_risk", "cancel_mitigation_task",
        // M98 (T629–T631, S80): an incident's, a response plan's and a plan task's deletion — always confirmed, outside the budget.
        "delete_incident", "delete_response_plan", "delete_response_plan_task",
        // M99 (T633, T634, S80): a person's record changed or deleted — always confirmed, outside the budget.
        "update_person", "delete_person",
        // M99 (T635, T636, S80): a finding's deletion and a change of its fields — always confirmed, outside the budget.
        "delete_finding", "update_finding_fields",
        // M100 (T638, T639, S80): an assessment's and a run's deletion — always confirmed, outside the budget.
        "delete_assessment", "delete_assessment_run",
        // M102 (T642–T646, T659, S80): the risk-level registers — always confirmed, outside the budget.
        "save_risk_correlation", "delete_risk_correlation", "update_kri", "retire_kri", "record_kri_reading", "void_kri_reading",
        "link_kri_risk", "unlink_kri_risk", "add_reassessment_event_risks", "assess_incident_backtest", "archive_risk",
        "reopen_risk_archive",
        // M103 (T647, T648, S80): a committee's change, its retirement and its members — always confirmed, outside the budget.
        "update_committee", "retire_committee", "add_committee_member", "remove_committee_member",
        // M104 (T649, T650, S80): a third party's change, its deletion and its links — always confirmed, outside the budget.
        "update_third_party", "delete_third_party", "link_third_party", "unlink_third_party",
        // M105 (T652–T654, S80): a data record's save, a requirement's change and deletion, an impact report's change, its links and
        // its retirement — always confirmed, outside the budget.
        "save_data_catalogue_record", "update_legal_requirement", "delete_legal_requirement", "update_dpia", "link_dpia", "unlink_dpia",
        "retire_dpia",
        // M106 (T655, T656, S80): an AI model's change, its data, its retirement, its readings and its risk links — always
        // confirmed, outside the budget.
        "update_ai_model", "set_ai_model_data", "retire_ai_model", "record_ai_model_reading", "void_ai_model_reading",
        "link_ai_model_risk", "unlink_ai_model_risk",
        // M108 (T660–T663, S80): a document's, an evidence file's and a timeline entry's deletion, an entry's correction and a
        // declaration taken back — always confirmed, outside the budget.
        "delete_entity_document", "delete_assessment_evidence", "update_incident_timeline_entry", "delete_incident_timeline_entry",
        "retract_risk_flag"
    };

    /// <summary>
    /// M79 review: every argument a schema declares, nested ones included — an array of objects names its items' arguments
    /// as <c>name[].argument</c>, an object its own as <c>name.argument</c> — so none escapes the screen below.
    /// </summary>
    private static List<(string Path, JsonObject Schema)> ArgumentPaths(JsonObject schema, string prefix = "")
    {
        var paths = new List<(string, JsonObject)>();
        foreach (var (name, node) in schema["properties"] as JsonObject ?? new JsonObject())
        {
            if (node is not JsonObject property) continue;
            paths.Add((prefix + name, property));
            if (property["items"] is JsonObject items && items["properties"] is JsonObject)
                paths.AddRange(ArgumentPaths(items, prefix + name + "[]."));
            if (property["properties"] is JsonObject) paths.AddRange(ArgumentPaths(property, prefix + name + "."));
        }
        return paths;
    }

    /// <summary>The arguments left to screen once <paramref name="allowlist"/> vouched for the tool's own exceptions.</summary>
    private static List<string> AfterAllowlist(IAgentTool tool, IReadOnlyDictionary<string, DecisionArgument[]> allowlist)
    {
        var properties = ArgumentPaths(tool.InputSchema()).ToDictionary(p => p.Path, p => p.Schema, StringComparer.Ordinal);
        var arguments = properties.Keys.ToList();
        if (!allowlist.TryGetValue(tool.Name, out var entries)) return arguments;
        var edit = Assert.IsAssignableFrom<IAgentEditTool>(tool);
        foreach (var entry in entries)
        {
            var schema = Assert.IsType<JsonObject>(properties.GetValueOrDefault(entry.Argument)); // an argument the tool has
            Assert.Equal(entry.Type, (string?)schema["type"]);
            if (entry.Enum is not null) Assert.Equal(entry.Enum, schema["enum"]!.AsArray().Select(v => (string)v!));
            if (entry.AlwaysConfirms) Assert.True(edit.AlwaysConfirms, $"{tool.Name}.{entry.Argument} needs AlwaysConfirms");
            if (entry.CreatesItems) Assert.True(edit.CreatesItems, $"{tool.Name}.{entry.Argument} needs CreatesItems");
            arguments.Remove(entry.Argument);
        }
        return arguments;
    }

    private static List<string> Forbidden(IEnumerable<string> arguments) =>
        arguments.Where(a => ForbiddenArgumentStems.Any(stem => a.Contains(stem, StringComparison.Ordinal))
                             || AgentSecretNames.IsCredentialLike(a)).ToList();

    [Theory]
    [MemberData(nameof(EditTools))]
    public void TestNoEditToolTakesAnArgumentThatCarriesADecisionOrACredential(string name)
    {
        var tool = Catalog().Single(t => t.Name == name);

        var forbidden = Forbidden(AfterAllowlist(tool, DecisionArguments));

        Assert.True(forbidden.Count == 0, $"{name} takes {string.Join(", ", forbidden)}");
    }

    [Fact]
    public void TestTheDecisionArgumentScreenDescendsIntoArraysOfObjects()
    {
        // M79 review: a forbidden argument inside a batch's items is caught like one at the top level.
        var schema = AgentSchema.Object(("items", new JsonObject
        {
            ["type"] = "array",
            ["items"] = AgentSchema.Object(AgentSchema.Id("owner_id", "x"), AgentSchema.Text("name", 10, "x"))
        }, true), ("filter", AgentSchema.Object(AgentSchema.Id("status_id", "x")), false));
        Assert.Equal(new[] { "items[].owner_id", "filter.status_id" }, Forbidden(ArgumentPaths(schema).Select(p => p.Path)));

        // create_entities' nested parent arguments are screened, and pass only through their allowlist entries.
        var batch = Catalog().Single(t => t.Name == "create_entities");
        Assert.Equal(new[] { "items[].parent_id", "items[].parent_ref" }, Forbidden(ArgumentPaths(batch.InputSchema()).Select(p => p.Path)));
        Assert.Empty(Forbidden(AfterAllowlist(batch, DecisionArguments)));
    }

    [Fact]
    public void TestTheDecisionArgumentAllowlistFixesTheTypeAndRequiresTheDeclaration()
    {
        // The rule the M72 review tools are held to, proved on a fixture until they exist (F5).
        var allowlist = new Dictionary<string, DecisionArgument[]>(StringComparer.Ordinal)
        {
            ["review_fixture"] = new[] { new DecisionArgument("owner_id", "integer", true) }
        };
        static IAgentEditTool Fixture(string type, bool alwaysConfirms, params string[] extra) => new AgentEditTool(
            "review_fixture", "fixture", AgentToolPermission.Claim(StubTool.StubPermission),
            AgentSchema.Object(new[] { AgentSchema.Id("risk_id", "The risk."), ("owner_id", new JsonObject { ["type"] = type }, false) }
                .Concat(extra.Select(e => (e, new JsonObject { ["type"] = "integer" }, false))).ToArray()),
            (_, _, _) => throw new InvalidOperationException("never prepared here"), alwaysConfirms: alwaysConfirms);

        Assert.Empty(Forbidden(AfterAllowlist(Fixture("integer", true), allowlist)));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AfterAllowlist(Fixture("string", true), allowlist));  // type not fixed
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AfterAllowlist(Fixture("integer", false), allowlist)); // not confirmed
        Assert.Equal(new[] { "manager_id" }, Forbidden(AfterAllowlist(Fixture("integer", true, "manager_id"), allowlist)));
        Assert.Equal(new[] { "owner_id" }, Forbidden(AfterAllowlist(Fixture("integer", true), DecisionArguments)));
        // What such a tool declares: every write confirmed, and none of them spends the write budget.
        Assert.True(Fixture("integer", true).AlwaysConfirms);
        Assert.False(Fixture("integer", true).CountsTowardsWriteBudget);
        Assert.True(Fixture("integer", false).CountsTowardsWriteBudget);
    }

    [Fact]
    public void TestEveryRiskReviewToolAlwaysConfirmsAndIsOutsideTheBudget()
    {
        var edits = Catalog().OfType<IAgentEditTool>().ToList();

        // The set is fixed by name: exactly the edit tools that always confirm without creating anything.
        Assert.Equal(RiskReviewTools.OrderBy(n => n, StringComparer.Ordinal),
            edits.Where(t => t.AlwaysConfirms && !t.CreatesItems).Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal));
        foreach (var name in RiskReviewTools)
        {
            var tool = edits.Single(t => t.Name == name);
            Assert.True(tool.AlwaysConfirms && AgentToolInventory.Reviewed[name].AlwaysConfirms, name);
            Assert.False(tool.CountsTowardsWriteBudget, name);
            Assert.EndsWith(" and not the third line", tool.Permission.Description);
        }
        Assert.All(DecisionArguments.Where(p => RiskReviewTools.Contains(p.Key)).SelectMany(p => p.Value),
            e => Assert.True(e.AlwaysConfirms, e.Argument));
        // The inventory pins AlwaysConfirms for every tool; a creation confirms and still counts; every other edit counts.
        foreach (var tool in Catalog())
        {
            var edit = tool as IAgentEditTool;
            Assert.True(AgentToolInventory.Reviewed[tool.Name].AlwaysConfirms == (edit?.AlwaysConfirms ?? false), tool.Name);
            if (edit is null) continue;
            Assert.True(edit.CountsTowardsWriteBudget == (!edit.AlwaysConfirms || edit.CreatesItems), tool.Name);
            if (edit.CreatesItems) Assert.True(edit.AlwaysConfirms && edit.CountsTowardsWriteBudget, tool.Name);
        }
    }

    [Fact]
    public void TestTheReviewListsAreReadToolsAndThePeopleListIsNeverTheThirdLines()
    {
        // M72: where the review tools take their values from. Reads, at the risk module's rule (stricter than the routes,
        // which admit any valid user); the people list also refuses the third line, which can set no owner or manager.
        var catalog = Catalog();
        var people = catalog.Single(t => t.Name == "list_risk_assignees");
        var options = catalog.Single(t => t.Name == "list_risk_review_options");

        Assert.False(people.RequiresEdit || people is IAgentEditTool);
        Assert.False(options.RequiresEdit || options is IAgentEditTool);
        Assert.Equal("role Administrator or permission riskmanagement and not the third line", people.Permission.Description);
        Assert.Equal("role Administrator or permission riskmanagement", options.Permission.Description);
        // The people list takes a name to search and nothing else: no paging through the whole directory.
        Assert.Equal(new[] { "query" }, people.InputSchema()["properties"]!.AsObject().Select(p => p.Key));
        Assert.Empty(options.InputSchema()["properties"]!.AsObject());
    }

    [Fact]
    public void TestTheTechniqueToolsTakeIdsAndTheirOwnVersionOnly()
    {
        // M72: the writes take a risk, its techniques_version and 1 to 5 ids — never a name (the catalogue's wins), never the
        // risk's 'version' (it does not cover techniques, D3); the reads mirror their routes exactly.
        foreach (var name in new[] { "add_risk_techniques", "unlink_risk_techniques" })
        {
            var tool = Assert.IsAssignableFrom<IAgentEditTool>(Catalog().Single(t => t.Name == name));
            var schema = tool.InputSchema();
            var properties = schema["properties"]!.AsObject();
            Assert.Equal(new[] { "risk_id", "technique_ids", "techniques_version" },
                properties.Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal));
            Assert.Equal(new[] { "risk_id", "technique_ids", "techniques_version" },
                schema["required"]!.AsArray().Select(r => (string)r!).OrderBy(k => k, StringComparer.Ordinal));
            var ids = properties["technique_ids"]!.AsObject();
            Assert.Equal((1, 5), ((int)ids["minItems"]!, (int)ids["maxItems"]!));
            Assert.Equal(("string", 16), ((string?)ids["items"]!["type"], (int)ids["items"]!["maxLength"]!));
            Assert.True(tool.AlwaysConfirms && !tool.CreatesItems && !tool.CountsTowardsWriteBudget, name);
            Assert.Equal("role Administrator or permission riskmanagement and claim submit_risks and not the third line",
                tool.Permission.Description);
        }

        var risk = Catalog().Single(t => t.Name == "get_risk_techniques");
        var search = Catalog().Single(t => t.Name == "search_attack_techniques");
        Assert.False(risk.RequiresEdit || risk is IAgentEditTool || search.RequiresEdit || search is IAgentEditTool);
        Assert.Equal("role Administrator or permission riskmanagement", risk.Permission.Description); // RequireRiskmanagement
        Assert.Equal("signed-in user", search.Permission.Description);                                 // RequireValidUser
        Assert.Equal(new[] { "risk_id" }, risk.InputSchema()["properties"]!.AsObject().Select(p => p.Key));
        var query = search.InputSchema()["properties"]!["query"]!.AsObject();
        Assert.Equal(64, (int)query["maxLength"]!);
        Assert.Equal(50, (int)search.InputSchema()["properties"]!["page_size"]!["maximum"]!);
    }

    [Fact]
    public void TestTheMitigationAndGateToolsTakeExactlyTheirArgumentsAndMirrorTheirRoutes()
    {
        // M77: each schema is pinned whole, so an owner, a status, a team, a withdrawal or an override can never be added
        // to one quietly; and each rule is the AND of the routes the tool calls (S67 tool table).
        var catalog = Catalog();
        string[] Properties(string name) => catalog.Single(t => t.Name == name).InputSchema()["properties"]!.AsObject()
            .Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        string Rule(string name) => catalog.Single(t => t.Name == name).Permission.Description;
        var mitigationFields = new[]
        {
            "cost_id", "current_solution", "effort_id", "percent_complete", "planning_date", "risk_id", "security_recommendations",
            "security_requirements", "strategy_id", "version"
        };

        Assert.Equal(mitigationFields, Properties("plan_risk_mitigation"));
        Assert.Equal(mitigationFields, Properties("update_risk_mitigation"));
        Assert.Equal(new[] { "flag", "flags_version", "reason", "risk_id" }, Properties("declare_risk_flag"));
        Assert.Equal(new[] { "flag", "flags_version", "reason", "risk_id" }, Properties("retract_risk_flag")); // M108 (T663)
        Assert.Equal(new[] { "reason", "risk_id", "version" }, Properties("request_risk_review"));
        Assert.Equal(new[] { "risk_id" }, Properties("get_risk_flags"));
        Assert.Empty(Properties("list_risk_mitigation_options"));
        // S67 D4: progress lowers the residual the appetite gates read. A plan declares only 0; an update declares 0 to 100
        // but the tool refuses anything above the current value (AgentEditToolTest.TestUpdateRiskMitigationMayKeepOrLower…).
        int Maximum(string name) => (int)catalog.Single(t => t.Name == name).InputSchema()["properties"]!["percent_complete"]!["maximum"]!;
        Assert.Equal(0, Maximum("plan_risk_mitigation"));
        Assert.Equal(100, Maximum("update_risk_mitigation"));
        Assert.Contains("never raise", (string?)catalog.Single(t => t.Name == "update_risk_mitigation").InputSchema()
            ["properties"]!["percent_complete"]!["description"]);

        Assert.Equal("role Administrator or permission riskmanagement and role Administrator or permission plan_mitigations " +
                     "and not the third line", Rule("plan_risk_mitigation"));            // + POST /Mitigations (RequirePlanMitigations)
        Assert.Equal("role Administrator or permission riskmanagement and role Administrator or any of accept_mitigation, " +
                     "plan_mitigations and not the third line", Rule("update_risk_mitigation")); // + PUT /Mitigations/{id} (RequireMitigation)
        Assert.Equal("role Administrator or any of accept_mitigation, plan_mitigations", Rule("list_risk_mitigation_options"));
        Assert.Equal("role Administrator or permission riskmanagement and not the third line", Rule("declare_risk_flag"));
        // M108 (T663): the declaring rule AND the withdrawal route's own (RequireMgmtReviewAccess).
        Assert.Equal("role Administrator or permission riskmanagement and any of " + string.Join(", ", AgentReadToolCatalog.ReviewPermissions) +
                     " and not the third line", Rule("retract_risk_flag"));
        Assert.Equal("role Administrator or permission riskmanagement and not the third line", Rule("request_risk_review"));
        Assert.Equal("role Administrator or permission riskmanagement", Rule("get_risk_flags"));
        Assert.False(catalog.Single(t => t.Name == "get_risk_flags").RequiresEdit);
        Assert.False(catalog.Single(t => t.Name == "list_risk_mitigation_options").RequiresEdit);
    }

    [Fact]
    public void TestNoToolReachesARouteThatLowersAGate()
    {
        // M77 (S67 guardrail 1): no tool is named for re-deriving the flags, recording a decision or clearing a review request —
        // routes that lower or settle a gate — and none of the gate tools' names reads as anything but raising or reading.
        // M108 (T663) reaches the withdrawal route for the flags no gate rests on, and only for those: retract_risk_flag.
        var names = AgentToolInventory.Reviewed.Keys.ToList();
        foreach (var stem in new[] { "withdraw", "refresh", "rederive", "decision", "decide", "clear", "acknowledge", "waive", "lift" })
            Assert.DoesNotContain(names, n => n.Contains(stem, StringComparison.Ordinal));
        Assert.Contains("declare_risk_flag", names);
        Assert.Contains("request_risk_review", names);
        // M108 (T663): the flags it takes back are named one by one, and none is a Gate A condition (1, 2, 3, 12) or the flag the
        // classification policy withholds by (5). AgentEditToolTest runs every code; a flag added to the catalogue is not here
        // until someone puts it here.
        Assert.Equal(new[] { "retract_risk_flag" }, names.Where(n => n.Contains("retract", StringComparison.Ordinal)));
        Assert.Equal(new[] { 4, 6, 7, 8, 9, 10, 11 }, AgentRiskFlagTools.RetractableFlags.Select(c => (int)c).OrderBy(c => c));
        Assert.DoesNotContain(AgentRiskFlagTools.RetractableFlags, c => Model.RiskFlags.RiskFlagCatalogue.Find(c)!.NonDiscretionary);
        Assert.DoesNotContain(RiskFlagCode.SensitiveData, AgentRiskFlagTools.RetractableFlags);
        // M102 (S80 D5, D9): the archive has a tool to make it and one to undo it, and none for its quarterly review.
        Assert.Equal(new[] { "archive_risk", "list_risk_archives", "reopen_risk_archive" },
            names.Where(n => n.Contains("archive", StringComparison.Ordinal)).OrderBy(n => n, StringComparer.Ordinal));
        // M103 (S80 D5, O5): a committee is constituted, changed and retired and its members change; no tool votes in one, and none
        // opens or withdraws what it decides ("decision" and "withdraw" above).
        Assert.Equal(new[] { "add_committee_member", "create_committee", "get_committee", "list_committees", "remove_committee_member",
                "retire_committee", "update_committee" },
            names.Where(n => n.Contains("committee", StringComparison.Ordinal)).OrderBy(n => n, StringComparer.Ordinal));
        Assert.DoesNotContain(names, n => n.Contains("vote", StringComparison.Ordinal) || n.Contains("ballot", StringComparison.Ordinal));
        // M104 (T651, S80 O5): a third party's record and links have tools; its assessments, their answers, its bills of materials and
        // its declarations have none, not even a read.
        Assert.Equal(new[] { "create_third_party", "delete_third_party", "get_third_party", "link_third_party", "list_third_parties",
                "unlink_third_party", "update_third_party" },
            names.Where(n => n.Contains("third_part", StringComparison.Ordinal)).OrderBy(n => n, StringComparer.Ordinal));
        foreach (var stem in new[] { "hecvat", "sbom", "bill_of_materials", "subprocessor", "data_location" })
            Assert.DoesNotContain(names, n => n.Contains(stem, StringComparison.Ordinal));
        // M105 (T652–T654, S80 D5, D8): a data record is saved and never deleted; an impact report is drafted, linked and retired, and
        // no tool of any kind is named for an approval.
        Assert.Equal(new[] { "create_dpia", "create_legal_requirement", "delete_legal_requirement", "get_data_record", "get_dpia", "link_dpia",
                "list_data_records", "list_dpias", "list_legal_requirements", "retire_dpia", "save_data_catalogue_record", "unlink_dpia",
                "update_dpia", "update_legal_requirement" },
            names.Where(n => n.Contains("dpia", StringComparison.Ordinal) || n.Contains("legal_requirement", StringComparison.Ordinal)
                             || n.Contains("data_record", StringComparison.Ordinal) || n.Contains("catalogue", StringComparison.Ordinal))
                .OrderBy(n => n, StringComparer.Ordinal));
        Assert.DoesNotContain(names, n => n.Contains("approv", StringComparison.Ordinal));
        // M106 (T655, T656, S80 D8, O5): an AI model is retired and never deleted, its readings are recorded and voided and never
        // edited, and no tool is named for an override (TestNoToolOverridesAnAiModelReading runs every one of them).
        Assert.Equal(new[] { "create_ai_model", "get_ai_model", "link_ai_model_risk", "list_ai_models", "record_ai_model_reading",
                "retire_ai_model", "set_ai_model_data", "unlink_ai_model_risk", "update_ai_model", "void_ai_model_reading" },
            names.Where(n => n.Contains("ai_model", StringComparison.Ordinal)).OrderBy(n => n, StringComparer.Ordinal));
        Assert.DoesNotContain(names, n => n.Contains("overrid", StringComparison.Ordinal));
    }

    [Fact]
    public void TestTheRegisterToolsTakeExactlyTheirArgumentsAndMirrorTheirRoutes()
    {
        // M102–M106 (T642–T656, T659, S80 D4, D8, D9): each schema pinned whole, required arguments included, so a state, a sign-off or
        // the clearing of a field can never be added quietly; each rule the AND of the routes the tool calls.
        const string submit = "role Administrator or permission riskmanagement and claim submit_risks and not the third line";
        const string define = "role Administrator or permission riskmanagement and role Admin or Administrator and not the third line";
        const string close = "role Administrator or permission riskmanagement and permission close_risks and not the third line";
        const string manage = "permission third_party_manage and not the third line";
        const string catalogue = "permission data_catalogue_manage and not the third line";
        const string record = "data_categories data_subjects entity_id international_transfer involves_minors large_volume locations notes " +
                              "personal_data purposes retention_basis retention_period_months retention_requirement_id retention_review_due_at " +
                              "retention_reviewed_at retention_trigger strategic_research transfer_mechanism version";
        const string requirement = "code description kind reference third_party_id title";
        const string models = "permission ai_governance_manage and not the third line";
        const string modelRisks = "role Administrator or permission riskmanagement and " + models;
        const string model = "entity_id human_oversight kind max_evaluation_age_days model_version model_version_since name notes owner_id " +
                             "purpose risk_tier source status third_party_id";
        const string report = "document_reference next_review_due_at performed_at residual_risk summary title";
        const string supplier = "audit_clause_reference contract_end contract_reference contract_start contracted_rpo_minutes " +
                                "contracted_rto_minutes country data_portability description entity_id exit_plan exit_plan_reviewed_at " +
                                "exit_plan_tested_at is_cloud_provider is_identity_provider legal_name name owner_id " +
                                "processes_personal_data right_to_audit sla_availability_percent status vulnerability_fix_days website";
        const string definition = "category description direction entity_id max_reading_age_days name owner_id source tolerance_rationale " +
                                  "tolerance_threshold unit warning_threshold";
        var expected = new (string Tool, string Arguments, string Required, string Rule, Type Result)[]
        {
            ("save_risk_correlation", "coefficient rationale risk_a_id risk_b_id version", "risk_a_id risk_b_id", submit, typeof(AgentEditResult)),
            ("delete_risk_correlation", "correlation_id expected_dependant_count version", "correlation_id expected_dependant_count version",
                submit, typeof(AgentEditResult)),
            ("create_kri", definition, "category direction name source tolerance_rationale tolerance_threshold unit", define, typeof(AgentEditResult)),
            ("update_kri", definition + " kri_id version", "kri_id version", define, typeof(AgentEditResult)),
            ("retire_kri", "expected_dependant_count kri_id version", "expected_dependant_count kri_id version", define, typeof(AgentEditResult)),
            ("record_kri_reading", "kri_id note observed_at value version", "kri_id observed_at value version", submit, typeof(AgentKriReadingResult)),
            ("void_kri_reading", "kri_id reading_id reason version", "kri_id reading_id reason version", submit, typeof(AgentKriReadingResult)),
            ("link_kri_risk", "kri_id risk_id", "kri_id risk_id", submit, typeof(AgentRiskLinkResult)),
            ("unlink_kri_risk", "kri_id risk_id", "kri_id risk_id", submit, typeof(AgentRiskLinkResult)),
            ("declare_reassessment_event", "description incident_id occurred_at risk_ids title trigger_type",
                "occurred_at risk_ids title trigger_type", submit, typeof(AgentReassessmentResult)),
            ("add_reassessment_event_risks", "event_id risk_ids version", "event_id risk_ids version", submit, typeof(AgentReassessmentResult)),
            ("assess_incident_backtest", "incident_id no_corresponding_scenario note risk_ids version", "incident_id version", submit,
                typeof(AgentEditResult)),
            ("archive_risk", "accept_open_work close_reason_id conditions justification risk_id version",
                "close_reason_id conditions justification risk_id version", close, typeof(AgentEditResult)),
            ("reopen_risk_archive", "reason risk_id version", "reason risk_id version", close, typeof(AgentEditResult)),
            // M103: no argument carries a vote, a decision, a state or a secretary.
            ("create_committee", "entity_id mandate name required_approvals", "name required_approvals", define, typeof(AgentEditResult)),
            ("update_committee", "committee_id entity_id mandate name required_approvals version", "committee_id version", define,
                typeof(AgentEditResult)),
            ("retire_committee", "committee_id expected_dependant_count version", "committee_id expected_dependant_count version", define,
                typeof(AgentEditResult)),
            ("add_committee_member", "committee_id user_id version", "committee_id user_id version", define, typeof(AgentCommitteeMemberResult)),
            ("remove_committee_member", "committee_id user_id version", "committee_id user_id version", define, typeof(AgentCommitteeMemberResult)),
            // M104: no argument carries a tax id, an assessment, a bill of materials, a declaration or a risk.
            ("create_third_party", supplier, "name", manage, typeof(AgentEditResult)),
            ("update_third_party", supplier + " third_party_id version", "third_party_id version", manage, typeof(AgentEditResult)),
            ("delete_third_party", "expected_dependant_count third_party_id version", "expected_dependant_count third_party_id version", manage,
                typeof(AgentEditResult)),
            ("link_third_party", "description entity_id third_party_id version", "entity_id third_party_id version", manage,
                typeof(AgentThirdPartyLinkResult)),
            ("unlink_third_party", "entity_id third_party_id version", "entity_id third_party_id version", manage, typeof(AgentThirdPartyLinkResult)),
            // M105: no argument carries a status, an approval or an approver.
            ("save_data_catalogue_record", record, "entity_id version", catalogue, typeof(AgentEditResult)),
            ("create_legal_requirement", requirement, "code kind title", catalogue, typeof(AgentEditResult)),
            ("update_legal_requirement", requirement + " requirement_id version", "requirement_id version", catalogue, typeof(AgentEditResult)),
            ("delete_legal_requirement", "expected_dependant_count requirement_id version", "expected_dependant_count requirement_id version",
                catalogue, typeof(AgentEditResult)),
            ("create_dpia", report, "title", catalogue, typeof(AgentEditResult)),
            ("update_dpia", report + " dpia_id version", "dpia_id version", catalogue, typeof(AgentEditResult)),
            ("link_dpia", "dpia_id entity_id version", "dpia_id entity_id version", catalogue, typeof(AgentDpiaLinkResult)),
            ("unlink_dpia", "dpia_id entity_id version", "dpia_id entity_id version", catalogue, typeof(AgentDpiaLinkResult)),
            ("retire_dpia", "dpia_id expected_dependant_count reason version", "dpia_id expected_dependant_count reason version", catalogue,
                typeof(AgentEditResult)),
            // M106: no argument carries a model's output, a person's decision against it, or the rate computed from them.
            ("create_ai_model", model, "kind max_evaluation_age_days model_version name purpose source", models, typeof(AgentEditResult)),
            ("update_ai_model", model + " model_id version", "model_id version", models, typeof(AgentEditResult)),
            ("set_ai_model_data", "data model_id version", "data model_id version", models, typeof(AgentEditResult)),
            ("retire_ai_model", "expected_dependant_count model_id reason version", "expected_dependant_count model_id reason version", models,
                typeof(AgentEditResult)),
            ("record_ai_model_reading", "evidence_reference measured_at method metric model_id period_end period_start sample_size value version",
                "metric model_id version", models, typeof(AgentAiModelReadingResult)),
            ("void_ai_model_reading", "model_id reading_id reason version", "model_id reading_id reason version", models,
                typeof(AgentAiModelReadingResult)),
            ("link_ai_model_risk", "model_id note risk_id version", "model_id risk_id version", modelRisks, typeof(AgentAiModelRiskLinkResult)),
            ("unlink_ai_model_risk", "model_id risk_id version", "model_id risk_id version", modelRisks, typeof(AgentAiModelRiskLinkResult))
        };

        static string[] Names(string text) => text.Split(' ').OrderBy(n => n, StringComparer.Ordinal).ToArray();
        foreach (var (name, arguments, required, rule, result) in expected)
        {
            var tool = Assert.IsAssignableFrom<IAgentEditTool>(Catalog().Single(t => t.Name == name));
            var schema = tool.InputSchema();
            Assert.Equal(Names(arguments), schema["properties"]!.AsObject().Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal));
            Assert.Equal(Names(required), schema["required"]!.AsArray().Select(n => (string)n!).OrderBy(k => k, StringComparer.Ordinal));
            Assert.Equal((name, rule), (name, tool.Permission.Description));
            Assert.Equal(result, tool.ResultType);
            // S80 D8: an indicator's definition and a committee are an administrator's, whatever permission a user holds; nothing
            // else here is.
            Assert.Equal((name, name is "create_kri" or "update_kri" or "retire_kri" || name.Contains("committee", StringComparison.Ordinal)),
                (name, tool.Permission.RequiresAdministrator));
        }
        // The approvals a committee asks for: two at least, since one would be an individual's (S50 §4.5).
        foreach (var name in new[] { "create_committee", "update_committee" })
        {
            var approvals = Catalog().Single(t => t.Name == name).InputSchema()["properties"]!["required_approvals"]!;
            Assert.Equal((2, 50), ((int)approvals["minimum"]!, (int)approvals["maximum"]!));
        }
        // An archive's reopening conditions: a trigger type of NetRisk's list and a description, 1 to 6 of them.
        var conditions = Catalog().Single(t => t.Name == "archive_risk").InputSchema()["properties"]!["conditions"]!;
        Assert.Equal((1, 6), ((int)conditions["minItems"]!, (int)conditions["maxItems"]!));
        Assert.Equal(new[] { "description", "trigger_type" }, conditions["items"]!["properties"]!.AsObject().Select(p => p.Key).OrderBy(k => k));
        // The results name ids, states and counts only: no name, subject, reason or note (S80 D3).
        Assert.Equal(new[] { "KriId", "LastReadingBreached", "LatestValue", "OpenBreachEventId", "Outcome", "ReadingId", "State", "Version" },
            typeof(AgentKriReadingResult).GetProperties().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal(new[] { "AlreadyTriggeredRiskIds", "EventId", "Outcome", "ReassessedRiskIds", "ReopenedRiskIds", "SkippedClosedRiskIds",
            "TriggerType", "Version" }, typeof(AgentReassessmentResult).GetProperties().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal(new[] { "CommitteeId", "MemberCount", "Outcome", "UserId", "Version" },
            typeof(AgentCommitteeMemberResult).GetProperties().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal(new[] { "EntityId", "Outcome", "ThirdPartyId", "Version" },
            typeof(AgentThirdPartyLinkResult).GetProperties().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal(new[] { "DpiaId", "EntityId", "Outcome", "Version" },
            typeof(AgentDpiaLinkResult).GetProperties().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal(new[] { "EvaluationState", "Metric", "ModelId", "Outcome", "ReadingId", "Value", "Version" },
            typeof(AgentAiModelReadingResult).GetProperties().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal(new[] { "ModelId", "Outcome", "RiskId", "Version" },
            typeof(AgentAiModelRiskLinkResult).GetProperties().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal));
        // The data an AI model uses: up to 100 uses, none being a declaration too, each a record and how it is used.
        var uses = Catalog().Single(t => t.Name == "set_ai_model_data").InputSchema()["properties"]!["data"]!;
        Assert.Equal((0, 100), ((int)uses["minItems"]!, (int)uses["maxItems"]!));
        Assert.Equal(new[] { "entity_id", "usage" }, uses["items"]!["properties"]!.AsObject().Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal(new[] { "entity_id", "usage" }, uses["items"]!["required"]!.AsArray().Select(n => (string)n!).OrderBy(k => k, StringComparer.Ordinal));
        // A data record's two lists: each item pinned whole too, with what it must carry.
        var lists = Catalog().Single(t => t.Name == "save_data_catalogue_record").InputSchema()["properties"]!;
        foreach (var (list, item, needed) in new[]
                 {
                     ("purposes", "basis_reference legal_basis legal_requirement_id purpose", "purpose"),
                     ("locations", "country purpose region", "country purpose")
                 })
        {
            Assert.Equal((1, 50), ((int)lists[list]!["minItems"]!, (int)lists[list]!["maxItems"]!));
            Assert.Equal(Names(item), lists[list]!["items"]!["properties"]!.AsObject().Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal));
            Assert.Equal(Names(needed), lists[list]!["items"]!["required"]!.AsArray().Select(n => (string)n!).OrderBy(k => k, StringComparer.Ordinal));
        }
    }

    /// <summary>Client calls that remove a row, by the ClientServices method's name.</summary>
    private static readonly string[] DeletingVerbs = { "Delete", "Remove", "Unlink", "Reopen", "Clean", "Purge", "Drop" };

    /// <summary>
    /// T626 (S80 D1, D6): the tools allowed to delete a record, each with the one deleting call it makes. A plan declared a
    /// deletion comes from these alone; each milestone that adds a delete tool names it here, on purpose. The CRUD matrix
    /// (<see cref="AgentCrudCoverageTest"/>) requires its delete column to be exactly these.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> AllowedDeleters = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // M87 (T553): a question and an option of an assessment.
        ["delete_assessment_option"] = nameof(IAssessmentsService.DeleteOptionAsync),
        ["delete_assessment_question"] = nameof(IAssessmentsService.DeleteQuestionAsync),
        // M79 (T508): an entity, with the descendants the user is shown.
        ["delete_entity"] = nameof(IEntitiesService.DeleteAsync),
        // M91 (T599), on the deletion contract since T625: one host.
        ["delete_host"] = nameof(IHostsService.DeleteHostAsync),
        // M97 (T627), on the deletion contract: one risk, through the awaited call (never the retrying DeleteRisk).
        ["delete_risk"] = nameof(IRisksService.DeleteRiskAsync),
        // M98 (T629–T631), on the deletion contract: one incident, one response plan, one task of a plan.
        ["delete_incident"] = nameof(IIncidentsService.DeleteAsync),
        ["delete_response_plan"] = nameof(IIncidentResponsePlansService.DeleteAsync),
        ["delete_response_plan_task"] = nameof(IIncidentResponsePlansService.DeleteTaskAsync),
        // M99 (T634), on the deletion contract: one person's record, through the Entities screen's delete — never IUsersService.
        ["delete_person"] = nameof(IEntitiesService.DeleteAsync),
        // M99 (T635), on the deletion contract: one finding no import keeps, through the awaited call.
        ["delete_finding"] = nameof(IVulnerabilitiesService.DeleteAsync),
        // M100 (T638, T639), on the deletion contract: one assessment (one transaction server side) and one run of one.
        ["delete_assessment"] = nameof(IAssessmentsService.DeleteAssessmentAsync),
        ["delete_assessment_run"] = nameof(IAssessmentsService.DeleteRunAsync),
        // M102 (T642), on the deletion contract: one correlation; retire_kri deletes no row (D8) and reopen_risk_archive is a
        // reopening, so neither is here. M103: nor is retire_committee (D8), nor remove_committee_member, whose row is an
        // association between a committee and a person — both stay, and the person can be added again.
        ["delete_risk_correlation"] = nameof(ITailRiskService.DeleteCorrelationAsync),
        // M104 (T649), on the deletion contract: one third party that is not in use. unlink_third_party removes an association.
        ["delete_third_party"] = nameof(IThirdPartiesService.DeleteAsync),
        // M105 (T653), on the deletion contract: one legal requirement nothing cites. retire_dpia deletes no row (D8), and
        // unlink_dpia removes an association. M106 (T655, T656): nor does retire_ai_model delete a row (D8), nor
        // void_ai_model_reading, and unlink_ai_model_risk removes an association, so M106 adds none.
        ["delete_legal_requirement"] = nameof(IDataCatalogueService.DeleteRequirementAsync),
        // M108 (T660–T662), on the deletion contract: one document of a process, one evidence file of an answer, one timeline
        // entry its author wrote. retract_risk_flag deletes no row: the flag's row keeps the reason and who withdrew it.
        ["delete_entity_document"] = nameof(IAgentEntityDocumentStore.DeleteAsync),
        ["delete_assessment_evidence"] = nameof(IAssessmentEvidenceService.DeleteEvidenceAsync),
        ["delete_incident_timeline_entry"] = nameof(IIncidentsService.DeleteTimelineEntryAsync)
    };

    [Fact]
    public async Task TestOnlyTheUnlinkToolsDeleteAnyRow()
    {
        // M72: every edit tool run once with its arguments (and set_risk_response_plan once more with clear), approved on
        // screen. A row goes only through unlink_risk_techniques (a technique link) and set_risk_response_plan with clear
        // (the plan link): both associations, not records. update_* and close_risk remove nothing. M78 (T501): and
        // update_response_plan_task once more unlinking a dependency (an association between two tasks of one plan).
        // T559 and T573: unlink_entity_applications and unassign_entity_responsible remove a reference row through the
        // Entities screen's PUT (SaveEntityAsync, every other row sent back as stored), never a deleting call, so they are
        // not on the list; what each sends is pinned by its own suite.
        var removals = new List<string>();
        var declaredDeletions = new List<string>();
        var runs = new AgentEditFixtures().Catalog().Select(t => (t.Name, Variant: ""))
            .Append(("set_risk_response_plan", Variant: "clear")).Append(("update_response_plan_task", Variant: "unlink")).ToList();
        foreach (var (tool, variant) in runs)
        {
            var f = new AgentEditFixtures();
            f.Risk.IncidentResponsePlanId = variant == "clear" ? 1 : null;
            var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) });
            var answer = await rig.CallAsync(tool, variant switch
            {
                "clear" => new JsonObject { ["risk_id"] = 1, ["version"] = f.RiskVersion(f.Risk), ["clear"] = true },
                "unlink" => new JsonObject
                {
                    ["plan_id"] = 1, ["task_id"] = 12, ["version"] = f.TaskVersion(12), ["unlink_depends_on_task_ids"] = new JsonArray(11)
                },
                _ => f.ArgumentsFor(tool)
            });
            Assert.False(answer.IsError, tool + ": " + answer.Body);

            var services = new object[]
            {
                f.Risks, f.Findings, f.TeamsService, f.Incidents, f.Assessments, f.Entities, f.Hosts, f.Mitigations, f.Plans,
                f.Users, f.RiskFlags, f.Signals,
                f.Documents, f.Evidence, // M108 (T660, T661): each deleted by one tool, never by the attach tools
                f.Governance, // M97 (T628): a mitigation task is cancelled, never deleted
                f.Register.TailRisk, f.Register.Monitoring, f.Register.DecisionCycle, // M102: the risk-level registers
                f.Register.ThirdParties, // M104
                f.Register.DataCatalogue, // M105
                f.Register.AiModels // M106
            };
            removals.AddRange(services.SelectMany(s => s.ReceivedCalls()).Select(c => c.GetMethodInfo().Name)
                .Where(m => DeletingVerbs.Any(v => m.StartsWith(v, StringComparison.Ordinal)))
                .Select(m => (variant.Length > 0 ? tool + "(" + variant + ")" : tool) + " -> " + m));
            // T626: whether the landing was a declared deletion (AgentEditPlan.Deletes, audited as ToolDeleted).
            if (rig.Rig.Audit.Events.Any(e => e.Kind == AgentAuditKind.ToolDeleted))
                declaredDeletions.Add(variant.Length > 0 ? tool + "(" + variant + ")" : tool);
        }

        Assert.Equal(new[]
        {
            // M100 (T638): one assessment, shown with its questions, options, runs and answers and approved with the boxes.
            "delete_assessment -> " + nameof(IAssessmentsService.DeleteAssessmentAsync),
            // M108 (T661): one evidence file of an answer, shown with its question and run and approved with the boxes.
            "delete_assessment_evidence -> " + nameof(IAssessmentEvidenceService.DeleteEvidenceAsync),
            // M87 (T553): a question and an option of an assessment, each shown with every count it removes and approved
            // with the acknowledgement boxes.
            "delete_assessment_option -> " + nameof(IAssessmentsService.DeleteOptionAsync),
            "delete_assessment_question -> " + nameof(IAssessmentsService.DeleteQuestionAsync),
            // M100 (T639): one run, shown with its answers, evidence files and risk links and approved with the boxes.
            "delete_assessment_run -> " + nameof(IAssessmentsService.DeleteRunAsync),
            // M79 (T508): the one tool that deletes a record, every call shown with each entity it removes and approved.
            "delete_entity -> " + nameof(IEntitiesService.DeleteAsync),
            // M108 (T660): one document of a process, shown with its size and process and approved with the permanence box.
            "delete_entity_document -> " + nameof(IAgentEntityDocumentStore.DeleteAsync),
            // M99 (T635): one finding, shown with its linked risks and what goes with it and approved with the boxes.
            "delete_finding -> " + nameof(IVulnerabilitiesService.DeleteAsync),
            // M91 (T599): one host, shown with its finding and service counts and approved with the acknowledgement boxes.
            "delete_host -> " + nameof(IHostsService.DeleteHostAsync),
            // M98 (T629–T631): one incident, one response plan, one task of a plan, each shown with what goes with it and
            // approved with the acknowledgement boxes.
            "delete_incident -> " + nameof(IIncidentsService.DeleteAsync),
            // M108 (T662): one timeline entry the user wrote, shown whole and approved with the permanence box.
            "delete_incident_timeline_entry -> " + nameof(IIncidentsService.DeleteTimelineEntryAsync),
            // M105 (T653): one legal requirement nothing cites, shown whole and approved with the permanence box.
            "delete_legal_requirement -> " + nameof(IDataCatalogueService.DeleteRequirementAsync),
            // M99 (T634): one person's record, shown with the count of the fields it erases and approved with both boxes.
            "delete_person -> " + nameof(IEntitiesService.DeleteAsync),
            "delete_response_plan -> " + nameof(IIncidentResponsePlansService.DeleteAsync),
            "delete_response_plan_task -> " + nameof(IIncidentResponsePlansService.DeleteTaskAsync),
            // M97 (T627): one risk, shown with everything that goes with it and approved with the acknowledgement boxes.
            "delete_risk -> " + nameof(IRisksService.DeleteRiskAsync),
            // M102 (T642): one correlation, shown with its two risks and approved with the permanence box.
            "delete_risk_correlation -> " + nameof(ITailRiskService.DeleteCorrelationAsync),
            // M104 (T649): one third party that is not in use, shown with what it declared and approved with the boxes.
            "delete_third_party -> " + nameof(IThirdPartiesService.DeleteAsync),
            // M103 (T648): one association — a person's seat on a committee; the votes they cast stay. retire_committee deletes
            // no row (S80 D8), so it is on no line here.
            "remove_committee_member -> " + nameof(IDecisionCycleService.RemoveCommitteeMemberAsync),
            // M102 (T659): the closure goes with the reopening (the server's), and the archive entry stays, as reopened.
            "reopen_risk_archive -> " + nameof(IDecisionCycleService.ReopenArchiveAsync),
            "set_risk_response_plan(clear) -> " + nameof(IRisksService.UnlinkIncidentResponsePlanAsync),
            // M106 (T656): one association — a risk's link to an AI model. retire_ai_model deletes no row (S80 D8).
            "unlink_ai_model_risk -> " + nameof(IAiGovernanceService.UnlinkRiskAsync),
            // M105 (T654): one association — what a draft impact report covers. retire_dpia deletes no row (S80 D8).
            "unlink_dpia -> " + nameof(IDataCatalogueService.UnlinkDpiaAsync),
            // M102 (T644): one association — an indicator's link to a risk.
            "unlink_kri_risk -> " + nameof(IMonitoringService.UnlinkRiskAsync),
            // M89 (T576–T578): one association each — a risk's entity, a run's, an answer's and a finding's link to a risk.
            "unlink_risk_from_assessment_answer -> " + nameof(IAssessmentsService.UnlinkAnswerRiskAsync),
            "unlink_risk_from_assessment_run -> " + nameof(IAssessmentsService.UnlinkRunRiskAsync),
            "unlink_risk_from_entity -> " + nameof(IRisksService.RemoveEntityFromRiskAsync),
            "unlink_risk_from_finding -> " + nameof(IVulnerabilitiesService.UnlinkRiskAsync),
            "unlink_risk_techniques -> " + nameof(IExploitationSignalsService.DeleteRiskTechniqueAsync),
            // T668: the same association as unlink_risk_from_finding, once per pair of the batch (here two), one approval.
            "unlink_risks_from_findings -> " + nameof(IVulnerabilitiesService.UnlinkRiskAsync),
            "unlink_risks_from_findings -> " + nameof(IVulnerabilitiesService.UnlinkRiskAsync),
            // M104 (T650): one association — a third party's link to an entity.
            "unlink_third_party -> " + nameof(IThirdPartiesService.UnlinkAsync),
            "update_response_plan_task(unlink) -> " + nameof(IIncidentResponsePlansService.RemoveDependencyAsync)
        }, removals.OrderBy(r => r, StringComparer.Ordinal));

        // T626 (S80 D1): a record is deleted only by an allowed deleter, named with its one deleting call, and only through a
        // plan declared a deletion (always confirmed, audited as one). Every other removal above is an association.
        Assert.Equal(AllowedDeleters.Keys.OrderBy(n => n, StringComparer.Ordinal),
            declaredDeletions.OrderBy(n => n, StringComparer.Ordinal));
        foreach (var (deleter, call) in AllowedDeleters)
            Assert.Equal(new[] { deleter + " -> " + call }, removals.Where(r => r.StartsWith(deleter + " -> ", StringComparison.Ordinal)));
        Assert.All(removals.Where(r => !AllowedDeleters.ContainsKey(r[..r.IndexOf(" -> ", StringComparison.Ordinal)])),
            r => Assert.False(r.StartsWith("delete_", StringComparison.Ordinal) || r.StartsWith("retire_", StringComparison.Ordinal), r));
    }

    [Fact]
    public void TestTheResponsePlanToolsTakeExactlyTheirArgumentsAndMirrorTheirRoutes()
    {
        // M78 (T501): each schema is pinned whole, so a status, an approval, a test or exercise record, a task outcome or a
        // delete can never be added to one quietly; and each rule is the AND of the routes the tool calls.
        var catalog = Catalog();
        string[] Properties(string name) => catalog.Single(t => t.Name == name).InputSchema()["properties"]!.AsObject()
            .Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        string Rule(string name) => catalog.Single(t => t.Name == name).Permission.Description;
        var taskFields = new[]
        {
            "assigned_to_id", "completion_criteria", "condition_to_proceed", "condition_to_skip", "description",
            "estimated_duration_minutes", "failure_criteria", "is_optional", "is_parallel", "is_sequential", "name", "notes",
            "priority", "success_criteria", "task_type", "verification_criteria"
        };

        Assert.Equal(new[] { "page", "plan_id" }, Properties("list_response_plan_tasks"));
        Assert.Equal(new[] { "description", "name", "notes", "risk_id", "version" }, Properties("create_response_plan"));
        Assert.Equal(new[] { "description", "name", "notes", "plan_id", "version" }, Properties("update_response_plan"));
        Assert.Equal(taskFields.Append("depends_on_task_ids").Append("plan_id").OrderBy(k => k, StringComparer.Ordinal),
            Properties("add_response_plan_task"));
        Assert.Equal(taskFields.Concat(new[] { "add_depends_on_task_ids", "plan_id", "task_id", "unlink_depends_on_task_ids", "version" })
            .OrderBy(k => k, StringComparer.Ordinal), Properties("update_response_plan_task"));
        Assert.Equal(new[] { "incident_id", "plan_id", "version" }, Properties("start_response_plan_execution"));
        // The task types are exactly the task screen's list; a duration and a dependency list are bounded.
        var add = catalog.Single(t => t.Name == "add_response_plan_task").InputSchema()["properties"]!;
        Assert.Equal(new[] { "documentation", "investigation", "mitigation", "monitoring", "notification", "recovery" },
            add["task_type"]!["enum"]!.AsArray().Select(v => (string)v!).OrderBy(v => v, StringComparer.Ordinal));
        Assert.Equal(43_200, (int)add["estimated_duration_minutes"]!["maximum"]!);
        Assert.Equal(10, (int)add["depends_on_task_ids"]!["maxItems"]!);

        const string plans = "permission incident-response-plans";
        Assert.Equal(plans, Rule("list_response_plan_tasks"));
        Assert.Equal("role Administrator or permission riskmanagement and claim submit_risks and " + plans + " and not the third line",
            Rule("create_response_plan"));
        foreach (var name in new[] { "update_response_plan", "add_response_plan_task", "update_response_plan_task" })
            Assert.Equal(plans + " and not the third line", Rule(name));
        Assert.Equal("permission incident_management and " + plans + " and not the third line", Rule("start_response_plan_execution"));
        // No plan tool is named for, or reaches, an approval, a task outcome or an execution's record.
        foreach (var stem in new[] { "approv", "outcome", "complete", "execution_status", "override", "test", "exercise" })
            Assert.DoesNotContain(catalog.Where(t => t.Name.Contains("response_plan", StringComparison.Ordinal)),
                t => t.Name.Contains(stem, StringComparison.Ordinal));
    }

    [Fact]
    public void TestTheAssessmentStructureToolsTakeExactlyTheirArgumentsAndMirrorTheirRoutes()
    {
        // M87 (S73 D1, D3, D8): each schema pinned whole, so an entity, a status, a scoring id, a risk owner, a nesting or a
        // whole-assessment creation or deletion can never be added quietly; each rule is RequireAssessmentAccess (the claim,
        // no role) and, for a write, not the third line; every write always confirms; only the two creating tools spend budget.
        var catalog = Catalog();
        string[] Properties(string name) => catalog.Single(t => t.Name == name).InputSchema()["properties"]!.AsObject()
            .Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        string[] Nested(string name, string argument) => catalog.Single(t => t.Name == name).InputSchema()["properties"]![argument]!
            ["items"]!["properties"]!.AsObject().Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        const string read = "claim assessments";
        const string write = read + " and not the third line";
        var optionFields = new[] { "risk_score", "risk_subject", "text" };

        Assert.Equal(new[] { "assessment_id", "page_number" }, Properties("get_assessment_structure"));
        Assert.Equal(new[] { "assessment_id", "name", "version" }, Properties("update_assessment"));
        Assert.Equal(new[] { "assessment_id", "questions", "version" }, Properties("create_assessment_questions"));
        Assert.Equal(new[]
        {
            "answer_type", "condition", "entity_filter", "explanation", "max_value", "min_value", "options", "page_number", "ref", "text"
        }, Nested("create_assessment_questions", "questions"));
        Assert.Equal(new[]
        {
            "answer_type", "assessment_id", "clear_condition", "clear_entity_filter", "condition", "entity_filter", "explanation",
            "max_value", "min_value", "question_id", "text", "version"
        }, Properties("update_assessment_question"));
        Assert.Equal(new[] { "assessment_id", "pages", "version" }, Properties("arrange_assessment_questions"));
        Assert.Equal(new[] { "page_number", "question_ids" }, Nested("arrange_assessment_questions", "pages"));
        Assert.Equal(new[] { "assessment_id", "expected_answer_count", "question_id", "version" }, Properties("delete_assessment_question"));
        Assert.Equal(new[] { "assessment_id", "options", "question_id", "version" }, Properties("add_assessment_options"));
        Assert.Equal(optionFields, Nested("add_assessment_options", "options"));
        Assert.Equal(new[] { "assessment_id", "option_id", "question_id", "risk_score", "risk_subject", "text", "version" },
            Properties("update_assessment_option"));
        Assert.Equal(new[] { "assessment_id", "expected_answer_count", "option_id", "question_id", "version" },
            Properties("delete_assessment_option"));
        // The rule of an existing question names an existing question only; a batch item may name an earlier item by ref.
        var condition = catalog.Single(t => t.Name == "update_assessment_question").InputSchema()["properties"]!["condition"]!;
        Assert.Equal(new[] { "operator", "question_id", "value" },
            condition["properties"]!.AsObject().Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal(new[] { "equals", "in", "gt", "lt", "notempty" }, condition["properties"]!["operator"]!["enum"]!.AsArray()
            .Select(v => (string)v!));
        Assert.Equal(new[] { "multiple_choice", "dropdown", "text", "date", "number", "file", "entity" },
            catalog.Single(t => t.Name == "update_assessment_question").InputSchema()["properties"]!["answer_type"]!["enum"]!
                .AsArray().Select(v => (string)v!));
        Assert.Equal((1, 50), ((int)catalog.Single(t => t.Name == "create_assessment_questions").InputSchema()["properties"]!["questions"]!["minItems"]!,
            (int)catalog.Single(t => t.Name == "create_assessment_questions").InputSchema()["properties"]!["questions"]!["maxItems"]!));

        Assert.Equal(read, catalog.Single(t => t.Name == "get_assessment_structure").Permission.Description);
        Assert.False(catalog.Single(t => t.Name == "get_assessment_structure").RequiresEdit);
        var writes = new[]
        {
            "update_assessment", "create_assessment_questions", "update_assessment_question", "arrange_assessment_questions",
            "delete_assessment_question", "add_assessment_options", "update_assessment_option", "delete_assessment_option"
        };
        foreach (var name in writes)
        {
            var tool = Assert.IsAssignableFrom<IAgentEditTool>(catalog.Single(t => t.Name == name));
            Assert.Equal(write, tool.Permission.Description);
            Assert.True(tool.AlwaysConfirms && AgentToolInventory.Reviewed[name].AlwaysConfirms, name);
            var creates = name is "create_assessment_questions" or "add_assessment_options";
            Assert.Equal(creates, tool.CreatesItems);
            Assert.Equal(creates, tool.CountsTowardsWriteBudget);
        }
        // No structure tool copies or imports a whole assessment, or moves it to another entity (D4); creating and deleting
        // one are M100's create_assessment and delete_assessment (T637, T638), pinned in AgentEditToolTest.AssessmentLifecycle.
        Assert.DoesNotContain(AgentToolInventory.Reviewed.Keys, n => n is "copy_assessment" or "import_assessment"
            or "move_assessment");
        Assert.All(writes, n => Assert.DoesNotContain("entity_id", Properties(n)));
    }

    [Fact]
    public void TestTheAssessmentRunToolsTakeExactlyTheirArgumentsAndMirrorTheirRoutes()
    {
        // M88 (T562, T563, S74 D1, D2, D8): each schema pinned whole, so an analyst, a status, a date or a submission can never
        // be added quietly; each rule is RequireAssessmentAccess (the claim, no role) and not the third line; every write
        // always confirms; only the run creation, an evidence file and the submission create and spend the write budget (O3).
        var catalog = Catalog();
        string[] Properties(string name) => catalog.Single(t => t.Name == name).InputSchema()["properties"]!.AsObject()
            .Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        const string write = "claim assessments and not the third line";

        // The pinned schema keeps answer_id as the option's name (S74 "answer_assessment_question (T562)").
        Assert.Equal(new[] { "answer_id", "assessment_id", "question_id", "run_id" }, Properties("answer_assessment_question"));
        Assert.Equal(new[] { "assessment_id", "comments", "entity_id", "host_id" }, Properties("create_assessment_run"));
        var required = catalog.Single(t => t.Name == "create_assessment_run").InputSchema()["required"]!.AsArray()
            .Select(n => (string)n!).OrderBy(n => n, StringComparer.Ordinal);
        Assert.Equal(new[] { "assessment_id", "entity_id" }, required);
        Assert.Equal(AgentEditLimits.NoteLength,
            (int)catalog.Single(t => t.Name == "create_assessment_run").InputSchema()["properties"]!["comments"]!["maxLength"]!);

        // M88 (T564, T565): the batch takes the answers version and 1–50 items of exactly these arguments; the evidence tool
        // takes no version (it only adds) and one file.
        Assert.Equal(new[] { "answers", "assessment_id", "run_id", "version" }, Properties("answer_assessment_questions"));
        var answers = catalog.Single(t => t.Name == "answer_assessment_questions").InputSchema()["properties"]!["answers"]!;
        Assert.Equal((1, 50), ((int)answers["minItems"]!, (int)answers["maxItems"]!));
        Assert.Equal(new[] { "comment", "date", "entity_id", "number", "option_id", "question_id", "text" },
            answers["items"]!["properties"]!.AsObject().Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal(new[] { "assessment_id", "file", "question_id", "run_id" }, Properties("attach_assessment_evidence"));
        // M88 (T568, S74 O1): the submission takes the run and its answers version, all required, and nothing to set.
        Assert.Equal(new[] { "assessment_id", "run_id", "version" }, Properties("submit_assessment_run"));
        Assert.Equal(new[] { "assessment_id", "run_id", "version" }, catalog.Single(t => t.Name == "submit_assessment_run")
            .InputSchema()["required"]!.AsArray().Select(n => (string)n!).OrderBy(n => n, StringComparer.Ordinal));

        foreach (var name in new[] { "answer_assessment_question", "create_assessment_run", "answer_assessment_questions", "attach_assessment_evidence" })
        {
            var tool = Assert.IsAssignableFrom<IAgentEditTool>(catalog.Single(t => t.Name == name));
            Assert.Equal(write, tool.Permission.Description);
            Assert.Equal(write, AgentToolInventory.Reviewed[name].Permission);
            Assert.True(tool.AlwaysConfirms && AgentToolInventory.Reviewed[name].AlwaysConfirms, name);
            var creates = name is "create_assessment_run" or "attach_assessment_evidence";
            Assert.Equal(creates, tool.CreatesItems);
            Assert.Equal(creates, tool.CountsTowardsWriteBudget);
        }
        // T568 (O1, decided by the owner on 2026-12-28): an agent may submit, under the claim and the rule that creates a
        // finding, always confirmed. No tool cancels or reopens a run. Deleting one is M100's delete_assessment_run (T639), on
        // the deletion contract and pinned in AgentEditToolTest.AssessmentLifecycle.
        const string submitRule =
            "claim assessments and permission vulnerabilities and permission vulnerabilities_create and not the third line";
        var submit = Assert.IsAssignableFrom<IAgentEditTool>(catalog.Single(t => t.Name == "submit_assessment_run"));
        Assert.Equal(submitRule, submit.Permission.Description);
        Assert.Equal(submitRule, AgentToolInventory.Reviewed["submit_assessment_run"].Permission);
        Assert.True(submit.AlwaysConfirms && AgentToolInventory.Reviewed["submit_assessment_run"].AlwaysConfirms);
        Assert.True(submit.CreatesItems && submit.CountsTowardsWriteBudget);
        Assert.DoesNotContain(AgentToolInventory.Reviewed.Keys, n => n is "cancel_assessment_run" or "reopen_assessment_run");
        Assert.All(catalog.Where(t => t.Name.Contains("assessment_run", StringComparison.Ordinal)),
            t => Assert.DoesNotContain(t.InputSchema()["properties"]!.AsObject(), p => p.Key is "analyst_id" or "status" or "run_date"));
    }

    [Fact]
    public void TestTheRiskLinkToolsTakeExactlyTheirArgumentsAndMirrorTheirRoutes()
    {
        // M89 (T576–T578, S76 D3, D5, D9): each schema pinned whole — ids only, the risk's version for the two entity tools
        // and none for the pair links — each rule the AND of the routes the tool calls, every write always confirmed,
        // outside the budget and never a creation; the answer is an ids-only record (or the standard edit result).
        var catalog = Catalog();
        string[] Properties(string name) => catalog.Single(t => t.Name == name).InputSchema()["properties"]!.AsObject()
            .Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        string[] Required(string name) => catalog.Single(t => t.Name == name).InputSchema()["required"]!.AsArray()
            .Select(n => (string)n!).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        const string riskRule = "role Administrator or permission riskmanagement";
        var expected = new (string Tool, string[] Arguments, string Rule, Type Result)[]
        {
            ("set_risk_entity", new[] { "entity_id", "risk_id", "version" }, riskRule + " and claim submit_risks", typeof(AgentEditResult)),
            ("unlink_risk_from_entity", new[] { "risk_id", "version" }, riskRule + " and claim submit_risks", typeof(AgentEditResult)),
            ("link_risk_to_assessment_run", new[] { "assessment_id", "risk_id", "run_id" }, "claim assessments and " + riskRule,
                typeof(AgentRiskLinkResult)),
            ("unlink_risk_from_assessment_run", new[] { "assessment_id", "risk_id", "run_id" }, "claim assessments and " + riskRule,
                typeof(AgentRiskLinkResult)),
            ("link_risk_to_assessment_answer", new[] { "assessment_id", "question_id", "risk_id", "run_id" },
                "claim assessments and " + riskRule, typeof(AgentRiskLinkResult)),
            ("unlink_risk_from_assessment_answer", new[] { "assessment_id", "question_id", "risk_id", "run_id" },
                "claim assessments and " + riskRule, typeof(AgentRiskLinkResult)),
            ("link_risk_to_finding", new[] { "finding_id", "risk_id" },
                "permission vulnerabilities and permission vulnerabilities_create and " + riskRule, typeof(AgentRiskLinkResult)),
            ("unlink_risk_from_finding", new[] { "finding_id", "risk_id" },
                "permission vulnerabilities and permission vulnerabilities_create and " + riskRule, typeof(AgentRiskLinkResult))
        };

        foreach (var (name, arguments, rule, result) in expected)
        {
            var tool = Assert.IsAssignableFrom<IAgentEditTool>(catalog.Single(t => t.Name == name));
            Assert.Equal(arguments, Properties(name));
            Assert.Equal(arguments, Required(name)); // nothing optional: no argument can be left out to mean "clear"
            Assert.Equal(rule + " and not the third line", tool.Permission.Description);
            Assert.Equal(rule + " and not the third line", AgentToolInventory.Reviewed[name].Permission);
            Assert.True(tool.AlwaysConfirms && AgentToolInventory.Reviewed[name].AlwaysConfirms, name);
            Assert.False(tool.CreatesItems || tool.CountsTowardsWriteBudget, name);
            Assert.Equal(result, tool.ResultType);
        }
        // The pair-link answer is ids and statuses only (S76 D9).
        Assert.Equal(new[] { "ItemId", "ItemType", "Outcome", "QuestionId", "RiskId" },
            typeof(AgentRiskLinkResult).GetProperties().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal));
        // S67 guardrail: no tool of the family is named for clearing, removing or deleting.
        Assert.All(expected, e => Assert.False(NamesForbiddenAction(e.Tool), e.Tool));
    }

    [Fact]
    public void TestTheHostToolsTakeExactlyTheirArgumentsAndMirrorTheirRoutes()
    {
        // M91 (T597–T599, S78 D3, D5): each schema pinned whole — no criticality, environment, owner, exposure, MAC, source
        // or date can be added quietly — each rule the AND of the routes the tool calls, every write always confirmed.
        var catalog = Catalog();
        string[] Properties(string name) => catalog.Single(t => t.Name == name).InputSchema()["properties"]!.AsObject()
            .Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        string[] Required(string name) => catalog.Single(t => t.Name == name).InputSchema()["required"]!.AsArray()
            .Select(n => (string)n!).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        const string createRule = "permission hosts and permission hosts_create and not the third line";
        var expected = new (string Tool, string[] Arguments, string[] Required, string Rule, bool Creates)[]
        {
            ("create_host", new[] { "comment", "entity_id", "fqdn", "host_name", "ip", "os", "status", "team_id" },
                new[] { "host_name", "ip" }, createRule, true),
            ("update_host", new[] { "entity_id", "fqdn", "host_id", "host_name", "ip", "status", "team_id", "version" },
                new[] { "host_id", "version" }, createRule, false),
            ("delete_host", new[] { "expected_finding_count", "host_id", "version" },
                new[] { "expected_finding_count", "host_id", "version" },
                "permission hosts and permission hosts_delete and not the third line", false)
        };

        foreach (var (name, arguments, required, rule, creates) in expected)
        {
            var tool = Assert.IsAssignableFrom<IAgentEditTool>(catalog.Single(t => t.Name == name));
            Assert.Equal(arguments, Properties(name));
            Assert.Equal(required, Required(name));
            Assert.Equal(rule, tool.Permission.Description);
            Assert.Equal(rule, AgentToolInventory.Reviewed[name].Permission);
            Assert.True(tool.AlwaysConfirms && AgentToolInventory.Reviewed[name].AlwaysConfirms, name);
            Assert.Equal(creates, tool.CreatesItems);
            Assert.Equal(creates, tool.CountsTowardsWriteBudget);
            Assert.Equal(typeof(AgentEditResult), tool.ResultType);
        }
        // update_host_fields keeps its contract: the comment and the OS text only, under the same rule as update_host.
        Assert.Equal(new[] { "comment", "host_id", "os", "version" }, Properties("update_host_fields"));
        Assert.Equal(createRule, catalog.Single(t => t.Name == "update_host_fields").Permission.Description);
    }

    [Fact]
    public void TestTheFindingToolsTakeExactlyTheirArgumentsAndMirrorTheirRoutes()
    {
        // M99 (T636, S80 O2): both schemas pinned whole — no status, analyst, risk, date, import marker or scanner field can be
        // added quietly — and both under the rule of POST and PUT /Vulnerabilities.
        const string rule = "permission vulnerabilities and permission vulnerabilities_create and not the third line";
        const string fields = "comments description entity_id host_id score severity solution source_type technology title";
        var expected = new (string Tool, string Arguments, string Required, bool Creates)[]
        {
            ("create_finding", fields + " fix_team_id", "description fix_team_id severity technology title", true),
            ("update_finding_fields", fields + " finding_id version", "finding_id version", false)
        };

        static string[] Names(string text) => text.Split(' ').OrderBy(n => n, StringComparer.Ordinal).ToArray();
        foreach (var (name, arguments, required, creates) in expected)
        {
            var tool = Assert.IsAssignableFrom<IAgentEditTool>(Catalog().Single(t => t.Name == name));
            var schema = tool.InputSchema();
            Assert.Equal(Names(arguments), schema["properties"]!.AsObject().Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal));
            Assert.Equal(Names(required), schema["required"]!.AsArray().Select(n => (string)n!).OrderBy(k => k, StringComparer.Ordinal));
            Assert.Equal(new[] { "insignificant", "low", "medium", "high", "critical" },
                schema["properties"]!["severity"]!["enum"]!.AsArray().Select(v => (string)v!));
            Assert.Equal((rule, rule), (tool.Permission.Description, AgentToolInventory.Reviewed[name].Permission));
            Assert.True(tool.AlwaysConfirms && AgentToolInventory.Reviewed[name].AlwaysConfirms, name);
            Assert.Equal((creates, creates), (tool.CreatesItems, tool.CountsTowardsWriteBudget));
            Assert.Equal(typeof(AgentEditResult), tool.ResultType);
        }
    }

    [Theory]
    [InlineData("reviewed_confirming_but_quiet")]
    [InlineData("unreviewed_confirming")]
    [InlineData("creating_without_confirming")]
    [InlineData("escaping_the_budget")]
    [InlineData("read_reviewed_as_confirming")]
    public void TestTheRegistryRefusesAToolWhoseConfirmationDiffersFromItsReview(string mismatch)
    {
        // M72 D1: whether every write waits for the user is pinned by name, so a tool cannot quietly stop confirming.
        IAgentTool tool = mismatch switch
        {
            "unreviewed_confirming" => new StubEditTool("review_item") { AlwaysConfirms = true },
            "creating_without_confirming" => new StubEditTool("review_item") { CreatesItems = true },
            "escaping_the_budget" => new StubEditTool("review_item") { Counts = false },
            "read_reviewed_as_confirming" => new StubTool("review_item", false),
            _ => new StubEditTool("review_item")
        };
        var reviewed = AgentRig.ReviewedWithStandIns(new[] { tool }).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        var own = reviewed["review_item"];
        reviewed["review_item"] = mismatch switch
        {
            "unreviewed_confirming" => own with { AlwaysConfirms = false },
            "creating_without_confirming" or "escaping_the_budget" => own,
            _ => own with { AlwaysConfirms = true }
        };

        var error = Assert.Throws<ArgumentException>(() =>
            new AgentToolRegistry(new[] { tool }, McpDispatcher.BootstrapToolNames, reviewed));
        Assert.Contains("confirm", error.Message);
    }

    public static TheoryData<string> EditTools() => AgentEditFixtures.AllTools();

    [Fact]
    public async Task TestNoListedToolNamesAForbiddenAction()
    {
        // Everything an administrator holding every permission is shown: the bootstrap tools and the whole catalog.
        var admin = AgentReadRig.Everything();
        admin.IsAdmin = true;
        var listed = await AgentReadRig.OverAllFixtures(user: admin).ListAsync();

        Assert.Equal(McpDispatcher.BootstrapToolNames.Concat(AgentToolInventory.Reviewed.Keys).OrderBy(n => n, StringComparer.Ordinal),
            listed.OrderBy(n => n, StringComparer.Ordinal));
        // M79 (T508): delete_entity is the reviewed exception to S55's "never exposed: delete", on the owner's request; M87
        // (T553) adds delete_assessment_question and delete_assessment_option — admitted by name only, and only while every
        // call is confirmed, creates nothing and spends no budget. Every other forbidden name still fails.
        Assert.Equal(ReviewedDeletions, listed.Where(NamesForbiddenAction).OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal(ReviewedDeletions, AgentToolInventory.Reviewed.Keys.Where(NamesForbiddenAction).OrderBy(n => n, StringComparer.Ordinal));
        foreach (var name in ReviewedDeletions)
        {
            var deletion = Assert.IsAssignableFrom<IAgentEditTool>(Catalog().Single(t => t.Name == name));
            Assert.True(deletion.AlwaysConfirms && !deletion.CreatesItems && !deletion.CountsTowardsWriteBudget, name);
            Assert.True(AgentToolInventory.Reviewed[name].AlwaysConfirms, name);
        }
    }

    /// <summary>M79 (T508), M87 (T553): the only tools whose name says delete or remove, in ordinal order.</summary>
    // M91 (T599, S78 D7): delete_host, on the owner's request — a host, never one an import keeps or one with open findings.
    // M97 (T627, S80 O1 answered 2026-12-22): delete_risk — every record that goes counted, listed and acknowledged.
    // M98 (T629–T631, S80): delete_incident, delete_response_plan and delete_response_plan_task, on the same contract.
    // M99 (T634, S80 D5): delete_person — a person's record, never a login account, refused while it holds records.
    // M99 (T635, S80): delete_finding — never one an import keeps; its linked risks listed, never deleted.
    // M100 (T638, T639, S80): delete_assessment and delete_assessment_run — what goes counted, listed and acknowledged.
    // M102 (T642, S80): delete_risk_correlation — a declared correlation, never the risks it joins.
    // M103 (T648, S80): remove_committee_member — "remove" is a forbidden word too: a seat on a committee, for an administrator
    // only; the committee, the person and the votes stay.
    // M104 (T649, S80): delete_third_party — never one in use: its links, assessments and bills of materials refuse it.
    // M105 (T653, S80): delete_legal_requirement — never one a risk, a purpose or a retention rule cites.
    // M108 (T660–T662, S80): delete_entity_document, delete_assessment_evidence — never one of a submitted run, or someone
    // else's file for a non-administrator — and delete_incident_timeline_entry — never someone else's entry.
    private static readonly string[] ReviewedDeletions =
    {
        "delete_assessment", "delete_assessment_evidence", "delete_assessment_option", "delete_assessment_question",
        "delete_assessment_run", "delete_entity", "delete_entity_document", "delete_finding", "delete_host", "delete_incident",
        "delete_incident_timeline_entry", "delete_legal_requirement", "delete_person",
        "delete_response_plan", "delete_response_plan_task",
        "delete_risk", "delete_risk_correlation", "delete_third_party", "remove_committee_member"
    };

    [Fact]
    public async Task TestEveryListedEditToolSaysItNeedsAReadWriteLeaseAndNoReadToolDoes()
    {
        // T425: edit tools are listed under any lease, so the definition itself tells the agent what running one takes.
        var admin = AgentReadRig.Everything();
        admin.IsAdmin = true;
        var definitions = await AgentReadRig.OverAllFixtures(user: admin, mode: AgentAccessMode.Read).ListDefinitionsAsync();

        var edits = 0;
        foreach (var definition in definitions)
        {
            var name = (string)definition!["name"]!;
            var description = (string)definition["description"]!;
            if (AgentToolInventory.Reviewed.TryGetValue(name, out var reviewed) && reviewed.RequiresEdit)
            {
                edits++;
                Assert.EndsWith(McpDispatcher.EditLeaseNote, description);
            }
            else
                Assert.DoesNotContain(McpDispatcher.EditLeaseNote, description);
        }
        Assert.Equal(AgentToolInventory.Reviewed.Values.Count(t => t.RequiresEdit), edits);
    }

    [Theory]
    [InlineData("delete_risk")]
    [InlineData("bulk_delete_findings")]
    [InlineData("approve_risk_acceptance")]
    [InlineData("sign_off_review")]
    [InlineData("signoff_gate")]
    [InlineData("set_user_permissions")]
    [InlineData("assign_role_permission")]
    [InlineData("read_secret")]
    [InlineData("list_credentials")]
    [InlineData("get_api_key")]
    [InlineData("refresh_token")]
    [InlineData("update_settings")]
    [InlineData("run_backup")]
    [InlineData("restore_backup")]
    [InlineData("reset_password")]
    [InlineData("list_vault_connections")]
    public void TestTheForbiddenNameRuleCatchesEachForbiddenAction(string name)
    {
        Assert.True(NamesForbiddenAction(name), name);
    }

    [Theory]
    [InlineData("search_risks")]
    [InlineData("update_finding_assignment")] // M63: "assignment" is not "sign"
    [InlineData("get_risk_overview")]
    [InlineData("list_risk_reviews")]
    public void TestTheForbiddenNameRuleLeavesOrdinaryNamesAlone(string name)
    {
        Assert.False(NamesForbiddenAction(name), name);
    }

    [Fact]
    public void TestEveryToolDeclaresAnObjectSchemaAndAResultShape()
    {
        foreach (var tool in Catalog())
        {
            Assert.Matches(AgentToolRegistry.NamePattern, tool.Name);
            Assert.Equal("object", (string?)tool.InputSchema()["type"]);
            Assert.False(tool.InputSchema()["properties"]!.AsObject().ContainsKey("agent_key"),
                tool.Name + " must not declare agent_key itself: the dispatcher adds it and never forwards it");
            Assert.NotNull(tool.ResultType);
            Assert.False(string.IsNullOrWhiteSpace(tool.Description));
        }
    }

    [Fact]
    public void TestEveryToolHasTestArguments()
    {
        var edits = new AgentEditFixtures();
        foreach (var tool in edits.Catalog()) Assert.NotNull(edits.ArgumentsFor(tool.Name));
        Assert.Equal(AgentToolInventory.Reviewed.Keys.OrderBy(n => n),
            AgentReadToolArguments.Names.Concat(edits.Catalog().Select(t => t.Name)).OrderBy(n => n));
    }

    [Fact]
    public void TestTheRegistryRefusesMalformedAndReservedNames()
    {
        var reviewed = AgentRig.ReviewedWithStandIns(new IAgentTool[]
        {
            new StubTool("Get-Risk", false), new StubTool("request_access", false), new StubTool("read_item", false)
        });
        Assert.Throws<ArgumentException>(() => new AgentToolRegistry(new[] { new StubTool("Get-Risk", false) },
            McpDispatcher.BootstrapToolNames, reviewed));
        Assert.Throws<ArgumentException>(() => new AgentToolRegistry(new[] { new StubTool("request_access", false) },
            McpDispatcher.BootstrapToolNames, reviewed));
        Assert.Throws<ArgumentException>(() => new AgentToolRegistry(
            new[] { new StubTool("read_item", false), new StubTool("read_item", false) }, McpDispatcher.BootstrapToolNames, reviewed));
    }

    // Whole words of the name that start with a forbidden stem ("sign" but not "assignment"), and stems that are
    // forbidden anywhere in the name ("apitoken", "bulkdelete").
    private static readonly string[] WordStems =
        { "delete", "remove", "purge", "approv", "sign", "permission", "role", "secret", "credential", "key", "token",
          "setting", "backup", "restore", "password", "vault" };

    private static readonly string[] AnywhereStems =
        { "delete", "approv", "permission", "secret", "credential", "token", "setting", "backup", "password", "vault" };

    private static bool NamesForbiddenAction(string name) =>
        name.Split('_').Any(word => WordStems.Any(stem => word.StartsWith(stem, StringComparison.Ordinal)))
        || AnywhereStems.Any(stem => name.Contains(stem, StringComparison.Ordinal));
}
