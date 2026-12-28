using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Models;
using GUIClient.Tools;
using GUIClient.Tools.Hosts;
using GUIClient.Tools.Navigation;
using Microsoft.Extensions.DependencyInjection;
using Model.Entities;

namespace GUIClient.Agents.ReadTools;

/// <summary>The ClientServices the read tools wrap — the same instances the GUI's own screens use.</summary>
public sealed record AgentReadServices(
    IRisksService Risks,
    IMitigationService Mitigations,
    IVulnerabilitiesService Findings,
    IIncidentsService Incidents,
    IIncidentResponsePlansService ResponsePlans,
    IAssessmentsService Assessments,
    IAssessmentEvidenceService AssessmentEvidence,
    IEntitiesService Entities,
    IHostsService Hosts,
    IUsersService Users,
    IExploitationSignalsService Signals,
    IRiskFlagsService RiskFlags)
{
    /// <summary>T627, T628 (S80): a risk's tasks, acceptances and what delete_risk counts; absent, get_risk and
    /// get_risk_mitigation leave those fields null.</summary>
    public IRiskGovernanceService? Governance { get; init; }

    /// <summary>M101 (T640, T641, S80): the Risk Governance workspace's sections; absent, their read tools are not composed.</summary>
    public AgentWorkspaceServices? Workspace { get; init; }

    /// <summary>T660 (S80): a process's documents, listed and nothing else; absent, list_entity_documents answers unavailable.</summary>
    public IAgentEntityDocumentList? Documents { get; init; }
}

/// <summary>
/// M101: the ClientServices the Risk Governance workspace reads (<c>Track9WorkspaceViewModel</c> and its section view-models),
/// beside <see cref="AgentReadServices.RiskFlags"/> and <see cref="AgentReadServices.Risks"/>, which it reads too.
/// </summary>
public sealed record AgentWorkspaceServices(
    ITreatmentEconomicsService TreatmentEconomics,
    ITailRiskService TailRisk,
    IMonitoringService Monitoring,
    IDecisionCycleService DecisionCycle,
    IThirdPartiesService ThirdParties,
    IDataCatalogueService DataCatalogue,
    IAiGovernanceService AiModels);

/// <summary>
/// The M62 read tools (T351, S55 tool surface). Each is a thin wrapper over existing ClientServices calls that reach the
/// API with the current session — never a process-wide cache — with a permission rule that mirrors the API policy of the
/// endpoints it calls (T350, <see cref="AgentToolInventory"/>), bounded paging and text, and an allowlist result (T352).
/// </summary>
public static class AgentReadToolCatalog
{
    public static readonly string[] ReviewPermissions =
        { "review_insignificant", "review_low", "review_medium", "review_high", "review_veryhigh" };

    public const string ResponsePlansPermission = "incident-response-plans";

    /// <summary>The composition the GUI uses: services and module tool sources (<see cref="IAgentToolSource"/>) from DI.</summary>
    public static IReadOnlyList<IAgentTool> Create(IServiceProvider services) =>
        Create(new AgentReadServices(
                services.GetRequiredService<IRisksService>(),
                services.GetRequiredService<IMitigationService>(),
                services.GetRequiredService<IVulnerabilitiesService>(),
                services.GetRequiredService<IIncidentsService>(),
                services.GetRequiredService<IIncidentResponsePlansService>(),
                services.GetRequiredService<IAssessmentsService>(),
                services.GetRequiredService<IAssessmentEvidenceService>(),
                services.GetRequiredService<IEntitiesService>(),
                services.GetRequiredService<IHostsService>(),
                services.GetRequiredService<IUsersService>(),
                services.GetRequiredService<IExploitationSignalsService>(),
                services.GetRequiredService<IRiskFlagsService>())
            {
                Governance = services.GetService<IRiskGovernanceService>(),
                Workspace = WorkspaceOf(services),
                Documents = AgentEntityDocumentStore.From(services)
            },
            services.GetServices<IAgentToolSource>().SelectMany(source => source.Tools));

    /// <summary>The workspace's sections from DI: the read tools' (M101) and the write tools' (M102) alike.</summary>
    internal static AgentWorkspaceServices WorkspaceOf(IServiceProvider services) => new(
        services.GetRequiredService<ITreatmentEconomicsService>(),
        services.GetRequiredService<ITailRiskService>(),
        services.GetRequiredService<IMonitoringService>(),
        services.GetRequiredService<IDecisionCycleService>(),
        services.GetRequiredService<IThirdPartiesService>(),
        services.GetRequiredService<IDataCatalogueService>(),
        services.GetRequiredService<IAiGovernanceService>());

    /// <param name="moduleTools">
    /// Tools a module composes itself — the Cyber Risk Overview's (<c>Tools/RiskIndex/RiskOverviewAgentTools</c>), since
    /// only the module names the index contracts (S40 §11.5).
    /// </param>
    public static IReadOnlyList<IAgentTool> Create(AgentReadServices s, IEnumerable<IAgentTool> moduleTools) =>
        Session().Concat(Risks(s)).Concat(EditTools.AgentRiskTechniqueTools.Reads(s))
            .Concat(EditTools.AgentRiskMitigationTools.Reads(s)).Concat(EditTools.AgentRiskFlagTools.Reads(s)).Concat(Findings(s))
            .Concat(Incidents(s)).Concat(EditTools.AgentResponsePlanTools.Reads(s)).Concat(Assessments(s))
            .Concat(EditTools.AgentAssessmentStructureTools.Reads(s.Assessments)).Concat(Inventory(s))
            // T632 (S80): the person's record, found and read — the name only.
            .Concat(EditTools.AgentPersonTools.Reads(s))
            // T660 (S80): a process's documents, by id and file name.
            .Concat(EditTools.AgentEntityDocumentTools.Reads(s))
            // M101 (T640, T641, S80): the Risk Governance workspace, read.
            .Concat(AgentWorkspaceReadTools.Reads(s))
            .Concat(moduleTools).ToList();

    private static IEnumerable<IAgentTool> Session()
    {
        yield return new AgentReadTool<AgentWhoAmI>("whoami",
            "The NetRisk user you are working as: their name and role names. Never returns a token or a key.",
            AgentToolPermission.SignedIn, AgentSchema.Object(),
            (call, _, _) =>
            {
                var user = call.User ?? throw new AgentToolException("unavailable", "Nobody is signed in to NetRisk.");
                var roles = new List<string>();
                if (!string.IsNullOrWhiteSpace(user.UserRole)) roles.Add(AgentReadMap.Title(user.UserRole)!);
                // The server issues the Admin role claim for the admin flag whatever the role is called.
                if (AdminRoleClaim.IsHeldBy(user) && !roles.Contains("Admin", StringComparer.Ordinal)) roles.Add("Admin");
                return Task.FromResult(new AgentWhoAmI(AgentReadMap.Title(user.UserName ?? user.UserAccount) ?? "", roles));
            });
    }

    private static IEnumerable<IAgentTool> Risks(AgentReadServices s)
    {
        // RequireRiskmanagement on GET /Risks, /Risks/{id}/Scoring and /Risks/{id}/Mitigation.
        var risks = AgentToolPermission.RoleOrPermission("Administrator", "riskmanagement");

        yield return new AgentReadTool<AgentPage<AgentRiskSummary>>("search_risks",
            "Search the risk register by text in the subject or reference id, optionally by status. Newest first.",
            risks,
            AgentSchema.Object(new[]
            {
                AgentSchema.Text("query", AgentResultLimits.MaxQueryLength, "Text to find in the subject or reference id."),
                AgentSchema.Text("status", 64, "Exact risk status, e.g. 'New' or 'Mitigation Planned'."),
                AgentSchema.Flag("include_closed", "Include closed risks (default false).")
            }.Concat(AgentSchema.Paging()).ToArray()),
            async (call, args, ct) =>
            {
                var query = args.Text("query", AgentResultLimits.MaxQueryLength);
                var status = args.Text("status", 64);
                var (page, pageSize) = args.Paging();
                var all = await s.Risks.GetAllRisksAsync(args.Flag("include_closed", false)) ?? throw AgentToolErrors.NoAnswerError();
                // T362: withheld before the query is matched, so the count says nothing about what a withheld risk says.
                var visible = await call.Classification.KeepAsync(all, AgentItemLinks.ForRisk, ct);
                var matching = visible
                    .Where(r => query is null || Contains(r.Subject, query) || Contains(r.ReferenceId, query))
                    .Where(r => status is null || string.Equals(r.Status, status, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(r => r.LastUpdate).ThenBy(r => r.Id);
                return AgentPage<AgentRiskSummary>.Of(matching, page, pageSize, AgentReadMap.RiskSummary);
            });

        yield return new AgentReadTool<AgentRiskDetail>("get_risk",
            "One risk: subject, status, owner, assessment and notes, scenario, links and current score; for the review " +
            "tools, also its closure when closed (reason and superseding risk), how far its mitigation is " +
            "(mitigation_percent) and whether a review was requested. For a user who may delete risks, also what " +
            "delete_risk would delete with it, by count and id (dependants) and their sum (total_dependants), which " +
            "delete_risk takes as expected_dependant_count; null when it could not be read.",
            risks, AgentSchema.Object(AgentSchema.Id("risk_id", "The risk id.")),
            async (call, args, ct) =>
            {
                var id = args.Id("risk_id");
                // IRisksService has no single-risk read; the register list (closed included) is the call the GUI uses.
                var all = await s.Risks.GetAllRisksAsync(includeClosed: true) ?? throw AgentToolErrors.NoAnswerError();
                var risk = all.FirstOrDefault(r => r.Id == id) ?? throw AgentToolErrors.NotFoundError("risk");
                await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForRisk(risk), cancellationToken: ct);
                // A risk without a score or an entity reads as null; any other failure fails the whole read. Both are part
                // of the version (M72 D3), read the same way update_risk reads them.
                var scoring = await AgentRiskReads.ScoringAsync(s.Risks, id);
                var entityId = await AgentRiskReads.EntityIdAsync(s.Risks, id);
                // M72: what close_risk decides on. GET /Risks/{id}/Mitigation and /Closure (RequireRiskmanagement, this
                // tool's rule) and GET /Risks/CloseReasons (valid user); the closure only for a closed risk.
                var mitigation = await s.Mitigations.GetByRiskIdAsync(id);
                var closure = risk.CloseId is null ? null : await ClosureAsync(s, call, all, id, ct);
                var dependants = await DependantsAsync(s, call, risk, ct);
                return AgentReadMap.RiskDetail(risk, scoring, entityId, closure, mitigation?.MitigationPercent)
                    with { TotalDependants = dependants?.Total, Dependants = dependants };
            });

        // T354: the lists create_risk takes ids from (EditRiskViewModel's two pickers). GET /Risks/Categories and /Sources
        // need only a valid user; the tool keeps the risk module's rule, stricter than the server, as the entity tools do.
        yield return new AgentReadTool<AgentRiskOptions>("list_risk_categories_and_sources",
            "The risk categories and risk sources NetRisk offers, by id and name: the ids create_risk takes.",
            risks, AgentSchema.Object(),
            async (_, _, _) =>
            {
                var categories = await s.Risks.GetRiskCategoriesAsync() ?? throw AgentToolErrors.NoAnswerError();
                var sources = (s.Risks.GetRiskSourcesAsync() is { } pending ? await pending : null)
                              ?? throw AgentToolErrors.NoAnswerError();
                return new AgentRiskOptions(
                    categories.OrderBy(c => c.Value).Take(AgentResultLimits.MaxNestedItems)
                        .Select(c => new AgentOption(c.Value, AgentReadMap.Title(c.Name) ?? "")).ToList(),
                    sources.OrderBy(x => x.Value).Take(AgentResultLimits.MaxNestedItems)
                        .Select(x => new AgentOption(x.Value, AgentReadMap.Title(x.Name) ?? "")).ToList());
            });

        // M72: the values close_risk and update_risk_classification take — the spec's open point "where the agent learns
        // the valid close reasons, likelihoods and impacts". GET /Risks/CloseReasons, /Probabilities and /Impacts need a
        // valid user only; the tool keeps the risk module's rule, stricter, as list_risk_categories_and_sources does.
        yield return new AgentReadTool<AgentRiskReviewOptions>("list_risk_review_options",
            "The values the risk-review tools take, by id and name: the close reasons (close_risk's close_reason_id) and " +
            "the likelihood and impact levels of the classic score (update_risk_classification's likelihood and impact).",
            risks, AgentSchema.Object(),
            async (_, _, _) =>
            {
                var reasons = await Task.Run(() => s.Risks.GetRiskCloseReasons()) ?? throw AgentToolErrors.NoAnswerError();
                var likelihoods = await s.Risks.GetProbabilitiesAsync() ?? throw AgentToolErrors.NoAnswerError();
                var impacts = await s.Risks.GetImpactsAsync() ?? throw AgentToolErrors.NoAnswerError();
                return new AgentRiskReviewOptions(
                    Options(reasons.Select(r => (r.Value, (string?)r.Name))),
                    Options(likelihoods.Select(l => (l.Value, l.Name))),
                    Options(impacts.Select(i => (i.Value, i.Name))));
            });

        // M72 D8: the people update_risk_classification may name as owner or manager — the list the GUI's risk screen fills
        // its owner and manager pickers from (GET /Users/Listings, UsersController: RequireValidUser), read from the API every
        // time (never UsersRestService's process-wide cache). Personal data (LGPD): an id and a display name only, capped,
        // searched by name, never paged; the risk module's rule (the screen's audience, stricter than the route) and never
        // the third line, which can set no owner or manager.
        yield return new AgentReadTool<AgentRiskAssignees>("list_risk_assignees",
            "The people NetRisk lets be a risk's owner or manager, by id and display name only (never a login, e-mail, " +
            $"phone or role): the ids update_risk_classification takes for owner_id and manager_id. At most " +
            $"{AgentRiskReads.AssigneeCap}, by name; narrow the list with query (part of the name).",
            AgentToolPermission.RoleOrPermission("Administrator", "riskmanagement").And(AgentToolPermission.NotThirdLine),
            AgentSchema.Object(AgentSchema.Text("query", AgentRiskReads.AssigneeQueryLength,
                "Part of the person's name, any case.")),
            async (_, args, _) =>
            {
                args.Only("query");
                var query = args.Text("query", AgentRiskReads.AssigneeQueryLength);
                var matching = (await AgentRiskReads.AssigneesAsync(s.Users))
                    .Where(p => query is null || Contains(p.Name, query))
                    .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Id)
                    .ToList();
                return new AgentRiskAssignees(
                    matching.Take(AgentRiskReads.AssigneeCap).Select(p => new AgentOption(p.Id, AgentReadMap.Title(p.Name) ?? ""))
                        .ToList(),
                    matching.Count, matching.Count > AgentRiskReads.AssigneeCap);
            });

        yield return new AgentReadTool<AgentRiskMitigation>("get_risk_mitigation",
            "The mitigation plan of one risk: strategy, effort, cost, owner, solution and progress, and its 'version', " +
            "which update_risk_mitigation takes; and its tasks (at most " + AgentResultLimits.MaxNestedItems + ", by id: " +
            "title, status, due date, owner id, whether completion evidence was recorded and the 'version' " +
            "cancel_mitigation_task takes) with total_tasks — both null when the tasks could not be read.",
            risks, AgentSchema.Object(AgentSchema.Id("risk_id", "The risk id.")),
            async (call, args, ct) =>
            {
                await EnsureRiskVisibleAsync(s, call, args.Id("risk_id"), ct);
                var mitigation = await s.Mitigations.GetByRiskIdAsync(args.Id("risk_id"))
                                 ?? throw AgentToolErrors.NotFoundError("mitigation for a risk");
                // T628: GET /Risks/{id}/MitigationTasks (RequireRiskmanagement, this tool's rule); lenient, never "none".
                var tasks = await TasksAsync(s, args.Id("risk_id"));
                return AgentReadMap.Mitigation(mitigation) with
                {
                    Tasks = tasks?.OrderBy(t => t.Id).Take(AgentResultLimits.MaxNestedItems).Select(AgentReadMap.MitigationTask)
                        .ToList(),
                    TotalTasks = tasks?.Count
                };
            });

        // RequireMgmtReviewAccess on GET /Risks/{id}/MgmtReviews: one of the review permissions, no role.
        yield return new AgentReadTool<AgentRiskReviews>("list_risk_reviews",
            "The management reviews of one risk, newest first: decision, reviewer, next step and next review date.",
            AgentToolPermission.AnyOf(ReviewPermissions),
            AgentSchema.Object(AgentSchema.Id("risk_id", "The risk id."), NestedPage("page", "reviews"), ItemsPerPage),
            async (call, args, ct) =>
            {
                var id = args.Id("risk_id");
                var page = NestedPageOf(args, "page");
                await EnsureRiskVisibleAsync(s, call, id, ct);
                var reviews = s.Risks.GetRiskMgmtReviews(id) ?? throw AgentToolErrors.NoAnswerError();
                return new AgentRiskReviews(id, AgentPage<AgentRiskReview>.Of(
                    reviews.OrderByDescending(r => r.SubmissionDate), page, ItemsPerPageOf(args),
                    AgentReadMap.Review));
            });
    }

    private static IEnumerable<IAgentTool> Findings(AgentReadServices s)
    {
        var findings = AgentToolPermission.Granted("vulnerabilities");

        yield return new AgentReadTool<AgentPage<AgentFindingSummary>>("search_findings",
            "Search vulnerabilities and findings with the findings screen's filter language (e.g. 'title@=*openssl', " +
            "'severity==Critical'; 'assessmentRunId==12' lists the findings assessment run 12 raised, each carrying its " +
            "assessment_run_id). An empty filter lists everything, one page at a time.",
            findings,
            AgentSchema.Object(new[]
            {
                AgentSchema.Text("filter", AgentResultLimits.MaxFilterLength,
                    "Filter expression as typed in the findings screen; the server validates it.")
            }.Concat(AgentSchema.Paging()).ToArray()),
            async (call, args, ct) =>
            {
                var filter = args.Text("filter", AgentResultLimits.MaxFilterLength) ?? "";
                var (page, pageSize) = args.Paging();
                var answer = await s.Findings.GetFilteredAsync(pageSize, page, filter) ?? throw AgentToolErrors.NoAnswerError();
                var pageItems = (answer.Item1 ?? throw AgentToolErrors.NoAnswerError()).Take(pageSize).ToList();
                // T362: the server pages and filters, so a withheld finding is dropped from this page and counted; the
                // page may come back shorter than page_size, and the total still counts it (a known gap, spec M64).
                var items = (await call.Classification.KeepAsync(pageItems, AgentItemLinks.ForFinding, ct))
                    .Select(AgentReadMap.FindingSummary).ToList();
                var total = Math.Max(answer.Item2, pageItems.Count);
                return new AgentPage<AgentFindingSummary>(items, total, page, pageSize, (long)page * pageSize < total);
            });

        yield return new AgentReadTool<AgentFindingDetail>("get_finding",
            "One vulnerability or finding: description, solution, scores, detection dates, host, status, the risks it is " +
            "linked to (risk_ids, those this user can see; link_risk_to_finding and unlink_risk_from_finding change them), the " +
            "'version' update_finding_fields and the other finding tools take " +
            "and, when an assessment raised it, the assessment run it came from (assessment_run_id). For a user who may delete " +
            "findings, also what delete_finding would remove with it, by count, and whether an import keeps it, which refuses " +
            "the deletion (dependants), and total_dependants, which delete_finding takes as expected_dependant_count; null " +
            "when it could not be read.",
            findings, AgentSchema.Object(AgentSchema.Id("finding_id", "The finding (vulnerability) id.")),
            async (call, args, ct) =>
            {
                var finding = await s.Findings.GetOneAsync(args.Id("finding_id")) ?? throw AgentToolErrors.NoAnswerError();
                await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForFinding(finding), cancellationToken: ct);
                var dependants = await FindingDependantsAsync(s, call, finding);
                return AgentReadMap.FindingDetail(finding) with { TotalDependants = dependants?.Total, Dependants = dependants };
            });

        yield return new AgentReadTool<AgentFindingLifecycle>("get_finding_lifecycle",
            "The triage lifecycle history of one finding, newest first: each status change, its source and justification.",
            findings,
            AgentSchema.Object(AgentSchema.Id("finding_id", "The finding (vulnerability) id."), NestedPage("page", "changes"), ItemsPerPage),
            async (call, args, ct) =>
            {
                var id = args.Id("finding_id");
                var page = NestedPageOf(args, "page");
                if (call.Classification.IsActive)
                {
                    var finding = await s.Findings.GetOneAsync(id) ?? throw AgentToolErrors.NoAnswerError();
                    await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForFinding(finding), cancellationToken: ct);
                }
                var history = await s.Findings.GetStatusHistoryAsync(id) ?? throw AgentToolErrors.NoAnswerError();
                return new AgentFindingLifecycle(id, AgentPage<AgentFindingLifecycleEntry>.Of(
                    history.OrderByDescending(h => h.ChangedAt), page, ItemsPerPageOf(args),
                    AgentReadMap.LifecycleEntry));
            });
    }

    private static IEnumerable<IAgentTool> Incidents(AgentReadServices s)
    {
        var incidents = AgentToolPermission.Granted("incident_management");
        var plans = AgentToolPermission.Granted(ResponsePlansPermission);

        yield return new AgentReadTool<AgentPage<AgentIncidentSummary>>("search_incidents",
            "Search incidents by text in the name, code or category, optionally by status. Most recently reported first.",
            incidents,
            AgentSchema.Object(new[]
            {
                AgentSchema.Text("query", AgentResultLimits.MaxQueryLength, "Text to find in the name, code or category."),
                AgentSchema.Int("status", 0, 1000, "Exact incident status id.")
            }.Concat(AgentSchema.Paging()).ToArray()),
            async (call, args, ct) =>
            {
                var query = args.Text("query", AgentResultLimits.MaxQueryLength);
                var status = args.OptionalInt("status", 0, 1000);
                var (page, pageSize) = args.Paging();
                var all = await s.Incidents.GetAllAsync() ?? throw AgentToolErrors.NoAnswerError();
                var matching = (await call.Classification.KeepAsync(all, AgentItemLinks.ForIncident, ct))
                    .Where(i => query is null || Contains(i.Name, query) || Contains(i.Category, query)
                                || Contains(AgentReadMap.IncidentCode(i), query))
                    .Where(i => status is null || i.Status == status)
                    .OrderByDescending(i => i.ReportDate).ThenBy(i => i.Id);
                return AgentPage<AgentIncidentSummary>.Of(matching, page, pageSize, AgentReadMap.IncidentSummary);
            });

        yield return new AgentReadTool<AgentIncidentDetail>("get_incident",
            "One incident with its description, impact, cause, solution, linked response plans and a dated timeline: the " +
            "incident's own dates, and the entries people recorded (event 'action'), each with the entry_id and version that " +
            "update_incident_timeline_entry and delete_incident_timeline_entry take and whether you wrote it (written_by_you: " +
            "only its author may change or delete it). total_timeline_entries counts the recorded entries on every page, which " +
            "delete_incident_timeline_entry takes as expected_entry_count; null, with no entry listed, when they could not be " +
            "read. For a user who may delete incidents, also what delete_incident would remove with it and what refuses it, by count and " +
            "id (dependants), and total_dependants, which delete_incident takes as expected_dependant_count; null when it " +
            "could not be read.",
            incidents,
            AgentSchema.Object(AgentSchema.Id("incident_id", "The incident id."), NestedPage("timeline_page", "timeline entries"), ItemsPerPage),
            async (call, args, ct) =>
            {
                var id = args.Id("incident_id");
                var timelinePage = NestedPageOf(args, "timeline_page");
                // IIncidentsService has no single-incident read; the list is the call the GUI uses.
                var all = await s.Incidents.GetAllAsync() ?? throw AgentToolErrors.NoAnswerError();
                var incident = all.FirstOrDefault(i => i.Id == id) ?? throw AgentToolErrors.NotFoundError("incident");
                await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForIncident(incident), cancellationToken: ct);
                var planIds = await s.Incidents.GetIncidentResponsPlanIdsByIdAsync(id) ?? throw AgentToolErrors.NoAnswerError();
                var dependants = await IncidentDependantsAsync(s, call, id);
                var recorded = await TimelineAsync(s, id);
                return AgentReadMap.IncidentDetail(incident, planIds, recorded, call.User?.UserId, timelinePage, ItemsPerPageOf(args))
                    with { TotalDependants = dependants?.Total, Dependants = dependants };
            });

        yield return new AgentReadTool<AgentPage<AgentResponsePlanSummary>>("search_response_plans",
            "Search incident response plans by text in the name. Most recently updated first.",
            plans,
            AgentSchema.Object(new[]
            {
                AgentSchema.Text("query", AgentResultLimits.MaxQueryLength, "Text to find in the plan name.")
            }.Concat(AgentSchema.Paging()).ToArray()),
            async (_, args, _) =>
            {
                var query = args.Text("query", AgentResultLimits.MaxQueryLength);
                var (page, pageSize) = args.Paging();
                var all = await s.ResponsePlans.GetAllAsync() ?? throw AgentToolErrors.NoAnswerError();
                var matching = all.Where(p => query is null || Contains(p.Name, query))
                    .OrderByDescending(p => p.LastUpdate).ThenBy(p => p.Id);
                return AgentPage<AgentResponsePlanSummary>.Of(matching, page, pageSize, AgentReadMap.PlanSummary);
            });

        yield return new AgentReadTool<AgentResponsePlanDetail>("get_response_plan",
            "One incident response plan with a page of its tasks (in execution order) and a page of its executions " +
            "(newest first); page through them with task_page and execution_page. For a user who may delete plans, also what " +
            "delete_response_plan would delete with it and what refuses it, by count and id (dependants), and " +
            "total_dependants, which delete_response_plan takes as expected_dependant_count; null when it could not be read.",
            plans,
            AgentSchema.Object(AgentSchema.Id("plan_id", "The response plan id."), NestedPage("task_page", "tasks"),
                NestedPage("execution_page", "executions"), ItemsPerPage),
            async (call, args, ct) =>
            {
                var id = args.Id("plan_id");
                var taskPage = NestedPageOf(args, "task_page");
                var executionPage = NestedPageOf(args, "execution_page");
                var plan = await s.ResponsePlans.GetByIdAsync(id, includeTasks: true) ?? throw AgentToolErrors.NoAnswerError();
                var executions = await s.ResponsePlans.GetExecutionsByPlanIdAsync(id) ?? throw AgentToolErrors.NoAnswerError();
                var dependants = await PlanDependantsAsync(s, call, plan, ct);
                return AgentReadMap.PlanDetail(plan, executions, taskPage, executionPage, ItemsPerPageOf(args))
                    with { TotalDependants = dependants?.Total, Dependants = dependants };
            });
    }

    private static IEnumerable<IAgentTool> Assessments(AgentReadServices s)
    {
        // RequireAssessmentAccess (AssessmentsController, AssessmentRunEvidenceController): the claim, no role.
        var assessments = AgentToolPermission.Claim("assessments");

        yield return new AgentReadTool<AgentPage<AgentAssessmentSummary>>("list_assessments",
            "List assessments (questionnaires), optionally by text in the name.",
            assessments,
            AgentSchema.Object(new[]
            {
                AgentSchema.Text("query", AgentResultLimits.MaxQueryLength, "Text to find in the assessment name.")
            }.Concat(AgentSchema.Paging()).ToArray()),
            async (call, args, ct) =>
            {
                var query = args.Text("query", AgentResultLimits.MaxQueryLength);
                var (page, pageSize) = args.Paging();
                var all = await s.Assessments.GetAssessmentsAsync() ?? throw AgentToolErrors.NoAnswerError();
                var matching = (await call.Classification.KeepAsync(all, a => AgentItemLinks.ForEntity(a.EntityId), ct)).Where(a => query is null || Contains(a.Name, query)).OrderBy(a => a.Id);
                return AgentPage<AgentAssessmentSummary>.Of(matching, page, pageSize, AgentReadMap.Assessment);
            });

        yield return new AgentReadTool<AgentAssessmentRuns>("list_assessment_runs",
            "The runs of one assessment, newest first: entity or host assessed, status and progress.",
            assessments,
            AgentSchema.Object(AgentSchema.Id("assessment_id", "The assessment id."), NestedPage("page", "runs"), ItemsPerPage),
            async (call, args, ct) =>
            {
                var id = args.Id("assessment_id");
                var page = NestedPageOf(args, "page");
                await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForAssessment(id), cancellationToken: ct);
                var runs = s.Assessments.GetAssessmentRuns(id) ?? throw AgentToolErrors.NoAnswerError();
                var visible = await call.Classification.KeepAsync(runs, AgentItemLinks.ForRun, ct);
                return new AgentAssessmentRuns(id, AgentPage<AgentAssessmentRun>.Of(
                    visible.OrderByDescending(r => r.RunDate), page, ItemsPerPageOf(args), AgentReadMap.AssessmentRun));
            });

        yield return new AgentReadTool<AgentAssessmentRunAnswers>("get_assessment_run_answers",
            "The answers given in one assessment run: each question and the answer chosen, a page at a time, each answer's " +
            "comment and evidence count, the risks the run and each answer are linked to (risks outside your scope are only " +
            "counted; link_risk_to_assessment_run and link_risk_to_assessment_answer add links, their unlink twins remove " +
            "them), the run's status and its answers 'version' — the one answer_assessment_questions takes.",
            assessments,
            AgentSchema.Object(AgentSchema.Id("assessment_id", "The assessment id."), AgentSchema.Id("run_id", "The run id."),
                NestedPage("page", "answers"), ItemsPerPage),
            async (call, args, ct) =>
            {
                var assessmentId = args.Id("assessment_id");
                var runId = args.Id("run_id");
                var page = NestedPageOf(args, "page");
                await EnsureRunVisibleAsync(s, call, assessmentId, runId, ct);
                var answers = s.Assessments.GetAssessmentRunAnsers(assessmentId, runId) ?? throw AgentToolErrors.NoAnswerError();
                // M86 (S72 D8): the risk links, read-only and already narrowed by the server to the user's risk scope.
                // A failure to read them leaves them out rather than failing the answers.
                var riskLinks = await s.Assessments.GetRunRiskLinksAsync(runId);
                var answerLinks = (riskLinks?.Answers ?? []).GroupBy(l => l.AnswerId)
                    .ToDictionary(g => g.Key, g => (Model.Assessments.AssessmentRiskLinkList)g.First());
                // M85 (S71): the answers the run viewer saved, of every type, additive to the legacy rows above. A
                // failure to read them leaves the list empty rather than failing the legacy answers. An answer with
                // nothing but risk links is listed too, so its links reach the agent.
                var drafts = await s.Assessments.GetDraftAnswersAsync(runId);
                // M88 (T564, S74 D7): the run's status and the answers version, digested over every answer and every
                // evidence count — not over the capped page — and handed out only when both could be read.
                var run = s.Assessments.GetAssessmentRuns(assessmentId)?.FirstOrDefault(r => r.Id == runId);
                IReadOnlyDictionary<int, int>? evidence = null;
                try
                {
                    evidence = (await s.AssessmentEvidence.GetRunEvidenceAsync(runId) ?? throw AgentToolErrors.NoAnswerError())
                        .GroupBy(e => e.QuestionId).ToDictionary(g => g.Key, g => g.Count());
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    evidence = null; // no version without the counts it digests
                }
                var version = run is not null && drafts is not null && evidence is not null
                    ? AgentVersions.AssessmentRunAnswers(run, drafts, answers, evidence)
                    : null;
                var responses = (drafts ?? [])
                    .Where(a => !string.IsNullOrEmpty(Model.Assessments.AssessmentAnswerLink.DecodeText(a.AnswerContentJson)) ||
                                a.EntityId != null || a.EntityRedacted || answerLinks.ContainsKey(a.Id) ||
                                !string.IsNullOrWhiteSpace(a.Comment) || evidence?.GetValueOrDefault(a.AssessmentQuestionId) > 0)
                    .ToList();
                var questions = responses.Count == 0
                    ? new Dictionary<int, DAL.Entities.AssessmentQuestion>()
                    : (s.Assessments.GetAssessmentQuestions(assessmentId) ?? []).ToDictionary(q => q.Id);
                // T639 (S80 D3): what delete_assessment_run counts, from the reads above, for a user who may delete runs.
                var dependants = RunDependants(call, run, drafts, answers, evidence, riskLinks);
                return new AgentAssessmentRunAnswers(assessmentId, runId, AgentPage<AgentAssessmentAnswer>.Of(
                    answers.OrderBy(a => a.QuestionId).ThenBy(a => a.Id), page, ItemsPerPageOf(args),
                    AgentReadMap.RunAnswer),
                    AgentCappedList<AgentAssessmentResponse>.Of(responses.OrderBy(a => a.AssessmentQuestionId),
                        a => AgentReadMap.Response(a, questions.GetValueOrDefault(a.AssessmentQuestionId),
                            answerLinks.GetValueOrDefault(a.Id), evidence?.GetValueOrDefault(a.AssessmentQuestionId) ?? 0)),
                    riskLinks is null ? null : AgentReadMap.RiskLinks(riskLinks.Run), version,
                    run is null ? null : AgentReadMap.RunStatus(run.Status))
                {
                    TotalDependants = dependants?.Total, Dependants = dependants
                };
            });

        yield return new AgentReadTool<AgentAssessmentEvidenceList>("list_assessment_evidence",
            "The evidence files attached to the answers of one assessment run: name, type, size and date (not the content), " +
            "with the evidence_id and version that delete_assessment_evidence takes and how many files the answer holds " +
            "(answer_files, its expected_file_count).",
            assessments,
            AgentSchema.Object(AgentSchema.Id("assessment_id", "The assessment the run belongs to."),
                AgentSchema.Id("run_id", "The run id.")),
            async (call, args, ct) =>
            {
                var assessmentId = args.Id("assessment_id");
                var runId = args.Id("run_id");
                // T362: the run is classified through its assessment, which the evidence endpoint does not name.
                await EnsureRunVisibleAsync(s, call, assessmentId, runId, ct);
                var evidence = await s.AssessmentEvidence.GetRunEvidenceAsync(runId) ?? throw AgentToolErrors.NoAnswerError();
                var files = evidence.GroupBy(e => e.QuestionId).ToDictionary(g => g.Key, g => g.Count());
                return new AgentAssessmentEvidenceList(runId, AgentCappedList<AgentAssessmentEvidence>.Of(
                    evidence.OrderBy(e => e.QuestionId).ThenBy(e => e.Timestamp),
                    e => AgentReadMap.Evidence(runId, e, files[e.QuestionId])));
            });
    }

    private static IEnumerable<IAgentTool> Inventory(AgentReadServices s)
    {
        // EntitiesController reads need only a valid user; the tools keep the GUI's stricter module rule.
        var entities = AgentToolPermission.Module(AvaliableViews.Entities);
        var hosts = AgentToolPermission.Granted("hosts");

        yield return new AgentReadTool<AgentPage<AgentEntitySummary>>("search_entities",
            "Search entities (organisation units, applications, processes, people…) by name, optionally by type.",
            entities,
            AgentSchema.Object(new[]
            {
                AgentSchema.Text("query", AgentResultLimits.MaxQueryLength, "Text to find in the entity name."),
                AgentSchema.Text("type", 64, "Entity type (definition name), e.g. 'application'.")
            }.Concat(AgentSchema.Paging()).ToArray()),
            async (call, args, ct) =>
            {
                var query = args.Text("query", AgentResultLimits.MaxQueryLength);
                var type = args.Text("type", 64);
                var (page, pageSize) = args.Paging();
                // T678: every entity's skeleton, classified whole before the filter so the withheld count never tests the
                // filter (S81 I4); the type ignores case. A server without the skeleton answers from the whole map.
                var all = await call.Classification.ReadEntityRowsAsync(s.Entities,
                    EntitySkeletonQuery.Complete(EntitySkeletonFields.Summary), ct);
                var matching = (await call.Classification.KeepAsync(all, e => AgentItemLinks.ForEntity(e.Id), ct))
                    .Where(e => type is null || string.Equals(e.Type, type, StringComparison.OrdinalIgnoreCase))
                    .Where(e => query is null || Contains(AgentReadMap.EntityName(e), query))
                    .OrderBy(e => e.Id);
                return AgentPage<AgentEntitySummary>.Of(matching, page, pageSize, AgentReadMap.EntitySummary);
            });

        yield return new AgentReadTool<AgentEntityDetail>("get_entity",
            "One entity with its properties. Only properties reviewed as safe are returned; credential-like and personal " +
            "contact properties are withheld and counted.",
            entities, AgentSchema.Object(AgentSchema.Id("entity_id", "The entity id.")),
            async (call, args, ct) =>
            {
                var id = args.Id("entity_id");
                var entity = await ReadEntityAsync(s, call, id, ct) ?? throw AgentToolErrors.NotFoundError("entity");
                await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(entity.Id), cancellationToken: ct);
                // A link to a withheld entity (a process's 'data', an application's module…) is withheld as well.
                var hidden = await WithheldReferencesAsync(call, entity, ct);
                return AgentReadMap.EntityDetail(entity, call.Withheld, hidden);
            });

        yield return new AgentReadTool<AgentEntityRelationships>("get_entity_relationships",
            "The parent and the direct children of one entity in the entity map.",
            entities, AgentSchema.Object(AgentSchema.Id("entity_id", "The entity id.")),
            async (call, args, ct) =>
            {
                var id = args.Id("entity_id");
                // T678: the entity, its children and what classifying them takes; the whole map on a server without it.
                var all = await call.Classification.ReadEntityRowsAsync(s.Entities,
                    EntitySkeletonQuery.Closure([id], children: true, EntitySkeletonFields.Summary), ct);
                var entity = all.FirstOrDefault(e => e.Id == id) ?? throw AgentToolErrors.NotFoundError("entity");
                await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(entity.Id), cancellationToken: ct);
                var parent = entity.ParentId is { } parentId ? all.FirstOrDefault(e => e.Id == parentId) : null;
                // A visible entity's parent is visible too (classes are inherited downwards); its children may not be.
                if (parent is not null && await call.Classification.IsEntityExcludedAsync(parent.Id, ct))
                {
                    call.Withheld.Add(AgentWithheldKind.Classified);
                    parent = null;
                }
                var children = await call.Classification.KeepAsync(all.Where(e => e.ParentId == id).OrderBy(e => e.Id),
                    e => AgentItemLinks.ForEntity(e.Id), ct);
                return new AgentEntityRelationships(id, parent is null ? null : AgentReadMap.EntityRef(parent),
                    AgentCappedList<AgentEntityRef>.Of(children, AgentReadMap.EntityRef));
            });

        yield return new AgentReadTool<AgentPage<AgentHostSummary>>("search_hosts",
            "Search hosts (devices) by host name, IP address or FQDN, optionally by status, sorted by host name. Use ip " +
            "and fqdn to find the host a server address belongs to, and before create_host.",
            hosts,
            AgentSchema.Object(new[]
            {
                AgentSchema.Text("query", AgentResultLimits.MaxQueryLength, "Text to find in the host name."),
                // T600 (S78 D8): the exact address and a part of the FQDN, so an agent finds a host before registering one.
                AgentSchema.Text("ip", AgentResultLimits.MaxQueryLength, "The exact IP address."),
                AgentSchema.Text("fqdn", AgentResultLimits.MaxQueryLength, "Text to find in the FQDN, ignoring case."),
                AgentSchema.Int("status", 0, 1000, "Exact host status id.")
            }.Concat(AgentSchema.Paging()).ToArray()),
            async (call, args, ct) =>
            {
                var filter = HostsFilterComposer.Compose(args.Text("query", AgentResultLimits.MaxQueryLength),
                    args.OptionalInt("status", 0, 1000), null, null, null);
                var clauses = new List<string>(3);
                if (filter.Length > 0) clauses.Add(filter);
                if (args.Text("ip", AgentResultLimits.MaxQueryLength) is { Length: > 0 } ip)
                    clauses.Add("ip==" + HostsFilterComposer.Escape(ip.Trim()));
                if (args.Text("fqdn", AgentResultLimits.MaxQueryLength) is { Length: > 0 } fqdn)
                    clauses.Add("fqdn@=*" + HostsFilterComposer.Escape(fqdn.Trim()));
                filter = string.Join(",", clauses);
                var (page, pageSize) = args.Paging();
                var (items, total) = await s.Hosts.GetFilteredAsync(pageSize, page, filter, IHostsService.DefaultSort);
                var pageItems = (items ?? throw AgentToolErrors.NoAnswerError()).Take(pageSize).ToList();
                // T362: server-paged, like findings — a withheld host leaves the page and is counted.
                var mapped = (await call.Classification.KeepAsync(pageItems, AgentItemLinks.ForHost, ct))
                    .Select(AgentReadMap.HostSummary).ToList();
                total = Math.Max(total, pageItems.Count);
                return new AgentPage<AgentHostSummary>(mapped, total, page, pageSize, (long)page * pageSize < total);
            });

        yield return new AgentReadTool<AgentHostDetail>("get_host",
            "One host with its network services and a count of its open findings by severity.",
            hosts, AgentSchema.Object(AgentSchema.Id("host_id", "The host id.")),
            async (call, args, ct) =>
            {
                var id = args.Id("host_id");
                // The filtered list endpoint, by id: always the API with this session. IHostsService.GetOne answers from a
                // process-wide cache that outlives a session.
                var (items, _) = await s.Hosts.GetFilteredAsync(1, 1, RecordNavigation.HostFilter(id), null);
                var host = items?.FirstOrDefault(h => h.Id == id) ?? throw AgentToolErrors.NotFoundError("host");
                await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForHost(host), cancellationToken: ct);
                var services = await s.Hosts.GetAllHostServiceAsync(id) ?? throw AgentToolErrors.NoAnswerError();
                var summary = await s.Hosts.GetVulnerabilitySummaryAsync(id);
                return AgentReadMap.HostDetail(host, services, summary);
            });
    }

    /// <summary>
    /// T362, for the tools that name a risk but do not read it (mitigation, reviews): the risk is read and classified
    /// first, only while the policy is active. A risk this user cannot read cannot be classified, so it is withheld.
    /// </summary>
    /// <summary>
    /// T627 (S80 D3): what delete_risk counts, read only for a user who holds delete_risk's whole rule (the review read
    /// included); null when the services are absent or any read fails — the deletion then cannot be prepared from it.
    /// </summary>
    private static async Task<AgentRiskDependants?> DependantsAsync(AgentReadServices s, AgentToolCall call,
        DAL.Entities.Risk risk, System.Threading.CancellationToken ct)
    {
        if (s.Governance is null || !EditTools.AgentWritePermissions.DeleteRisk.IsHeldBy(call.User)) return null;
        try
        {
            var all = await EditTools.RiskDependants.ReadAsync(s.Risks, s.Mitigations, s.Governance, s.RiskFlags, s.Signals,
                risk);
            return all.ToResult(await call.Classification.KeepAsync(all.Findings, AgentItemLinks.ForFinding, ct));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>
    /// T629 (S80 D3): what delete_incident counts, read only for a user who holds its rule; null when any read fails — the
    /// deletion then cannot be prepared from it.
    /// </summary>
    /// <summary>
    /// T639 (S80 D3): what delete_assessment_run counts, only for a user who holds its rule and only when every read it
    /// needs answered (the run, both answer lists, the evidence counts and the risk links); null otherwise.
    /// </summary>
    private static AgentAssessmentRunDependants? RunDependants(AgentToolCall call, DAL.Entities.AssessmentRun? run,
        IEnumerable<DAL.Entities.AssessmentRunAnswer>? drafts, IEnumerable<DAL.Entities.AssessmentRunsAnswer>? legacy,
        IReadOnlyDictionary<int, int>? evidence, Model.Assessments.AssessmentRunRiskLinks? links) =>
        EditTools.AgentWritePermissions.DeleteAssessmentRun.IsHeldBy(call.User) && run is not null && drafts is not null &&
        legacy is not null && evidence is not null && links is not null
            ? EditTools.AssessmentRunDependants.Of(run, drafts, legacy, evidence, links).ToResult()
            : null;

    /// <summary>
    /// T635 (S80 D3): what delete_finding counts, read only for a user who holds its rule; null when any read fails — the
    /// deletion then cannot be prepared from it.
    /// </summary>
    private static async Task<AgentFindingDependants?> FindingDependantsAsync(AgentReadServices s, AgentToolCall call,
        DAL.Entities.Vulnerability finding)
    {
        if (!EditTools.AgentWritePermissions.DeleteFinding.IsHeldBy(call.User)) return null;
        try
        {
            return (await EditTools.FindingDependants.ReadAsync(s.Findings, s.Signals, finding))
                .ToResult(EditTools.AgentFindingDeletionTools.KeptByImport(finding));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>
    /// T662: the entries recorded on an incident (<c>GET /Incidents/{id}/Timeline</c>, the class's own rule); null when the read
    /// fails — a server older than the route — which the answer says, never "none recorded".
    /// </summary>
    private static async Task<List<Model.DTO.IncidentTimelineEntryDto>?> TimelineAsync(AgentReadServices s, int id)
    {
        try
        {
            return await s.Incidents.GetTimelineAsync(id);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Serilog.Log.Warning("get_incident: the timeline of incident {Id} could not be read ({Error})", id, e.GetType().Name);
            return null;
        }
    }

    private static async Task<AgentIncidentDependants?> IncidentDependantsAsync(AgentReadServices s, AgentToolCall call, int id)
    {
        if (!EditTools.AgentWritePermissions.DeleteIncident.IsHeldBy(call.User)) return null;
        try
        {
            return (await EditTools.IncidentDependants.ReadAsync(s.Incidents, id)).ToResult();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>
    /// T630 (S80 D3): what delete_response_plan counts, read only for a user who holds its rule (the risk read included);
    /// only the tasks and risks the user may see are counted. Null when any read fails.
    /// </summary>
    private static async Task<AgentResponsePlanDependants?> PlanDependantsAsync(AgentReadServices s, AgentToolCall call,
        DAL.Entities.IncidentResponsePlan plan, System.Threading.CancellationToken ct)
    {
        if (!EditTools.AgentWritePermissions.DeleteResponsePlan.IsHeldBy(call.User)) return null;
        try
        {
            var all = await EditTools.ResponsePlanDependants.ReadAsync(s.ResponsePlans, s.Risks, plan.Id,
                EditTools.AgentResponsePlanDeletionTools.IsApproved(plan));
            return all.ToResult(
                await call.Classification.KeepAsync(all.Tasks, t => AgentItemLinks.ForEntity(t.AssignedToId), ct),
                await call.Classification.KeepAsync(all.Risks, AgentItemLinks.ForRisk, ct));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return null;
        }
    }

    private static async Task<List<DAL.Entities.MitigationTask>?> TasksAsync(AgentReadServices s, int riskId)
    {
        if (s.Governance is null) return null;
        try
        {
            return await s.Governance.GetTasksByRiskAsync(riskId);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static async Task EnsureRiskVisibleAsync(AgentReadServices s, AgentToolCall call, int riskId,
        System.Threading.CancellationToken ct)
    {
        if (!call.Classification.IsActive) return;
        List<DAL.Entities.Risk>? all;
        try
        {
            all = await s.Risks.GetAllRisksAsync(includeClosed: true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            all = null;
        }
        if (all is null)
        {
            call.Withheld.Add(AgentWithheldKind.Classified);
            throw AgentToolErrors.WithheldError(edit: false);
        }
        var risk = all.FirstOrDefault(r => r.Id == riskId) ?? throw AgentToolErrors.NotFoundError("risk");
        await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForRisk(risk), cancellationToken: ct);
    }

    /// <summary>
    /// M72: a closed risk's closure for get_risk — the reason by name, the date and the successor. A successor the policy
    /// withholds (or that this user's register does not hold, so it cannot be classified) is left out and counted, so a
    /// visible risk never names a withheld one. Null when the closure row is gone (404).
    /// </summary>
    private static async Task<AgentRiskClosure?> ClosureAsync(AgentReadServices s, AgentToolCall call,
        IReadOnlyList<DAL.Entities.Risk> register, int riskId, System.Threading.CancellationToken ct)
    {
        var closure = await AgentRiskReads.ClosureAsync(s.Risks, riskId);
        if (closure is null) return null;
        var reasons = await Task.Run(() => s.Risks.GetRiskCloseReasons()) ?? throw AgentToolErrors.NoAnswerError();
        var successor = closure.SupersededByRiskId;
        if (successor is { } successorId && call.Classification.IsActive &&
            (register.FirstOrDefault(r => r.Id == successorId) is not { } next ||
             await call.Classification.IsExcludedAsync(AgentItemLinks.ForRisk(next), ct)))
        {
            call.Withheld.Add(AgentWithheldKind.Classified);
            successor = null;
        }
        return new AgentRiskClosure(closure.CloseReason,
            AgentReadMap.Title(reasons.FirstOrDefault(r => r.Value == closure.CloseReason)?.Name), closure.ClosureDate, successor);
    }

    /// <summary>A NetRisk list as (id, name) options, by id, capped.</summary>
    private static List<AgentOption> Options(IEnumerable<(int Id, string? Name)> items) =>
        items.OrderBy(i => i.Id).Take(AgentResultLimits.MaxNestedItems)
            .Select(i => new AgentOption(i.Id, AgentReadMap.Title(i.Name) ?? "")).ToList();

    /// <summary>T362: an assessment run is classified by its own entity or host and by its assessment's entity.</summary>
    internal static async Task EnsureRunVisibleAsync(AgentReadServices s, AgentToolCall call, int assessmentId, int runId,
        System.Threading.CancellationToken ct)
    {
        if (!call.Classification.IsActive) return;
        await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForAssessment(assessmentId), cancellationToken: ct);
        var run = (s.Assessments.GetAssessmentRuns(assessmentId) ?? throw AgentToolErrors.NoAnswerError())
                  .FirstOrDefault(r => r.Id == runId) ?? throw AgentToolErrors.NotFoundError("run of this assessment");
        await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForRun(run), cancellationToken: ct);
    }

    /// <summary>
    /// T678 (S81 D5): the entity get_entity returns, null when there is none. With a policy active, two reads in this order —
    /// the entity, then the skeleton of it and of every entity it refers to — so what decides whether it is withheld is
    /// never older than what would be returned. A server without the skeleton answers both from one read of the whole map,
    /// as does a call with nothing to classify: an entity read afresh is never classified from an older cached map.
    /// </summary>
    private static async Task<DAL.Entities.Entity?> ReadEntityAsync(AgentReadServices s, AgentToolCall call, int id,
        System.Threading.CancellationToken ct)
    {
        if (call.Classification.IsActive)
        {
            if (await s.Entities.GetByIdFromServerAsync(id) is not { } entity) return null;
            var ids = ReferencesOf(entity).Append(id).Where(i => i > 0).Distinct().ToList();
            var query = ids.Count <= EntitySkeletonQuery.MaxIds
                ? EntitySkeletonQuery.Closure(ids)
                : EntitySkeletonQuery.Complete();
            if (await call.Classification.ReadSkeletonAsync(s.Entities, query, ct) is not null) return entity;
        }

        return (await call.Classification.ReadEntitiesAsync(s.Entities, ct)).FirstOrDefault(e => e.Id == id);
    }

    /// <summary>The ids an entity's reference properties point at, one per value that reads as an id.</summary>
    private static IEnumerable<int> ReferencesOf(DAL.Entities.Entity entity)
    {
        foreach (var property in entity.EntitiesProperties ?? Array.Empty<DAL.Entities.EntitiesProperty>())
            if (AgentDataPolicy.EntityReferenceProperties.Contains(property.Type ?? "") &&
                int.TryParse(property.Value?.Trim(), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var target))
                yield return target;
    }

    /// <summary>The ids of the withheld entities an entity's reference properties point at (T362).</summary>
    private static async Task<IReadOnlySet<int>> WithheldReferencesAsync(AgentToolCall call, DAL.Entities.Entity entity,
        System.Threading.CancellationToken ct)
    {
        var hidden = new HashSet<int>();
        if (!call.Classification.IsActive) return hidden;
        foreach (var target in ReferencesOf(entity))
            if (await call.Classification.IsEntityExcludedAsync(target, ct)) hidden.Add(target);
        return hidden;
    }

    internal static (string, System.Text.Json.Nodes.JsonObject, bool) NestedPage(string name, string what) =>
        AgentSchema.Int(name, 1, AgentResultLimits.MaxPage,
            $"Page of {what}, from 1 (default 1); 'items_per_page' items per page.");

    internal static readonly (string, System.Text.Json.Nodes.JsonObject, bool) ItemsPerPage =
        AgentSchema.Int("items_per_page", 1, AgentResultLimits.NestedPageSize,
            $"Items per page of the lists inside the item (default and maximum {AgentResultLimits.NestedPageSize}); " +
            "lower it if a page is too large.");

    internal static int NestedPageOf(AgentArgs args, string name) =>
        args.OptionalInt(name, 1, AgentResultLimits.MaxPage) ?? 1;

    internal static int ItemsPerPageOf(AgentArgs args) =>
        args.OptionalInt("items_per_page", 1, AgentResultLimits.NestedPageSize) ?? AgentResultLimits.NestedPageSize;

    internal static bool Contains(string? value, string query) =>
        value is not null && value.Contains(query, StringComparison.OrdinalIgnoreCase);
}
