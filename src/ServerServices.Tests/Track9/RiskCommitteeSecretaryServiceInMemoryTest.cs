using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using DAL.Auditing;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Model.DecisionCycle;
using Model.Exceptions;
using ServerServices.Governance;
using ServerServices.Interfaces;
using ServerServices.Services;
using ServerServices.Tests.Mock;
using Xunit;

namespace ServerServices.Tests.Track9;

/// <summary>
/// M75 (S65) — the committee secretary against the real model, scope filters, insert-only guard and audit interceptor on
/// the EF in-memory provider. One test per spec claim in "Evidence required": D4, D5, D6, D7, D8; plus the designation
/// (D2), the meeting lifecycle, every guard branch, scope and the audit trail.
/// </summary>
[TestSubject(typeof(RiskCommitteeSecretaryService))]
public class RiskCommitteeSecretaryServiceInMemoryTest : DecisionCycleTestBase
{
    private const int Secretary = 20;
    private const int Holder = 21;
    private const int Former = 22;
    private const int RoleWithMinutes = 60;

    private IRiskCommitteeSecretaryService Secretariat => GetService<IRiskCommitteeSecretaryService>();
    private IRiskCommitteesService Committees => GetService<IRiskCommitteesService>();

    public RiskCommitteeSecretaryServiceInMemoryTest()
    {
        SeedUnscoped(ctx =>
        {
            var keys = new[]
            {
                CommitteeSecretaryPermissions.Manage, CommitteeSecretaryPermissions.MeetingRequest,
                CommitteeSecretaryPermissions.MinutesRegister, CommitteeSecretaryPermissions.ResolutionRegister,
                CommitteeSecretaryPermissions.RecordsView
            };
            var permissions = keys.Select((k, i) => new Permission { Id = 901 + i, Key = k, Name = k, Description = k, Order = 1 })
                .ToList();
            ctx.Permissions.AddRange(permissions);
            ctx.Roles.Add(new Role
            {
                Value = RoleWithMinutes, Name = "Minutes clerk",
                Permissions = { permissions.Single(p => p.Key == CommitteeSecretaryPermissions.MinutesRegister) }
            });

            ctx.Users.Add(NewUser(Secretary, "secretary"));
            var holder = NewUser(Holder, "holder");
            foreach (var p in permissions) holder.Permissions.Add(p);
            ctx.Users.Add(holder);
            ctx.Users.Add(NewUser(Former, "former").WithEnabled(false));
        });
    }

    // --- helpers -------------------------------------------------------------------------------------------------

    private async Task<int> Committee(int? entityId = null)
    {
        var id = (await Committees.CreateCommitteeAsync(new RiskCommitteeRequest
        {
            Name = "Information security committee", Mandate = "Board resolution 2026/03.", RequiredApprovals = 2,
            EntityId = entityId
        }, Cro)).Id;
        foreach (var member in new[] { MemberA, MemberB, MemberC }) await Committees.AddMemberAsync(id, member, Cro);
        return id;
    }

    private async Task<int> CommitteeWithSecretary(int? entityId = null, int secretary = Secretary)
    {
        var id = await Committee(entityId);
        await Secretariat.AppointAsync(id, new RiskCommitteeSecretaryAppointRequest { UserId = secretary }, Cro);
        return id;
    }

    private static RiskCommitteeMeetingRequest MeetingRequest(ActingCapacity? capacity = ActingCapacity.Committee) => new()
    {
        Title = "Q4 ordinary meeting", Agenda = "1. Ransomware posture. 2. Kiosk exception.",
        ProposedAt = DateTime.UtcNow.AddDays(7), ActingCapacity = capacity
    };

    // The meeting is held now, not "an hour ago": the service compares the meeting's UTC day with the day a decision was
    // opened (D6), so an hour ago fell on yesterday's day for the first hour after midnight UTC and the decisions this
    // suite opens just before it were then "opened after the meeting". Now is never in the future for the service.
    private static RiskCommitteeMeetingUpdateRequest Act(RiskCommitteeMeetingAction action,
        ActingCapacity? capacity = ActingCapacity.Committee) => new()
    {
        Action = action, ScheduledAt = DateTime.UtcNow.AddDays(-2), HeldAt = DateTime.UtcNow,
        CancellationReason = action == RiskCommitteeMeetingAction.Cancel ? "No quorum." : null, ActingCapacity = capacity
    };

    private async Task<int> HeldMeeting(int committeeId, int secretary = Secretary)
    {
        var id = (await Secretariat.RequestMeetingAsync(committeeId, MeetingRequest(), secretary)).Id;
        await Secretariat.UpdateMeetingAsync(id, Act(RiskCommitteeMeetingAction.Schedule), secretary);
        await Secretariat.UpdateMeetingAsync(id, Act(RiskCommitteeMeetingAction.Hold), secretary);
        return id;
    }

    private static RiskCommitteeMinutesRequest Minutes(int? supersedes = null,
        ActingCapacity? capacity = ActingCapacity.Committee) => new()
    {
        Content = supersedes is null ? "Present: A, B, C. Item 1 discussed." : "Corrected: item 1 was deferred.",
        SupersedesId = supersedes, ActingCapacity = capacity
    };

    private static RiskCommitteeResolutionRequest Resolution(int? riskId = null, int? decisionId = null,
        ActingCapacity? capacity = ActingCapacity.Committee) => new()
    {
        Kind = ResolutionKind.Recommendation, Text = "Treat before the next quarter.", RiskId = riskId,
        DecisionId = decisionId, ActingCapacity = capacity
    };

    private void SetRelation(int riskId, string relation, int userId) => SeedUnscoped(ctx =>
    {
        var risk = ctx.Risks.Single(r => r.Id == riskId);
        switch (relation)
        {
            case "submitted": risk.SubmittedBy = userId; break;
            case "owns": risk.Owner = userId; break;
            default: risk.Manager = userId; break;
        }
    });

    private int Count<T>() where T : class => Read(ctx => ctx.Set<T>().IgnoreQueryFilters().Count());

    // --- D2: the designation ---------------------------------------------------------------------------------------

    /// <summary>A1 — an administrator appoints; the seat is a row, audited with who appointed, and the missing grants are named.</summary>
    [Fact]
    public async Task TestA1_AnAdministratorAppointsASecretary()
    {
        var committee = await Committee();

        var state = await Secretariat.AppointAsync(committee, new RiskCommitteeSecretaryAppointRequest { UserId = Secretary }, Cro);

        var current = Assert.IsType<RiskCommitteeSecretaryDto>(state.Current);
        Assert.Equal(((int?)Secretary, "secretary", true, (int?)Cro), (current.UserId, current.UserName, current.IsServing,
            current.AppointedById));
        Assert.Equal(CommitteeSecretaryPermissions.SecretaryActs, current.MissingPermissions);
        Assert.Single(state.History);

        var audit = Assert.Single(Audit(nameof(RiskCommitteeSecretary)));
        Assert.Equal((AuditLogAction.Create, (int?)Cro), (audit.Action, audit.UserId));
        Assert.Contains($"UserId={Secretary}", audit.NewValue);

        var again = await Secretariat.AppointAsync(committee, new RiskCommitteeSecretaryAppointRequest { UserId = Secretary }, Cro);
        Assert.Single(again.History);
    }

    /// <summary>A2 — a new appointment ends the serving one in the same write; ending sets ended_at and deletes nothing.</summary>
    [Fact]
    public async Task TestA2_TheSeatChangesHandsAndTheHistoryStays()
    {
        var committee = await CommitteeWithSecretary();

        var replaced = await Secretariat.AppointAsync(committee, new RiskCommitteeSecretaryAppointRequest { UserId = MemberA }, Cro);
        Assert.Equal(MemberA, replaced.Current!.UserId);
        Assert.Equal(2, replaced.History.Count);
        var previous = replaced.History.Single(h => h.UserId == Secretary);
        Assert.False(previous.IsServing);
        Assert.NotNull(previous.EndedAt);

        var ended = await Secretariat.EndAsync(committee, Cro);
        Assert.Null(ended.Current);
        Assert.Equal(2, ended.History.Count);
        Assert.All(Read(ctx => ctx.RiskCommitteeSecretaries.ToList()), s => Assert.Null(s.IsServing));
        Assert.Contains(Audit(nameof(RiskCommitteeSecretary)), a => a.Action == AuditLogAction.Update && a.Field == "EndedAt");

        await Assert.ThrowsAsync<DataNotFoundException>(() => Secretariat.EndAsync(committee, Cro));
    }

    /// <summary>A3 — every invalid appointment is refused and writes nothing.</summary>
    [Fact]
    public async Task TestA3_AnInvalidAppointmentIsRefused()
    {
        var committee = await Committee();

        Assert.Equal("UserId", (await Assert.ThrowsAsync<InvalidParameterException>(() =>
            Secretariat.AppointAsync(committee, new RiskCommitteeSecretaryAppointRequest(), Cro))).ParameterName);
        await Assert.ThrowsAsync<DataNotFoundException>(() =>
            Secretariat.AppointAsync(committee, new RiskCommitteeSecretaryAppointRequest { UserId = 999 }, Cro));
        await Assert.ThrowsAsync<InvalidParameterException>(() =>
            Secretariat.AppointAsync(committee, new RiskCommitteeSecretaryAppointRequest { UserId = Former }, Cro));
        Assert.Equal(ThirdLineAssurance.CannotApproveRule, (await Assert.ThrowsAsync<RuleBrokenException>(() =>
            Secretariat.AppointAsync(committee, new RiskCommitteeSecretaryAppointRequest { UserId = Auditor }, Cro))).RuleName);
        await Assert.ThrowsAsync<DataNotFoundException>(() =>
            Secretariat.AppointAsync(999, new RiskCommitteeSecretaryAppointRequest { UserId = Secretary }, Cro));
        await Assert.ThrowsAsync<DataNotFoundException>(() => Secretariat.GetSecretaryAsync(999));

        await Committees.RetireCommitteeAsync(committee, Cro);
        Assert.Equal(RiskCommitteesService.RetiredRule, (await Assert.ThrowsAsync<RuleBrokenException>(() =>
            Secretariat.AppointAsync(committee, new RiskCommitteeSecretaryAppointRequest { UserId = Secretary }, Cro))).RuleName);

        Assert.Equal(0, Count<RiskCommitteeSecretary>());
    }

    /// <summary>A4 — the designation names the secretary permissions still to grant: role and direct grants count, an administrator lacks none.</summary>
    [Fact]
    public async Task TestA4_MissingPermissionsFollowRoleAndDirectGrants()
    {
        SeedUnscoped(ctx => ctx.Users.Single(u => u.Value == Secretary).RoleId = RoleWithMinutes);
        var committee = await CommitteeWithSecretary();

        Assert.Equal(new[] { CommitteeSecretaryPermissions.MeetingRequest, CommitteeSecretaryPermissions.ResolutionRegister },
            (await Secretariat.GetSecretaryAsync(committee)).Current!.MissingPermissions);

        await Secretariat.AppointAsync(committee, new RiskCommitteeSecretaryAppointRequest { UserId = Holder }, Cro);
        Assert.Empty((await Secretariat.GetSecretaryAsync(committee)).Current!.MissingPermissions);

        await Secretariat.AppointAsync(committee, new RiskCommitteeSecretaryAppointRequest { UserId = Cro }, Cro);
        Assert.Empty((await Secretariat.GetSecretaryAsync(committee)).Current!.MissingPermissions);
    }

    /// <summary>
    /// A5 (D2, regression) — deleting the secretary's account keeps the designation (user_id SET NULL, as a vote's voter):
    /// the seat then serves nobody, and the next appointment ends it. The records the account registered stay too.
    /// </summary>
    [Fact]
    public async Task TestA5_DeletingTheSecretarysAccountKeepsTheDesignation()
    {
        var committee = await CommitteeWithSecretary();
        var held = await HeldMeeting(committee);
        await Secretariat.RegisterMinutesAsync(held, Minutes(), Secretary);

        SeedUnscoped(ctx =>
        {
            _ = ctx.RiskCommitteeSecretaries.ToList();
            _ = ctx.RiskCommitteeMeetings.ToList();
            _ = ctx.RiskCommitteeMinutes.ToList();
            ctx.Users.Remove(ctx.Users.Single(u => u.Value == Secretary));
        });

        var kept = Assert.Single(Read(ctx => ctx.RiskCommitteeSecretaries.ToList()));
        Assert.Equal(((int?)null, (bool?)true), (kept.UserId, kept.IsServing));
        Assert.Null(Read(ctx => ctx.RiskCommitteeMinutes.Single()).RegisteredById);

        var vacant = await Secretariat.GetSecretaryAsync(committee);
        Assert.Equal(((int?)null, "", true), (vacant.Current!.UserId, vacant.Current.UserName, vacant.Current.IsServing));
        Assert.Empty(vacant.Current.MissingPermissions);

        var replaced = await Secretariat.AppointAsync(committee, new RiskCommitteeSecretaryAppointRequest { UserId = MemberA }, Cro);
        Assert.Equal(MemberA, replaced.Current!.UserId);
        Assert.Equal(2, replaced.History.Count);
        Assert.NotNull(replaced.History.Single(h => h.UserId == null).EndedAt);
    }

    /// <summary>
    /// A6 (D2) — replacing the serving secretary writes the outgoing designation before the incoming one, in separate
    /// statements, so uq_..._is_serving never depends on EF's batch order. On MariaDB both run in one transaction
    /// (DAL.IntegrationTests <c>CommitteeSecretarySchemaTests.TestAppointingThroughTheServiceReplacesTheSecretary</c>).
    /// </summary>
    [Fact]
    public async Task TestA6_TheOutgoingSecretaryIsEndedBeforeTheIncomingOneIsWritten()
    {
        var committee = await CommitteeWithSecretary();
        var dal = (InMemoryDalService)GetService<IDalService>();

        var before = dal.SaveChangesCount;
        await Secretariat.AppointAsync(committee, new RiskCommitteeSecretaryAppointRequest { UserId = MemberA }, Cro);

        Assert.Equal(2, dal.SaveChangesCount - before);
        var rows = Read(ctx => ctx.RiskCommitteeSecretaries.OrderBy(s => s.Id).ToList());
        Assert.Equal(new (int?, bool?)[] { (Secretary, null), (MemberA, true) }, rows.Select(s => (s.UserId, s.IsServing)));
    }

    // --- meetings --------------------------------------------------------------------------------------------------

    /// <summary>M1 — the secretary requests, schedules and holds a meeting, each act audited with its capacity.</summary>
    [Fact]
    public async Task TestM1_TheSecretaryRunsAMeeting()
    {
        var committee = await CommitteeWithSecretary();

        var requested = await Secretariat.RequestMeetingAsync(committee, MeetingRequest(), Secretary);
        Assert.Equal((MeetingStatus.Requested, ActingCapacity.Committee, (int?)Secretary, "secretary"),
            (requested.Status, requested.ActingCapacity, requested.RequestedById, requested.RequestedByName));

        var scheduled = await Secretariat.UpdateMeetingAsync(requested.Id, Act(RiskCommitteeMeetingAction.Schedule), Secretary);
        Assert.Equal(MeetingStatus.Scheduled, scheduled.Status);
        Assert.NotNull(scheduled.ScheduledAt);

        var held = await Secretariat.UpdateMeetingAsync(requested.Id, Act(RiskCommitteeMeetingAction.Hold), Secretary);
        Assert.Equal(MeetingStatus.Held, held.Status);
        Assert.NotNull(held.HeldAt);

        Assert.Equal(requested.Id, Assert.Single(await Secretariat.GetMeetingsAsync(committee)).Id);

        var audit = Audit(nameof(RiskCommitteeMeeting));
        Assert.Contains(audit, a => a.Action == AuditLogAction.Create && a.UserId == Secretary &&
                                    a.NewValue!.Contains("ActingCapacity=Committee"));
        Assert.Contains(audit, a => a.Field == "Status" && a.NewValue == "Held" && a.UserId == Secretary);
    }

    /// <summary>M2 — the lifecycle: held and cancelled are final, hold needs a schedule, and every bad input names its field.</summary>
    [Fact]
    public async Task TestM2_MeetingTransitionsAndInputsAreGuarded()
    {
        var committee = await CommitteeWithSecretary();
        var id = (await Secretariat.RequestMeetingAsync(committee, MeetingRequest(), Secretary)).Id;

        await Assert.ThrowsAsync<InvalidStateTransitionException>(() =>
            Secretariat.UpdateMeetingAsync(id, Act(RiskCommitteeMeetingAction.Hold), Secretary));
        Assert.Equal("ScheduledAt", (await Assert.ThrowsAsync<InvalidParameterException>(() => Secretariat.UpdateMeetingAsync(id,
            new RiskCommitteeMeetingUpdateRequest
                { Action = RiskCommitteeMeetingAction.Schedule, ActingCapacity = ActingCapacity.Committee }, Secretary))).ParameterName);
        Assert.Equal("CancellationReason", (await Assert.ThrowsAsync<InvalidParameterException>(() => Secretariat.UpdateMeetingAsync(id,
            new RiskCommitteeMeetingUpdateRequest
                { Action = RiskCommitteeMeetingAction.Cancel, ActingCapacity = ActingCapacity.Committee }, Secretary))).ParameterName);
        Assert.Equal("Action", (await Assert.ThrowsAsync<InvalidParameterException>(() => Secretariat.UpdateMeetingAsync(id,
            new RiskCommitteeMeetingUpdateRequest { ActingCapacity = ActingCapacity.Committee }, Secretary))).ParameterName);
        Assert.Equal("ActingCapacity", (await Assert.ThrowsAsync<InvalidParameterException>(() =>
            Secretariat.UpdateMeetingAsync(id, Act(RiskCommitteeMeetingAction.Schedule, null), Secretary))).ParameterName);

        await Secretariat.UpdateMeetingAsync(id, Act(RiskCommitteeMeetingAction.Schedule), Secretary);
        var future = Act(RiskCommitteeMeetingAction.Hold);
        future.HeldAt = DateTime.UtcNow.AddDays(1);
        Assert.Equal("HeldAt", (await Assert.ThrowsAsync<InvalidParameterException>(() =>
            Secretariat.UpdateMeetingAsync(id, future, Secretary))).ParameterName);

        var cancelled = await Secretariat.UpdateMeetingAsync(id, Act(RiskCommitteeMeetingAction.Cancel), Secretary);
        Assert.Equal((MeetingStatus.Cancelled, "No quorum."), (cancelled.Status, cancelled.CancellationReason));
        foreach (var action in Enum.GetValues<RiskCommitteeMeetingAction>())
            await Assert.ThrowsAsync<InvalidStateTransitionException>(() => Secretariat.UpdateMeetingAsync(id, Act(action), Secretary));

        var noTitle = MeetingRequest();
        noTitle.Title = " ";
        Assert.Equal("Title", (await Assert.ThrowsAsync<InvalidParameterException>(() =>
            Secretariat.RequestMeetingAsync(committee, noTitle, Secretary))).ParameterName);
        var longTitle = MeetingRequest();
        longTitle.Title = new string('x', CommitteeSecretaryLimits.MaxMeetingTitleLength + 1);
        Assert.Equal("Title", (await Assert.ThrowsAsync<InvalidParameterException>(() =>
            Secretariat.RequestMeetingAsync(committee, longTitle, Secretary))).ParameterName);
        var noDate = MeetingRequest();
        noDate.ProposedAt = null;
        Assert.Equal("ProposedAt", (await Assert.ThrowsAsync<InvalidParameterException>(() =>
            Secretariat.RequestMeetingAsync(committee, noDate, Secretary))).ParameterName);
        Assert.Equal("ActingCapacity", (await Assert.ThrowsAsync<InvalidParameterException>(() =>
            Secretariat.RequestMeetingAsync(committee, MeetingRequest((ActingCapacity)9), Secretary))).ParameterName);

        await Assert.ThrowsAsync<DataNotFoundException>(() => Secretariat.GetMeetingAsync(999));
        await Assert.ThrowsAsync<DataNotFoundException>(() =>
            Secretariat.UpdateMeetingAsync(999, Act(RiskCommitteeMeetingAction.Schedule), Secretary));
        Assert.Single(await Secretariat.GetMeetingsAsync(committee));
    }

    /// <summary>
    /// M4 (regression) — a hold and a cancel racing on one scheduled meeting: the second write finds the meeting changed (its
    /// concurrency token) and is refused with 409, so the meeting is cancelled, not "held" with a cancellation reason.
    /// </summary>
    [Fact]
    public async Task TestM4_AHoldRacingACancelIsRefused()
    {
        var committee = await CommitteeWithSecretary();
        var id = (await Secretariat.RequestMeetingAsync(committee, MeetingRequest(), Secretary)).Id;
        await Secretariat.UpdateMeetingAsync(id, Act(RiskCommitteeMeetingAction.Schedule), Secretary);

        RiskCommitteeSecretaryService New() => new(GetService<Serilog.ILogger>(), GetService<IDalService>());
        var rival = New();
        var late = New();
        late.BeforeMeetingSaved = () => rival.UpdateMeetingAsync(id, Act(RiskCommitteeMeetingAction.Cancel), Secretary);

        var refused = await Assert.ThrowsAsync<DataAlreadyExistsException>(() =>
            late.UpdateMeetingAsync(id, Act(RiskCommitteeMeetingAction.Hold), Secretary));

        Assert.Contains("nothing was changed", refused.Message);
        var row = Read(ctx => ctx.RiskCommitteeMeetings.Single(m => m.Id == id));
        Assert.Equal((MeetingStatus.Cancelled, (DateTime?)null, 2), (row.Status, row.HeldAt, row.Version));
    }

    /// <summary>M3 — a retired committee has no secretary acts, though its designation can still be ended.</summary>
    [Fact]
    public async Task TestM3_ARetiredCommitteeTakesNoSecretaryAct()
    {
        var committee = await CommitteeWithSecretary();
        var held = await HeldMeeting(committee);
        await Committees.RetireCommitteeAsync(committee, Cro);

        Assert.Equal(RiskCommitteesService.RetiredRule, (await Assert.ThrowsAsync<RuleBrokenException>(() =>
            Secretariat.RequestMeetingAsync(committee, MeetingRequest(), Secretary))).RuleName);
        Assert.Equal(RiskCommitteesService.RetiredRule, (await Assert.ThrowsAsync<RuleBrokenException>(() =>
            Secretariat.RegisterMinutesAsync(held, Minutes(), Secretary))).RuleName);
        Assert.Null((await Secretariat.EndAsync(committee, Cro)).Current);
    }

    // --- D8: the permission is not authority ------------------------------------------------------------------------

    /// <summary>
    /// D8 — a user holding every secretary permission but no designation is refused (403, <c>committee_secretary</c>); so is an
    /// administrator (who passes every permission attribute), the secretary of another committee, and a former secretary.
    /// </summary>
    [Fact]
    public async Task TestD8_APermissionWithoutTheDesignationIsRefused()
    {
        var committee = await CommitteeWithSecretary();
        var other = await CommitteeWithSecretary(secretary: MemberA);
        var held = await HeldMeeting(committee);

        foreach (var caller in new[] { Holder, Cro, MemberA })
        {
            var refused = await Assert.ThrowsAsync<PermissionInvalidException>(() =>
                Secretariat.RequestMeetingAsync(committee, MeetingRequest(), caller));
            Assert.Equal(RiskCommitteeSecretaryService.NotSecretaryPermission, refused.Permission);
            await Assert.ThrowsAsync<PermissionInvalidException>(() => Secretariat.RegisterMinutesAsync(held, Minutes(), caller));
            await Assert.ThrowsAsync<PermissionInvalidException>(() => Secretariat.RegisterResolutionAsync(held, Resolution(), caller));
            await Assert.ThrowsAsync<PermissionInvalidException>(() =>
                Secretariat.UpdateMeetingAsync(held, Act(RiskCommitteeMeetingAction.Cancel), caller));
        }

        await Secretariat.EndAsync(committee, Cro);
        await Assert.ThrowsAsync<PermissionInvalidException>(() => Secretariat.RegisterMinutesAsync(held, Minutes(), Secretary));

        Assert.Equal(0, Count<RiskCommitteeMinutes>());
        Assert.Equal(0, Count<RiskCommitteeResolution>());
        Assert.Single(await Secretariat.GetMeetingsAsync(committee));
        Assert.Empty(await Secretariat.GetMeetingsAsync(other));
    }

    // --- D5: one hat per act -----------------------------------------------------------------------------------------

    /// <summary>
    /// D5 — the serving secretary declaring <c>RiskManager</c> cannot register minutes (nor a resolution, nor run a meeting),
    /// and neither as <c>RiskAnalyst</c>; the same call as the committee succeeds, so the refusal is the capacity itself.
    /// </summary>
    [Fact]
    public async Task TestD5_CapacityRiskManagerCannotRegisterMinutes()
    {
        var committee = await CommitteeWithSecretary();
        var held = await HeldMeeting(committee);

        foreach (var capacity in new[] { ActingCapacity.RiskManager, ActingCapacity.RiskAnalyst })
        {
            Assert.Equal(RiskCommitteeSecretaryService.CapacityRule, (await Assert.ThrowsAsync<RuleBrokenException>(() =>
                Secretariat.RegisterMinutesAsync(held, Minutes(capacity: capacity), Secretary))).RuleName);
            Assert.Equal(RiskCommitteeSecretaryService.CapacityRule, (await Assert.ThrowsAsync<RuleBrokenException>(() =>
                Secretariat.RegisterResolutionAsync(held, Resolution(capacity: capacity), Secretary))).RuleName);
            Assert.Equal(RiskCommitteeSecretaryService.CapacityRule, (await Assert.ThrowsAsync<RuleBrokenException>(() =>
                Secretariat.RequestMeetingAsync(committee, MeetingRequest(capacity), Secretary))).RuleName);
            Assert.Equal(RiskCommitteeSecretaryService.CapacityRule, (await Assert.ThrowsAsync<RuleBrokenException>(() =>
                Secretariat.UpdateMeetingAsync(held, Act(RiskCommitteeMeetingAction.Cancel, capacity), Secretary))).RuleName);
        }

        Assert.Equal(0, Count<RiskCommitteeMinutes>());

        var minutes = await Secretariat.RegisterMinutesAsync(held, Minutes(), Secretary);
        Assert.Equal(ActingCapacity.Committee, minutes.ActingCapacity);
        Assert.Contains(Audit(nameof(RiskCommitteeMinutes)), a => a.NewValue!.Contains("ActingCapacity=Committee"));
    }

    // --- D6: recusal --------------------------------------------------------------------------------------------------

    private async Task<int> OpenDecision(int committee, int riskId) =>
        (await Committees.OpenDecisionAsync(committee, new RiskCommitteeDecisionRequest
        {
            RiskId = riskId, Kind = RiskCommitteeDecisionKind.Accept, Name = "Exception",
            BusinessJustification = "Isolated network.", ExpiresAt = DateTime.UtcNow.AddDays(180)
        }, Cro)).Id;

    /// <summary>
    /// D6 — a secretary who submitted, owns or manages the risk cannot record the committee's verdict on it: not as a
    /// resolution naming the risk, nor through the risk's decision. The refusal names the remedy that exists: a committee
    /// has one secretary, so an administrator appoints another (regression: it used to say another secretary must do it).
    /// </summary>
    [Theory]
    [InlineData("submitted")]
    [InlineData("owns")]
    [InlineData("manages")]
    public async Task TestD6_TheSecretaryIsRecusedFromTheirOwnRisk(string relation)
    {
        ReviewedRisk(1);
        ReviewedRisk(2);
        SetRelation(2, relation, Secretary);
        var committee = await CommitteeWithSecretary();
        var decision = await OpenDecision(committee, 2);
        var held = await HeldMeeting(committee);

        var direct = await Assert.ThrowsAsync<RuleBrokenException>(() =>
            Secretariat.RegisterResolutionAsync(held, Resolution(riskId: 2), Secretary));
        Assert.Equal(RiskCommitteeSecretaryService.RecusedRule, direct.RuleName);
        Assert.Contains("an administrator must appoint another", direct.Message);
        Assert.DoesNotContain("Another secretary", direct.Message);
        Assert.Equal(RiskCommitteeSecretaryService.RecusedRule, (await Assert.ThrowsAsync<RuleBrokenException>(() =>
            Secretariat.RegisterResolutionAsync(held, Resolution(decisionId: decision), Secretary))).RuleName);

        await Secretariat.RegisterResolutionAsync(held, Resolution(riskId: 1), Secretary);
        Assert.Equal(1, Count<RiskCommitteeResolution>());
    }

    /// <summary>
    /// D6 (regression) — minutes registered before any resolution: the meeting is still about the risks whose committee
    /// decision was before the committee the day it met, open or decided since. A secretary who submitted, owns or manages
    /// one is refused. Before the fix the minutes looked only at resolutions already registered, found none, and passed.
    /// </summary>
    [Theory]
    [InlineData("submitted")]
    [InlineData("owns")]
    [InlineData("manages")]
    public async Task TestD6_MinutesFirstByAConflictedSecretaryIsRefused(string relation)
    {
        ReviewedRisk(2);
        SetRelation(2, relation, Secretary);
        var committee = await CommitteeWithSecretary();
        var decision = await OpenDecision(committee, 2);
        var held = await HeldMeeting(committee);

        Assert.Equal(RiskCommitteeSecretaryService.RecusedRule, (await Assert.ThrowsAsync<RuleBrokenException>(() =>
            Secretariat.RegisterMinutesAsync(held, Minutes(), Secretary))).RuleName);

        // Decided (here withdrawn) after the meeting: it was still before the committee that day.
        await Committees.WithdrawAsync(decision, new RiskCommitteeWithdrawRequest { Reason = "Superseded." }, Cro);
        Assert.Equal(RiskCommitteeSecretaryService.RecusedRule, (await Assert.ThrowsAsync<RuleBrokenException>(() =>
            Secretariat.RegisterMinutesAsync(held, Minutes(), Secretary))).RuleName);
        Assert.Equal(0, Count<RiskCommitteeMinutes>());
    }

    /// <summary>D6 — a decision closed before the meeting day, or opened after it, was not before the committee when it met.</summary>
    [Fact]
    public async Task TestD6_DecisionsOutsideTheMeetingDayDoNotRecuse()
    {
        ReviewedRisk(2);
        ReviewedRisk(3);
        SetRelation(2, "manages", Secretary);
        SetRelation(3, "manages", Secretary);
        var committee = await CommitteeWithSecretary();
        var closedBefore = await OpenDecision(committee, 2);
        var openedAfter = await OpenDecision(committee, 3);
        var held = await HeldMeeting(committee);
        SeedUnscoped(ctx =>
        {
            var before = ctx.RiskCommitteeDecisions.Single(d => d.Id == closedBefore);
            before.Status = RiskCommitteeDecisionStatus.Withdrawn;
            before.OpenedAt = DateTime.UtcNow.AddDays(-10);
            before.ClosedAt = DateTime.UtcNow.AddDays(-2);
            ctx.RiskCommitteeDecisions.Single(d => d.Id == openedAfter).OpenedAt = DateTime.UtcNow.AddDays(1);
        });

        Assert.Equal(Secretary, (await Secretariat.RegisterMinutesAsync(held, Minutes(), Secretary)).RegisteredById);
    }

    /// <summary>D6 — a resolution on the secretary's risk registered earlier (by a previous secretary) makes the minutes about it too.</summary>
    [Fact]
    public async Task TestD6_MinutesAreAboutEveryRiskTheMeetingResolvedOn()
    {
        ReviewedRisk(2);
        SetRelation(2, "manages", Secretary);
        var committee = await CommitteeWithSecretary();
        var held = await HeldMeeting(committee);
        SeedUnscoped(ctx => ctx.RiskCommitteeResolutions.Add(new RiskCommitteeResolution
        {
            MeetingId = held, RiskId = 2, Kind = ResolutionKind.Deliberation, Text = "Discussed.", RegisteredById = MemberA,
            ActingCapacity = ActingCapacity.Committee, RegisteredAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow
        }));

        Assert.Equal(RiskCommitteeSecretaryService.RecusedRule, (await Assert.ThrowsAsync<RuleBrokenException>(() =>
            Secretariat.RegisterMinutesAsync(held, Minutes(), Secretary))).RuleName);
        Assert.Equal(0, Count<RiskCommitteeMinutes>());
    }

    /// <summary>
    /// D6 (regression) from the other side — minutes registered when nothing tied the meeting to the secretary's risk, then
    /// a resolution on that risk by the next secretary: refused while the minutes in force are the recused author's, and
    /// accepted once the serving secretary has corrected them. Before the fix the resolution went through.
    /// </summary>
    [Fact]
    public async Task TestD6_AResolutionCannotMakeTheMinutesInForceARecusedRecord()
    {
        ReviewedRisk(2);
        SetRelation(2, "manages", Secretary);
        var committee = await CommitteeWithSecretary();
        var held = await HeldMeeting(committee);
        var first = await Secretariat.RegisterMinutesAsync(held, Minutes(), Secretary);
        await Secretariat.AppointAsync(committee, new RiskCommitteeSecretaryAppointRequest { UserId = MemberA }, Cro);

        Assert.Equal(RiskCommitteeSecretaryService.RecusedRule, (await Assert.ThrowsAsync<RuleBrokenException>(() =>
            Secretariat.RegisterResolutionAsync(held, Resolution(riskId: 2), MemberA))).RuleName);
        Assert.Equal(0, Count<RiskCommitteeResolution>());

        await Secretariat.RegisterMinutesAsync(held, Minutes(first.Id), MemberA);
        Assert.Equal(2, (await Secretariat.RegisterResolutionAsync(held, Resolution(riskId: 2), MemberA)).RiskId);
    }

    // --- D4: a resolution is not an approval -------------------------------------------------------------------------

    /// <summary>
    /// D4 — one approving vote plus a resolution referencing the decision is not an approval: the decision stays open, no
    /// acceptance exists; the second member's vote, and only it, creates the acceptance. The secretary (a member, D3) keeps
    /// their vote and the quorum arithmetic is unchanged by the appointment.
    /// </summary>
    [Fact]
    public async Task TestD4_AResolutionCreatesNoAcceptance()
    {
        ReviewedRisk(1);
        var committee = await CommitteeWithSecretary(secretary: MemberC);
        var decision = (await Committees.OpenDecisionAsync(committee, new RiskCommitteeDecisionRequest
        {
            RiskId = 1, Kind = RiskCommitteeDecisionKind.Accept, Name = "Kiosk exception",
            BusinessJustification = "Isolated network, decommissioning in Q1.", ExpiresAt = DateTime.UtcNow.AddDays(180)
        }, Cro)).Id;
        Assert.Equal(3, (await Committees.GetDecisionAsync(decision)).EligibleVoters);

        await Committees.VoteAsync(decision, new RiskCommitteeVoteRequest { Choice = RiskCommitteeVoteChoice.Approve }, MemberA);
        var held = await HeldMeeting(committee, MemberC);

        foreach (var kind in Enum.GetValues<ResolutionKind>())
        {
            var request = Resolution(decisionId: decision);
            request.Kind = kind;
            var resolution = await Secretariat.RegisterResolutionAsync(held, request, MemberC);
            Assert.Equal((1, decision), (resolution.RiskId, resolution.DecisionId));
        }

        var after = await Committees.GetDecisionAsync(decision);
        Assert.Equal((RiskCommitteeDecisionStatus.Open, 1, (int?)null), (after.Status, after.Approvals, after.AcceptanceId));
        Assert.Equal(0, Count<RiskAcceptance>());

        var approved = await Committees.VoteAsync(decision,
            new RiskCommitteeVoteRequest { Choice = RiskCommitteeVoteChoice.Approve }, MemberC);
        Assert.Equal(RiskCommitteeDecisionStatus.Approved, approved.Status);
        Assert.Equal(1, Count<RiskAcceptance>());
    }

    /// <summary>D4 by construction: the service cannot reach the acceptance path, and no resolution kind is an acceptance.</summary>
    [Fact]
    public void TestD4_TheServiceHasNoAcceptancePath()
    {
        var parameters = typeof(RiskCommitteeSecretaryService).GetConstructors().Single().GetParameters()
            .Select(p => p.ParameterType).ToList();

        Assert.DoesNotContain(typeof(IRiskAcceptancesService), parameters);
        Assert.DoesNotContain(typeof(IRiskCommitteesService), parameters);
        Assert.DoesNotContain(Enum.GetNames<ResolutionKind>(), n => n.Contains("Accept", StringComparison.Ordinal));
    }

    // --- D7: insert-only --------------------------------------------------------------------------------------------

    /// <summary>D7 — a correction supersedes the version in force; a second original, a double correction or a foreign one is refused.</summary>
    [Fact]
    public async Task TestD7_ACorrectionSupersedesAndNeverEdits()
    {
        var committee = await CommitteeWithSecretary();
        var held = await HeldMeeting(committee);
        var elsewhere = await HeldMeeting(committee);

        var first = await Secretariat.RegisterMinutesAsync(held, Minutes(), Secretary);
        await Assert.ThrowsAsync<DataAlreadyExistsException>(() => Secretariat.RegisterMinutesAsync(held, Minutes(), Secretary));

        var corrected = await Secretariat.RegisterMinutesAsync(held, Minutes(first.Id), Secretary);
        Assert.Equal(first.Id, corrected.SupersedesId);
        await Assert.ThrowsAsync<DataAlreadyExistsException>(() =>
            Secretariat.RegisterMinutesAsync(held, Minutes(first.Id), Secretary));
        Assert.Equal("SupersedesId", (await Assert.ThrowsAsync<InvalidParameterException>(() =>
            Secretariat.RegisterMinutesAsync(elsewhere, Minutes(first.Id), Secretary))).ParameterName);

        var versions = await Secretariat.GetMinutesAsync(held);
        Assert.Equal(new[] { (first.Id, false, (int?)corrected.Id), (corrected.Id, true, (int?)null) },
            versions.Select(v => (v.Id, v.IsCurrent, v.SupersededById)).ToList());
        Assert.Equal("Present: A, B, C. Item 1 discussed.", versions[0].Content);

        // The marker uq_risk_committee_minutes_meeting_id_is_original keys on: the original only (DAL.IntegrationTests races it).
        Assert.Equal(new bool?[] { true, null },
            Read(ctx => ctx.RiskCommitteeMinutes.OrderBy(m => m.Id).Select(m => m.IsOriginal).ToList()));
    }

    /// <summary>
    /// D7 (regression) — only a lost race on the minutes' or the seat's unique index becomes a 409; a foreign key or CHECK
    /// failure is not a race and is not dressed up as one (it used to be: every DbUpdateException mapped to 409).
    /// </summary>
    [Fact]
    public void TestD7_OnlyALostUniqueIndexRaceIsAConflict()
    {
        static DbUpdateException Failure(string message) =>
            new("An error occurred while saving the entity changes.", new InvalidOperationException(message));

        Assert.True(RiskCommitteeSecretaryService.LostRace(Failure(
            "Duplicate entry '7-1' for key 'uq_risk_committee_minutes_meeting_id_is_original'"),
            RiskCommitteeSecretaryService.MinutesIndexes));
        Assert.True(RiskCommitteeSecretaryService.LostRace(Failure(
            "Duplicate entry '3' for key 'uq_risk_committee_minutes_supersedes_id'"), RiskCommitteeSecretaryService.MinutesIndexes));
        Assert.True(RiskCommitteeSecretaryService.LostRace(Failure(
            "Duplicate entry '1-1' for key 'uq_risk_committee_secretaries_committee_id_is_serving'"),
            RiskCommitteeSecretaryService.SeatIndexes));

        Assert.False(RiskCommitteeSecretaryService.LostRace(Failure(
            "Cannot add or update a child row: a foreign key constraint fails (`fk_risk_committee_minutes_meeting_id`)"),
            RiskCommitteeSecretaryService.MinutesIndexes));
        Assert.False(RiskCommitteeSecretaryService.LostRace(Failure(
            "CONSTRAINT `ck_risk_committee_minutes_original` failed for `netrisk`.`risk_committee_minutes`"),
            RiskCommitteeSecretaryService.MinutesIndexes));
        Assert.False(RiskCommitteeSecretaryService.LostRace(Failure(
            "Duplicate entry '1-1' for key 'uq_risk_committee_secretaries_committee_id_is_serving'"),
            RiskCommitteeSecretaryService.MinutesIndexes));
    }

    /// <summary>D7 — no update path exists: not in the service's surface, and not through the context (CommitteeRecordGuard).</summary>
    [Fact]
    public async Task TestD7_NoUpdatePathExists()
    {
        var records = typeof(IRiskCommitteeSecretaryService).GetMethods()
            .Where(m => m.Name.Contains("Minutes") || m.Name.Contains("Resolution")).Select(m => m.Name).OrderBy(n => n);
        Assert.Equal(new[] { "GetMinutesAsync", "GetResolutionsAsync", "RegisterMinutesAsync", "RegisterResolutionAsync" }, records);

        ReviewedRisk(1);
        var committee = await CommitteeWithSecretary();
        var held = await HeldMeeting(committee);
        var minutes = await Secretariat.RegisterMinutesAsync(held, Minutes(), Secretary);
        var resolution = await Secretariat.RegisterResolutionAsync(held, Resolution(riskId: 1), Secretary);

        Assert.Equal(CommitteeRecordGuard.Message, Assert.Throws<InvalidOperationException>(() =>
            SeedUnscoped(ctx => ctx.RiskCommitteeMinutes.Single(m => m.Id == minutes.Id).Content = "Rewritten.")).Message);
        Assert.Throws<InvalidOperationException>(() =>
            SeedUnscoped(ctx => ctx.RiskCommitteeMinutes.Remove(ctx.RiskCommitteeMinutes.Single(m => m.Id == minutes.Id))));
        Assert.Throws<InvalidOperationException>(() =>
            SeedUnscoped(ctx => ctx.RiskCommitteeResolutions.Single(r => r.Id == resolution.Id).Kind = ResolutionKind.Directive));
        Assert.Throws<InvalidOperationException>(() => SeedUnscoped(ctx =>
            ctx.RiskCommitteeResolutions.Remove(ctx.RiskCommitteeResolutions.Single(r => r.Id == resolution.Id))));

        Assert.Equal("Present: A, B, C. Item 1 discussed.", (await Secretariat.GetMinutesAsync(held)).Single().Content);
        Assert.Equal(ResolutionKind.Recommendation, (await Secretariat.GetResolutionsAsync(held)).Single().Kind);

        // Regression: clearing a reference by hand is an edit like any other — the guard used to let any null through.
        Assert.Throws<InvalidOperationException>(() =>
            SeedUnscoped(ctx => ctx.RiskCommitteeResolutions.Single(r => r.Id == resolution.Id).RiskId = null));
        Assert.Throws<InvalidOperationException>(() =>
            SeedUnscoped(ctx => ctx.RiskCommitteeMinutes.Single(m => m.Id == minutes.Id).RegisteredById = null));
        Assert.Equal(1, Read(ctx => ctx.RiskCommitteeResolutions.Single(r => r.Id == resolution.Id).RiskId));

        // The one change allowed is the database's own: SET NULL when the referenced risk is deleted in the same save.
        SeedUnscoped(ctx =>
        {
            _ = ctx.RiskCommitteeResolutions.Single(r => r.Id == resolution.Id);
            ctx.Risks.Remove(ctx.Risks.Single(r => r.Id == 1));
        });
        Assert.Null(Read(ctx => ctx.RiskCommitteeResolutions.Single(r => r.Id == resolution.Id).RiskId));
    }

    // --- records: the remaining guards ------------------------------------------------------------------------------

    /// <summary>R1 — minutes and resolutions are of a held meeting; a requested or cancelled one takes neither.</summary>
    [Fact]
    public async Task TestR1_RecordsNeedAHeldMeeting()
    {
        var committee = await CommitteeWithSecretary();
        var requested = (await Secretariat.RequestMeetingAsync(committee, MeetingRequest(), Secretary)).Id;

        Assert.Equal(RiskCommitteeSecretaryService.MeetingNotHeldRule, (await Assert.ThrowsAsync<RuleBrokenException>(() =>
            Secretariat.RegisterMinutesAsync(requested, Minutes(), Secretary))).RuleName);
        Assert.Equal(RiskCommitteeSecretaryService.MeetingNotHeldRule, (await Assert.ThrowsAsync<RuleBrokenException>(() =>
            Secretariat.RegisterResolutionAsync(requested, Resolution(), Secretary))).RuleName);
        await Assert.ThrowsAsync<DataNotFoundException>(() => Secretariat.RegisterMinutesAsync(999, Minutes(), Secretary));
        await Assert.ThrowsAsync<DataNotFoundException>(() => Secretariat.GetMinutesAsync(999));
        await Assert.ThrowsAsync<DataNotFoundException>(() => Secretariat.GetResolutionsAsync(999));
    }

    /// <summary>R2 — every invalid record names its field, a decision before another committee or about another risk is refused.</summary>
    [Fact]
    public async Task TestR2_AnInvalidRecordIsRefused()
    {
        ReviewedRisk(1);
        ReviewedRisk(2);
        var committee = await CommitteeWithSecretary();
        var other = await Committee();
        var foreign = (await Committees.OpenDecisionAsync(other, new RiskCommitteeDecisionRequest
        {
            RiskId = 1, Kind = RiskCommitteeDecisionKind.Accept, BusinessJustification = "Cheap.",
            ExpiresAt = DateTime.UtcNow.AddDays(90)
        }, Cro)).Id;
        var held = await HeldMeeting(committee);

        async Task<string?> Field(RiskCommitteeResolutionRequest request) =>
            (await Assert.ThrowsAsync<InvalidParameterException>(() =>
                Secretariat.RegisterResolutionAsync(held, request, Secretary))).ParameterName;

        var noKind = Resolution();
        noKind.Kind = null;
        Assert.Equal("Kind", await Field(noKind));
        var noText = Resolution();
        noText.Text = "";
        Assert.Equal("Text", await Field(noText));
        var longText = Resolution();
        longText.Text = new string('x', CommitteeSecretaryLimits.MaxResolutionTextLength + 1);
        Assert.Equal("Text", await Field(longText));
        Assert.Equal("RiskId", await Field(Resolution(riskId: 0)));
        Assert.Equal("DecisionId", await Field(Resolution(decisionId: -1)));
        Assert.Equal("DecisionId", await Field(Resolution(decisionId: foreign)));
        Assert.Equal("ActingCapacity", await Field(Resolution(capacity: null)));

        await Assert.ThrowsAsync<DataNotFoundException>(() =>
            Secretariat.RegisterResolutionAsync(held, Resolution(riskId: 999), Secretary));
        await Assert.ThrowsAsync<DataNotFoundException>(() =>
            Secretariat.RegisterResolutionAsync(held, Resolution(decisionId: 999), Secretary));

        var mine = (await Committees.OpenDecisionAsync(committee, new RiskCommitteeDecisionRequest
        {
            RiskId = 2, Kind = RiskCommitteeDecisionKind.Accept, BusinessJustification = "Cheap.",
            ExpiresAt = DateTime.UtcNow.AddDays(90)
        }, Cro)).Id;
        Assert.Equal("RiskId", await Field(Resolution(riskId: 1, decisionId: mine)));

        var noContent = Minutes();
        noContent.Content = " ";
        Assert.Equal("Content", (await Assert.ThrowsAsync<InvalidParameterException>(() =>
            Secretariat.RegisterMinutesAsync(held, noContent, Secretary))).ParameterName);
        Assert.Equal("SupersedesId", (await Assert.ThrowsAsync<InvalidParameterException>(() =>
            Secretariat.RegisterMinutesAsync(held, Minutes(0), Secretary))).ParameterName);

        Assert.Equal(0, Count<RiskCommitteeResolution>());
        Assert.Equal(0, Count<RiskCommitteeMinutes>());
    }

    /// <summary>R3 — a unit's committee records resolutions only on that unit's risks.</summary>
    [Fact]
    public async Task TestR3_AUnitCommitteeResolvesOnlyItsUnitsRisks()
    {
        ReviewedRisk(1, unit: UnitA);
        var committee = await CommitteeWithSecretary(entityId: UnitB);
        var held = await HeldMeeting(committee);

        Assert.Equal(RiskCommitteesService.EntityMismatchRule, (await Assert.ThrowsAsync<RuleBrokenException>(() =>
            Secretariat.RegisterResolutionAsync(held, Resolution(riskId: 1), Secretary))).RuleName);
    }

    // --- scope and the trail ------------------------------------------------------------------------------------------

    /// <summary>S1 — another unit's committee and its records are not found; a resolution on a risk the reader cannot see is hidden.</summary>
    [Fact]
    public async Task TestS1_RecordsFollowTheScope()
    {
        ReviewedRisk(1, unit: UnitA);
        ReviewedRisk(2, unit: UnitB);
        var unitB = await CommitteeWithSecretary(entityId: UnitB);
        var heldB = await HeldMeeting(unitB);
        var organization = await CommitteeWithSecretary();
        var held = await HeldMeeting(organization);
        await Secretariat.RegisterResolutionAsync(held, Resolution(riskId: 1), Secretary);
        await Secretariat.RegisterResolutionAsync(held, Resolution(riskId: 2), Secretary);

        ScopeTo(UnitA);

        await Assert.ThrowsAsync<DataNotFoundException>(() => Secretariat.GetSecretaryAsync(unitB));
        await Assert.ThrowsAsync<DataNotFoundException>(() => Secretariat.GetMeetingsAsync(unitB));
        await Assert.ThrowsAsync<DataNotFoundException>(() => Secretariat.GetMinutesAsync(heldB));
        Assert.Equal(new[] { 1 }, (await Secretariat.GetResolutionsAsync(held)).Select(r => r.RiskId!.Value));
        Assert.Equal(Secretary, (await Secretariat.GetSecretaryAsync(organization)).Current!.UserId);
    }

    /// <summary>T1 — every type is in the governance trail and has a scope rule for reading its history.</summary>
    [Fact]
    public void TestT1_EveryTypeIsAudited()
    {
        foreach (var type in new[]
                 {
                     nameof(RiskCommitteeSecretary), nameof(RiskCommitteeMeeting), nameof(RiskCommitteeMinutes),
                     nameof(RiskCommitteeResolution)
                 })
        {
            Assert.Contains(type, GovernanceAuditInterceptor.AuditedTypes);
            Assert.Contains(type, AuditTrailService.RecordScopes.Keys);
        }
    }
}
