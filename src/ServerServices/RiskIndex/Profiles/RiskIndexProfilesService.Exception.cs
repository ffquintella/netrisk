using DAL.Auditing;
using DAL.Enums;
using Model.RiskIndex;
using ServerServices.RiskIndex.Read;

namespace ServerServices.RiskIndex.Profiles;

/// <summary>
/// The exceptional regime of the first profile (S40 §11.4.1; T463): its own actions, never a fallback of
/// <see cref="ApproveAsync"/>. The policy attribute in front of each admits an administrator; the direct grant read here
/// is what decides (<see cref="RiskIndexExceptionalRegimeRules"/>).
/// </summary>
public sealed partial class RiskIndexProfilesService
{
    public async Task<RiskIndexExceptionalRegimeDto> GetExceptionalRegimeAsync(RiskIndexCaller caller,
        CancellationToken ct = default)
    {
        Require(caller, RiskIndexPermissions.ExceptionalPublish);
        var holds = await RiskIndexExceptionalRegimeRules.HoldsGrantAsync(dalService, caller.UserId, ct);
        var approved = await RiskIndexExceptionalRegimeRules.AnyProfileApprovedAsync(dalService, ct);
        return new RiskIndexExceptionalRegimeDto(holds, approved, holds && !approved);
    }

    /// <summary>
    /// Approves the first profile without the rite: no segregation-of-duties checks, no committee reference or minutes, no
    /// Board reference, no rebaseline confirmation. Still required: the direct grant, a justification, a profile awaiting
    /// approval, no profile ever approved, and the S39 §12.4 validation. Activation as <see cref="ApproveAsync"/>.
    /// </summary>
    public async Task<RiskIndexProfileDto> ApproveByExceptionAsync(int id, RiskIndexExceptionalApproveRequest request,
        RiskIndexCaller caller, CancellationToken ct = default)
    {
        Require(caller, RiskIndexPermissions.ExceptionalPublish);
        await RiskIndexExceptionalRegimeRules.RequireGrantAsync(dalService, caller.UserId, ct);
        var justification = RiskIndexExceptionalRegimeRules.Justification(request?.Justification);

        await using var db = dalService.GetContext();
        var profile = await FindAsync(db, id, tracked: true, ct);
        if (profile.Status != RiskIndexProfileStatus.PendingApproval)
            throw RiskIndexException.Conflict(RiskIndexErrors.InvalidTransition, "The profile must be awaiting approval.");
        if (await RiskIndexExceptionalRegimeRules.AnyProfileApprovedAsync(dalService, ct))
            throw RiskIndexExceptionalRegimeRules.Unavailable();

        var validation = await ValidateAsync(db, profile, ct);
        if (!validation.IsValid)
            throw RiskIndexException.BadRequest(RiskIndexErrors.ProfileInvalid, "The profile does not pass the S39 §12.4 rules.",
                new Dictionary<string, object?> { ["errors"] = validation.Errors });

        // In force from the next snapshot, as the committee's approval (S39 §13.1). No predecessor: none was ever approved.
        // The committee's reference is empty, not null: the CHECK on approved profiles requires the column, not a decision.
        var now = DateTime.UtcNow;
        var effective = RiskIndexSnapshotService.SnapshotInstant(now).AddDays(1);
        var revision = profile.Revision;
        profile.Status = RiskIndexProfileStatus.Active;
        profile.ApprovedAt = now;
        profile.ApprovedById = caller.UserId;
        profile.ApprovalGrantSource = RiskIndexExceptionalRegime.GrantSource;
        profile.CommitteeDecisionRef = "";
        profile.BoardApprovalRef = null;
        profile.IsRebaseline = validation.RequiresRebaseline;
        profile.EffectiveFrom = effective;
        Touch(db, profile, revision);

        var approver = await RiskIndexExceptionalRegimeRules.UserLabelAsync(db, caller.UserId, ct);
        RiskIndexExceptionalRegimeRules.AddEntry(db, profile.Id, RetainedAuditEntries.ExceptionalApprovalField,
            RiskIndexExceptionalRegimeRules.ApprovalText(profile, approver, justification), caller.UserId);
        // The check above is a read; this row is the guard. Two approvals racing past it collide on its PRIMARY KEY.
        RiskIndexExceptionalRegimeRules.StageClaim(db, RiskIndexSettingKeys.ExceptionUsed,
            $"profile {profile.Id} " + RiskIndexExceptionalRegimeRules.Stamp("approved by exception", caller.UserId));
        await RiskIndexExceptionalRegimeRules.SaveClaimingAsync(db, RiskIndexSettingKeys.ExceptionUsed,
            RiskIndexExceptionalRegimeRules.Unavailable, Transition, ct);

        cache.Clear();
        logger.Warning("Risk index profile v{Version} ({ProfileId}) approved WITHOUT the approval rite by user {UserId} under " +
                       "the exceptional regime of the first profile (S40 §11.4.1), in force from {Effective:u}; justification of " +
                       "{JustificationLength} characters in the audit trail", profile.Version, profile.Id, caller.UserId, effective,
            justification.Length);
        return await DtoAsync(db, profile, ct);
    }

    /// <summary>
    /// Publishes the profile in force when it was approved under the exception: the direct grant suffices, without
    /// <c>risk_index_approve</c>. Any other profile is the committee's to publish (<c>SetPublicationAsync</c>).
    /// </summary>
    public async Task<RiskIndexPublicationDto> PublishByExceptionAsync(int id, RiskIndexCaller caller, CancellationToken ct = default)
    {
        Require(caller, RiskIndexPermissions.ExceptionalPublish);
        await RiskIndexExceptionalRegimeRules.RequireGrantAsync(dalService, caller.UserId, ct);

        await using (var db = dalService.GetContext())
        {
            var profile = await FindAsync(db, id, tracked: false, ct);
            var active = await ActiveAsync(db, DateTime.UtcNow, ct)
                         ?? throw RiskIndexException.Conflict(RiskIndexErrors.NoApprovedProfile, "No profile is in force.");
            if (active.Id != profile.Id || !RiskIndexExceptionalRegime.IsExceptionGrantSource(active.ApprovalGrantSource))
                throw NotExceptionProfile();
        }

        return await RiskIndexExceptionalRegimeRules.TryPublishAsync(dalService, cache, logger, caller.UserId, id, ct)
               ?? throw NotExceptionProfile();
    }

    private static RiskIndexException NotExceptionProfile() =>
        RiskIndexException.Conflict(RiskIndexErrors.NotExceptionProfile,
            "Only the profile in force, approved under the exceptional regime, is published this way; the committee " +
            "publishes the others.");
}
