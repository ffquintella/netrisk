using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DAL.Entities;
using GUIClient.Agents.ReadTools;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// T576 (S76 D2, docs/features/agent-risk-link-tools.md): <c>set_risk_entity</c> files a risk under one entity in both its
/// scope entity (<c>risks.entity_id</c>, who can see it) and its associated entity (the risk screen's Entity field), scope
/// first; <c>unlink_risk_from_entity</c> removes the association only (no tool name says "clear", the S67 guardrail). Both take the risk's version, always confirm and spend
/// no write budget (D9).
/// </summary>
public static class AgentRiskEntityTools
{
    public const string SetToolName = "set_risk_entity";
    public const string UnlinkToolName = "unlink_risk_from_entity";

    /// <summary>The dialog row of the risk's scope entity (<c>risks.entity_id</c>): who can see the risk follows it.</summary>
    public const string ScopeEntityField = "scope_entity";

    /// <summary>The dialog row of the associated entity (the risk screen's Entity field), as update_risk_classification names it.</summary>
    public const string EntityField = "entity";

    /// <summary>Dialog lines (three <c>Localization*.resx</c>): what NetRisk does when the change lands.</summary>
    public const string SetSideEffectsKey = "AgentSetRiskEntitySideEffectsMSG";
    public const string UnlinkSideEffectsKey = "AgentUnlinkRiskFromEntitySideEffectsMSG";

    public static IReadOnlyList<string> SideEffectKeys { get; } = new[] { SetSideEffectsKey, UnlinkSideEffectsKey };

    public static IEnumerable<IAgentTool> Edits(AgentEditServices s)
    {
        yield return Set(s);
        yield return Unlink(s);
    }

    private static readonly (string, JsonObject, bool) VersionArgument =
        (AgentEditArgs.VersionArgument, new JsonObject
        {
            ["type"] = "string", ["maxLength"] = AgentEditLimits.VersionLength,
            ["description"] = "The risk's 'version' from get_risk. A stale version is refused: read again."
        }, true);

    // ---- set_risk_entity -------------------------------------------------------------------------------------------

    private static IAgentTool Set(AgentEditServices s) => new AgentEditTool(SetToolName,
        "File one risk under one entity: its scope entity (get_risk's entity_id, which decides who can see the risk) and " +
        "its associated entity (the risk screen's Entity field) both become the entity named. Written in that order; if " +
        "the second step fails the answer is written_partially and names 'entity'. NetRisk refuses an entity outside the " +
        "user's scope, and a person's record is refused. Takes the risk's 'version' from get_risk and an entity id from " +
        "search_entities. The user approves every change on screen, with both entities shown by name; a risk already " +
        "filed there in both fields is answered unchanged. To remove the association only: unlink_risk_from_entity " +
        "(update_risk_classification's entity_id sets the association alone).",
        AgentWritePermissions.RiskEntity,
        AgentSchema.Object(AgentSchema.Id("risk_id", "The risk id."), VersionArgument,
            AgentSchema.Id("entity_id", "The entity to file the risk under: an entity id the user can see (search_entities).")),
        async (call, args, ct) =>
        {
            var id = args.Id("risk_id");
            var version = args.Version();
            var entityId = args.Id("entity_id");

            var (risk, _) = await AgentRiskReviewTools.VisibleRiskAsync(call, s, id, ct);
            var associated = await AgentRiskReads.EntityIdAsync(s.Risks, id);
            if (AgentVersions.Risk(risk, await AgentRiskReads.ScoringAsync(s.Risks, id), associated) != version)
                throw AgentEditArgs.Stale("get_risk");

            // Always from the API with this session (T572: the one entity named, never the whole map).
            var target = await s.Entities.GetByIdFromServerAsync(entityId) ?? throw AgentToolErrors.NotFoundError("entity");
            // T362: filing the risk under a withheld entity would withhold the risk; such an entity is never named.
            await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(entityId), edit: true, ct);
            if (AgentEditToolCatalog.ProtectedDefinitions.Contains(target.DefinitionName))
                throw new AgentToolException(AgentToolErrors.Refused,
                    "A person's record is personal data: an agent files no risk under one. Nothing was written.");
            var targetVersion = AgentVersions.Entity(target);
            var label = EntityLabel(target, entityId);

            var changes = new List<AgentFieldChange>();
            if (risk.EntityId != entityId)
                changes.Add(new AgentFieldChange(ScopeEntityField, await LabelOfAsync(s, risk.EntityId), label));
            if (associated != entityId)
                changes.Add(new AgentFieldChange(EntityField, await LabelOfAsync(s, associated), label));

            AgentEditPlan? plan = null;
            plan = new AgentEditPlan(new AgentItemRef(AgentItemKinds.Risk, id), AgentRiskReviewTools.Label(risk.Subject),
                changes, "updated", async cancellation =>
                {
                    // What the user saw is what is written (S75 D10): the risk (both fields are in its version), the
                    // entity (renamed, moved or deleted meanwhile) and neither classified while the dialog was open.
                    var fresh = await AgentRiskReviewTools.UnchangedSinceAsync(s, id, version);
                    var now = await s.Entities.GetByIdFromServerAsync(entityId);
                    if (now is null || AgentVersions.Entity(now) != targetVersion)
                        throw AgentEditArgs.ChangedSincePrepared("get_entity");
                    var classification = AgentEntityTools.FreshClassification(call);
                    await classification.EnsureVisibleAsync(AgentItemLinks.ForRisk(fresh), edit: true, cancellation);
                    await AgentEntityTools.EnsureStillVisibleAsync(classification, new[] { entityId }, cancellation);

                    // D2: the scope first (PUT /Risks/{id}; its write guard refuses an entity outside the user's scope, 403
                    // since D15), then the association (PUT /Risks/{id}/Entity). No transaction across the two.
                    var steps = new List<(string Field, Func<Task> Write)>();
                    if (changes.Any(c => c.Field == ScopeEntityField))
                        steps.Add((ScopeEntityField, () => Task.Run(() =>
                        {
                            (fresh.EntityId, fresh.Entity) = (entityId, null);
                            s.Risks.SaveRisk(fresh);
                        })));
                    if (changes.Any(c => c.Field == EntityField))
                        steps.Add((EntityField, () => Task.Run(() => s.Risks.AssociateEntityToRisk(id, entityId))));
                    for (var i = 0; i < steps.Count; i++)
                    {
                        try
                        {
                            await steps[i].Write();
                        }
                        catch (Exception) when (i > 0)
                        {
                            // What landed stays; the answer names what did not (written_partially). The REST service logged it.
                            plan!.ReportNotWritten(steps.Skip(i).Select(step => step.Field));
                            break;
                        }
                    }
                    return await AgentRiskReviewTools.TryVersion(s, id);
                }, version) { SideEffectsKey = SetSideEffectsKey };
            return plan;
        }, alwaysConfirms: true);

    // ---- unlink_risk_from_entity -----------------------------------------------------------------------------------

    private static IAgentTool Unlink(AgentEditServices s) => new AgentEditTool(UnlinkToolName,
        "Remove the associated entity of one risk (the risk screen's Entity field). The risk's scope entity (get_risk's " +
        "entity_id) stays as it is, so who can see the risk does not change; to file the risk under another entity use " +
        "set_risk_entity instead. A risk with no associated entity is answered unchanged. Takes the risk's 'version' from " +
        "get_risk. The user approves every change on screen.",
        AgentWritePermissions.RiskEntity,
        AgentSchema.Object(AgentSchema.Id("risk_id", "The risk id."), VersionArgument),
        async (call, args, ct) =>
        {
            var id = args.Id("risk_id");
            var version = args.Version();

            var (risk, _) = await AgentRiskReviewTools.VisibleRiskAsync(call, s, id, ct);
            var associated = await AgentRiskReads.EntityIdAsync(s.Risks, id);
            if (AgentVersions.Risk(risk, await AgentRiskReads.ScoringAsync(s.Risks, id), associated) != version)
                throw AgentEditArgs.Stale("get_risk");

            var changes = associated is { } current
                ? new List<AgentFieldChange> { new(EntityField, await LabelOfAsync(s, current), null) }
                : new List<AgentFieldChange>();
            return new AgentEditPlan(new AgentItemRef(AgentItemKinds.Risk, id), AgentRiskReviewTools.Label(risk.Subject),
                changes, "updated", async cancellation =>
                {
                    // The association is part of the risk's version: unchanged means it is still the one shown.
                    var fresh = await AgentRiskReviewTools.UnchangedSinceAsync(s, id, version);
                    await AgentEntityTools.FreshClassification(call)
                        .EnsureVisibleAsync(AgentItemLinks.ForRisk(fresh), edit: true, cancellation);
                    await s.Risks.RemoveEntityFromRiskAsync(id, associated!.Value);
                    return await AgentRiskReviewTools.TryVersion(s, id);
                }, version) { SideEffectsKey = UnlinkSideEffectsKey };
        }, alwaysConfirms: true);

    // ---- shared ----------------------------------------------------------------------------------------------------

    /// <summary>How the dialog names an entity the risk names now; null for none. Shown to the user only.</summary>
    private static async Task<string?> LabelOfAsync(AgentEditServices s, int? id) =>
        id is { } value ? EntityLabel(await s.Entities.GetByIdFromServerAsync(value), value) : null;

    /// <summary>
    /// "Name (#id)", or "#id" when NetRisk has no name for it: one clean line (<see cref="AgentWriteDisplay.Line"/>), so a
    /// name holding a line break cannot fake another row of the dialog.
    /// </summary>
    internal static string EntityLabel(Entity? entity, int id) =>
        (entity is null ? null : AgentReadMap.EntityName(entity)) is { } name && AgentWriteDisplay.Line(name) is { Length: > 0 } line
            ? AgentRiskReviewTools.Label(line) + " (#" + id.ToString(CultureInfo.InvariantCulture) + ")"
            : "#" + id.ToString(CultureInfo.InvariantCulture);
}
