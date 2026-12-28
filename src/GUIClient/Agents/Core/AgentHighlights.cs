using System;
using System.Collections.Generic;
using System.Linq;

namespace GUIClient.Agents;

/// <summary>
/// T356: what one screen highlights for one item — the controls showing a field an agent changed that the user has not
/// acknowledged or edited, the agent, and the tooltip text those controls carry (so colour is never the only signal).
/// </summary>
public sealed class AgentFieldHighlights
{
    public static AgentFieldHighlights None { get; } =
        new(new HashSet<string>(StringComparer.Ordinal), Array.Empty<string>(), Array.Empty<string>(), null, null);

    public AgentFieldHighlights(IReadOnlySet<string> controls, IReadOnlyList<string> fields,
        IReadOnlyList<string> notShown, string? agentName, string? tip)
    {
        Controls = controls;
        Fields = fields;
        NotShown = notShown;
        AgentName = agentName;
        Tip = tip;
    }

    /// <summary>The control identities this screen lights.</summary>
    public IReadOnlySet<string> Controls { get; }

    /// <summary>Every changed field not yet acknowledged, as the agent's tools name them (the notice lists them).</summary>
    public IReadOnlyList<string> Fields { get; }

    /// <summary>Changed fields this screen has no control for: named in the notice only.</summary>
    public IReadOnlyList<string> NotShown { get; }

    public string? AgentName { get; }

    public string? Tip { get; }

    public bool Any => Fields.Count > 0;

    public bool IsLit(string control) => Controls.Contains(control);

    /// <summary>The tooltip for <paramref name="control"/>: the text when it is lit, otherwise null (no tooltip).</summary>
    public string? TipFor(string control) => IsLit(control) ? Tip : null;
}

/// <summary>
/// T356: which control of a screen shows which field the agent tools write (<see cref="AgentFieldChange.Field"/>). A field
/// is either mapped to a control identity — the view binds that identity — or declared <see cref="NotShown"/> on this
/// screen. <c>AgentScreenGuardTest</c> runs every edit tool and fails on a field a screen of its kind does neither for.
/// </summary>
public sealed class AgentHighlightScreen
{
    /// <param name="notShownPrefixes">
    /// M72: families of fields named in the notice only, by prefix — a technique link is one field per technique id
    /// (<c>added T1059.001</c>), so a write that lands in part can name exactly what did not.
    /// </param>
    public AgentHighlightScreen(string name, string kind, IReadOnlyDictionary<string, string> controls,
        IReadOnlyCollection<string> notShown, IReadOnlyCollection<string>? notShownPrefixes = null)
    {
        Name = name;
        Kind = kind;
        Controls = controls;
        NotShown = new HashSet<string>(notShown, StringComparer.Ordinal);
        NotShownPrefixes = (notShownPrefixes ?? Array.Empty<string>()).ToList();
    }

    public string Name { get; }

    public string Kind { get; }

    /// <summary>Field → control identity (the <c>ConverterParameter</c> the view passes).</summary>
    public IReadOnlyDictionary<string, string> Controls { get; }

    public IReadOnlySet<string> NotShown { get; }

    /// <summary>M72: prefixes of the fields named in the notice only (see the constructor).</summary>
    public IReadOnlyList<string> NotShownPrefixes { get; }

    /// <summary>Whether this screen accounts for <paramref name="field"/> (a control, or named in the notice only).</summary>
    public bool Covers(string field) => Controls.ContainsKey(field) || NotShown.Contains(field)
                                        || NotShownPrefixes.Any(p => field.StartsWith(p, StringComparison.Ordinal));

    /// <summary>The highlights for an item's unacknowledged change (<see cref="AgentPresence.Unacknowledged"/>).</summary>
    public AgentFieldHighlights StateFor(AgentItemChange? pending, string? tip)
    {
        if (pending is null || pending.Item.Kind != Kind || pending.Fields.Count == 0) return AgentFieldHighlights.None;
        var controls = pending.Fields.Where(Controls.ContainsKey).Select(f => Controls[f])
            .ToHashSet(StringComparer.Ordinal);
        // A field the map does not know is still named (fail visible): it is reported as not shown, never dropped.
        var notShown = pending.Fields.Where(f => !Controls.ContainsKey(f)).ToList();
        return new AgentFieldHighlights(controls, pending.Fields.ToList(), notShown, pending.AgentName, tip);
    }
}

/// <summary>T356: the screens that highlight an agent's changes, one map each.</summary>
public static class AgentHighlightScreens
{
    private static Dictionary<string, string> Map(params (string Field, string Control)[] pairs) =>
        pairs.ToDictionary(p => p.Field, p => p.Control, StringComparer.Ordinal);

    /// <summary>
    /// The risk register's detail panel (RiskView). M72: the review tools' manager, entity, likelihood, impact, closure and
    /// plan lines have no highlighted control there; they are named in the notice. M77: so are the mitigation plan's fields
    /// (its own dialog holds them) and the gate tools' flag, declaration, Gate A and review-request lines.
    /// </summary>
    public static AgentHighlightScreen Risks { get; } = new("risks", AgentItemKinds.Risk, Map(
        ("subject", "Subject"), ("notes", "Notes"), ("scenario_cause", "ScenarioCause"),
        ("scenario_vulnerability", "ScenarioVulnerability"), ("scenario_central_event", "ScenarioCentralEvent"),
        ("scenario_consequences", "ScenarioConsequences"), ("category", "Category"), ("source", "Source"),
        ("status", "Status"), ("owner", "Owner"), ("score", "Score")),
        new[]
        {
            "manager", "entity", "likelihood", "impact", "close_reason", "reason", "superseded_by", "response_plan",
            "mitigation_strategy", "mitigation_effort", "mitigation_cost", "planning_date", "percent_complete", "mitigation_owner",
            "current_solution", "security_requirements", "security_recommendations", "flag", "declared", "gate_a",
            "review_requested",
            // T576 (S76): the risk's scope entity has no control on the risk screen either; named in the notice.
            EditTools.AgentRiskEntityTools.ScopeEntityField,
            // T628 (S80): a mitigation task's status lives in the governance window, not the risk screen.
            EditTools.AgentMitigationTaskTools.StatusField,
            // T663 (S80): whether a flag stays set once its declaration is taken back.
            EditTools.AgentRiskFlagTools.IsSetField
        }.Concat(EditTools.AgentRiskDeletionTools.Fields).ToArray(), // T627: what a deletion takes, counted in the notice
        // M102 (T644, T645, T659, S80): an indicator's link, a reassessment and an archive entry live in the governance window.
        new[]
        {
            EditTools.AgentRiskTechniqueTools.AddedFieldPrefix, EditTools.AgentRiskTechniqueTools.RemovedFieldPrefix,
            EditTools.AgentRiskArchiveTools.FieldPrefix
        });

    /// <summary>
    /// The incident detail panel (IncidentsView). It shows no category, no reporting user and no timeline. M78: nor the plan
    /// start_response_plan_execution links, the execution it starts or who is e-mailed: named in the notice.
    /// </summary>
    public static AgentHighlightScreen Incidents { get; } = new("incidents", AgentItemKinds.Incident, Map(
        ("name", "Name"), ("description", "Description"), ("report", "Report"), ("impact", "Impact"), ("cause", "Cause"),
        ("solution", "Solution"), ("recommendations", "Recommendations"), ("notes", "Notes"), ("status", "Status"),
        ("kind", "Kind"), ("duration", "Duration")),
        new[] { "category", "reported_by", "timeline_entry", "response_plan", "execution", "notified_assignees" }
            .Concat(EditTools.AgentIncidentDeletionTools.Fields) // T629: the code and the links a deletion removes
            .Concat(EditTools.AgentIncidentTimelineTools.Fields).ToArray(), // T662: a deleted entry's moment and how many are left
        new[] { EditTools.AgentBacktestTools.FieldPrefix }); // M102 (T646): its backtest lives in the governance window

    /// <summary>
    /// M78 (T501): an incident response plan. Its window binds no agent highlights, so every field the plan tools write —
    /// the plan's and its tasks' — is named in the notice only.
    /// </summary>
    public static AgentHighlightScreen ResponsePlans { get; } = new("response_plans", AgentItemKinds.ResponsePlan,
        new Dictionary<string, string>(StringComparer.Ordinal),
        new[] { "name", "description", "notes", "status", "approved", "risk", "has_been_updated" }
            .Concat(EditTools.AgentResponsePlanDeletionTools.PlanFields).ToArray(), // T630: what a plan's deletion takes
        new[] { EditTools.AgentResponsePlanTools.TaskFieldPrefix });

    /// <summary>
    /// The finding detail panel (VulnerabilitiesView): the lifecycle shows in its timeline, notes in its actions. T578: a
    /// risk link (one row per risk) lights no control there; it is named in the notice. T667, T668: nor a batch's dialog
    /// rows (item_n.…); presence records each finding's own field names, which the map above covers. T635: nor what
    /// delete_finding removes, a count per kind (its linked risks, one row each, are the unlinked-risk rows). T636: nor what
    /// create_finding and update_finding_fields write, except the fix team.
    /// </summary>
    public static AgentHighlightScreen Findings { get; } = new("findings", AgentItemKinds.Finding, Map(
        ("lifecycle_status", "Timeline"), ("justification", "Timeline"), ("fix_team", "FixTeam"), ("note", "Actions")),
        EditTools.AgentFindingDeletionTools.Fields.Union(EditTools.AgentFindingEditTools.Fields).ToArray(), new[]
        {
            EditTools.AgentRiskLinkTools.LinkedFieldPrefix, EditTools.AgentRiskLinkTools.UnlinkedFieldPrefix,
            EditTools.AgentFindingBatchTools.ItemFieldPrefix
        });

    /// <summary>
    /// The host detail panel (HostsView). M91 (T597–T599): the name, addresses, status, team and entity update_host writes,
    /// and delete_host's counts, light no control there; they are named in the notice.
    /// </summary>
    public static AgentHighlightScreen Hosts { get; } = new("hosts", AgentItemKinds.Host, Map(
        ("comment", "Comment"), ("os", "Os")),
        new[]
        {
            EditTools.AgentHostTools.HostNameField, EditTools.AgentHostTools.IpField, EditTools.AgentHostTools.FqdnField,
            EditTools.AgentHostTools.StatusField, EditTools.AgentHostTools.TeamField, EditTools.AgentHostTools.EntityField,
            EditTools.AgentHostTools.FindingsDeletedField, EditTools.AgentHostTools.ServicesDeletedField
        });

    /// <summary>The entity form (EntityForm): a field's control is the property field of the same key.</summary>
    // M79 (T506–T508): the type, the parent, the values NetRisk sets on a new entity, a batch's tree and its items, and a
    // deletion's entities and risk count are named in the notice; the form has no control that lights for them. T559: nor an
    // application link (one row per application), since the form's multi-select lights nothing. T573: nor a responsible
    // person (one row each), nor the "responsible now" row that only shows who holds the field before the change. T575: nor
    // create_person's "same name" row, which only lists who else is registered under the name. T633: a person's e-mail and
    // phone light their own fields. T634: delete_person's count of the fields it removes is named in the notice. T660: so is
    // a process's document an agent deleted: the panel beside the form lists documents and lights none.
    public static AgentHighlightScreen EntityForm { get; } = new("entity_form", AgentItemKinds.Entity, Map(
        ("name", "name"), ("description", "description"), ("objective", "objective"), ("technology", "technology"),
        ("email", "email"), ("phoneNumber", "phoneNumber")),
        new[]
        {
            EditTools.AgentEntityTools.DefinitionField, EditTools.AgentEntityTools.ParentField,
            EditTools.AgentEntityTools.DefaultsField, EditTools.AgentEntityTools.TreeField,
            EditTools.AgentEntityTools.RisksFiledUnderField, McpDispatcher.BatchCreatedField,
            EditTools.AgentEntityResponsibleTools.CurrentField, EditTools.AgentEntityTools.SameNameField,
            EditTools.AgentPersonTools.PersonalFieldsField
        }.Concat(EditTools.AgentEntityDocumentTools.DeletionFields).ToArray(),
        new[] { EditTools.AgentEntityTools.BatchItemFieldPrefix, EditTools.AgentEntityTools.DeletedEntityFieldPrefix }
            .Concat(EditTools.AgentEntityLinkTools.FieldPrefixes).Concat(EditTools.AgentEntityResponsibleTools.FieldPrefixes)
            .ToArray());

    /// <summary>
    /// The assessment run dialog: comments only; it shows no analyst and no answers. M88 (T562–T566): the run tools' rows
    /// (the run's target, answered questions, a new run's fields, evidence and impact) are named in the notice; the run
    /// viewer lights the questions themselves (<see cref="AssessmentRunCowork"/>).
    /// </summary>
    public static AgentHighlightScreen AssessmentRunDialog { get; } = new("assessment_run_dialog", AgentItemKinds.AssessmentRun,
        Map(("comments", "Comments")), new[] { "analyst", "answer" },
        // T577 (S76): a run's or an answer's risk link, one row each, named in the notice; the viewer's Risks panels re-read.
        EditTools.AgentAssessmentRunTools.FieldPrefixes.Concat(EditTools.AgentRiskLinkTools.FieldPrefixes).ToArray());

    /// <summary>T521: the process documents panel; it lists documents and lights no field, so each one is named.</summary>
    public static AgentHighlightScreen EntityDocuments { get; } = new("entity_documents", AgentItemKinds.EntityDocument,
        new Dictionary<string, string>(StringComparer.Ordinal), EditTools.AgentEntityDocumentTools.Fields);

    /// <summary>
    /// M87 (T554): the assessment builder. Its rows name questions and options by id, so no fixed control map fits: the
    /// notice names every row, and the builder lights the card of each question a row names
    /// (<see cref="AssessmentBuilderCowork.ChangedQuestions"/>) and the questions a batch created while it was open.
    /// </summary>
    public static AgentHighlightScreen AssessmentBuilder { get; } = new("assessment_builder", AgentItemKinds.Assessment,
        new Dictionary<string, string>(StringComparer.Ordinal), new[] { McpDispatcher.BatchCreatedField },
        EditTools.AgentAssessmentStructureTools.FieldPrefixes);

    /// <summary>
    /// M102 (S80): the Risk Governance workspace's correlations, indicators and reassessment events. Its lists bind no agent
    /// highlights, so every field their tools write is named in the notice only.
    /// </summary>
    public static AgentHighlightScreen RiskCorrelations { get; } = new("risk_correlations", AgentItemKinds.RiskCorrelation,
        new Dictionary<string, string>(StringComparer.Ordinal), EditTools.AgentRiskCorrelationTools.Fields,
        EditTools.AgentRiskCorrelationTools.FieldPrefixes);

    public static AgentHighlightScreen Kris { get; } = new("kris", AgentItemKinds.Kri,
        new Dictionary<string, string>(StringComparer.Ordinal), EditTools.AgentKriTools.Fields,
        EditTools.AgentKriTools.FieldPrefixes);

    public static AgentHighlightScreen ReassessmentEvents { get; } = new("reassessment_events", AgentItemKinds.ReassessmentEvent,
        new Dictionary<string, string>(StringComparer.Ordinal), EditTools.AgentReassessmentTools.Fields,
        EditTools.AgentReassessmentTools.FieldPrefixes);

    /// <summary>M103 (S80): the workspace's Committees section, whose fields bind no agent highlights either.</summary>
    public static AgentHighlightScreen RiskCommittees { get; } = new("risk_committees", AgentItemKinds.RiskCommittee,
        new Dictionary<string, string>(StringComparer.Ordinal), EditTools.AgentCommitteeTools.Fields,
        EditTools.AgentCommitteeTools.FieldPrefixes);

    /// <summary>M104 (S80): the workspace's Third parties section, whose fields bind no agent highlights either.</summary>
    public static AgentHighlightScreen ThirdParties { get; } = new("third_parties", AgentItemKinds.ThirdParty,
        new Dictionary<string, string>(StringComparer.Ordinal), EditTools.AgentThirdPartyTools.Fields,
        EditTools.AgentThirdPartyTools.FieldPrefixes);

    /// <summary>M105 (S80): the Data catalogue, Legal requirements and Impact reports sections, which bind none either.</summary>
    public static AgentHighlightScreen DataCatalogue { get; } = new("data_catalogue", AgentItemKinds.DataCatalogueRecord,
        new Dictionary<string, string>(StringComparer.Ordinal), EditTools.AgentDataCatalogueTools.Fields,
        EditTools.AgentDataCatalogueTools.FieldPrefixes);

    public static AgentHighlightScreen LegalRequirements { get; } = new("legal_requirements", AgentItemKinds.LegalRequirement,
        new Dictionary<string, string>(StringComparer.Ordinal), EditTools.AgentLegalRequirementTools.Fields);

    public static AgentHighlightScreen ImpactReports { get; } = new("impact_reports", AgentItemKinds.Dpia,
        new Dictionary<string, string>(StringComparer.Ordinal), EditTools.AgentDpiaTools.Fields, EditTools.AgentDpiaTools.FieldPrefixes);

    /// <summary>M106 (S80): the AI models section, likewise a governance grid: nothing marked, everything counted.</summary>
    public static AgentHighlightScreen AiModels { get; } = new("ai_models", AgentItemKinds.AiModel,
        new Dictionary<string, string>(StringComparer.Ordinal), EditTools.AgentAiModelTools.Fields, EditTools.AgentAiModelTools.FieldPrefixes);

    public static IReadOnlyList<AgentHighlightScreen> All { get; } = new[]
    {
        Risks, Incidents, Findings, Hosts, EntityForm, AssessmentRunDialog, ResponsePlans, EntityDocuments, AssessmentBuilder,
        RiskCorrelations, Kris, ReassessmentEvents, RiskCommittees, ThirdParties, DataCatalogue, LegalRequirements,
        ImpactReports, AiModels
    };

    /// <summary>The screen a watcher of <paramref name="kind"/> highlights on (the list screens and the entity form).</summary>
    public static AgentHighlightScreen? ForKind(string kind) => kind switch
    {
        AgentItemKinds.Risk => Risks,
        AgentItemKinds.Incident => Incidents,
        AgentItemKinds.ResponsePlan => ResponsePlans,
        AgentItemKinds.Finding => Findings,
        AgentItemKinds.Host => Hosts,
        AgentItemKinds.Entity => EntityForm,
        AgentItemKinds.AssessmentRun => AssessmentRunDialog,
        AgentItemKinds.EntityDocument => EntityDocuments,
        AgentItemKinds.Assessment => AssessmentBuilder,
        AgentItemKinds.RiskCorrelation => RiskCorrelations,
        AgentItemKinds.Kri => Kris,
        AgentItemKinds.ReassessmentEvent => ReassessmentEvents,
        AgentItemKinds.RiskCommittee => RiskCommittees,
        AgentItemKinds.ThirdParty => ThirdParties,
        AgentItemKinds.DataCatalogueRecord => DataCatalogue,
        AgentItemKinds.LegalRequirement => LegalRequirements,
        AgentItemKinds.Dpia => ImpactReports,
        AgentItemKinds.AiModel => AiModels,
        _ => null
    };
}
