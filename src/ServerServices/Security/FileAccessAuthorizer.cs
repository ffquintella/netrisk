using DAL.Context;
using DAL.Entities;
using Microsoft.EntityFrameworkCore;
using Model.Exceptions;
using Serilog;
using ServerServices.Interfaces;
using ServerServices.Services;

namespace ServerServices.Security;

/// <summary>
/// Per-file access control for attachments (security finding NR-2026-017).
///
/// Track 7 left this open with a stated reason: an attachment is reachable through six different
/// parents — a risk, a mitigation, an incident, an incident response plan, an IRP execution or task,
/// and a risk acceptance (and, since GitHub #80, an assessment answer) — each with its own permission
/// rules, and inventing that model inside a
/// hardening pass would have been a guess at product behaviour. The model is now this:
///
/// <list type="number">
/// <item>The <c>entity_id</c> column and its query filter close cross-tenant reads outright: a file
/// belonging to another business entity is not found, whoever asks.</item>
/// <item>Within an entity, the caller must be able to reach the file's <em>parent</em>. The parent's
/// own permission is the authority, because that is what the product already means by "may see this
/// risk" or "may see this incident".</item>
/// <item>The uploader may always read back what they uploaded, which is what makes an upload-then-
/// attach flow work, and an administrator may read anything.</item>
/// <item>A file with no parent at all is readable only by its uploader. Those are uploads mid-flow;
/// before this, the unguessable name was the only thing protecting them.</item>
/// </list>
///
/// The unguessable unique name stays — defence in depth — but it is no longer the whole control.
/// </summary>
public class FileAccessAuthorizer(ILogger logger, IDalService dalService, IPermissionsService permissions,
    IApprovalEvidenceReadRule? approvalEvidence = null)
    : ServiceBase(logger, dalService), IFileAccessAuthorizer
{
    /// <summary>The permission that grants access to the risk register and everything hanging off it.</summary>
    public const string RiskPermission = "riskmanagement";

    public const string IncidentPermission = "incident_management";

    public const string IncidentResponsePlanPermission = "incident-response-plans";

    /// <summary>Finding acceptances are part of the vulnerability register, as in Track 3.</summary>
    public const string AcceptancePermission = "vulnerabilities";

    /// <summary>
    /// Evidence on an assessment answer (GitHub #80, S44 D4): the permission behind
    /// <c>RequireAssessmentAccess</c>, which gates the runs themselves.
    /// </summary>
    public const string AssessmentPermission = "assessments";

    public async Task EnsureCanReadAsync(NrFile file, User user)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(user);

        // The committee's minutes on an index profile (S40 §11.3) follow the profile's own read rule — global scope and the
        // shadow pilot — which binds administrators too; only the uploader reads them back unconditionally.
        if (file.RiskIndexProfileId is { } profileId && file.User != user.Value)
        {
            await EnsureCanReadApprovalEvidenceAsync(file, profileId, user);
            return;
        }

        if (user.Admin) return;

        // The uploader always can. Anything else would break the upload-then-attach flow, where the
        // file exists with no parent for the length of one dialog.
        if (file.User == user.Value) return;

        await using var db = DalService.GetContext();

        // T504: a business process's documents are read by whoever may see the process — any signed-in user whose
        // entity scope holds it. The entity map has no read permission of its own (GET /Entities is open to every
        // valid user), so the scope is the whole rule; the nr_files filter already applied it to the row itself.
        if (file.DocumentedEntityId is { } documentedEntityId)
        {
            await EnsureCanReadEntityDocumentAsync(db, file, documentedEntityId, user);
            return;
        }

        var required = await RequiredPermissionAsync(db, file);

        if (required is null)
        {
            Logger.Warning(
                "Refused file {File} to user {User}: the file has no parent record, so only its " +
                "uploader can read it", file.Id, user.Value);

            throw new UserNotAuthorizedException(user.Name, user.Value, "files");
        }

        var held = await permissions.GetUserPermissionsAsync(user);
        if (held.Any(p => string.Equals(p, required, StringComparison.OrdinalIgnoreCase))) return;

        // The register's own relationship rules are the fallback: a risk's owner, manager or
        // submitter can read the risk without the blanket permission, so they can read its
        // attachments too.
        if (required == RiskPermission && await IsRelatedToRiskAsync(db, file, user.Value)) return;

        Logger.Warning("Refused file {File} to user {User}: {Permission} required", file.Id, user.Value,
            required);

        throw new UserNotAuthorizedException(user.Name, user.Value, required);
    }

    /// <summary>
    /// The read rule of a business process's document (T504): the process exists and the caller's entity scope holds
    /// it. Missing and out of scope are refused identically, so the route does not say which processes exist elsewhere.
    /// </summary>
    private async Task EnsureCanReadEntityDocumentAsync(AuditableContext db, NrFile file, int entityId, User user)
    {
        if (DalService.GetCurrentEntityScope().Allows(entityId) && await db.Entities.AnyAsync(e => e.Id == entityId))
            return;

        Logger.Warning("Refused file {File} to user {User}: the entity {Entity} it documents is outside the caller's scope",
            file.Id, user.Value, entityId);
        throw new UserNotAuthorizedException(user.Name, user.Value, "entities");
    }

    /// <summary>
    /// The read rule of a file attached as approval evidence: asked of the parent's own module
    /// (<see cref="IApprovalEvidenceReadRule"/>) with the caller's permissions read from the database. Without that module
    /// registered, nobody but the uploader reads the file — the rule fails closed.
    /// </summary>
    private async Task EnsureCanReadApprovalEvidenceAsync(NrFile file, int profileId, User user)
    {
        var refusal = approvalEvidence is null
            ? "risk_index_view"
            : await approvalEvidence.RefusalAsync(profileId, user, await permissions.GetUserPermissionsAsync(user));
        if (refusal is null) return;

        Logger.Warning("Refused file {File} to user {User}: committee evidence of profile {Profile} ({Refusal})", file.Id,
            user.Value, profileId, refusal);
        throw new UserNotAuthorizedException(user.Name, user.Value, refusal);
    }

    /// <summary>
    /// Attaching to a risk acceptance needs the permission its own write routes demand
    /// (<c>RiskAcceptancesController</c>), not the read permission: an acceptance is evidence of a
    /// decision, and adding to it is changing it.
    /// </summary>
    public const string AcceptanceWritePermission = "vulnerabilities_update";

    /// <summary>
    /// The write-side counterpart of <see cref="EnsureCanReadAsync"/> (security finding NR-2026-035).
    ///
    /// Before this, <c>POST /Files</c> and <c>POST /Files/local/complete</c> attached a file to whatever
    /// parent the request body named, and stamped it with whatever <c>entity_id</c> the body carried:
    /// any authenticated user could plant a file on another entity's risk or incident, where it showed
    /// up in that record's attachment list to everyone allowed to read it. The rule is the read rule
    /// applied to the parent rather than to a stored file:
    ///
    /// <list type="number">
    /// <item>A file names at most one parent. The check below is for one record; a second FK would hang
    /// the file off a record nobody checked.</item>
    /// <item>The parent has to be visible to the caller — it exists and it is inside their entity scope
    /// (the Track 2.3 query filter does the scoping). Administrators included: a dangling FK is not a
    /// permission question. Missing and out-of-scope are refused identically, so the route does not
    /// tell a caller which ids exist in another entity.</item>
    /// <item>Then the parent's permission, exactly as for reads — with risk acceptances requiring
    /// <see cref="AcceptanceWritePermission"/> — and the same risk-relationship fallback, because the
    /// owner, manager or submitter of a risk can edit it without the blanket permission.</item>
    /// </list>
    ///
    /// A file with no parent passes: <see cref="EnsureCanReadAsync"/> shows it to its uploader only.
    /// </summary>
    public async Task EnsureCanAttachAsync(NrFile file, User user)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(user);

        var parents = FileParents.Declared(file);
        if (parents.Count == 0) return;

        // The minutes are linked by POST /RiskIndex/Profiles/{id}/Attachments, which knows the profile's state and that the
        // linker holds risk_index_approve explicitly (S40 §8.4). The generic routes know neither — administrators included.
        if (parents.Any(p => p.Kind == FileParents.Kind.RiskIndexProfile))
            throw new InvalidParameterException("file",
                "A profile's evidence is linked through /RiskIndex/Profiles/{id}/Attachments.");

        // T504: a process's documents are attached by POST /Entities/{id}/Documents, which knows the entity's type, its
        // scope, entities_manage, the size cap and the per-entity limit. The generic routes know none of that.
        if (parents.Any(p => p.Kind == FileParents.Kind.EntityDocument))
            throw new InvalidParameterException("file",
                "A business process's documents are attached through /Entities/{id}/Documents.");

        if (parents.Count > 1)
            throw new InvalidParameterException("file", "An attachment belongs to exactly one parent record.");

        var parent = parents[0];

        await using var db = DalService.GetContext();

        if (!await IsVisibleAsync(db, parent))
        {
            Logger.Warning(
                "Refused attaching a file to {ParentKind} {ParentId} for user {User}: the parent does not " +
                "exist in the caller's entity scope", parent.Kind, parent.Id, user.Value);

            throw new UserNotAuthorizedException(user.Name, user.Value, "files");
        }

        if (user.Admin) return;

        var required = WritePermissionFor(parent.Kind);

        var held = await permissions.GetUserPermissionsAsync(user);
        if (held.Any(p => string.Equals(p, required, StringComparison.OrdinalIgnoreCase))) return;

        if (required == RiskPermission && await IsRelatedToRiskAsync(db, file, user.Value)) return;

        Logger.Warning("Refused attaching a file to {ParentKind} {ParentId} for user {User}: {Permission} required",
            parent.Kind, parent.Id, user.Value, required);

        throw new UserNotAuthorizedException(user.Name, user.Value, required);
    }

    private static string WritePermissionFor(FileParents.Kind kind) => kind switch
    {
        FileParents.Kind.Risk or FileParents.Kind.Mitigation => RiskPermission,
        FileParents.Kind.RiskAcceptance => AcceptanceWritePermission,
        FileParents.Kind.Incident => IncidentPermission,
        FileParents.Kind.IncidentResponsePlan or FileParents.Kind.IncidentResponsePlanExecution
            or FileParents.Kind.IncidentResponsePlanTask
            or FileParents.Kind.IncidentResponsePlanTaskExecution => IncidentResponsePlanPermission,
        FileParents.Kind.AssessmentRunAnswer => AssessmentPermission,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };

    /// <summary>
    /// Whether the parent exists as the caller sees the database. Risks, mitigations, acceptances,
    /// incidents and assessment answers carry query filters, so this is also the entity-scope check;
    /// incident response plans are not entity-scoped, so for them it is an existence check.
    /// </summary>
    private static Task<bool> IsVisibleAsync(AuditableContext db, FileParents.Parent parent) => parent.Kind switch
    {
        FileParents.Kind.Risk => db.Risks.AnyAsync(r => r.Id == parent.Id),
        FileParents.Kind.Mitigation => db.Mitigations.AnyAsync(m => m.Id == parent.Id),
        FileParents.Kind.RiskAcceptance => db.RiskAcceptances.AnyAsync(a => a.Id == parent.Id),
        FileParents.Kind.Incident => db.Incidents.AnyAsync(i => i.Id == parent.Id),
        FileParents.Kind.IncidentResponsePlan => db.IncidentResponsePlans.AnyAsync(p => p.Id == parent.Id),
        FileParents.Kind.IncidentResponsePlanExecution =>
            db.IncidentResponsePlanExecutions.AnyAsync(e => e.Id == parent.Id),
        FileParents.Kind.IncidentResponsePlanTask => db.IncidentResponsePlanTasks.AnyAsync(t => t.Id == parent.Id),
        FileParents.Kind.IncidentResponsePlanTaskExecution =>
            db.IncidentResponsePlanTaskExecutions.AnyAsync(e => e.Id == parent.Id),
        FileParents.Kind.AssessmentRunAnswer => db.AssessmentRunAnswers.AnyAsync(a => a.Id == parent.Id),
        _ => throw new ArgumentOutOfRangeException(nameof(parent), parent.Kind, null)
    };

    /// <summary>
    /// The permission the file's parent is gated on, or null when it has no parent.
    ///
    /// Checked in the order the attachment columns were added, which is also least-to-most specific:
    /// a file carries at most one of these, but a row that somehow carries two is resolved
    /// deterministically rather than by whichever branch happens to run first.
    /// </summary>
    private static async Task<string?> RequiredPermissionAsync(AuditableContext db, NrFile file)
    {
        if (file.RiskId is not null) return RiskPermission;

        if (file.MitigationId is not null)
        {
            // A mitigation is a child of a risk, so the risk's permission governs. Confirming the
            // mitigation exists keeps a dangling FK from silently granting access.
            var exists = await db.Mitigations.AnyAsync(m => m.Id == file.MitigationId.Value);
            return exists ? RiskPermission : null;
        }

        if (file.RiskAcceptanceId is not null) return AcceptancePermission;

        if (file.IncidentId is not null) return IncidentPermission;

        if (file.IncidentResponsePlanId is not null ||
            file.IncidentResponsePlanExecutionId is not null ||
            file.IncidentResponsePlanTaskId is not null ||
            file.IncidentResponsePlanTaskExecutionId is not null)
            return IncidentResponsePlanPermission;

        if (file.AssessmentRunAnswerId is not null)
        {
            // The answer is read through its scope filter (answer -> run -> assessment entity), so an
            // answer outside the caller's entities — or a dangling FK — grants nothing, exactly as a
            // missing mitigation does above.
            var visible = await db.AssessmentRunAnswers.AnyAsync(a => a.Id == file.AssessmentRunAnswerId.Value);
            return visible ? AssessmentPermission : null;
        }

        return null;
    }

    /// <summary>
    /// Whether the caller is the owner, manager or submitter of the risk the file hangs off —
    /// directly or through a mitigation.
    /// </summary>
    private static async Task<bool> IsRelatedToRiskAsync(AuditableContext db, NrFile file, int userId)
    {
        var riskId = file.RiskId;

        if (riskId is null && file.MitigationId is not null)
            riskId = await db.Mitigations.Where(m => m.Id == file.MitigationId.Value)
                .Select(m => (int?)m.RiskId).FirstOrDefaultAsync();

        if (riskId is null) return false;

        return await db.Risks.AnyAsync(r => r.Id == riskId.Value &&
                                            (r.Owner == userId || r.Manager == userId ||
                                             r.SubmittedBy == userId));
    }
}
