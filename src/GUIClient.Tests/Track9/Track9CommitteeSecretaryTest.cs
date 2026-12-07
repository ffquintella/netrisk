using System;
using System.Collections.Generic;
using DAL.Enums;
using GUIClient.Tools.Track9;
using JetBrains.Annotations;
using Model.Authentication;
using Model.DecisionCycle;
using Xunit;

namespace GUIClient.Tests.Track9;

/// <summary>
/// S65 (T491) — the committee secretary area's headless rules: who may press what (a mirror of D8 and the permission
/// keys), which meeting transitions are open, and that minutes are only ever inserted — a correction supersedes the
/// version in force, nothing edits one. The acting capacity is passed through as declared, never corrected.
/// </summary>
[TestSubject(typeof(Track9CommitteeSecretary))]
public class Track9CommitteeSecretaryTest
{
    private const int SecretaryId = 9;

    private static AuthenticatedUserInfo User(int? id, params string[] permissions) => new()
    {
        UserId = id, UserRole = "User", UserPermissions = new List<string>(permissions)
    };

    private static AuthenticatedUserInfo Admin(int? id, params string[] permissions) => new()
    {
        UserId = id, UserRole = "Analyst", IsAdmin = true, UserPermissions = new List<string>(permissions)
    };

    private static RiskCommitteeSecretaryStateDto Serving(int userId = SecretaryId, params string[] missing) => new()
    {
        CommitteeId = 6,
        Current = new RiskCommitteeSecretaryDto
            { Id = 2, CommitteeId = 6, UserId = userId, IsServing = true, MissingPermissions = [.. missing] }
    };

    private static RiskCommitteeSecretaryStateDto Vacant() => new() { CommitteeId = 6 };

    // --- the designation -----------------------------------------------------------------------

    [Fact]
    public void TestAppointingNeedsTheManagePermissionOrTheAdminClaimOnACommitteeInOffice()
    {
        Assert.True(Track9CommitteeSecretary.CanAppoint(User(1, CommitteeSecretaryPermissions.Manage), false));
        Assert.True(Track9CommitteeSecretary.CanAppoint(Admin(1), false));
        Assert.False(Track9CommitteeSecretary.CanAppoint(User(1, CommitteeSecretaryPermissions.MeetingRequest), false));
        Assert.False(Track9CommitteeSecretary.CanAppoint(User(1, CommitteeSecretaryPermissions.Manage), true));
        Assert.False(Track9CommitteeSecretary.CanAppoint(null, false));
    }

    [Fact]
    public void TestEndingNeedsSomeoneServingAndWorksOnARetiredCommittee()
    {
        var manager = User(1, CommitteeSecretaryPermissions.Manage);

        Assert.True(Track9CommitteeSecretary.CanEnd(manager, Serving()));
        Assert.False(Track9CommitteeSecretary.CanEnd(manager, Vacant()));
        Assert.False(Track9CommitteeSecretary.CanEnd(manager, null));
        Assert.False(Track9CommitteeSecretary.CanEnd(User(1), Serving()));
    }

    [Fact]
    public void TestTheThirdLineAppointsAndActsOnNothingEvenAsAnAdministrator()
    {
        var auditor = Admin(SecretaryId, ThirdLineAssurance.PermissionKey, CommitteeSecretaryPermissions.Manage,
            CommitteeSecretaryPermissions.MeetingRequest);

        Assert.False(Track9CommitteeSecretary.CanAppoint(auditor, false));
        Assert.False(Track9CommitteeSecretary.CanEnd(auditor, Serving()));
        Assert.False(Track9CommitteeSecretary.CanAct(auditor, Serving(), false, CommitteeSecretaryPermissions.MeetingRequest));
    }

    /// <summary>D8: the permission without the seat acts on nothing — administrators included.</summary>
    [Fact]
    public void TestAPermissionWithoutTheDesignationDoesNotAct()
    {
        var holder = User(4, CommitteeSecretaryPermissions.MeetingRequest);

        Assert.False(Track9CommitteeSecretary.IsServingSecretary(holder, Serving()));
        Assert.False(Track9CommitteeSecretary.CanAct(holder, Serving(), false, CommitteeSecretaryPermissions.MeetingRequest));
        Assert.False(Track9CommitteeSecretary.CanAct(Admin(4), Serving(), false, CommitteeSecretaryPermissions.MeetingRequest));
        Assert.False(Track9CommitteeSecretary.CanAct(holder, Vacant(), false, CommitteeSecretaryPermissions.MeetingRequest));
    }

    [Fact]
    public void TestTheServingSecretaryActsOnlyWithTheVerbsPermissionAndOnACommitteeInOffice()
    {
        var secretary = User(SecretaryId, CommitteeSecretaryPermissions.MinutesRegister);

        Assert.True(Track9CommitteeSecretary.IsServingSecretary(secretary, Serving()));
        Assert.True(Track9CommitteeSecretary.CanAct(secretary, Serving(), false, CommitteeSecretaryPermissions.MinutesRegister));
        Assert.False(Track9CommitteeSecretary.CanAct(secretary, Serving(), false,
            CommitteeSecretaryPermissions.ResolutionRegister));
        Assert.False(Track9CommitteeSecretary.CanAct(secretary, Serving(), true, CommitteeSecretaryPermissions.MinutesRegister));
        Assert.True(Track9CommitteeSecretary.CanAct(Admin(SecretaryId), Serving(), false,
            CommitteeSecretaryPermissions.ResolutionRegister));
    }

    [Fact]
    public void TestAnEndedDesignationIsNoSeat()
    {
        var ended = new RiskCommitteeSecretaryStateDto
        {
            CommitteeId = 6,
            Current = new RiskCommitteeSecretaryDto { UserId = SecretaryId, IsServing = false, EndedAt = DateTime.UtcNow }
        };

        Assert.False(Track9CommitteeSecretary.IsServingSecretary(User(SecretaryId), ended));
        Assert.Empty(Track9CommitteeSecretary.MissingPermissions(ended));
    }

    [Fact]
    public void TestTheMissingPermissionsAreTheServingSecretarysAsTheServerReportsThem()
    {
        var state = Serving(SecretaryId, CommitteeSecretaryPermissions.MinutesRegister,
            CommitteeSecretaryPermissions.ResolutionRegister);

        Assert.Equal(new[] { CommitteeSecretaryPermissions.MinutesRegister, CommitteeSecretaryPermissions.ResolutionRegister },
            Track9CommitteeSecretary.MissingPermissions(state));
        Assert.Empty(Track9CommitteeSecretary.MissingPermissions(Serving()));
        Assert.Empty(Track9CommitteeSecretary.MissingPermissions(Vacant()));
        Assert.Empty(Track9CommitteeSecretary.MissingPermissions(null));
    }

    // --- capacity (D5) ----------------------------------------------------------------------------

    [Theory]
    [InlineData(ActingCapacity.Committee, true)]
    [InlineData(ActingCapacity.RiskManager, false)]
    [InlineData(ActingCapacity.RiskAnalyst, false)]
    public void TestOnlyActingAsTheCommitteeCarriesSecretaryPowers(ActingCapacity capacity, bool powers)
    {
        Assert.Equal(powers, Track9CommitteeSecretary.GrantsSecretaryPowers(capacity));
    }

    /// <summary>The capacity is the person's declaration: every request carries it unchanged, for the server to judge.</summary>
    [Theory]
    [InlineData(ActingCapacity.Committee)]
    [InlineData(ActingCapacity.RiskManager)]
    [InlineData(ActingCapacity.RiskAnalyst)]
    public void TestEveryRequestCarriesTheDeclaredCapacityUnchanged(ActingCapacity capacity)
    {
        Assert.Equal(capacity, Track9CommitteeSecretary.MeetingRequest("T", null, DateTimeOffset.Now, null, capacity)
            .ActingCapacity);
        Assert.Equal(capacity, Track9CommitteeSecretary.MinutesRequest("x", false, [], capacity).ActingCapacity);
        Assert.Equal(capacity, Track9CommitteeSecretary.ResolutionRequest(ResolutionKind.Directive, "x", null, null,
            capacity).ActingCapacity);
    }

    // --- meetings ----------------------------------------------------------------------------------

    [Theory]
    [InlineData(MeetingStatus.Requested, true, false, true, false)]
    [InlineData(MeetingStatus.Scheduled, true, true, true, false)]
    [InlineData(MeetingStatus.Held, false, false, false, true)]
    [InlineData(MeetingStatus.Cancelled, false, false, false, false)]
    public void TestTheMeetingTransitionsMirrorTheServer(MeetingStatus status, bool schedule, bool hold, bool cancel,
        bool records)
    {
        Assert.Equal(schedule, Track9CommitteeSecretary.CanSchedule(status));
        Assert.Equal(hold, Track9CommitteeSecretary.CanHold(status));
        Assert.Equal(cancel, Track9CommitteeSecretary.CanCancel(status));
        Assert.Equal(records, Track9CommitteeSecretary.TakesRecords(status));
    }

    [Fact]
    public void TestHoldingRecordsThePastScheduledTimeAndLeavesAFutureOneToTheServer()
    {
        var now = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
        // The server answers UTC without an offset: an unspecified kind is UTC, not local time.
        var past = new RiskCommitteeMeetingDto { ScheduledAt = new DateTime(2026, 12, 7, 9, 0, 0, DateTimeKind.Unspecified) };
        var future = new RiskCommitteeMeetingDto { ScheduledAt = now.AddHours(2) };

        var held = Track9CommitteeSecretary.HeldAt(past, now);
        Assert.Equal(new DateTime(2026, 12, 7, 9, 0, 0, DateTimeKind.Utc), held);
        Assert.Equal(DateTimeKind.Utc, held!.Value.Kind);
        Assert.Null(Track9CommitteeSecretary.HeldAt(future, now));
        Assert.Null(Track9CommitteeSecretary.HeldAt(new RiskCommitteeMeetingDto(), now));
    }

    [Fact]
    public void TestAPickedLocalDateAndTimeIsSentAsTheUtcInstant()
    {
        var date = new DateTimeOffset(new DateTime(2026, 12, 20), TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 20)));

        var utc = Track9CommitteeSecretary.ToUtc(date, new TimeSpan(14, 30, 0));

        Assert.Equal(DateTimeKind.Utc, utc!.Value.Kind);
        Assert.Equal(new DateTime(2026, 12, 20, 14, 30, 0), utc.Value.ToLocalTime());
        Assert.Equal(new DateTime(2026, 12, 20, 0, 0, 0), Track9CommitteeSecretary.ToUtc(date, null)!.Value.ToLocalTime());
        Assert.Null(Track9CommitteeSecretary.ToUtc(null, new TimeSpan(9, 0, 0)));
    }

    [Fact]
    public void TestAMeetingRequestNeedsATitleWithinBoundsAndAProposedDate()
    {
        var date = DateTimeOffset.Now;

        Assert.True(Track9CommitteeSecretary.IsMeetingRequestComplete("Quarterly", date));
        Assert.False(Track9CommitteeSecretary.IsMeetingRequestComplete("  ", date));
        Assert.False(Track9CommitteeSecretary.IsMeetingRequestComplete(null, date));
        Assert.False(Track9CommitteeSecretary.IsMeetingRequestComplete("Quarterly", null));
        Assert.False(Track9CommitteeSecretary.IsMeetingRequestComplete(
            new string('x', CommitteeSecretaryLimits.MaxMeetingTitleLength + 1), date));
    }

    [Fact]
    public void TestAMeetingRequestIsTrimmedAndAnEmptyAgendaIsNone()
    {
        var request = Track9CommitteeSecretary.MeetingRequest("  Quarterly ", "   ", DateTimeOffset.Now, null,
            ActingCapacity.Committee);

        Assert.Equal("Quarterly", request.Title);
        Assert.Null(request.Agenda);
        Assert.Equal(DateTimeKind.Utc, request.ProposedAt!.Value.Kind);
        Assert.Equal("Top risks.",
            Track9CommitteeSecretary.MeetingRequest("T", " Top risks. ", DateTimeOffset.Now, null, ActingCapacity.Committee)
                .Agenda);
    }

    // --- minutes: insert-only (D7) ------------------------------------------------------------------

    private static RiskCommitteeMinutesDto Minutes(int id, int? supersedes, int? supersededBy, int minute) => new()
    {
        Id = id, MeetingId = 11, Content = $"v{id}", SupersedesId = supersedes, SupersededById = supersededBy,
        IsCurrent = supersededBy is null, RegisteredAt = new DateTime(2026, 12, 7, 10, minute, 0, DateTimeKind.Utc)
    };

    [Fact]
    public void TestTheFirstMinutesAreAnOriginalThatSupersedesNothing()
    {
        IReadOnlyCollection<RiskCommitteeMinutesDto> none = [];

        Assert.True(Track9CommitteeSecretary.CanRegisterOriginal(none));
        Assert.False(Track9CommitteeSecretary.CanRegisterCorrection(none));
        Assert.Null(Track9CommitteeSecretary.VersionInForce(none));
        Assert.Null(Track9CommitteeSecretary.MinutesRequest("Discussed.", false, none, ActingCapacity.Committee).SupersedesId);
    }

    [Fact]
    public void TestACorrectionSupersedesTheVersionInForceAndAnOriginalIsNoLongerOffered()
    {
        IReadOnlyCollection<RiskCommitteeMinutesDto> history = [Minutes(21, null, 22, 0), Minutes(22, 21, null, 5)];

        Assert.False(Track9CommitteeSecretary.CanRegisterOriginal(history));
        Assert.True(Track9CommitteeSecretary.CanRegisterCorrection(history));
        Assert.Equal(22, Track9CommitteeSecretary.VersionInForce(history)!.Id);

        var correction = Track9CommitteeSecretary.MinutesRequest("Corrected.", true, history, ActingCapacity.Committee);
        Assert.Equal(22, correction.SupersedesId);
        Assert.Equal("Corrected.", correction.Content);

        // Not a correction: it names nothing, and the server answers 409 because the meeting already has minutes.
        Assert.Null(Track9CommitteeSecretary.MinutesRequest("Again.", false, history, ActingCapacity.Committee).SupersedesId);
    }

    [Fact]
    public void TestAResolutionCarriesTheRiskAndTheDecisionAsPicked()
    {
        var request = Track9CommitteeSecretary.ResolutionRequest(ResolutionKind.Recommendation, "Treat it.", 4, 8,
            ActingCapacity.Committee);

        Assert.Equal((ResolutionKind.Recommendation, "Treat it.", 4, 8),
            (request.Kind!.Value, request.Text, request.RiskId!.Value, request.DecisionId!.Value));
        Assert.Null(Track9CommitteeSecretary.ResolutionRequest(ResolutionKind.Deliberation, "x", null, null,
            ActingCapacity.Committee).RiskId);
    }

    // --- presentation -------------------------------------------------------------------------------

    [Fact]
    public void TestAStoredInstantIsShownInLocalTimeAndNothingIsEmpty()
    {
        var stored = new DateTime(2026, 12, 7, 9, 0, 0, DateTimeKind.Unspecified);
        var expected = new DateTime(2026, 12, 7, 9, 0, 0, DateTimeKind.Utc).ToLocalTime()
            .ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(expected, Track9CommitteeSecretary.Display(stored));
        Assert.Equal(string.Empty, Track9CommitteeSecretary.Display(null));
    }
}
