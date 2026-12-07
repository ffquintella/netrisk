using System;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using ClientServices.Services;
using ClientServices.Tests.Mock;
using DAL.Enums;
using JetBrains.Annotations;
using Model.DecisionCycle;
using Model.Exceptions;
using RestSharp;
using Xunit;

namespace ClientServices.Tests.Services;

/// <summary>
/// S65 (T491) — <see cref="CommitteeSecretaryRestService"/> over <see cref="StubRestBackend"/>, so every URL, body and
/// status branch of the eleven secretary calls runs for real. The capacity is sent as declared, and a refusal keeps the
/// server's sentence.
/// </summary>
[TestSubject(typeof(CommitteeSecretaryRestService))]
public class CommitteeSecretaryRestServiceTest : BaseServiceTest
{
    private readonly StubRestBackend _backend = new();
    private readonly ICommitteeSecretaryService _service;

    public CommitteeSecretaryRestServiceTest()
    {
        _service = ResolveWith<ICommitteeSecretaryService>(_backend);
    }

    private static RiskCommitteeSecretaryStateDto State() => new()
    {
        CommitteeId = 6,
        Current = new RiskCommitteeSecretaryDto
        {
            Id = 2, CommitteeId = 6, UserId = 9, UserName = "Secretary", IsServing = true,
            MissingPermissions = [CommitteeSecretaryPermissions.MinutesRegister]
        },
        History =
        [
            new RiskCommitteeSecretaryDto { Id = 2, CommitteeId = 6, UserId = 9, UserName = "Secretary", IsServing = true },
            new RiskCommitteeSecretaryDto
            {
                Id = 1, CommitteeId = 6, UserId = 4, UserName = "Former", EndedAt = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc)
            }
        ]
    };

    private static RiskCommitteeMeetingDto Meeting(int id = 11) => new()
    {
        Id = id, CommitteeId = 6, Title = "Quarterly", Status = MeetingStatus.Held,
        ActingCapacity = ActingCapacity.Committee, MinutesCount = 2, ResolutionsCount = 1
    };

    private static RiskCommitteeMinutesDto Minutes(int id = 21, int? supersedes = null) => new()
    {
        Id = id, MeetingId = 11, Content = "Discussed.", SupersedesId = supersedes, IsCurrent = true,
        ActingCapacity = ActingCapacity.Committee
    };

    private static RiskCommitteeResolutionDto Resolution(int id = 31) => new()
    {
        Id = id, MeetingId = 11, RiskId = 4, DecisionId = 8, Kind = ResolutionKind.Recommendation, Text = "Treat it.",
        ActingCapacity = ActingCapacity.Committee
    };

    private bool BodyHas(string fragment) =>
        _backend.LastRequest.Body.Contains(fragment, StringComparison.OrdinalIgnoreCase);

    // --- the designation ----------------------------------------------------------------------

    [Fact]
    public async Task TestTheSecretaryIsReadWithTheMissingPermissionsAndTheHistory()
    {
        _backend.OnGet("/RiskCommittees/6/Secretary", State());

        var state = await _service.GetSecretaryAsync(6);

        Assert.Equal((9, true), (state.Current!.UserId, state.Current.IsServing));
        Assert.Equal(CommitteeSecretaryPermissions.MinutesRegister, Assert.Single(state.Current.MissingPermissions));
        Assert.Equal(2, state.History.Count);
        Assert.NotNull(state.History[1].EndedAt);
        Assert.True(_backend.Sent(Method.Get, "/RiskCommittees/6/Secretary"));
    }

    [Fact]
    public async Task TestASecretaryIsAppointedWithTheUserAndEndedWithoutABody()
    {
        _backend.OnPut("/RiskCommittees/6/Secretary", State());
        _backend.OnDelete("/RiskCommittees/6/Secretary", new RiskCommitteeSecretaryStateDto { CommitteeId = 6 });

        var appointed = await _service.AppointSecretaryAsync(6, 9);
        Assert.Equal(9, appointed.Current!.UserId);
        Assert.True(_backend.Sent(Method.Put, "/RiskCommittees/6/Secretary"));
        Assert.True(BodyHas("\"userId\":9"));
        // Appointing is an administrative act: no acting capacity travels with it.
        Assert.False(BodyHas("actingCapacity"));

        var ended = await _service.EndSecretaryAsync(6);
        Assert.Null(ended.Current);
        Assert.True(_backend.Sent(Method.Delete, "/RiskCommittees/6/Secretary"));
        Assert.True(string.IsNullOrEmpty(_backend.LastRequest.Body));
    }

    // --- meetings -----------------------------------------------------------------------------

    [Fact]
    public async Task TestTheMeetingsAreListedAndOneIsRead()
    {
        _backend.OnGet("/RiskCommittees/6/Meetings", new[] { Meeting() });
        _backend.OnGet("/RiskCommittees/Meetings/11", Meeting());

        var meeting = Assert.Single(await _service.GetMeetingsAsync(6));
        Assert.Equal((11, MeetingStatus.Held, 2, 1),
            (meeting.Id, meeting.Status, meeting.MinutesCount, meeting.ResolutionsCount));
        Assert.True(_backend.Sent(Method.Get, "/RiskCommittees/6/Meetings"));

        var read = await _service.GetMeetingAsync(11);
        Assert.Equal("Quarterly", read.Title);
        Assert.True(_backend.Sent(Method.Get, "/RiskCommittees/Meetings/11"));
    }

    [Fact]
    public async Task TestAMeetingIsRequestedWithItsBodyAndDeclaredCapacity()
    {
        _backend.OnPost("/RiskCommittees/6/Meetings", Meeting());

        var requested = await _service.RequestMeetingAsync(6, new RiskCommitteeMeetingRequest
        {
            Title = "Quarterly", Agenda = "Top risks.", ProposedAt = new DateTime(2026, 12, 20, 14, 0, 0, DateTimeKind.Utc),
            ActingCapacity = ActingCapacity.Committee
        });

        Assert.Equal(11, requested.Id);
        Assert.True(_backend.Sent(Method.Post, "/RiskCommittees/6/Meetings"));
        Assert.True(BodyHas("\"title\":\"Quarterly\""));
        Assert.True(BodyHas("\"agenda\":\"Top risks.\""));
        Assert.True(BodyHas("\"proposedAt\":\"2026-12-20T14:00:00Z\""));
        Assert.True(BodyHas("\"actingCapacity\":1"));
    }

    [Fact]
    public async Task TestAMeetingIsScheduledHeldOrCancelledWithTheCapacityAsDeclared()
    {
        _backend.OnPut("/RiskCommittees/Meetings/11", Meeting());

        await _service.UpdateMeetingAsync(11, new RiskCommitteeMeetingUpdateRequest
        {
            Action = RiskCommitteeMeetingAction.Cancel, CancellationReason = "No quorum.",
            ActingCapacity = ActingCapacity.RiskManager
        });

        Assert.True(_backend.Sent(Method.Put, "/RiskCommittees/Meetings/11"));
        Assert.True(BodyHas("\"action\":3"));
        Assert.True(BodyHas("\"cancellationReason\":\"No quorum.\""));
        // The client does not correct a capacity the server will refuse: the refusal is the server's to give.
        Assert.True(BodyHas("\"actingCapacity\":2"));

        await _service.UpdateMeetingAsync(11, new RiskCommitteeMeetingUpdateRequest
        {
            Action = RiskCommitteeMeetingAction.Schedule, ScheduledAt = new DateTime(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc),
            ActingCapacity = ActingCapacity.Committee
        });
        Assert.True(BodyHas("\"action\":1"));
        Assert.True(BodyHas("\"scheduledAt\":\"2026-12-21T09:00:00Z\""));
    }

    // --- minutes and resolutions --------------------------------------------------------------

    [Fact]
    public async Task TestTheMinutesAreReadAndACorrectionNamesWhatItSupersedes()
    {
        _backend.OnGet("/RiskCommittees/Meetings/11/Minutes", new[] { Minutes(21), Minutes(22, 21) });
        _backend.OnPost("/RiskCommittees/Meetings/11/Minutes", Minutes(23, 22));

        var history = await _service.GetMinutesAsync(11);
        Assert.Equal(2, history.Count);
        Assert.Equal(21, history[1].SupersedesId);
        Assert.True(_backend.Sent(Method.Get, "/RiskCommittees/Meetings/11/Minutes"));

        var corrected = await _service.RegisterMinutesAsync(11, new RiskCommitteeMinutesRequest
        {
            Content = "Corrected.", SupersedesId = 22, ActingCapacity = ActingCapacity.Committee
        });
        Assert.Equal((23, 22), (corrected.Id, corrected.SupersedesId));
        Assert.True(_backend.Sent(Method.Post, "/RiskCommittees/Meetings/11/Minutes"));
        Assert.True(BodyHas("\"content\":\"Corrected.\""));
        Assert.True(BodyHas("\"supersedesId\":22"));
        Assert.True(BodyHas("\"actingCapacity\":1"));
    }

    [Fact]
    public async Task TestTheResolutionsAreReadAndOneIsRegisteredWithItsBody()
    {
        _backend.OnGet("/RiskCommittees/Meetings/11/Resolutions", new[] { Resolution() });
        _backend.OnPost("/RiskCommittees/Meetings/11/Resolutions", Resolution());

        var read = Assert.Single(await _service.GetResolutionsAsync(11));
        Assert.Equal((ResolutionKind.Recommendation, 4, 8), (read.Kind, read.RiskId, read.DecisionId));
        Assert.True(_backend.Sent(Method.Get, "/RiskCommittees/Meetings/11/Resolutions"));

        await _service.RegisterResolutionAsync(11, new RiskCommitteeResolutionRequest
        {
            Kind = ResolutionKind.Directive, Text = "Report monthly.", RiskId = 4, DecisionId = 8,
            ActingCapacity = ActingCapacity.RiskAnalyst
        });
        Assert.True(_backend.Sent(Method.Post, "/RiskCommittees/Meetings/11/Resolutions"));
        Assert.True(BodyHas("\"kind\":3"));
        Assert.True(BodyHas("\"text\":\"Report monthly.\""));
        Assert.True(BodyHas("\"riskId\":4"));
        Assert.True(BodyHas("\"decisionId\":8"));
        Assert.True(BodyHas("\"actingCapacity\":3"));
    }

    // --- refusals -----------------------------------------------------------------------------

    [Fact]
    public async Task TestANullRequestIsRefusedBeforeAnyCall()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => _service.RequestMeetingAsync(6, null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => _service.UpdateMeetingAsync(11, null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => _service.RegisterMinutesAsync(11, null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => _service.RegisterResolutionAsync(11, null!));
        Assert.Empty(_backend.Requests);
    }

    /// <summary>One call per client method, each against its own route, so every refusal branch is checked on all.</summary>
    private static (string Name, Method Method, string Path, Func<ICommitteeSecretaryService, Task> Call)[] Calls() =>
    [
        ("GetSecretary", Method.Get, "/RiskCommittees/6/Secretary", s => s.GetSecretaryAsync(6)),
        ("AppointSecretary", Method.Put, "/RiskCommittees/6/Secretary", s => s.AppointSecretaryAsync(6, 9)),
        ("EndSecretary", Method.Delete, "/RiskCommittees/6/Secretary", s => s.EndSecretaryAsync(6)),
        ("GetMeetings", Method.Get, "/RiskCommittees/6/Meetings", s => s.GetMeetingsAsync(6)),
        ("RequestMeeting", Method.Post, "/RiskCommittees/6/Meetings",
            s => s.RequestMeetingAsync(6, new RiskCommitteeMeetingRequest())),
        ("GetMeeting", Method.Get, "/RiskCommittees/Meetings/11", s => s.GetMeetingAsync(11)),
        ("UpdateMeeting", Method.Put, "/RiskCommittees/Meetings/11",
            s => s.UpdateMeetingAsync(11, new RiskCommitteeMeetingUpdateRequest())),
        ("GetMinutes", Method.Get, "/RiskCommittees/Meetings/11/Minutes", s => s.GetMinutesAsync(11)),
        ("RegisterMinutes", Method.Post, "/RiskCommittees/Meetings/11/Minutes",
            s => s.RegisterMinutesAsync(11, new RiskCommitteeMinutesRequest())),
        ("GetResolutions", Method.Get, "/RiskCommittees/Meetings/11/Resolutions", s => s.GetResolutionsAsync(11)),
        ("RegisterResolution", Method.Post, "/RiskCommittees/Meetings/11/Resolutions",
            s => s.RegisterResolutionAsync(11, new RiskCommitteeResolutionRequest()))
    ];

    [Fact]
    public void TestEveryClientMethodIsCoveredByTheRefusalChecks()
    {
        // Eleven controller actions, eleven client methods, one Calls() entry each.
        var methods = typeof(ICommitteeSecretaryService).GetMethods().Select(m => m.Name).Distinct().Count();
        Assert.Equal(11, methods);
        Assert.Equal(methods, Calls().Length);
    }

    [Fact]
    public async Task TestA404IsNotFoundOnEveryMethod()
    {
        foreach (var (_, method, path, _) in Calls()) _backend.OnStatus(method, path, HttpStatusCode.NotFound);

        foreach (var (_, _, _, call) in Calls())
            await Assert.ThrowsAsync<DataNotFoundException>(() => call(_service));
    }

    /// <summary>The three S65 refusals and a validation error reach the person with the server's sentence.</summary>
    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "not_permitted", "You are not the serving secretary of this committee.")]
    [InlineData(HttpStatusCode.UnprocessableEntity, "committee_secretary_capacity",
        "Acting as RiskManager you hold no secretary power.")]
    [InlineData(HttpStatusCode.UnprocessableEntity, "committee_secretary_recused",
        "You cannot record the verdict on risk 4 because you own it.")]
    [InlineData(HttpStatusCode.Conflict, "already_exists", "This meeting already has minutes.")]
    [InlineData(HttpStatusCode.BadRequest, "invalid_parameter", "A meeting needs a title.")]
    public async Task TestARefusalKeepsTheServersSentenceOnEveryMethod(HttpStatusCode status, string error, string sentence)
    {
        foreach (var (_, method, path, _) in Calls())
            _backend.On(method, path, new { error, message = sentence }, status);

        foreach (var (name, _, _, call) in Calls())
        {
            var thrown = await Assert.ThrowsAsync<InvalidHttpRequestException>(() => call(_service));
            Assert.True(thrown.Message.Contains(sentence), name);
            Assert.True(thrown.Message.Contains(error), name);
        }
    }

    [Fact]
    public async Task TestAServerErrorIsAGenericFailureOnEveryMethod()
    {
        foreach (var (_, method, path, _) in Calls()) _backend.OnStatus(method, path, HttpStatusCode.InternalServerError);

        foreach (var (name, _, path, call) in Calls())
        {
            var thrown = await Assert.ThrowsAsync<InvalidHttpRequestException>(() => call(_service));
            Assert.True(thrown.Message.Contains($"Error calling {path}"), name);
        }
    }

    [Fact]
    public async Task TestAnEmptySuccessBodyIsAFailureNotANull()
    {
        _backend.OnStatus(Method.Get, "/RiskCommittees/6/Secretary", HttpStatusCode.OK);

        var thrown = await Assert.ThrowsAsync<InvalidHttpRequestException>(() => _service.GetSecretaryAsync(6));
        Assert.Contains("empty body", thrown.Message);
    }

    [Fact]
    public async Task TestATransportFailureIsACommunicationErrorNotARefusal()
    {
        _backend.OnTransportFailure(Method.Post, "/RiskCommittees/Meetings/11/Minutes");

        await Assert.ThrowsAsync<RestComunicationException>(() =>
            _service.RegisterMinutesAsync(11, new RiskCommitteeMinutesRequest { Content = "x" }));
    }
}
