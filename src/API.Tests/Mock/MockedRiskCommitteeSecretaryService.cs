using System.Collections.Generic;
using DAL.Enums;
using Model.DecisionCycle;
using NSubstitute;
using ServerServices.Interfaces;

namespace API.Tests.Mock;

/// <summary>
/// A deterministic <see cref="IRiskCommitteeSecretaryService"/> (M75, S65); the committee or meeting id drives the error
/// branch through <see cref="DecisionCycleIds.Gate"/>, as the Stage 9.9 doubles do.
/// </summary>
public static class MockedRiskCommitteeSecretaryService
{
    public static RiskCommitteeSecretaryStateDto State(int committeeId)
    {
        var current = new RiskCommitteeSecretaryDto
        {
            Id = 1, CommitteeId = committeeId, UserId = 3, UserName = "Secretary", AppointedAt = DecisionCycleIds.When,
            AppointedById = 1, IsServing = true
        };
        return new RiskCommitteeSecretaryStateDto { CommitteeId = committeeId, Current = current, History = [current] };
    }

    public static RiskCommitteeMeetingDto Meeting(int id, int committeeId = DecisionCycleIds.Known) => new()
    {
        Id = id, CommitteeId = committeeId, Title = "Quarterly", Status = MeetingStatus.Requested,
        ProposedAt = DecisionCycleIds.When, RequestedById = 3, ActingCapacity = ActingCapacity.Committee,
        CreatedAt = DecisionCycleIds.When
    };

    public static RiskCommitteeMinutesDto Minutes(int meetingId) => new()
    {
        Id = 20, MeetingId = meetingId, Content = "Present: A, B.", IsCurrent = true, RegisteredById = 3,
        ActingCapacity = ActingCapacity.Committee, RegisteredAt = DecisionCycleIds.When
    };

    public static RiskCommitteeResolutionDto Resolution(int meetingId) => new()
    {
        Id = 30, MeetingId = meetingId, RiskId = 4, Kind = ResolutionKind.Recommendation, Text = "Treat it.",
        RegisteredById = 3, ActingCapacity = ActingCapacity.Committee, RegisteredAt = DecisionCycleIds.When
    };

    public static IRiskCommitteeSecretaryService Create()
    {
        var service = Substitute.For<IRiskCommitteeSecretaryService>();

        service.GetSecretaryAsync(Arg.Any<int>()).Returns(call =>
        {
            DecisionCycleIds.Gate(call.Arg<int>());
            return State(call.Arg<int>());
        });
        service.AppointAsync(Arg.Any<int>(), Arg.Any<RiskCommitteeSecretaryAppointRequest>(), Arg.Any<int>()).Returns(call =>
        {
            DecisionCycleIds.Gate(call.ArgAt<int>(0));
            return State(call.ArgAt<int>(0));
        });
        service.EndAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(call =>
        {
            DecisionCycleIds.Gate(call.ArgAt<int>(0));
            return new RiskCommitteeSecretaryStateDto { CommitteeId = call.ArgAt<int>(0) };
        });

        service.GetMeetingsAsync(Arg.Any<int>()).Returns(call =>
        {
            DecisionCycleIds.Gate(call.Arg<int>());
            return new List<RiskCommitteeMeetingDto> { Meeting(5, call.Arg<int>()) };
        });
        service.GetMeetingAsync(Arg.Any<int>()).Returns(call =>
        {
            DecisionCycleIds.Gate(call.Arg<int>());
            return Meeting(call.Arg<int>());
        });
        service.RequestMeetingAsync(Arg.Any<int>(), Arg.Any<RiskCommitteeMeetingRequest>(), Arg.Any<int>()).Returns(call =>
        {
            DecisionCycleIds.Gate(call.ArgAt<int>(0));
            return Meeting(5, call.ArgAt<int>(0));
        });
        service.UpdateMeetingAsync(Arg.Any<int>(), Arg.Any<RiskCommitteeMeetingUpdateRequest>(), Arg.Any<int>()).Returns(call =>
        {
            DecisionCycleIds.Gate(call.ArgAt<int>(0));
            var meeting = Meeting(call.ArgAt<int>(0));
            meeting.Status = MeetingStatus.Scheduled;
            return meeting;
        });

        service.GetMinutesAsync(Arg.Any<int>()).Returns(call =>
        {
            DecisionCycleIds.Gate(call.Arg<int>());
            return new List<RiskCommitteeMinutesDto> { Minutes(call.Arg<int>()) };
        });
        service.RegisterMinutesAsync(Arg.Any<int>(), Arg.Any<RiskCommitteeMinutesRequest>(), Arg.Any<int>()).Returns(call =>
        {
            DecisionCycleIds.Gate(call.ArgAt<int>(0));
            return Minutes(call.ArgAt<int>(0));
        });

        service.GetResolutionsAsync(Arg.Any<int>()).Returns(call =>
        {
            DecisionCycleIds.Gate(call.Arg<int>());
            return new List<RiskCommitteeResolutionDto> { Resolution(call.Arg<int>()) };
        });
        service.RegisterResolutionAsync(Arg.Any<int>(), Arg.Any<RiskCommitteeResolutionRequest>(), Arg.Any<int>())
            .Returns(call =>
            {
                DecisionCycleIds.Gate(call.ArgAt<int>(0));
                return Resolution(call.ArgAt<int>(0));
            });

        return service;
    }
}
