namespace DAL.Enums;

/// <summary>
/// Where an archive stands (Stage 9.9, S50 §4.1). Stored as <c>risk_archives.status</c> (int, CHECK 1–2).
///
/// <see cref="Archived"/> is the record's own state. Whether the archive is <em>live</em> is computed on read: the risk
/// must still be closed by the closure the archive made (S50 D1) — a risk reopened through
/// <c>DELETE /Risks/{id}/Closure</c> leaves an <see cref="Archived"/> row that no longer governs anything.
/// </summary>
public enum RiskArchiveStatus
{
    /// <summary>The risk was archived with a justification and reopening conditions.</summary>
    Archived = 1,

    /// <summary>The archive was reopened — by a condition, at its quarterly review or by hand.</summary>
    Reopened = 2
}

/// <summary>What reopened an archive (S50 §4.1). Stored as <c>risk_archives.reopen_origin</c> (CHECK 1–3).</summary>
public enum RiskArchiveReopenOrigin
{
    /// <summary>A reassessment event of a type the archive watches reached the risk (S50 §4.3) — fires once.</summary>
    Condition = 1,

    /// <summary>The quarterly review decided to reopen it.</summary>
    QuarterlyReview = 2,

    /// <summary>A person reopened it, with a reason.</summary>
    Manual = 3
}

/// <summary>The outcome of an archive's quarterly review (S50 §4.2). Stored as <c>risk_archive_reviews.outcome</c>.</summary>
public enum RiskArchiveReviewOutcome
{
    /// <summary>Still not worth treating: the archive stands and the next review is a quarter away.</summary>
    KeepArchived = 1,

    /// <summary>No longer: the archive is reopened.</summary>
    Reopen = 2
}

/// <summary>What a risk committee is asked to decide (S50 §4.6). Stored as <c>risk_committee_decisions.kind</c>.</summary>
public enum RiskCommitteeDecisionKind
{
    /// <summary>Accept the residual risk — a new acceptance.</summary>
    Accept = 1,

    /// <summary>Renew a live or lapsed acceptance — a new acceptance chained to the previous one.</summary>
    Renew = 2
}

/// <summary>Where a committee decision stands (S50 §4.6). Stored as <c>risk_committee_decisions.status</c>.</summary>
public enum RiskCommitteeDecisionStatus
{
    /// <summary>Voting.</summary>
    Open = 1,

    /// <summary>The required approvals were reached; the acceptance was created in the same write.</summary>
    Approved = 2,

    /// <summary>The required approvals can no longer be reached by the members who may still vote.</summary>
    Rejected = 3,

    /// <summary>Withdrawn by whoever submitted it, or by an administrator, with a reason.</summary>
    Withdrawn = 4
}

/// <summary>A member's vote (S50 §4.6). Stored as <c>risk_committee_votes.choice</c>; a vote is final.</summary>
public enum RiskCommitteeVoteChoice
{
    Approve = 1,
    Reject = 2,
    Abstain = 3
}

/// <summary>
/// Where a committee meeting stands (S65 D7). Stored as <c>risk_committee_meetings.status</c> (int, CHECK 1–4). A meeting
/// is closed — held or cancelled — and never deleted: its minutes and resolutions are evidence.
/// </summary>
public enum MeetingStatus
{
    /// <summary>The secretary asked for it; no date yet.</summary>
    Requested = 1,

    /// <summary>A date was set (<c>scheduled_at</c>).</summary>
    Scheduled = 2,

    /// <summary>It took place (<c>held_at</c>); minutes and resolutions may now be registered. Final.</summary>
    Held = 3,

    /// <summary>Called off, with a reason. Final.</summary>
    Cancelled = 4
}

/// <summary>
/// The hat a user declares on each secretary act (S65 D5). Stored on the row it writes (<c>acting_capacity</c>, CHECK
/// 1–3) and in the audit trail. Secretary powers exist only under <see cref="Committee"/>; under the other two the user has
/// exactly what their role and <c>UserEntityRole</c> give — never the union of every hat they wear.
/// </summary>
public enum ActingCapacity
{
    /// <summary>As the committee's serving secretary.</summary>
    Committee = 1,

    /// <summary>As a risk manager — no secretary power.</summary>
    RiskManager = 2,

    /// <summary>As a risk analyst — no secretary power.</summary>
    RiskAnalyst = 3
}

/// <summary>
/// What a resolution the secretary registers records (S65 D4). Stored as <c>risk_committee_resolutions.kind</c> (CHECK
/// 1–4). Deliberately no "acceptance": a resolution records a deliberation and never creates a <c>RiskAcceptance</c> —
/// only the committee's votes do (S50 §4.6).
/// </summary>
public enum ResolutionKind
{
    /// <summary>A deliberation of the committee, recorded.</summary>
    Deliberation = 1,

    /// <summary>A recommendation to the risk's owner, manager or another body.</summary>
    Recommendation = 2,

    /// <summary>A determination the committee issues (an action, a deadline, a report).</summary>
    Directive = 3,

    /// <summary>The committee took note of a report, an incident or a status.</summary>
    Acknowledgement = 4
}
