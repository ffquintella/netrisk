using DAL.Enums;

namespace Model.DecisionCycle;

/// <summary>
/// The permissions of the committee secretary (S65, seeded by <c>Data/125.sql</c>). A permission says the product allows the
/// verb; the designation says this person holds the seat (D8) — the server requires both for every secretary act.
/// </summary>
public static class CommitteeSecretaryPermissions
{
    /// <summary>Appoint and end a committee's secretary — an administrator's act; granted to no role.</summary>
    public const string Manage = "committee_secretary_manage";

    /// <summary>Request, schedule, hold and cancel the committee's meetings, as its serving secretary.</summary>
    public const string MeetingRequest = "committee_meeting_request";

    /// <summary>Register the minutes of a held meeting and their corrections, as its serving secretary.</summary>
    public const string MinutesRegister = "committee_minutes_register";

    /// <summary>Register the resolutions of a held meeting, as its serving secretary.</summary>
    public const string ResolutionRegister = "committee_resolution_register";

    /// <summary>Read a committee's secretary, meetings, minutes and resolutions; granted to every role holding riskmanagement.</summary>
    public const string RecordsView = "committee_records_view";

    /// <summary>The permissions a secretary needs to act; reported as missing on the designation until granted.</summary>
    public static readonly IReadOnlyList<string> SecretaryActs = [MeetingRequest, MinutesRegister, ResolutionRegister];
}

/// <summary>The bounds every secretary input is validated against (S65) — one place for the service and its tests.</summary>
public static class CommitteeSecretaryLimits
{
    public const int MaxMeetingTitleLength = 255;

    /// <summary>A <c>text</c> column holds 65 535 bytes: at four bytes a character, 16 000 characters always fit.</summary>
    public const int MaxAgendaLength = 16000;

    public const int MaxCancellationReasonLength = 1000;

    /// <summary><c>longtext</c>; bounded anyway, so one request cannot carry an unbounded body (G-002, input size).</summary>
    public const int MaxMinutesContentLength = 1_000_000;

    public const int MaxResolutionTextLength = 16000;

    /// <summary>The rows a list returns at most.</summary>
    public const int MaxListLimit = 500;
}

/// <summary>What a <c>PUT /RiskCommittees/Meetings/{id}</c> does to a meeting.</summary>
public enum RiskCommitteeMeetingAction
{
    /// <summary>Set (or move) its date: Requested or Scheduled → Scheduled.</summary>
    Schedule = 1,

    /// <summary>Record that it took place: Scheduled → Held. Final.</summary>
    Hold = 2,

    /// <summary>Call it off with a reason: Requested or Scheduled → Cancelled. Final.</summary>
    Cancel = 3
}

public class RiskCommitteeSecretaryAppointRequest
{
    public int? UserId { get; set; }
}

public class RiskCommitteeMeetingRequest
{
    public string? Title { get; set; }

    public string? Agenda { get; set; }

    /// <summary>The date the secretary proposes for the meeting.</summary>
    public DateTime? ProposedAt { get; set; }

    public ActingCapacity? ActingCapacity { get; set; }
}

public class RiskCommitteeMeetingUpdateRequest
{
    public RiskCommitteeMeetingAction? Action { get; set; }

    /// <summary>For <see cref="RiskCommitteeMeetingAction.Schedule"/>.</summary>
    public DateTime? ScheduledAt { get; set; }

    /// <summary>For <see cref="RiskCommitteeMeetingAction.Hold"/>; now when omitted.</summary>
    public DateTime? HeldAt { get; set; }

    /// <summary>For <see cref="RiskCommitteeMeetingAction.Cancel"/>.</summary>
    public string? CancellationReason { get; set; }

    public ActingCapacity? ActingCapacity { get; set; }
}

public class RiskCommitteeMinutesRequest
{
    public string? Content { get; set; }

    /// <summary>The minutes this registration corrects — the current version of the meeting's minutes.</summary>
    public int? SupersedesId { get; set; }

    public ActingCapacity? ActingCapacity { get; set; }
}

public class RiskCommitteeResolutionRequest
{
    public ResolutionKind? Kind { get; set; }

    public string? Text { get; set; }

    public int? RiskId { get; set; }

    /// <summary>A committee decision it refers to, read-only: a resolution never decides it (D4).</summary>
    public int? DecisionId { get; set; }

    public ActingCapacity? ActingCapacity { get; set; }
}

public class RiskCommitteeSecretaryDto
{
    public int Id { get; set; }

    public int CommitteeId { get; set; }

    /// <summary>Null when the account was deleted: the designation is kept (S65 D2), its holder is not known anymore.</summary>
    public int? UserId { get; set; }

    public string UserName { get; set; } = string.Empty;

    public DateTime AppointedAt { get; set; }

    public int? AppointedById { get; set; }

    public DateTime? EndedAt { get; set; }

    public bool IsServing { get; set; }

    /// <summary>For the serving secretary: the <see cref="CommitteeSecretaryPermissions.SecretaryActs"/> they do not hold yet.</summary>
    public List<string> MissingPermissions { get; set; } = [];
}

public class RiskCommitteeSecretaryStateDto
{
    public int CommitteeId { get; set; }

    /// <summary>The serving secretary, or null.</summary>
    public RiskCommitteeSecretaryDto? Current { get; set; }

    /// <summary>Every designation, newest first — the serving one included.</summary>
    public List<RiskCommitteeSecretaryDto> History { get; set; } = [];
}

public class RiskCommitteeMeetingDto
{
    public int Id { get; set; }

    public int CommitteeId { get; set; }

    public string Title { get; set; } = string.Empty;

    public string? Agenda { get; set; }

    public MeetingStatus Status { get; set; }

    public DateTime ProposedAt { get; set; }

    public DateTime? ScheduledAt { get; set; }

    public DateTime? HeldAt { get; set; }

    public int? RequestedById { get; set; }

    public string? RequestedByName { get; set; }

    public ActingCapacity ActingCapacity { get; set; }

    public string? CancellationReason { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime? UpdatedAt { get; set; }

    public int MinutesCount { get; set; }

    public int ResolutionsCount { get; set; }
}

public class RiskCommitteeMinutesDto
{
    public int Id { get; set; }

    public int MeetingId { get; set; }

    public string Content { get; set; } = string.Empty;

    public int? SupersedesId { get; set; }

    /// <summary>The correction that replaced this version, if any.</summary>
    public int? SupersededById { get; set; }

    /// <summary>Whether this is the version in force (nothing supersedes it).</summary>
    public bool IsCurrent { get; set; }

    public int? RegisteredById { get; set; }

    public string? RegisteredByName { get; set; }

    public ActingCapacity ActingCapacity { get; set; }

    public DateTime RegisteredAt { get; set; }
}

public class RiskCommitteeResolutionDto
{
    public int Id { get; set; }

    public int MeetingId { get; set; }

    public int? RiskId { get; set; }

    public string? RiskSubject { get; set; }

    public int? DecisionId { get; set; }

    public ResolutionKind Kind { get; set; }

    public string Text { get; set; } = string.Empty;

    public int? RegisteredById { get; set; }

    public string? RegisteredByName { get; set; }

    public ActingCapacity ActingCapacity { get; set; }

    public DateTime RegisteredAt { get; set; }
}
