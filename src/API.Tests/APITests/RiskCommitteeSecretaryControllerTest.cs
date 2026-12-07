using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using API.Controllers;
using API.Tests.Mock;
using DAL.Enums;
using DAL.Exceptions;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Model.DecisionCycle;
using NSubstitute;
using ServerServices.Interfaces;
using Xunit;

namespace API.Tests.APITests;

/// <summary>
/// M75 (S65 §API) — <see cref="RiskCommitteeSecretaryController"/>: each action's success shape, that the acting user and
/// every argument (the declared capacity included) reach the service, and the mapping of every domain exception through
/// <c>DecisionCycleErrors</c>. A scope violation is re-thrown for the middleware's 403.
/// </summary>
[TestSubject(typeof(RiskCommitteeSecretaryController))]
public class RiskCommitteeSecretaryControllerTest : BaseControllerTest
{
    private const int Known = DecisionCycleIds.Known;

    private readonly RiskCommitteeSecretaryController _controller;

    public RiskCommitteeSecretaryControllerTest()
    {
        _controller = _serviceProvider.GetRequiredService<RiskCommitteeSecretaryController>();
    }

    private static string? Property(object? body, string name) =>
        JsonDocument.Parse(JsonSerializer.Serialize(body)).RootElement.GetProperty(name).GetString();

    private static readonly RiskCommitteeSecretaryAppointRequest AppointBody = new() { UserId = 3 };

    private static readonly RiskCommitteeMeetingRequest MeetingBody = new()
    {
        Title = "Quarterly", Agenda = "Ransomware posture.", ProposedAt = DecisionCycleIds.When,
        ActingCapacity = ActingCapacity.Committee
    };

    private static readonly RiskCommitteeMeetingUpdateRequest ScheduleBody = new()
        { Action = RiskCommitteeMeetingAction.Schedule, ScheduledAt = DecisionCycleIds.When, ActingCapacity = ActingCapacity.Committee };

    private static readonly RiskCommitteeMinutesRequest MinutesBody = new()
        { Content = "Present: A, B.", SupersedesId = 19, ActingCapacity = ActingCapacity.Committee };

    private static readonly RiskCommitteeResolutionRequest ResolutionBody = new()
    {
        Kind = ResolutionKind.Recommendation, Text = "Treat it.", RiskId = 4, DecisionId = 8,
        ActingCapacity = ActingCapacity.RiskManager
    };

    /// <summary>Every action, called with an id that drives the double to an error.</summary>
    private IEnumerable<(string Name, Func<int, Task<ActionResult?>> Call)> IdDrivenActions()
    {
        yield return ("GetSecretary", async id => (await _controller.GetSecretary(id)).Result);
        yield return ("AppointSecretary", async id => (await _controller.AppointSecretary(id, AppointBody)).Result);
        yield return ("EndSecretary", async id => (await _controller.EndSecretary(id)).Result);
        yield return ("GetMeetings", async id => (await _controller.GetMeetings(id)).Result);
        yield return ("RequestMeeting", async id => (await _controller.RequestMeeting(id, MeetingBody)).Result);
        yield return ("GetMeeting", async id => (await _controller.GetMeeting(id)).Result);
        yield return ("UpdateMeeting", async id => (await _controller.UpdateMeeting(id, ScheduleBody)).Result);
        yield return ("GetMinutes", async id => (await _controller.GetMinutes(id)).Result);
        yield return ("RegisterMinutes", async id => (await _controller.RegisterMinutes(id, MinutesBody)).Result);
        yield return ("GetResolutions", async id => (await _controller.GetResolutions(id)).Result);
        yield return ("RegisterResolution", async id => (await _controller.RegisterResolution(id, ResolutionBody)).Result);
    }

    // --- success ------------------------------------------------------------------------------

    [Fact]
    public async Task TestTheDesignationActionsAnswer200WithTheState()
    {
        var read = Assert.IsType<OkObjectResult>((await _controller.GetSecretary(7)).Result);
        var state = Assert.IsType<RiskCommitteeSecretaryStateDto>(read.Value);
        Assert.Equal((7, 3), (state.CommitteeId, state.Current!.UserId));

        var appointed = Assert.IsType<OkObjectResult>((await _controller.AppointSecretary(7, AppointBody)).Result);
        Assert.True(Assert.IsType<RiskCommitteeSecretaryStateDto>(appointed.Value).Current!.IsServing);

        var ended = Assert.IsType<OkObjectResult>((await _controller.EndSecretary(7)).Result);
        Assert.Null(Assert.IsType<RiskCommitteeSecretaryStateDto>(ended.Value).Current);
    }

    [Fact]
    public async Task TestTheMeetingActionsAnswer200WithTheirDtos()
    {
        var list = Assert.IsType<OkObjectResult>((await _controller.GetMeetings(7)).Result);
        Assert.Equal(7, Assert.Single(Assert.IsType<List<RiskCommitteeMeetingDto>>(list.Value)).CommitteeId);

        var requested = Assert.IsType<OkObjectResult>((await _controller.RequestMeeting(7, MeetingBody)).Result);
        Assert.Equal(MeetingStatus.Requested, Assert.IsType<RiskCommitteeMeetingDto>(requested.Value).Status);

        var one = Assert.IsType<OkObjectResult>((await _controller.GetMeeting(5)).Result);
        Assert.Equal(5, Assert.IsType<RiskCommitteeMeetingDto>(one.Value).Id);

        var scheduled = Assert.IsType<OkObjectResult>((await _controller.UpdateMeeting(5, ScheduleBody)).Result);
        Assert.Equal(MeetingStatus.Scheduled, Assert.IsType<RiskCommitteeMeetingDto>(scheduled.Value).Status);
    }

    [Fact]
    public async Task TestTheRecordActionsAnswer200WithTheirDtos()
    {
        var minutes = Assert.IsType<OkObjectResult>((await _controller.GetMinutes(5)).Result);
        Assert.True(Assert.Single(Assert.IsType<List<RiskCommitteeMinutesDto>>(minutes.Value)).IsCurrent);

        var registered = Assert.IsType<OkObjectResult>((await _controller.RegisterMinutes(5, MinutesBody)).Result);
        Assert.Equal(5, Assert.IsType<RiskCommitteeMinutesDto>(registered.Value).MeetingId);

        var resolutions = Assert.IsType<OkObjectResult>((await _controller.GetResolutions(5)).Result);
        Assert.Equal(ResolutionKind.Recommendation,
            Assert.Single(Assert.IsType<List<RiskCommitteeResolutionDto>>(resolutions.Value)).Kind);

        var resolved = Assert.IsType<OkObjectResult>((await _controller.RegisterResolution(5, ResolutionBody)).Result);
        Assert.Equal(4, Assert.IsType<RiskCommitteeResolutionDto>(resolved.Value).RiskId);
    }

    // --- arguments ----------------------------------------------------------------------------

    /// <summary>The acting user's id, every argument and the declared capacity reach the service; nothing is fixed by the controller.</summary>
    [Fact]
    public async Task TestTheUserIdArgumentsAndCapacityReachTheService()
    {
        var recording = MockedRiskCommitteeSecretaryService.Create();
        var controller = ResolveController<RiskCommitteeSecretaryController>(s => s.AddSingleton(recording));

        await controller.GetSecretary(7);
        await controller.AppointSecretary(7, AppointBody);
        await controller.EndSecretary(7);
        await controller.GetMeetings(7);
        await controller.RequestMeeting(7, MeetingBody);
        await controller.GetMeeting(5);
        await controller.UpdateMeeting(5, ScheduleBody);
        await controller.GetMinutes(5);
        await controller.RegisterMinutes(5, MinutesBody);
        await controller.GetResolutions(5);
        await controller.RegisterResolution(5, ResolutionBody);

        await recording.Received(1).GetSecretaryAsync(7);
        await recording.Received(1).AppointAsync(7, Arg.Is<RiskCommitteeSecretaryAppointRequest>(r => r.UserId == 3), 1);
        await recording.Received(1).EndAsync(7, 1);
        await recording.Received(1).GetMeetingsAsync(7);
        await recording.Received(1).RequestMeetingAsync(7, Arg.Is<RiskCommitteeMeetingRequest>(r =>
            r.Title == "Quarterly" && r.Agenda == "Ransomware posture." && r.ProposedAt == DecisionCycleIds.When &&
            r.ActingCapacity == ActingCapacity.Committee), 1);
        await recording.Received(1).GetMeetingAsync(5);
        await recording.Received(1).UpdateMeetingAsync(5, Arg.Is<RiskCommitteeMeetingUpdateRequest>(r =>
            r.Action == RiskCommitteeMeetingAction.Schedule && r.ScheduledAt == DecisionCycleIds.When), 1);
        await recording.Received(1).GetMinutesAsync(5);
        await recording.Received(1).RegisterMinutesAsync(5, Arg.Is<RiskCommitteeMinutesRequest>(r =>
            r.Content == "Present: A, B." && r.SupersedesId == 19 && r.ActingCapacity == ActingCapacity.Committee), 1);
        await recording.Received(1).GetResolutionsAsync(5);
        await recording.Received(1).RegisterResolutionAsync(5, Arg.Is<RiskCommitteeResolutionRequest>(r =>
            r.Kind == ResolutionKind.Recommendation && r.RiskId == 4 && r.DecisionId == 8 &&
            r.ActingCapacity == ActingCapacity.RiskManager), 1);
    }

    /// <summary>A missing body reaches the service as an empty request, so the service names the missing field.</summary>
    [Fact]
    public async Task TestAMissingBodyReachesTheServiceAsAnEmptyRequest()
    {
        var recording = MockedRiskCommitteeSecretaryService.Create();
        var controller = ResolveController<RiskCommitteeSecretaryController>(s => s.AddSingleton(recording));

        await controller.AppointSecretary(7, null);
        await controller.RequestMeeting(7, null);
        await controller.UpdateMeeting(5, null);
        await controller.RegisterMinutes(5, null);
        await controller.RegisterResolution(5, null);

        await recording.Received(1).AppointAsync(7, Arg.Is<RiskCommitteeSecretaryAppointRequest>(r => r.UserId == null), 1);
        await recording.Received(1).RequestMeetingAsync(7, Arg.Is<RiskCommitteeMeetingRequest>(r =>
            r.Title == null && r.ActingCapacity == null), 1);
        await recording.Received(1).UpdateMeetingAsync(5, Arg.Is<RiskCommitteeMeetingUpdateRequest>(r => r.Action == null), 1);
        await recording.Received(1).RegisterMinutesAsync(5, Arg.Is<RiskCommitteeMinutesRequest>(r => r.Content == null), 1);
        await recording.Received(1).RegisterResolutionAsync(5, Arg.Is<RiskCommitteeResolutionRequest>(r => r.Kind == null), 1);
    }

    // --- error mapping ------------------------------------------------------------------------

    [Fact]
    public async Task TestAnInvalidParameterIsA400NamingIt()
    {
        foreach (var (name, call) in IdDrivenActions())
        {
            var result = Assert.IsType<BadRequestObjectResult>(await call(DecisionCycleIds.Invalid));
            Assert.True(("invalid_parameter", "Reason") ==
                        (Property(result.Value, "error"), Property(result.Value, "ParameterName")), name);
        }
    }

    [Fact]
    public async Task TestNotFoundIsA404OnEveryAction()
    {
        foreach (var (name, call) in IdDrivenActions())
            Assert.True(await call(DecisionCycleIds.Missing) is NotFoundResult, name);
    }

    [Fact]
    public async Task TestAnExistingRecordIsA409()
    {
        foreach (var (name, call) in IdDrivenActions())
        {
            var result = Assert.IsType<ConflictObjectResult>(await call(DecisionCycleIds.Conflict));
            Assert.True("already_exists" == Property(result.Value, "error"), name);
        }
    }

    /// <summary>D8 surfaces as a 403 naming the refused authority, not as a 500 or a 422.</summary>
    [Fact]
    public async Task TestAPermissionRefusalIsA403NamingIt()
    {
        foreach (var (name, call) in IdDrivenActions())
        {
            var result = Assert.IsType<ObjectResult>(await call(DecisionCycleIds.Forbidden));
            Assert.Equal(StatusCodes.Status403Forbidden, result.StatusCode);
            Assert.True(("not_permitted", "committee_member") ==
                        (Property(result.Value, "error"), Property(result.Value, "Permission")), name);
        }
    }

    [Fact]
    public async Task TestABrokenRuleIsA422NamingTheRule()
    {
        foreach (var (name, call) in IdDrivenActions())
        {
            var result = Assert.IsType<UnprocessableEntityObjectResult>(await call(DecisionCycleIds.Rule));
            Assert.True("risk_archive_not_live" == Property(result.Value, "error"), name);
        }
    }

    [Fact]
    public async Task TestAnInvalidStateTransitionIsA422NamingBothStates()
    {
        foreach (var (name, call) in IdDrivenActions())
        {
            var result = Assert.IsType<UnprocessableEntityObjectResult>(await call(DecisionCycleIds.Transition));
            Assert.True(("invalid_transition", "Closed", "Open") == (Property(result.Value, "error"),
                Property(result.Value, "FromState"), Property(result.Value, "ToState")), name);
        }
    }

    [Fact]
    public async Task TestAScopeViolationPropagatesToTheMiddleware()
    {
        foreach (var (_, call) in IdDrivenActions())
            await Assert.ThrowsAsync<EntityScopeViolationException>(() => call(DecisionCycleIds.Scope));
    }

    [Fact]
    public async Task TestAnUnexpectedFailureIsA500WithoutDetail()
    {
        foreach (var (name, call) in IdDrivenActions())
        {
            var result = Assert.IsType<StatusCodeResult>(await call(DecisionCycleIds.Broken));
            Assert.True(StatusCodes.Status500InternalServerError == result.StatusCode, name);
        }
    }

    /// <summary>The known id is a success for every action, so the error tests above are not passing on a broken double.</summary>
    [Fact]
    public async Task TestTheKnownIdSucceedsOnEveryAction()
    {
        foreach (var (name, call) in IdDrivenActions())
            Assert.True(await call(Known) is OkObjectResult, name);
    }
}
