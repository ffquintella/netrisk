using Model.DecisionCycle;

namespace ServerServices.Interfaces;

/// <summary>
/// M75 (S65) — the secretary of the existing risk committee (D1): appointed and ended by an administrator (D2); as the
/// serving secretary (D8), acting as the committee (D5), requests and runs meetings and registers their minutes and
/// resolutions alone. Minutes and resolutions have no update or delete here (D7). A resolution never creates an acceptance
/// (D4). Errors: 400, 404 (also out of scope), 403 <c>committee_secretary</c> (D8), 409, 422 (<c>committee_secretary_capacity</c>,
/// <c>committee_secretary_recused</c>, <c>committee_meeting_not_held</c>, <c>committee_retired</c>, ...).
/// </summary>
public interface IRiskCommitteeSecretaryService
{
    Task<RiskCommitteeSecretaryStateDto> GetSecretaryAsync(int committeeId);

    /// <summary>Appoints <c>request.UserId</c>; a serving secretary is ended in the same write.</summary>
    Task<RiskCommitteeSecretaryStateDto> AppointAsync(int committeeId, RiskCommitteeSecretaryAppointRequest request,
        int actingUserId);

    /// <summary>Ends the serving secretary's designation (sets <c>ended_at</c>; nothing is deleted).</summary>
    Task<RiskCommitteeSecretaryStateDto> EndAsync(int committeeId, int actingUserId);

    Task<List<RiskCommitteeMeetingDto>> GetMeetingsAsync(int committeeId);

    Task<RiskCommitteeMeetingDto> GetMeetingAsync(int meetingId);

    Task<RiskCommitteeMeetingDto> RequestMeetingAsync(int committeeId, RiskCommitteeMeetingRequest request,
        int actingUserId);

    /// <summary>Schedules, holds or cancels a meeting; a held or cancelled meeting is final.</summary>
    Task<RiskCommitteeMeetingDto> UpdateMeetingAsync(int meetingId, RiskCommitteeMeetingUpdateRequest request,
        int actingUserId);

    Task<List<RiskCommitteeMinutesDto>> GetMinutesAsync(int meetingId);

    Task<RiskCommitteeMinutesDto> RegisterMinutesAsync(int meetingId, RiskCommitteeMinutesRequest request,
        int actingUserId);

    Task<List<RiskCommitteeResolutionDto>> GetResolutionsAsync(int meetingId);

    Task<RiskCommitteeResolutionDto> RegisterResolutionAsync(int meetingId, RiskCommitteeResolutionRequest request,
        int actingUserId);
}
