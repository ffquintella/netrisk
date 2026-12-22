using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using Model.RiskFlags;
using Model.TailRisk;
using Model.TreatmentEconomics;

namespace GUIClient.Agents.ReadTools;

/// <summary>
/// M101 (T640, T641, S80): the Risk Governance workspace, read — one tool per computed section and a list and a get over
/// each editable section's records. Each reads through the section's own ClientServices call under its routes' read policy
/// (S80 D4), applies the data-class exclusion (T362) and returns an allowlist record: people and pointed-at records by id
/// (S80 D3), the item's own text clipped, every list paged or capped. Nothing here writes.
/// </summary>
public static partial class AgentWorkspaceReadTools
{
    /// <summary>The flag that counts the Gate A condition "no legitimate acceptance", the highest code a flag filter takes.</summary>
    private const int MaxFlagCode = (int)RiskFlagCode.NoLegitimateAcceptance;

    /// <summary>The longest list of risk ids a portfolio tool takes; the server's own bound is lower for the exposure.</summary>
    private const int MaxPortfolioIds = TreatmentEconomicsLimits.MaxPortfolioMitigations;

    /// <summary>A page of archive entries is at most this long: each carries two free texts and its conditions.</summary>
    internal const int ArchivePageSize = 20;

    /// <summary>A nested list of rows with text is capped here, a list of ids at <see cref="AgentResultLimits.MaxNestedItems"/>.</summary>
    private const int RowsWithText = AgentResultLimits.MaxPageSize;

    // RequireRiskmanagement on every route of the risk-level sections; the register read policies on the three registers.
    private static AgentToolPermission RiskRead => AgentToolPermission.RoleOrPermission("Administrator", "riskmanagement");
    private static AgentToolPermission ThirdPartyRead => AgentToolPermission.RegisterRead("third_party_manage");
    private static AgentToolPermission DataCatalogueRead => AgentToolPermission.RegisterRead("data_catalogue_manage");
    private static AgentToolPermission AiModelRead => AgentToolPermission.RegisterRead("ai_governance_manage");

    /// <summary>The 25 tools, or none when the workspace's services are not composed.</summary>
    public static IEnumerable<IAgentTool> Reads(AgentReadServices s)
    {
        if (s.Workspace is not { } w) yield break;
        // T640: the six computed sections.
        yield return TopRisks(s);
        yield return FlaggedRisks(s);
        yield return TreatmentPortfolio(s, w);
        yield return PortfolioExposure(s, w);
        yield return MethodologyMetrics(w);
        yield return SupplierConcentration(w);
        // T641: the records of the eleven editable sections.
        foreach (var tool in RiskRegisters(s, w)) yield return tool;
        foreach (var tool in ComplianceRegisters(s, w)) yield return tool;
    }

    // ---- shared ------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// How to classify a risk named by id: through the register this user is shown (GET /Risks, closed included), as
    /// <see cref="AgentItemLinks.ForRisk"/> reads it; a risk the register does not list cannot be classified, so it is
    /// withheld. Reads the register only while a policy is active.
    /// </summary>
    internal static async Task<Func<int, AgentItemLinks>> RiskLinksAsync(AgentReadServices s, AgentToolCall call)
    {
        if (!call.Classification.IsActive) return id => AgentItemLinks.ForRiskId(id);
        var register = await s.Risks.GetAllRisksAsync(includeClosed: true) ?? throw AgentToolErrors.NoAnswerError();
        var byId = register.GroupBy(r => r.Id).ToDictionary(g => g.Key, g => g.First());
        return id => byId.TryGetValue(id, out var risk) ? AgentItemLinks.ForRisk(risk) : AgentItemLinks.Unclassifiable;
    }

    /// <summary>
    /// <see cref="RiskLinksAsync"/> for a reader the risk register may refuse (an AI-governance reader without
    /// riskmanagement): when GET /Risks is refused while a policy is active, no risk can be classified, so every one is
    /// withheld (fail closed, S52 D4) instead of the whole record being refused.
    /// </summary>
    internal static async Task<Func<int, AgentItemLinks>> RiskLinksOrNoneAsync(AgentReadServices s, AgentToolCall call)
    {
        try
        {
            return await RiskLinksAsync(s, call);
        }
        catch (Exception ex) when (AgentToolErrors.From(ex).Status == AgentToolErrors.Refused)
        {
            return _ => AgentItemLinks.Unclassifiable;
        }
    }

    /// <summary>
    /// How to classify a third party named by id: by its entity, from the register (GET /ThirdParties, terminated ones
    /// included); one the register does not hold cannot be classified. Reads the register only while a policy is active.
    /// </summary>
    internal static async Task<Func<int, AgentItemLinks>> ThirdPartyLinksAsync(AgentWorkspaceServices w, AgentToolCall call)
    {
        if (!call.Classification.IsActive) return _ => AgentItemLinks.Nothing;
        var register = await w.ThirdParties.GetThirdPartiesAsync(includeTerminated: true) ?? throw AgentToolErrors.NoAnswerError();
        var byId = register.GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.First().EntityId);
        return id => byId.TryGetValue(id, out var entity) ? AgentItemLinks.ForEntity(entity) : AgentItemLinks.Unclassifiable;
    }

    /// <summary>Everything <paramref name="links"/> name, together: an item naming two risks is withheld with either.</summary>
    internal static AgentItemLinks Union(IEnumerable<AgentItemLinks> links)
    {
        var all = links.ToList();
        return new AgentItemLinks(all.SelectMany(l => l.Entities).Distinct().ToArray(),
            all.SelectMany(l => l.Hosts).Distinct().ToArray(), all.SelectMany(l => l.RiskIds).Distinct().ToArray(),
            all.Select(l => l.Assessment).FirstOrDefault(a => a is not null));
    }

    private static (string, System.Text.Json.Nodes.JsonObject, bool)[] With(
        IEnumerable<(string, System.Text.Json.Nodes.JsonObject, bool)> first,
        IEnumerable<(string, System.Text.Json.Nodes.JsonObject, bool)> paging) => first.Concat(paging).ToArray();

    private static IReadOnlyList<string> Clipped(IEnumerable<string>? values, int cap = 10) =>
        (values ?? Enumerable.Empty<string>()).Take(cap).Select(v => AgentReadMap.Title(v) ?? "").ToList();

    private static AgentCappedList<AgentRegisterFinding> Findings<TCode>(IEnumerable<(TCode Code, string? Message)>? findings)
        where TCode : struct, Enum =>
        AgentCappedList<AgentRegisterFinding>.Of(findings,
            f => new AgentRegisterFinding(AgentSchema.ChoiceName(f.Code), AgentReadMap.Title(f.Message)), RowsWithText);

    private static DateTime? Utc(DateOnly? date) => date?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

    private static AgentToolException Invalid(string message) => new(AgentToolErrors.Invalid, message);

    // ---- get_top_risks -------------------------------------------------------------------------------------------------------

    // GET /RiskFlags/TopRisks (ReadPolicy = RequireRiskmanagement): the section's ranking, never re-derived here.
    private static IAgentTool TopRisks(AgentReadServices s) => new AgentReadTool<AgentTopRisks>("get_top_risks",
        "The Top risks section: the open risks ranked as the Risk Governance workspace ranks them (limit, 10 by default, " +
        "at most 50), each with its reference, subject, status, entity id, owner id, Gate A and its conditions, the flag codes " +
        "set (as get_risk_flags codes them), the decision in force and when, inherent and residual scores, expected annual " +
        "loss, business rank, trend, evidence confidence and the next decision due. open_risks counts every open risk.",
        RiskRead,
        AgentSchema.Object(AgentSchema.Int("limit", 1, 50, "How many risks to rank (default 10).")),
        async (call, args, ct) =>
        {
            var limit = args.OptionalInt("limit", 1, 50) ?? 10;
            var top = await s.RiskFlags.GetTopRisksAsync(limit) ?? throw AgentToolErrors.NoAnswerError();
            var visible = await call.Classification.KeepAsync(top.Items ?? new(),
                t => AgentItemLinks.ForRiskId(t.RiskId, t.EntityId), ct);
            return new AgentTopRisks(top.GeneratedAt, top.Limit, top.OpenRisks, visible.Take(limit).Select(t =>
            {
                var trend = t.Trend ?? new RiskTrendDto();
                var next = t.NextDecision ?? new NextDecisionDto();
                return new AgentTopRisk(t.Rank, t.RiskId, AgentReadMap.Title(t.ReferenceId), AgentReadMap.Title(t.Subject),
                    AgentReadMap.Title(t.Status), t.EntityId, t.OwnerId, t.GateA, Codes(t.GateAConditions), Codes(t.Flags),
                    t.Decision, t.DecidedAt, t.Inherent, t.Residual, t.ExpectedAnnualLoss, t.BusinessRank,
                    new AgentRiskTrend(trend.Direction, trend.Current, trend.Baseline, trend.Delta, trend.BaselineAt,
                        trend.WindowDays, trend.Points),
                    t.Confidence, new AgentNextRiskDecision(next.Kind, next.DueAt, next.Overdue));
            }).ToList());
        });

    private static IReadOnlyList<int> Codes(IEnumerable<RiskFlagCode>? codes) =>
        (codes ?? Enumerable.Empty<RiskFlagCode>()).Where(RiskFlagCatalogue.IsDefined).Select(c => (int)c).Distinct()
        .OrderBy(c => c).ToList();

    // ---- list_flagged_risks --------------------------------------------------------------------------------------------------

    // GET /RiskFlags/Catalogue and /RiskFlags/Flagged (ReadPolicy = RequireRiskmanagement).
    private static IAgentTool FlaggedRisks(AgentReadServices s) => new AgentReadTool<AgentFlaggedRisks>("list_flagged_risks",
        "The Flagged risks section: the flag catalogue (code, number, name, description, whether it is declared only or also " +
        "derived, and whether it is a Gate A condition) and a page of the risks with a flag set, each with its reference, " +
        "subject, status, entity id, the flag codes set and whether Gate A holds. Filter by one flag code (1 to 12) or by " +
        "Gate A.",
        RiskRead,
        AgentSchema.Object(With(new[]
        {
            AgentSchema.Int("flag", 1, MaxFlagCode, "Only risks with this flag set, by its code from the catalogue."),
            AgentSchema.Flag("gate_a", "true: only risks Gate A blocks; false: only those it does not.")
        }, AgentSchema.Paging())),
        async (call, args, ct) =>
        {
            RiskFlagCode? flag = args.OptionalInt("flag", 1, MaxFlagCode) is { } code ? (RiskFlagCode)code : null;
            if (flag is { } f && !RiskFlagCatalogue.IsDefined(f)) throw Invalid("Argument 'flag' is not a flag NetRisk codes.");
            var gateA = args.OptionalFlag("gate_a");
            var (page, pageSize) = args.Paging();
            var catalogue = await s.RiskFlags.GetCatalogueAsync() ?? throw AgentToolErrors.NoAnswerError();
            var flagged = await s.RiskFlags.GetFlaggedAsync(flag, gateA) ?? throw AgentToolErrors.NoAnswerError();
            var visible = await call.Classification.KeepAsync(flagged, r => AgentItemLinks.ForRiskId(r.RiskId, r.EntityId), ct);
            return new AgentFlaggedRisks(
                catalogue.Where(d => d is not null && RiskFlagCatalogue.IsDefined(d.Code)).OrderBy(d => (int)d.Code)
                    .Select(d => new AgentRiskFlagDescriptor((int)d.Code, d.Number, AgentReadMap.Title(d.Name) ?? "",
                        AgentReadMap.Text(d.Description),
                        d.Derivation == RiskFlagDerivation.None ? "declared_only" : AgentSchema.ChoiceName(d.Derivation),
                        d.NonDiscretionary))
                    .ToList(),
                AgentPage<AgentFlaggedRisk>.Of(visible, page, pageSize, r => new AgentFlaggedRisk(r.RiskId,
                    AgentReadMap.Title(r.ReferenceId), AgentReadMap.Title(r.Subject), AgentReadMap.Title(r.Status), r.EntityId,
                    Codes(r.Flags), r.GateA)));
        });

    // ---- get_treatment_portfolio ---------------------------------------------------------------------------------------------

    // GET /Risks, the candidates the section offers (every open risk with a mitigation plan), and POST
    // /TreatmentEconomics/Portfolio, a selection the server computes and does not store (RequireRiskmanagement on both).
    private static IAgentTool TreatmentPortfolio(AgentReadServices s, AgentWorkspaceServices w) =>
        new AgentReadTool<AgentTreatmentPortfolio>("get_treatment_portfolio",
            "The Treatment portfolio section: Gate D's selection of mitigation plans under a budget, optionally a people " +
            "capacity, a start date and a deadline, over every open risk with a mitigation plan you can see, or the risks in " +
            "risk_ids. Returns the totals (budget and people used, expected reduction, selected, considered, shortfalls, " +
            "escalations) and a page of the candidates: mitigation and risk ids, option, tier, status, selection order, " +
            "reasons, Gate C, costs, effort, duration, prerequisites and flags. Computed on each call; nothing is stored.",
            RiskRead,
            AgentSchema.Object(With(new[]
            {
                AgentSchema.Number("budget", 0, TreatmentEconomicsLimits.MaxAmount,
                    "The cash available for first-year costs.", required: true),
                AgentSchema.Number("people_capacity_person_days", 0, TreatmentEconomicsLimits.MaxEffortPersonDays,
                    "The people capacity of the period, in person-days (default: unconstrained)."),
                AgentSchema.Date("start_date", "When the period starts (default: today)"),
                AgentSchema.Date("deadline", "Every selected plan must end by this date (default: none)"),
                AgentSchema.IdList("risk_ids", MaxPortfolioIds,
                    "Only these risks' mitigation plans (default: every open risk with a plan).")
            }, AgentSchema.Paging())),
            async (call, args, ct) =>
            {
                var budget = args.OptionalNumber("budget", 0, TreatmentEconomicsLimits.MaxAmount)
                             ?? throw Invalid("Argument 'budget' is required.");
                var capacity = args.OptionalNumber("people_capacity_person_days", 0, TreatmentEconomicsLimits.MaxEffortPersonDays);
                var start = args.OptionalDate("start_date");
                var deadline = args.OptionalDate("deadline");
                if (start is { } from && deadline is { } until && until < from)
                    throw Invalid("Argument 'deadline' is before 'start_date'.");
                var riskIds = args.OptionalIds("risk_ids", MaxPortfolioIds);
                var (page, pageSize) = args.Paging();

                var candidates = await CandidatesAsync(s, call, riskIds, r => r.MitigationId is not null,
                    "an open risk with a mitigation plan", ct);
                var mitigationIds = candidates.Select(r => r.MitigationId!.Value).Distinct().ToList();
                if (mitigationIds.Count > TreatmentEconomicsLimits.MaxPortfolioMitigations)
                    throw Invalid($"More than {TreatmentEconomicsLimits.MaxPortfolioMitigations} candidates: narrow them with 'risk_ids'.");

                var selection = await w.TreatmentEconomics.SelectPortfolioAsync(new PortfolioSelectionRequest
                {
                    Budget = budget, PeopleCapacityPersonDays = capacity, StartDate = start, Deadline = deadline,
                    MitigationIds = mitigationIds
                }) ?? throw AgentToolErrors.NoAnswerError();
                // Only what was sent: the server answers for the explicit list, and nothing else may slip through.
                var sent = mitigationIds.ToHashSet();
                var items = (selection.Items ?? new()).Where(i => sent.Contains(i.MitigationId));
                return new AgentTreatmentPortfolio(selection.GeneratedAt, selection.Budget, selection.BudgetUsed,
                    selection.PeopleCapacityPersonDays, selection.PeopleUsed, selection.StartDate, selection.Deadline,
                    selection.ExpectedReduction, selection.SelectedWithUnknownBenefit, selection.Considered, selection.Selected,
                    selection.GateAShortfall, selection.ProtectedShortfall, selection.EscalationsRequired,
                    AgentPage<AgentPortfolioItem>.Of(items, page, pageSize, i => new AgentPortfolioItem(i.MitigationId, i.RiskId,
                        i.Option, i.Tier, i.Status, i.SelectionOrder, i.SelectedFor, Clipped(i.Reasons),
                        i.GateC?.Outcome ?? default, (i.GateC?.NotAssessableReasons ?? new()).Take(10).ToList(),
                        i.GateC?.ExpectedLossBefore, i.GateC?.ExpectedLossAfter, i.FirstYearCost, i.EffortPersonDays,
                        i.DurationDays, i.CompletionDay,
                        (i.PrerequisiteMitigationIds ?? new()).Take(AgentResultLimits.MaxNestedItems).ToList(), i.GateA,
                        i.Systemic, i.Tail, i.AboveAppetite, i.RequiresEscalation)));
            });

    /// <summary>
    /// The open risks a portfolio section offers (GET /Risks, as the screen reads it), withheld ones left out and counted,
    /// narrowed to <paramref name="riskIds"/> when given — each of which must be one of them, or the call is refused without
    /// saying which (a withheld risk and one that does not exist answer alike).
    /// </summary>
    private static async Task<List<Risk>> CandidatesAsync(AgentReadServices s, AgentToolCall call, IReadOnlyList<int>? riskIds,
        Func<Risk, bool> eligible, string what, CancellationToken ct)
    {
        var open = await s.Risks.GetAllRisksAsync() ?? throw AgentToolErrors.NoAnswerError();
        var visible = await call.Classification.KeepAsync(open.Where(eligible), AgentItemLinks.ForRisk, ct);
        if (riskIds is null) return visible;
        var byId = visible.GroupBy(r => r.Id).ToDictionary(g => g.Key, g => g.First());
        if (riskIds.Any(id => !byId.ContainsKey(id)))
            throw Invalid($"Argument 'risk_ids' names a risk that is not {what} visible to you.");
        return riskIds.Select(id => byId[id]).ToList();
    }

    // ---- get_portfolio_exposure ----------------------------------------------------------------------------------------------

    // GET /Risks, the section's candidates (every open risk), and POST /TailRisk/Portfolio, a simulation the server runs and
    // does not store (RequireRiskmanagement on both).
    private static IAgentTool PortfolioExposure(AgentReadServices s, AgentWorkspaceServices w) =>
        new AgentReadTool<AgentPortfolioExposure>("get_portfolio_exposure",
            "The Portfolio exposure section: the aggregated loss distribution of every open risk you can see, or of the risks " +
            $"in risk_ids (at most {TailRiskLimits.MaxPortfolioRisks}), on a basis (residual by default) and a seed (the " +
            $"section's {TailRiskLimits.DefaultPortfolioSeed} by default, so a call can be repeated). Returns expected loss, " +
            "P95 and CVaR95 with their confidence intervals, the probability of a loss, diversification, the appetite " +
            "evaluation, a page of the members (risk id, run, expected loss, P95, CVaR95 and its contribution) and the risks " +
            "that could not be quantified, with why. Computed on each call; nothing is stored.",
            RiskRead,
            AgentSchema.Object(With(new[]
            {
                AgentSchema.Choice<PortfolioBasis>("basis",
                    "Each risk's residual run where it exists (residual, the default) or its inherent run."),
                AgentSchema.Int("seed", 0, int.MaxValue, "The simulation seed."),
                AgentSchema.IdList("risk_ids", TailRiskLimits.MaxPortfolioRisks, "Only these risks (default: every open risk).")
            }, AgentSchema.Paging())),
            async (call, args, ct) =>
            {
                var basis = args.OptionalChoice<PortfolioBasis>("basis") ?? PortfolioBasis.Residual;
                var seed = args.OptionalInt("seed", 0, int.MaxValue) ?? TailRiskLimits.DefaultPortfolioSeed;
                var riskIds = args.OptionalIds("risk_ids", TailRiskLimits.MaxPortfolioRisks);
                var (page, pageSize) = args.Paging();

                var candidates = await CandidatesAsync(s, call, riskIds, _ => true, "an open risk", ct);
                if (candidates.Count > TailRiskLimits.MaxPortfolioRisks)
                    throw Invalid($"More than {TailRiskLimits.MaxPortfolioRisks} open risks: choose them with 'risk_ids'.");
                var ids = candidates.Select(r => r.Id).Distinct().ToList();
                var result = await w.TailRisk.AggregatePortfolioAsync(new PortfolioTailRequest
                {
                    RiskIds = ids, Basis = basis, Seed = seed
                }) ?? throw AgentToolErrors.NoAnswerError();
                var sent = ids.ToHashSet();
                var appetite = result.Appetite ?? new TailAppetiteEvaluation();
                return new AgentPortfolioExposure(result.GeneratedAt, result.Basis, result.Seed, result.Iterations,
                    result.ConfidenceLevel, result.Dependence, result.DeclaredPairs, result.ExpectedLoss,
                    result.ExpectedLossCiLow, result.ExpectedLossCiHigh, result.P95, result.P95CiLow, result.P95CiHigh,
                    result.Cvar95, result.Cvar95CiLow, result.Cvar95CiHigh, result.ProbabilityOfLoss, result.SumOfExpectedLoss,
                    result.SumOfP95, result.SumOfCvar95, result.Diversification,
                    new AgentTailAppetite(appetite.State, (appetite.Reasons ?? new()).Take(10).ToList(), appetite.AppetiteId,
                        appetite.ExpectedLoss, appetite.P95, appetite.Cvar95, appetite.MaxExpectedLoss, appetite.MaxP95,
                        appetite.MaxCvar95, appetite.Marginal, appetite.QuantifiedRisks, appetite.TotalRisks,
                        AgentReadMap.Text(appetite.Explanation)),
                    AgentPage<AgentPortfolioMember>.Of((result.Members ?? new()).Where(m => sent.Contains(m.RiskId)), page,
                        pageSize, m => new AgentPortfolioMember(m.RiskId, m.EntityId, m.Run, m.StoredIterations,
                            m.ExpectedLoss, m.P95, m.Cvar95, m.Cvar95Contribution, m.ScenarioAppetite)),
                    AgentCappedList<AgentPortfolioUnquantified>.Of(
                        (result.NotQuantified ?? new()).Where(n => sent.Contains(n.RiskId)),
                        n => new AgentPortfolioUnquantified(n.RiskId, n.Reason)));
            });

    // ---- get_methodology_metrics ---------------------------------------------------------------------------------------------

    // GET /Monitoring/Metrics (MonitoringController.ReadPolicy = RequireRiskmanagement): counts and rates only.
    private static IAgentTool MethodologyMetrics(AgentWorkspaceServices w) =>
        new AgentReadTool<AgentMethodologyMetrics>("get_methodology_metrics",
            "The Methodology metrics section: the indicators' health (active, within tolerance, warning, breached, stale, " +
            "no reading, retired), the reassessment health (events in 90 days, pending, answered, closed, mean days to answer) " +
            "and a page of the methodology metrics — code, name, availability, value, unit, numerator and denominator, " +
            "detail, source and stage. Counts and rates only.",
            RiskRead,
            AgentSchema.Object(AgentSchema.Paging()),
            async (_, args, _) =>
            {
                var (page, pageSize) = args.Paging();
                var metrics = await w.Monitoring.GetMetricsAsync() ?? throw AgentToolErrors.NoAnswerError();
                var kris = metrics.Kris ?? new Model.Monitoring.KriHealthDto();
                var reassessment = metrics.Reassessment ?? new Model.Monitoring.ReassessmentHealthDto();
                return new AgentMethodologyMetrics(metrics.ComputedAt,
                    new AgentKriHealth(kris.Active, kris.WithinTolerance, kris.Warning, kris.Breached, kris.Stale,
                        kris.NoReading, kris.Retired),
                    new AgentReassessmentHealth(reassessment.EventsLast90Days, reassessment.Pending, reassessment.Answered,
                        reassessment.RiskClosed, reassessment.MeanDaysToAnswer),
                    AgentPage<AgentMethodologyMetric>.Of(metrics.Metrics ?? new(), page, pageSize, m =>
                        new AgentMethodologyMetric(AgentReadMap.Title(m.Code), m.Metric, AgentReadMap.Title(m.Name),
                            m.Availability, m.Value, AgentReadMap.Title(m.Unit), m.Numerator, m.Denominator,
                            AgentReadMap.Text(m.Detail), AgentReadMap.Title(m.Source), AgentReadMap.Title(m.Stage))));
            });

    // ---- get_supplier_concentration ------------------------------------------------------------------------------------------

    // GET /ThirdParties/Concentration and, while a policy is active, GET /ThirdParties to classify each supplier by its
    // entity (RequireThirdPartyRead on both).
    private static IAgentTool SupplierConcentration(AgentWorkspaceServices w) =>
        new AgentReadTool<AgentSupplierConcentration>("get_supplier_concentration",
            "The Supplier concentration section: how many critical processes depend on each supplier, cloud provider and " +
            "identity provider — per dimension the provider count, the largest share and its third party id, and up to " +
            $"{RowsWithText} suppliers with their name, dependent critical processes (by entity id), share, whether reached " +
            "through subprocessing and links without declared dependents.",
            ThirdPartyRead,
            AgentSchema.Object(),
            async (call, _, ct) =>
            {
                var report = await w.ThirdParties.GetConcentrationAsync() ?? throw AgentToolErrors.NoAnswerError();
                var parties = await ThirdPartyLinksAsync(w, call);

                async Task<AgentConcentrationDimension> Dimension(Model.ThirdParties.ConcentrationDimensionDto? d)
                {
                    d ??= new Model.ThirdParties.ConcentrationDimensionDto();
                    var entries = await call.Classification.KeepAsync(d.Entries ?? new(), e => parties(e.ThirdPartyId), ct);
                    var rows = new List<AgentConcentrationEntry>();
                    foreach (var e in entries.Take(RowsWithText))
                    {
                        var processes = await call.Classification.KeepAsync(e.CriticalProcesses ?? new(),
                            p => AgentItemLinks.ForEntity(p.EntityId), ct);
                        rows.Add(new AgentConcentrationEntry(e.ThirdPartyId, AgentReadMap.Title(e.Name),
                            e.DependentCriticalProcessCount, e.Share, AgentCappedList<int>.Of(processes, p => p.EntityId),
                            e.ReachedThroughSubprocessing, e.LinksWithoutDeclaredDependents));
                    }
                    var most = d.MostConcentratedThirdPartyId is { } id && entries.Any(e => e.ThirdPartyId == id) ? id : (int?)null;
                    return new AgentConcentrationDimension(d.Dimension, d.ProviderCount, d.MaxShare, most,
                        new AgentCappedList<AgentConcentrationEntry>(rows, entries.Count, entries.Count > rows.Count));
                }

                return new AgentSupplierConcentration(report.ComputedAt, report.CriticalProcessCount, report.IsScopeRestricted,
                    await Dimension(report.Suppliers), await Dimension(report.Cloud), await Dimension(report.Identity));
            });
}
