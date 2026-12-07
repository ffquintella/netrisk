using System;
using System.Collections.Generic;
using DAL.Enums;

namespace DAL.Entities;

/// <summary>
/// The designation of a committee's secretary (S65 D2): a row, not a role. At most one serving secretary per committee —
/// enforced in the database by <c>uq_risk_committee_secretaries_committee_id_is_serving</c> over <see cref="IsServing"/>,
/// which is <c>true</c> while serving and <c>null</c> once ended (a unique index ignores NULLs). Ending sets
/// <see cref="EndedAt"/>, never deletes: the history of who held the seat is evidence — deleting the account clears
/// <see cref="UserId"/> (SET NULL, as a <see cref="RiskCommitteeVote"/>'s voter) and keeps the row.
/// </summary>
public class RiskCommitteeSecretary
{
    public int Id { get; set; }

    public int CommitteeId { get; set; }

    /// <summary>
    /// Null only if that account is later deleted; the row stays (D2). A serving row whose account was deleted holds the
    /// seat for nobody — no one passes the designation check (D8) — until an administrator appoints or ends.
    /// </summary>
    public int? UserId { get; set; }

    /// <summary>UTC.</summary>
    public DateTime AppointedAt { get; set; }

    /// <summary>Null only if that account is later deleted; the trail keeps who appointed.</summary>
    public int? AppointedById { get; set; }

    /// <summary>UTC. Null while serving.</summary>
    public DateTime? EndedAt { get; set; }

    /// <summary>
    /// <c>true</c> while serving, <c>null</c> once ended — never <c>false</c> (CHECK <c>ck_risk_committee_secretaries_serving</c>).
    /// Exists only so the database can refuse a second serving secretary.
    /// </summary>
    public bool? IsServing { get; set; }

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>UTC.</summary>
    public DateTime? UpdatedAt { get; set; }

    public virtual RiskCommittee Committee { get; set; } = null!;

    public virtual User? User { get; set; }

    public virtual User? AppointedBy { get; set; }
}

/// <summary>
/// A meeting of the committee (S65): requested by the secretary, scheduled, then held or cancelled. Closed, never deleted
/// (D7). <see cref="ActingCapacity"/> is the hat declared when it was requested (D5).
/// </summary>
public class RiskCommitteeMeeting
{
    public int Id { get; set; }

    public int CommitteeId { get; set; }

    public string Title { get; set; } = null!;

    public string? Agenda { get; set; }

    public MeetingStatus Status { get; set; } = MeetingStatus.Requested;

    /// <summary>UTC. When the secretary asked for it.</summary>
    public DateTime ProposedAt { get; set; }

    /// <summary>UTC. The date it was set for.</summary>
    public DateTime? ScheduledAt { get; set; }

    /// <summary>UTC. When it took place.</summary>
    public DateTime? HeldAt { get; set; }

    /// <summary>Null only if that account is later deleted; the trail keeps who requested it.</summary>
    public int? RequestedById { get; set; }

    public ActingCapacity ActingCapacity { get; set; }

    public string? CancellationReason { get; set; }

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>UTC.</summary>
    public DateTime? UpdatedAt { get; set; }

    /// <summary>
    /// Optimistic concurrency token, incremented by every schedule, hold and cancel (as <see cref="RiskCommitteeDecision.Version"/>):
    /// a hold and a cancel racing on the same meeting cannot both commit — the second write finds the row changed and is
    /// refused (409).
    /// </summary>
    public int Version { get; set; }

    public virtual RiskCommittee Committee { get; set; } = null!;

    public virtual User? RequestedBy { get; set; }

    public virtual ICollection<RiskCommitteeMinutes> Minutes { get; set; } = new List<RiskCommitteeMinutes>();

    public virtual ICollection<RiskCommitteeResolution> Resolutions { get; set; } = new List<RiskCommitteeResolution>();
}

/// <summary>
/// The minutes (ata) of a held meeting (S65 D7): insert-only evidence. A correction is a new row whose
/// <see cref="SupersedesId"/> names the row it corrects — never an edit (<c>CommitteeRecordGuard</c> refuses one).
/// </summary>
public class RiskCommitteeMinutes
{
    public int Id { get; set; }

    public int MeetingId { get; set; }

    public string Content { get; set; } = null!;

    /// <summary>The minutes this row corrects; each row is superseded at most once (<c>uq_risk_committee_minutes_supersedes_id</c>).</summary>
    public int? SupersedesId { get; set; }

    /// <summary>
    /// <c>true</c> on a meeting's original minutes, <c>null</c> on a correction — never <c>false</c> (CHECK
    /// <c>ck_risk_committee_minutes_original</c>, tied to <see cref="SupersedesId"/>). Exists only so the database refuses a
    /// second original for the same meeting (<c>uq_risk_committee_minutes_meeting_id_is_original</c>), as
    /// <see cref="RiskCommitteeSecretary.IsServing"/> does for the seat.
    /// </summary>
    public bool? IsOriginal { get; set; }

    /// <summary>Null only if that account is later deleted; the trail keeps who registered it.</summary>
    public int? RegisteredById { get; set; }

    public ActingCapacity ActingCapacity { get; set; }

    /// <summary>UTC.</summary>
    public DateTime RegisteredAt { get; set; }

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }

    public virtual RiskCommitteeMeeting Meeting { get; set; } = null!;

    public virtual RiskCommitteeMinutes? Supersedes { get; set; }

    public virtual User? RegisteredBy { get; set; }
}

/// <summary>
/// A resolution of the committee, registered by its secretary for a held meeting (S65 D4, D7): insert-only evidence. It
/// records a deliberation and never creates a <see cref="RiskAcceptance"/>; <see cref="DecisionId"/> is a read-only
/// reference to a <see cref="RiskCommitteeDecision"/>, which only the members' votes decide.
/// </summary>
public class RiskCommitteeResolution
{
    public int Id { get; set; }

    public int MeetingId { get; set; }

    /// <summary>The risk it is about, if any; set from the decision when only the decision is named.</summary>
    public int? RiskId { get; set; }

    /// <summary>A read-only reference to the committee decision it refers to, if any.</summary>
    public int? DecisionId { get; set; }

    public ResolutionKind Kind { get; set; }

    public string Text { get; set; } = null!;

    /// <summary>Null only if that account is later deleted; the trail keeps who registered it.</summary>
    public int? RegisteredById { get; set; }

    public ActingCapacity ActingCapacity { get; set; }

    /// <summary>UTC.</summary>
    public DateTime RegisteredAt { get; set; }

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }

    public virtual RiskCommitteeMeeting Meeting { get; set; } = null!;

    public virtual Risk? Risk { get; set; }

    public virtual RiskCommitteeDecision? Decision { get; set; }

    public virtual User? RegisteredBy { get; set; }
}
