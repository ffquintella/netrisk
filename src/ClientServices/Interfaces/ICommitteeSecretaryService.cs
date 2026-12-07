using System.Collections.Generic;
using System.Threading.Tasks;
using Model.DecisionCycle;

namespace ClientServices.Interfaces;

/// <summary>
/// REST client for the risk committee's secretary (S65, T491): the eleven actions of <c>RiskCommitteeSecretaryController</c>.
/// Minutes and resolutions have no update or delete because the server has none (D7): a correction is a new minutes
/// registration naming the version it supersedes. The acting capacity is sent exactly as the request declares it, so the
/// server's refusal of a capacity reaches the person unchanged.
/// </summary>
public interface ICommitteeSecretaryService
{
    // --- the designation ---------------------------------------------------------------------

    /// <summary>The serving secretary (with the secretary permissions they still lack) and every past designation.</summary>
    Task<RiskCommitteeSecretaryStateDto> GetSecretaryAsync(int committeeId);

    /// <summary>Appoints <paramref name="userId"/>; a serving secretary is ended in the same write.</summary>
    Task<RiskCommitteeSecretaryStateDto> AppointSecretaryAsync(int committeeId, int userId);

    /// <summary>Ends the serving secretary's designation; the row stays as evidence.</summary>
    Task<RiskCommitteeSecretaryStateDto> EndSecretaryAsync(int committeeId);

    // --- meetings ----------------------------------------------------------------------------

    Task<List<RiskCommitteeMeetingDto>> GetMeetingsAsync(int committeeId);

    Task<RiskCommitteeMeetingDto> RequestMeetingAsync(int committeeId, RiskCommitteeMeetingRequest request);

    Task<RiskCommitteeMeetingDto> GetMeetingAsync(int meetingId);

    /// <summary>Schedules, holds or cancels a meeting. A meeting is closed, never deleted.</summary>
    Task<RiskCommitteeMeetingDto> UpdateMeetingAsync(int meetingId, RiskCommitteeMeetingUpdateRequest request);

    // --- minutes and resolutions: read and register only (D7) --------------------------------

    /// <summary>Every version of the meeting's minutes, oldest first, the one in force marked.</summary>
    Task<List<RiskCommitteeMinutesDto>> GetMinutesAsync(int meetingId);

    /// <summary>Registers the minutes of a held meeting, or a correction when the request names what it supersedes.</summary>
    Task<RiskCommitteeMinutesDto> RegisterMinutesAsync(int meetingId, RiskCommitteeMinutesRequest request);

    Task<List<RiskCommitteeResolutionDto>> GetResolutionsAsync(int meetingId);

    /// <summary>Registers a resolution of a held meeting. It records a deliberation and never accepts a risk (D4).</summary>
    Task<RiskCommitteeResolutionDto> RegisterResolutionAsync(int meetingId, RiskCommitteeResolutionRequest request);
}
