using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using DAL.Entities;
using GUIClient.Agents.ReadTools;
using GUIClient.Tools;
using Model.DTO;
using Model.Exceptions;
using Model.Risks;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// M72 (T464): update_risk_classification, close_risk and set_risk_response_plan. Each always confirms (outside the write
/// budget), runs under a read-write lease, refuses a stale version at prepare and at the write, refuses every withheld item
/// it names (T362), takes values only from NetRisk's lists and shows the change in words. None reopens or deletes a risk.
/// </summary>
public static class AgentRiskReviewTools
{
    /// <summary>D4: the box the user ticks to close a risk whose mitigation is still open.</summary>
    public const string ActiveMitigationAcknowledgementKey = "AgentAckActiveMitigationMSG";

    /// <summary>D4: the box the user ticks to close a risk with a review request pending.</summary>
    public const string ReviewRequestedAcknowledgementKey = "AgentAckReviewRequestedMSG";

    /// <summary>
    /// What changing a risk's plan link does beyond the link: the response-readiness factor (CTL.RESP) the risk contributes
    /// to the Cyber Risk Overview at its next computation (RegisterFactsReader → IcrAnchors.Irp → RiskIndexObjectCollector).
    /// </summary>
    public const string PlanSideEffectsKey = "AgentRiskPlanSideEffectsMSG";

    /// <summary>Every acknowledgement a review tool may ask for; each resolves in the three shipped cultures (tested).</summary>
    public static IReadOnlyList<string> AcknowledgementKeys { get; } =
        new[] { ActiveMitigationAcknowledgementKey, ReviewRequestedAcknowledgementKey };

    /// <summary>The closing reason: at least this long, so "ok" or "done" cannot close a risk.</summary>
    public const int ReasonMinLength = 10;

    /// <summary>The closing reason: at most this long (it is stored as the closure's note).</summary>
    public const int ReasonMaxLength = 1000;

    /// <summary>The classic likelihood × impact method (EditRiskViewModel and create_risk write 1).</summary>
    public const int ClassicScoringMethod = 1;

    /// <summary>What the dialog shows where a risk has no plan after the change.</summary>
    public const string NoPlan = "(none)";

    /// <summary>What the dialog shows as a closed risk's new status.</summary>
    public static readonly string ClosedStatus = RiskHelper.GetRiskStatusName(RiskStatus.Closed);

    public static IEnumerable<IAgentTool> Create(AgentEditServices s)
    {
        yield return Classification(s);
        yield return Close(s);
        yield return ResponsePlan(s);
    }

    private static readonly (string, JsonObject, bool) VersionArgument =
        (AgentEditArgs.VersionArgument, new JsonObject
        {
            ["type"] = "string", ["maxLength"] = AgentEditLimits.VersionLength,
            ["description"] = "The risk's 'version' from get_risk. A stale version is refused: read again."
        }, true);

    private static (string, JsonObject, bool) Level(string name, string description) =>
        (name, new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 5, ["description"] = description }, false);

    // ---- update_risk_classification ----------------------------------------------------------------------------------

    private static IAgentTool Classification(AgentEditServices s) => new AgentEditTool("update_risk_classification",
        "Reclassify one risk during a review: its category and source (ids from list_risk_categories_and_sources), its " +
        "entity (an entity id the user can see), its owner and manager (ids from list_risk_assignees only) and, for a risk " +
        "scored with the classic method, its likelihood and impact (levels from list_risk_review_options); NetRisk " +
        "recomputes the score. Send at least one. The user approves every change on screen, shown by name. Written in a " +
        "fixed order — the risk, then its entity, then its score; if a later step fails the answer is written_partially " +
        "and names what did not land.",
        AgentWritePermissions.RiskClassification,
        AgentSchema.Object(AgentSchema.Id("risk_id", "The risk id."), VersionArgument,
            AgentSchema.OptionalId("category_id", "A risk category id from list_risk_categories_and_sources."),
            AgentSchema.OptionalId("source_id", "A risk source id from list_risk_categories_and_sources."),
            AgentSchema.OptionalId("entity_id", "The entity the risk belongs to: an entity id the user can see."),
            AgentSchema.OptionalId("owner_id", "The risk owner: a person id from list_risk_assignees."),
            AgentSchema.OptionalId("manager_id", "The risk manager: a person id from list_risk_assignees."),
            Level("likelihood", "The classic likelihood level, from list_risk_review_options."),
            Level("impact", "The classic impact level, from list_risk_review_options.")),
        async (call, args, ct) =>
        {
            var id = args.Id("risk_id");
            var version = args.Version();
            var categoryId = args.OptionalId("category_id");
            var sourceId = args.OptionalId("source_id");
            var entityId = args.OptionalId("entity_id");
            var ownerId = args.OptionalId("owner_id");
            var managerId = args.OptionalId("manager_id");
            var likelihood = args.OptionalId("likelihood");
            var impact = args.OptionalId("impact");
            if (new[] { categoryId, sourceId, entityId, ownerId, managerId, likelihood, impact }.All(v => v is null))
                throw new AgentToolException(AgentToolErrors.Invalid, "No field to change was given. Nothing was written.");

            var (risk, _) = await VisibleRiskAsync(call, s, id, ct);
            var scoring = await AgentRiskReads.ScoringAsync(s.Risks, id);
            var currentEntity = await AgentRiskReads.EntityIdAsync(s.Risks, id);
            if (AgentVersions.Risk(risk, scoring, currentEntity) != version) throw AgentEditArgs.Stale("get_risk");

            var riskChanges = new List<AgentFieldChange>();
            Category? category = null;
            if (categoryId is { } c)
            {
                // EditRiskViewModel's pickers are these lists; an id that is not on them is refused the same way.
                var categories = await s.Risks.GetRiskCategoriesAsync() ?? throw AgentToolErrors.NoAnswerError();
                category = categories.FirstOrDefault(x => x.Value == c) ?? throw AgentToolErrors.NotFoundError("risk category");
                if (risk.Category != c)
                    riskChanges.Add(new AgentFieldChange("category",
                        Named(risk.Category, categories.FirstOrDefault(x => x.Value == risk.Category)?.Name), Named(c, category.Name)));
                else category = null;
            }

            Source? source = null;
            if (sourceId is { } so)
            {
                var sources = (s.Risks.GetRiskSourcesAsync() is { } pending ? await pending : null)
                              ?? throw AgentToolErrors.NoAnswerError();
                source = sources.FirstOrDefault(x => x.Value == so) ?? throw AgentToolErrors.NotFoundError("risk source");
                if (risk.Source != so)
                    riskChanges.Add(new AgentFieldChange("source",
                        Named(risk.Source, sources.FirstOrDefault(x => x.Value == risk.Source)?.Name), Named(so, source.Name)));
                else source = null;
            }

            // D8: owner and manager only from list_risk_assignees, the list the GUI's risk screen offers.
            List<UserListing>? people = null;
            if (ownerId is not null || managerId is not null) people = await AgentRiskReads.AssigneesAsync(s.Users);
            var newOwner = Person(people, ownerId, risk.Owner, risk.OwnerUser, "owner", riskChanges);
            var newManager = Person(people, managerId, risk.Manager, risk.ManagerUser, "manager", riskChanges);

            var entityChanges = new List<AgentFieldChange>();
            if (entityId is { } e)
            {
                // Always from the API with this session; IEntitiesService.GetEntity reads a process-wide cache. T572: the
                // entities named, by id, never the whole map.
                var target = await s.Entities.GetByIdFromServerAsync(e) ?? throw AgentToolErrors.NotFoundError("entity");
                // T362: filing the risk under a withheld entity would withhold the risk; such an entity is never linked.
                await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(e), edit: true, ct);
                if (currentEntity != e)
                    entityChanges.Add(new AgentFieldChange("entity",
                        currentEntity is { } old ? EntityLabel(await s.Entities.GetByIdFromServerAsync(old), old) : null,
                        EntityLabel(target, e)));
                else entityId = null;
            }

            var scoreChanges = new List<AgentFieldChange>();
            (int Likelihood, int Impact, float Score)? newScore = null;
            if (likelihood is not null || impact is not null)
            {
                if (scoring is null || scoring.ScoringMethod != ClassicScoringMethod)
                    throw new AgentToolException(AgentToolErrors.ScoringMethod,
                        "This risk is not scored with NetRisk's classic likelihood × impact method, so a likelihood or " +
                        "impact does not apply to it. Nothing was written; ask the user.");
                var likelihoods = await s.Risks.GetProbabilitiesAsync() ?? throw AgentToolErrors.NoAnswerError();
                var impacts = await s.Risks.GetImpactsAsync() ?? throw AgentToolErrors.NoAnswerError();
                var levels = likelihoods.Select(l => (l.Value, l.Name)).ToList();
                var impactLevels = impacts.Select(i => (i.Value, i.Name)).ToList();
                var l2 = LevelOf("likelihood", likelihood, scoring.ClassicLikelihood, levels);
                var i2 = LevelOf("impact", impact, scoring.ClassicImpact, impactLevels);
                // The screen's score (EditRiskViewModel.CalculateValue); 0 is the REST client's answer to a failed call.
                var score = await Task.Run(() => s.Risks.GetRiskScore(l2, i2), ct);
                if (!(score > 0)) throw AgentToolErrors.NoAnswerError();
                if (!Same(scoring.ClassicLikelihood, l2))
                    scoreChanges.Add(new AgentFieldChange("likelihood", LevelLabel(scoring.ClassicLikelihood, levels),
                        LevelLabel(l2, levels)));
                if (!Same(scoring.ClassicImpact, i2))
                    scoreChanges.Add(new AgentFieldChange("impact", LevelLabel(scoring.ClassicImpact, impactLevels),
                        LevelLabel(i2, impactLevels)));
                if (scoreChanges.Count > 0)
                {
                    scoreChanges.Add(new AgentFieldChange("score", Number(scoring.CalculatedRisk), Number(score)));
                    newScore = (l2, i2, score);
                }
            }

            var changes = riskChanges.Concat(entityChanges).Concat(scoreChanges).ToList();
            // The fixed order of the writes (spec): PUT /Risks/{id}, then PUT …/Entity, then PUT …/Scoring.
            var steps = new List<(IReadOnlyList<string> Fields, Func<Risk, Task> Write)>();
            if (riskChanges.Count > 0)
                steps.Add((riskChanges.Select(x => x.Field).ToList(), async fresh =>
                {
                    if (category is not null) (fresh.Category, fresh.CategoryNavigation) = (category.Value, null);
                    if (source is not null) (fresh.Source, fresh.SourceNavigation) = (source.Value, null);
                    if (newOwner is { } o) (fresh.Owner, fresh.OwnerUser) = (o, null);
                    if (newManager is { } m) (fresh.Manager, fresh.ManagerUser) = (m, null);
                    await Task.Run(() => s.Risks.SaveRisk(fresh));
                }));
            if (entityChanges.Count > 0 && entityId is { } newEntity)
                steps.Add((new[] { "entity" }, _ => Task.Run(() => s.Risks.AssociateEntityToRisk(id, newEntity))));
            if (newScore is { } ns)
                steps.Add((scoreChanges.Select(x => x.Field).ToList(), async _ =>
                {
                    // The fresh score: the version check below already proved its method, likelihood and impact unmoved.
                    var current = await AgentRiskReads.ScoringAsync(s.Risks, id) ?? throw AgentToolErrors.NoAnswerError();
                    (current.ClassicLikelihood, current.ClassicImpact, current.CalculatedRisk) = (ns.Likelihood, ns.Impact, ns.Score);
                    await Task.Run(() => s.Risks.SaveRiskScoring(current));
                }));

            AgentEditPlan? plan = null;
            plan = new AgentEditPlan(new AgentItemRef(AgentItemKinds.Risk, id), Label(risk.Subject), changes, "updated",
                async _ =>
                {
                    var fresh = await UnchangedSinceAsync(s, id, version);
                    var landed = false;
                    for (var i = 0; i < steps.Count; i++)
                    {
                        try
                        {
                            await steps[i].Write(fresh);
                            landed = true;
                        }
                        catch (Exception) when (landed)
                        {
                            // No transaction across the three calls: what landed stays and the answer names what did not
                            // (written_partially), never "nothing was written". The REST service has logged the failure.
                            plan!.ReportNotWritten(steps.Skip(i).SelectMany(step => step.Fields));
                            break;
                        }
                    }
                    return await TryVersion(s, id);
                }, version);
            return plan;
        }, alwaysConfirms: true);

    /// <summary>The owner or manager the agent named, checked against the people list, and its line of the diff.</summary>
    private static int? Person(IReadOnlyList<UserListing>? people, int? requested, int? current, User? currentUser, string field,
        List<AgentFieldChange> changes)
    {
        if (requested is not { } id) return null;
        var person = people?.FirstOrDefault(p => p.Id == id) ?? throw AgentToolErrors.NotFoundError("person on list_risk_assignees");
        if (current == id) return null;
        var before = current is { } was ? Named(was, people!.FirstOrDefault(p => p.Id == was)?.Name ?? currentUser?.Name) : null;
        changes.Add(new AgentFieldChange(field, before, Named(id, person.Name)));
        return id;
    }

    /// <summary>The level the risk gets: the one asked for (on NetRisk's list), else its current one, which must be a level.</summary>
    private static int LevelOf(string argument, int? requested, float current, IReadOnlyList<(int Value, string? Name)> levels)
    {
        if (requested is { } value)
            return levels.Any(l => l.Value == value)
                ? value
                : throw Invalid(argument, "is not one of NetRisk's levels (list_risk_review_options)");
        var rounded = (int)Math.Round(current);
        return Same(current, rounded) && levels.Any(l => l.Value == rounded)
            ? rounded
            : throw Invalid(argument, "is required too: the risk's current one is not one of NetRisk's levels");
    }

    private static bool Same(float value, int level) => Math.Abs(value - level) < 0.001;

    private static string LevelLabel(float value, IReadOnlyList<(int Value, string? Name)> levels)
    {
        var name = levels.FirstOrDefault(l => Same(value, l.Value)).Name;
        return Number(value) + (Label(name) is { Length: > 0 } n ? " (" + n + ")" : "");
    }

    private static string Number(float value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static string EntityLabel(Entity? entity, int id) =>
        (entity is null ? null : AgentReadMap.EntityName(entity)) is { Length: > 0 } name ? name + " (#" + id + ")" : "#" + id;

    // ---- close_risk ----------------------------------------------------------------------------------------------

    private static IAgentTool Close(AgentEditServices s) => new AgentEditTool("close_risk",
        "Close one risk during a review, with a close reason id from list_risk_review_options and a reason (10 to 1,000 " +
        "characters, at most 20 lines) that NetRisk stores as the closure's note; optionally the id of the open risk that " +
        "supersedes it. A risk with open work (an active mitigation or a review request) is refused unless " +
        "accept_open_work is true, and then the user must also tick each fact on screen. A closing NetRisk's rules would " +
        "refuse (a review asking for another review, a pending counter-signature, Gate A) is refused without asking. The " +
        "user approves every closing on screen. Reopening a risk stays with the user.",
        AgentWritePermissions.CloseRisk,
        AgentSchema.Object(AgentSchema.Id("risk_id", "The risk id."), VersionArgument,
            AgentSchema.Id("close_reason_id", "A close reason id from list_risk_review_options."),
            ("reason", new JsonObject
            {
                ["type"] = "string", ["minLength"] = ReasonMinLength, ["maxLength"] = ReasonMaxLength,
                ["description"] = "Why the risk is closed (10 to 1,000 characters, at most 20 lines); stored as the " +
                                  "closure's note. " + AgentEditToolCatalog.StoredAsUserText
            }, true),
            AgentSchema.OptionalId("superseded_by_risk_id", "The open risk that replaces this one, if any (not itself)."),
            AgentSchema.Flag("accept_open_work",
                "Close although the risk still has open work; the user must then tick each open item on screen.")),
        async (call, args, ct) =>
        {
            var id = args.Id("risk_id");
            var version = args.Version();
            var reasonId = args.Id("close_reason_id");
            var reason = args.Text("reason", ReasonMaxLength, required: true)!;
            if (reason.Length < ReasonMinLength) throw Invalid("reason", $"must be at least {ReasonMinLength} characters");
            var supersededBy = args.OptionalId("superseded_by_risk_id");
            var acceptOpenWork = args.Flag("accept_open_work") ?? false;
            var userId = call.User?.UserId ?? throw new AgentToolException("unavailable", "Nobody is signed in to NetRisk.");

            var (risk, register) = await VisibleRiskAsync(call, s, id, ct);
            if (await AgentRiskReads.VersionAsync(s.Risks, risk) != version) throw AgentEditArgs.Stale("get_risk");
            if (string.Equals(risk.Status, ClosedStatus, StringComparison.Ordinal))
                throw new AgentToolException(AgentToolErrors.Invalid, "This risk is already closed. Nothing was written.");

            var closeReason = (await Task.Run(() => s.Risks.GetRiskCloseReasons(), ct) ?? throw AgentToolErrors.NoAnswerError())
                              .FirstOrDefault(r => r.Value == reasonId) ?? throw AgentToolErrors.NotFoundError("close reason");

            // The server's rules for the successor (RisksController.SupersedingRiskRefusal), checked here so the user is not
            // asked to approve what it would refuse; and T362: a withheld risk is never named.
            Risk? successor = null;
            if (supersededBy is { } next)
            {
                if (next == id) throw Invalid("superseded_by_risk_id", "must be another risk, not this one");
                successor = register.FirstOrDefault(r => r.Id == next) ?? throw AgentToolErrors.NotFoundError("risk");
                await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForRisk(successor), edit: true, ct);
                if (string.Equals(successor.Status, ClosedStatus, StringComparison.Ordinal))
                    throw Invalid("superseded_by_risk_id", "names a closed risk; it must be an open one");
            }

            await EnsureTheServerWouldCloseAsync(call, s, id);

            var (mitigationOpen, reviewOpen) = await OpenWorkAsync(s, risk);
            if ((mitigationOpen || reviewOpen) && !acceptOpenWork)
                throw new AgentToolException(AgentToolErrors.OpenWork,
                    "This risk still has open work (" + OpenWorkText(mitigationOpen, reviewOpen) + "). Nothing was " +
                    "written. Send accept_open_work: true only if the user wants it closed anyway; they will then have " +
                    "to tick it on screen.");
            var acknowledgements = new List<string>();
            if (mitigationOpen) acknowledgements.Add(ActiveMitigationAcknowledgementKey);
            if (reviewOpen) acknowledgements.Add(ReviewRequestedAcknowledgementKey);

            var changes = new List<AgentFieldChange>
            {
                new("status", Label(risk.Status), ClosedStatus),
                new("close_reason", null, Named(closeReason.Value, closeReason.Name)),
                new("reason", null, reason)
            };
            if (successor is not null)
                changes.Add(new AgentFieldChange("superseded_by", null, "#" + successor.Id + " " + Label(successor.Subject)));

            return new AgentEditPlan(new AgentItemRef(AgentItemKinds.Risk, id), Label(risk.Subject), changes, "updated",
                async _ =>
                {
                    var fresh = await UnchangedSinceAsync(s, id, version);
                    // The version covers the review request and the mitigation's id, not its progress: open work the user
                    // did not acknowledge, appearing while the dialog was open, stops the closing.
                    var (mitigationNow, reviewNow) = await OpenWorkAsync(s, fresh);
                    if ((mitigationNow && !mitigationOpen) || (reviewNow && !reviewOpen))
                        throw AgentEditArgs.ChangedSincePrepared("get_risk");
                    if (successor is not null) await EnsureSuccessorStillVisibleAsync(call, s, successor.Id, ct);
                    var closure = RiskReviewChoices.NewClosure(id, userId, closeReason.Value, reason,
                        successor is null ? null : new SupersedingRiskOption(successor.Id, ""));
                    try
                    {
                        // The server stamps the author and the date (M72 D5) and applies its rules once more.
                        await Task.Run(() => s.Risks.CloseRisk(closure));
                    }
                    catch (RuleBrokenException ex)
                    {
                        throw RiskReviewChoices.IsSupersedingRefusal(ex.RuleName)
                            ? new AgentToolException(AgentToolErrors.Invalid,
                                "NetRisk refused the superseding risk (itself, gone or not visible, or closed). Nothing was written.")
                            : new AgentToolException(AgentToolErrors.RefusedByRule,
                                "NetRisk's governance rules refused closing this risk (a management review, a " +
                                "counter-signature or Gate A). Nothing was written; ask the user.");
                    }
                    return await TryVersion(s, id);
                }, version) { AcknowledgementKeys = acknowledgements };
        }, alwaysConfirms: true);

    /// <summary>
    /// T362 at the write: the successor was visible when the user was asked, but its entity, flags or links may have moved
    /// while the dialog was open. It is classified afresh, through a new scope: the call's own caches the first answers.
    /// </summary>
    private static async Task EnsureSuccessorStillVisibleAsync(AgentToolCall call, AgentEditServices s, int successorId,
        CancellationToken ct)
    {
        var register = await s.Risks.GetAllRisksAsync(includeClosed: true) ?? throw AgentToolErrors.NoAnswerError();
        var successor = register.FirstOrDefault(r => r.Id == successorId) ?? throw AgentToolErrors.NotFoundError("risk");
        await call.ClassificationAfterApproval()
            .EnsureVisibleAsync(AgentItemLinks.ForRisk(successor), edit: true, ct);
    }

    /// <summary>
    /// What the server would refuse anyway (RiskWorkflowService: Gate A; the latest review asking for another review or
    /// waiting for a counter-signature), refused before the user is asked. The reviews are read only by a user who holds
    /// their policy (RequireMgmtReviewAccess). Fails closed: a read that fails fails the call.
    /// </summary>
    /// <remarks>M102 (T659): archiving a risk closes it, so archive_risk asks the same of the server's rules first.</remarks>
    internal static async Task EnsureTheServerWouldCloseAsync(AgentToolCall call, AgentEditServices s, int riskId)
    {
        var flags = await s.RiskFlags.GetRiskFlagsAsync(riskId) ?? throw AgentToolErrors.NoAnswerError();
        if (flags.GateA?.Holds == true) throw RefusedByRule("Gate A holds on it (a non-discretionary condition)");

        if (!AgentToolPermission.AnyOf(AgentReadToolCatalog.ReviewPermissions).IsHeldBy(call.User)) return;
        var reviews = await Task.Run(() => s.Risks.GetRiskMgmtReviews(riskId)) ?? throw AgentToolErrors.NoAnswerError();
        var latest = reviews.OrderByDescending(r => r.SubmissionDate).ThenByDescending(r => r.Id).FirstOrDefault();
        if (latest is { RequiresCountersignature: true, SecondReviewerId: null })
            throw RefusedByRule("its latest management review is waiting for a counter-signature");
        if (latest?.Review == ReviewCodes.RequestRiskReview)
            throw RefusedByRule("its latest management review asked for another review");
    }

    private static AgentToolException RefusedByRule(string why) => new(AgentToolErrors.RefusedByRule,
        "NetRisk would refuse to close this risk: " + why + ". Nothing was written and the user was not asked.");

    /// <summary>
    /// Whether the risk's mitigation is still open (below 100%) and whether a review is requested. Fails closed: the strict
    /// read answers null only when the server says the risk has no mitigation (404) and throws for any other failure
    /// (403, 5xx, transport), which is "could not tell", never "none" — legacy rows may lack MitigationId, so the id cannot
    /// stand in for the answer. A risk naming a mitigation the server then says does not exist is refused as well.
    /// </summary>
    internal static async Task<(bool Mitigation, bool Review)> OpenWorkAsync(AgentEditServices s, Risk risk)
    {
        Mitigation? mitigation;
        try
        {
            mitigation = await s.Mitigations.GetByRiskIdOrThrowAsync(risk.Id);
        }
        catch (RestComunicationException)
        {
            throw CouldNotTellMitigation();
        }

        if (mitigation is null && risk.MitigationId is not null) throw CouldNotTellMitigation();
        return (mitigation is { MitigationPercent: < 100 }, risk.ReviewRequested);
    }

    private static AgentToolException CouldNotTellMitigation() => new(AgentToolErrors.NoAnswer,
        "NetRisk could not tell whether this risk's mitigation is still open, so an agent does not close it. " +
        "Nothing was written.");

    internal static string OpenWorkText(bool mitigation, bool review) =>
        string.Join(" and ", new[] { mitigation ? "an active mitigation" : null, review ? "a review request" : null }
            .Where(t => t is not null));

    // ---- set_risk_response_plan ----------------------------------------------------------------------------------------

    private static IAgentTool ResponsePlan(AgentEditServices s) => new AgentEditTool("set_risk_response_plan",
        "Link one risk to an existing incident response plan the user can read (plan_id, from search_response_plans), or " +
        "remove its link (clear: true) — exactly one of the two. The plan itself is not created or changed. Changing the " +
        "link changes the response-readiness factor the risk contributes to the Cyber Risk Overview at its next " +
        "computation. The user approves every change on screen, shown by plan name.",
        AgentWritePermissions.RiskResponsePlan,
        AgentSchema.Object(AgentSchema.Id("risk_id", "The risk id."), VersionArgument,
            AgentSchema.OptionalId("plan_id", "An existing response plan to link (search_response_plans)."),
            AgentSchema.Flag("clear", "true to remove the risk's plan link instead.")),
        async (call, args, ct) =>
        {
            var id = args.Id("risk_id");
            var version = args.Version();
            var planId = args.OptionalId("plan_id");
            var clear = args.Flag("clear");
            if (planId is not null && clear is not null)
                throw Invalid("clear", "cannot be sent with 'plan_id': send exactly one of them");
            if (planId is null && clear != true)
                throw Invalid("plan_id", "or 'clear': true is required");

            var (risk, _) = await VisibleRiskAsync(call, s, id, ct);
            if (await AgentRiskReads.VersionAsync(s.Risks, risk) != version) throw AgentEditArgs.Stale("get_risk");

            var changes = new List<AgentFieldChange>();
            if (planId is { } p)
            {
                var plan = await ReadablePlanAsync(s, p);
                if (risk.IncidentResponsePlanId != p)
                    changes.Add(new AgentFieldChange("response_plan", await CurrentPlanLabelAsync(s, risk),
                        PlanLabel(plan.Name, p)));
            }
            else if (risk.IncidentResponsePlanId is not null)
                changes.Add(new AgentFieldChange("response_plan", await CurrentPlanLabelAsync(s, risk), NoPlan));

            return new AgentEditPlan(new AgentItemRef(AgentItemKinds.Risk, id), Label(risk.Subject), changes, "updated",
                async _ =>
                {
                    await UnchangedSinceAsync(s, id, version);
                    // PATCH and DELETE /Risks/{id}/IncidentResponsePlan: RequireRiskmanagement + incident-response-plans.
                    if (planId is { } link) await s.Risks.AssociateRiskToIncidentResponsePlanAsync(id, link);
                    else await s.Risks.UnlinkIncidentResponsePlanAsync(id);
                    return await TryVersion(s, id);
                }, version) { SideEffectsKey = PlanSideEffectsKey };
        }, alwaysConfirms: true);

    /// <summary>
    /// The plan as get_response_plan reads it (GET /IncidentResponsePlans/{id}, incident-response-plans). One that does not
    /// exist and one the server refuses get the same answer, so the refusal tells nobody which plan ids exist.
    /// </summary>
    private static async Task<IncidentResponsePlan> ReadablePlanAsync(AgentEditServices s, int planId)
    {
        IncidentResponsePlan? plan;
        try
        {
            plan = await s.ResponsePlans.GetByIdAsync(planId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException &&
                                   AgentToolErrors.From(ex).Status != AgentToolErrors.ServerUnavailable)
        {
            plan = null; // the REST service logged it; the agent learns only "no such plan visible to this user"
        }
        return plan ?? throw AgentToolErrors.NotFoundError("response plan");
    }

    /// <summary>The risk's current plan by name for the dialog; its id alone when the plan cannot be read.</summary>
    private static async Task<string?> CurrentPlanLabelAsync(AgentEditServices s, Risk risk)
    {
        if (risk.IncidentResponsePlanId is not { } current) return null;
        try
        {
            return PlanLabel((await s.ResponsePlans.GetByIdAsync(current))?.Name, current);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return "#" + current.ToString(CultureInfo.InvariantCulture); // the label only; the change does not depend on it
        }
    }

    private static string PlanLabel(string? name, int id) =>
        Label(name) is { Length: > 0 } n ? n + " (#" + id + ")" : "#" + id;

    // ---- shared ----------------------------------------------------------------------------------------------------

    /// <summary>The risk from the register (closed included), refused when withheld (T362), with the register itself.</summary>
    internal static async Task<(Risk Risk, List<Risk> Register)> VisibleRiskAsync(AgentToolCall call, AgentEditServices s,
        int id, CancellationToken ct)
    {
        // IRisksService has no single-risk read; the register list (closed included) is what the risk screens edit.
        var register = await s.Risks.GetAllRisksAsync(includeClosed: true) ?? throw AgentToolErrors.NoAnswerError();
        var risk = register.FirstOrDefault(r => r.Id == id) ?? throw AgentToolErrors.NotFoundError("risk");
        await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForRisk(risk), edit: true, ct);
        return (risk, register);
    }

    /// <summary>Review M63 #2: the risk read again at the write, refused when anything its version covers has moved.</summary>
    internal static async Task<Risk> UnchangedSinceAsync(AgentEditServices s, int id, string version)
    {
        var register = await s.Risks.GetAllRisksAsync(includeClosed: true) ?? throw AgentToolErrors.NoAnswerError();
        var fresh = register.FirstOrDefault(r => r.Id == id) ?? throw AgentToolErrors.NotFoundError("risk");
        if (await AgentRiskReads.VersionAsync(s.Risks, fresh) != version) throw AgentEditArgs.ChangedSincePrepared("get_risk");
        return fresh;
    }

    /// <summary>The risk's version after the write; null (not a failure) when the read-back itself fails.</summary>
    internal static async Task<string?> TryVersion(AgentEditServices s, int id)
    {
        try
        {
            var register = await s.Risks.GetAllRisksAsync(includeClosed: true);
            var fresh = register?.FirstOrDefault(r => r.Id == id);
            return fresh is null ? null : await AgentRiskReads.VersionAsync(s.Risks, fresh);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>A list entry by its name for the dialog (its id only when it has none); null when nothing was set.</summary>
    internal static string? Named(int? id, string? name) =>
        id is not { } value ? null : Label(name) is { Length: > 0 } n ? n : "#" + value.ToString(CultureInfo.InvariantCulture);

    internal static string Label(string? value) => AgentResultLimits.Clip(value, AgentResultLimits.TitleLength) ?? "";

    internal static AgentToolException Invalid(string argument, string problem) =>
        new(AgentToolErrors.Invalid, $"Argument '{argument}' {problem}. Nothing was written.");
}
