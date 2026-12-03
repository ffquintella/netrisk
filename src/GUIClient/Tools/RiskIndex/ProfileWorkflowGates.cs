using System;
using System.Collections.Generic;
using System.Linq;
using DAL.Enums;
using Model.RiskIndex;

namespace GUIClient.Tools.RiskIndex;

/// <summary>
/// Whether a command of the configuration screens is enabled and, when it is not, why (S40 §6.1–§6.4, IX-4): every gate
/// answers a resource key the button's tooltip shows; a failed approval check also carries the server's own sentence, shown
/// only when no resource translates the key. Enabling only — the API refuses whatever slips through, with the same codes.
/// </summary>
public readonly record struct Gate(bool Enabled, string? ReasonKey, string? ReasonText = null)
{
    public static readonly Gate Open = new(true, null);

    public static Gate Closed(string reasonKey) => new(false, reasonKey);

    public static Gate ClosedWithText(string text) => new(false, null, text);

    /// <summary>
    /// The tooltip of a closed command, in the reader's language first: the resource behind the key when
    /// <paramref name="lookup"/> finds one, else the server's sentence, else the key itself.
    /// </summary>
    public string Describe(Func<string, string?> lookup) =>
        Enabled ? "" : (ReasonKey is null ? null : lookup(ReasonKey)) ?? ReasonText ?? ReasonKey ?? "";
}

public static class ProfileWorkflowGates
{
    /// <summary>The justification a rebaseline proposal needs on submission (S40 §6.2.3: <c>rebaseline_reason_required</c>).</summary>
    public const int RebaselineJustificationLength = 40;

    public static Gate NewDraft(bool canConfigure, RiskIndexProfileSummaryDto? openDraft) =>
        !canConfigure ? Gate.Closed(RiskIndexAdminAccess.RequiresConfigure)
        : openDraft is not null ? Gate.Closed("RiskAdminOpenDraftExists")
        : Gate.Open;

    /// <summary>The draft in progress: at most one profile is a draft or pending approval at a time (S40 §6.1).</summary>
    public static RiskIndexProfileSummaryDto? OpenDraft(IEnumerable<RiskIndexProfileSummaryDto> profiles) =>
        profiles.Where(p => p.Status is RiskIndexProfileStatus.Draft or RiskIndexProfileStatus.PendingApproval)
            .OrderByDescending(p => p.Version).FirstOrDefault();

    public static Gate DeleteDraft(bool canConfigure, RiskIndexProfileSummaryDto? selected) =>
        !canConfigure ? Gate.Closed(RiskIndexAdminAccess.RequiresConfigure)
        : selected?.Status != RiskIndexProfileStatus.Draft ? Gate.Closed("RiskAdminOnlyDraftsDeleted")
        : Gate.Open;

    public static Gate Compare(RiskIndexProfileSummaryDto? a, RiskIndexProfileSummaryDto? b) =>
        a is null || b is null || a.Id == b.Id ? Gate.Closed("RiskAdminSelectTwoVersions") : Gate.Open;

    /// <summary>Save: dirty, idle, every field parses, and the profile is still a draft (S40 §6.2.1).</summary>
    public static Gate SaveDraft(bool canConfigure, bool isDirty, bool isBusy, bool structurallyValid,
        RiskIndexProfileStatus? status)
    {
        if (!canConfigure) return Gate.Closed(RiskIndexAdminAccess.RequiresConfigure);
        if (status is RiskIndexProfileStatus.PendingApproval) return Gate.Closed("RiskAdminDraftPendingApproval");
        if (status is not null and not RiskIndexProfileStatus.Draft) return Gate.Closed("RiskAdminNoDraft");
        if (!isDirty) return Gate.Closed("RiskAdminNoChanges");
        if (isBusy) return Gate.Closed("RiskAdminLoading");
        return structurallyValid ? Gate.Open : Gate.Closed("RiskAdminFixFieldValues");
    }

    public static Gate ValidateOnServer(bool canConfigure, bool hasDraft, bool isDirty) =>
        !canConfigure ? Gate.Closed(RiskIndexAdminAccess.RequiresConfigure)
        : !hasDraft ? Gate.Closed("RiskAdminNoDraft")
        : isDirty ? Gate.Closed("RiskAdminSaveBeforeValidating")
        : Gate.Open;

    public static Gate RunPreview(bool canConfigure, bool hasDraft, bool isDirty, RiskIndexPreviewState state) =>
        !canConfigure ? Gate.Closed(RiskIndexAdminAccess.RequiresConfigure)
        : !hasDraft ? Gate.Closed("RiskAdminNoDraft")
        : isDirty ? Gate.Closed("RiskAdminSaveDraftFirst")
        : state is RiskIndexPreviewState.Queued or RiskIndexPreviewState.Running ? Gate.Closed("RiskAdminPreviewRunning")
        : Gate.Open;

    /// <summary>
    /// Submit (S40 §6.3): the server said the saved draft is valid (a rebaseline proposal may still be submitted), the
    /// preview completed for these parameters (the server reports <see cref="RiskIndexPreviewState.Stale"/> otherwise), and a
    /// justification is written — 40 characters when the submission is a rebaseline proposal.
    /// </summary>
    public static Gate Submit(bool canConfigure, bool isDirty, RiskIndexValidationResultDto? validation,
        RiskIndexPreviewState previewState, string? justification)
    {
        if (!canConfigure) return Gate.Closed(RiskIndexAdminAccess.RequiresConfigure);
        if (isDirty) return Gate.Closed("RiskAdminSaveDraftFirst");
        if (validation is null) return Gate.Closed("RiskAdminValidateFirst");
        if (!validation.IsValid) return Gate.Closed("RiskAdminFixDraftErrors");
        if (previewState != RiskIndexPreviewState.Completed) return Gate.Closed("RiskAdminRunPreviewFirst");
        var length = justification?.Trim().Length ?? 0;
        if (length == 0) return Gate.Closed("RiskAdminWriteJustification");
        if (validation.RequiresRebaseline && length < RebaselineJustificationLength)
            return Gate.Closed("RiskAdminRebaselineJustification");
        return Gate.Open;
    }

    /// <summary>
    /// Approve (S40 §6.4): every server-computed segregation check passes — the first failing one's own sentence is the
    /// reason, so the screen never words a refusal differently from the API — then the committee reference and its minutes,
    /// the Board reference when required, and the rebaseline confirmation when there is a trigger.
    /// </summary>
    public static Gate Approve(bool canApprove, RiskIndexProfileStatus? status, RiskIndexApprovalEligibilityDto? eligibility,
        string? committeeRef, int evidenceCount, string? boardRef, bool confirmRebaseline)
    {
        if (!canApprove) return Gate.Closed(RiskIndexAdminAccess.RequiresApprove);
        if (status is not RiskIndexProfileStatus.PendingApproval) return Gate.Closed("RiskAdminNotPendingApproval");
        if (eligibility is null) return Gate.Closed("RiskAdminLoading");
        if (eligibility.Checks.FirstOrDefault(c => !c.Passed) is { } failed)
            return new Gate(false, CheckKey(failed), string.IsNullOrWhiteSpace(failed.Message) ? null : failed.Message);
        if (string.IsNullOrWhiteSpace(committeeRef) || evidenceCount == 0) return Gate.Closed("RiskAdminCommitteeRequired");
        if (eligibility.RequiresBoardRef && string.IsNullOrWhiteSpace(boardRef)) return Gate.Closed("RiskAdminBoardRequired");
        if (eligibility.RebaselineTriggers.Count > 0 && !confirmRebaseline) return Gate.Closed("RiskAdminConfirmRebaseline");
        return Gate.Open;
    }

    /// <summary>The resource key of a segregation-of-duties check: <c>RiskApprovalCheck_‹code›</c>.</summary>
    public static string CheckKey(RiskIndexApprovalCheckDto check) => "RiskApprovalCheck_" + check.Code;

    /// <summary>
    /// A check's sentence in the reader's language: the translation of its code when one exists, else the sentence the
    /// server sent (always English), else the key.
    /// </summary>
    public static string CheckText(RiskIndexApprovalCheckDto check, Func<string, string?> lookup) =>
        lookup(CheckKey(check)) ?? (string.IsNullOrWhiteSpace(check.Message) ? CheckKey(check) : check.Message);

    public static Gate Reject(bool canApprove, RiskIndexProfileStatus? status, string? reason) =>
        !canApprove ? Gate.Closed(RiskIndexAdminAccess.RequiresApprove)
        : status is not RiskIndexProfileStatus.PendingApproval ? Gate.Closed("RiskAdminNotPendingApproval")
        : string.IsNullOrWhiteSpace(reason) ? Gate.Closed("RiskAdminWriteReason")
        : Gate.Open;

    public static Gate AttachEvidence(bool canApprove, RiskIndexProfileStatus? status) =>
        !canApprove ? Gate.Closed(RiskIndexAdminAccess.RequiresApprove)
        : status is not RiskIndexProfileStatus.PendingApproval ? Gate.Closed("RiskAdminNotPendingApproval")
        : Gate.Open;

    /// <summary>
    /// Publish: the shadow pilot, and an active profile carrying the committee's decision (S40 §6.4) — or, approved under the
    /// exceptional regime, published by a holder of its direct grant (§11.4.1; T463), whom the server reports.
    /// </summary>
    public static Gate Publish(bool canApprove, RiskIndexPublicationState? publication, RiskIndexProfileDto? active,
        bool holdsExceptionGrant = false)
    {
        var exception = IsException(active);
        if (!canApprove && !(holdsExceptionGrant && exception)) return Gate.Closed(RiskIndexAdminAccess.RequiresApprove);
        if (publication is not RiskIndexPublicationState.Shadow) return Gate.Closed("RiskAdminAlreadyPublished");
        if (exception) return holdsExceptionGrant ? Gate.Open : Gate.Closed("RiskAdminExceptionPublishNeedsGrant");
        return active is null || string.IsNullOrWhiteSpace(active.CommitteeDecisionRef)
            ? Gate.Closed("RiskAdminNeedsApprovedActive")
            : Gate.Open;
    }

    /// <summary>Whether the button publishes through the exceptional route: the active profile is the exception's.</summary>
    public static bool PublishesByException(RiskIndexProfileDto? active, bool holdsExceptionGrant) =>
        holdsExceptionGrant && IsException(active);

    /// <summary>
    /// "Approved by exception, without the approval rite, by ‹name› on ‹day›" — what the versions list and the approval tab
    /// say of a profile approved under the exceptional regime (S40 §11.4.1); null for one approved by the rite.
    /// </summary>
    public static string? ExceptionApprovalNote(string? grantSource, string? approvedBy, DateTime? approvedAtUtc, TextLookup lookup,
        IFormatProvider culture)
    {
        if (!RiskIndexExceptionalRegime.IsExceptionGrantSource(grantSource)) return null;
        const string key = "RiskAdminExceptionApprovedFMT";
        var day = approvedAtUtc is { } at ? at.ToLocalTime().ToString("d", culture) : "—";
        return string.Format(culture, lookup(key) ?? key + " {0} {1}", string.IsNullOrWhiteSpace(approvedBy) ? "—" : approvedBy, day);
    }

    /// <summary>Whether a profile was approved under the exceptional regime of the first profile (S40 §11.4.1).</summary>
    public static bool IsException(RiskIndexProfileDto? profile) =>
        profile is not null && RiskIndexExceptionalRegime.IsExceptionGrantSource(profile.ApprovalGrantSource);

    /// <summary>
    /// Approve by exception (S40 §11.4.1; T463): the server says the caller holds the direct grant and no profile was ever
    /// approved; the profile awaits approval; the justification is written, within its bound and one line of plain text
    /// (<see cref="RiskIndexExceptionalRegime.IsAcceptableJustification"/>, the server's own rule). The rest is skipped.
    /// </summary>
    public static Gate ApproveByException(RiskIndexExceptionalRegimeDto? regime, RiskIndexProfileStatus? status,
        string? justification)
    {
        if (regime is null) return Gate.Closed("RiskAdminLoading");
        if (!regime.HoldsGrant) return Gate.Closed("RiskApi_exception_grant_requiredMSG");
        if (regime.AnyProfileApproved) return Gate.Closed("RiskApi_exception_unavailableMSG");
        if (status is not RiskIndexProfileStatus.PendingApproval) return Gate.Closed("RiskAdminNotPendingApproval");
        var text = justification?.Trim() ?? "";
        if (text.Length == 0) return Gate.Closed("RiskAdminExceptionJustificationRequired");
        if (text.Length > RiskIndexExceptionalRegime.MaxJustificationLength) return Gate.Closed("RiskApi_justification_too_longMSG");
        return RiskIndexExceptionalRegime.IsAcceptableJustification(text) ? Gate.Open : Gate.Closed("RiskApi_justification_invalidMSG");
    }

    /// <summary>Suspend publication: retire the active profile, with a justification and the committee's reference.</summary>
    public static Gate Suspend(bool canApprove, RiskIndexProfileDto? active, string? justification, string? committeeRef) =>
        !canApprove ? Gate.Closed(RiskIndexAdminAccess.RequiresApprove)
        : active is null ? Gate.Closed("RiskAdminNoActiveProfile")
        : string.IsNullOrWhiteSpace(justification) || string.IsNullOrWhiteSpace(committeeRef)
            ? Gate.Closed("RiskAdminSuspendNeedsReasons")
            : Gate.Open;
}
