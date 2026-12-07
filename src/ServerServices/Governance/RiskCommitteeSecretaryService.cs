using System.Globalization;
using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Model.DecisionCycle;
using Model.Exceptions;
using Serilog;
using ServerServices.Interfaces;
using ServerServices.Services;

namespace ServerServices.Governance;

/// <summary>
/// M75 (S65) — the secretary of the existing risk committee. Every rule is enforced here, not only in attributes: the
/// designation (D8), the declared capacity (D5), recusal (D6) and insert-only records (D7, also <c>CommitteeRecordGuard</c>).
/// D4 holds by construction: this service takes no acceptance service, so no path through it can create a
/// <see cref="RiskAcceptance"/>; acceptances still come only from <see cref="RiskCommitteesService"/>'s votes.
/// </summary>
public class RiskCommitteeSecretaryService(ILogger logger, IDalService dalService)
    : ServiceBase(logger, dalService), IRiskCommitteeSecretaryService
{
    /// <summary>D8: the caller is not the committee's serving secretary (403).</summary>
    public const string NotSecretaryPermission = "committee_secretary";

    /// <summary>D5: the declared capacity is not the committee's (422).</summary>
    public const string CapacityRule = "committee_secretary_capacity";

    /// <summary>D6: the secretary submitted, owns or manages a risk the record is about (422).</summary>
    public const string RecusedRule = "committee_secretary_recused";

    /// <summary>Minutes and resolutions are of a meeting that took place (422).</summary>
    public const string MeetingNotHeldRule = "committee_meeting_not_held";

    /// <summary>The unique index a second serving secretary of one committee collides on (D2).</summary>
    internal static readonly string[] SeatIndexes = ["uq_risk_committee_secretaries_committee_id_is_serving"];

    /// <summary>The unique indexes a second original, or a second correction of one version, collides on (D7).</summary>
    internal static readonly string[] MinutesIndexes =
        ["uq_risk_committee_minutes_meeting_id_is_original", "uq_risk_committee_minutes_supersedes_id"];

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>The clock, replaceable by tests.</summary>
    public Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;

    /// <summary>Test seam: runs after a meeting update is staged and before it is saved, so a rival update can win the race.</summary>
    public Func<Task>? BeforeMeetingSaved { get; set; }

    // --- the designation (D2) ----------------------------------------------------------------------------------

    public async Task<RiskCommitteeSecretaryStateDto> GetSecretaryAsync(int committeeId)
    {
        await using var db = DalService.GetContext();
        await RequireCommitteeAsync(db, committeeId);
        return await ReadStateAsync(db, committeeId);
    }

    public async Task<RiskCommitteeSecretaryStateDto> AppointAsync(int committeeId,
        RiskCommitteeSecretaryAppointRequest request, int actingUserId)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.UserId is not { } userId || userId <= 0)
            throw new InvalidParameterException(nameof(RiskCommitteeSecretaryAppointRequest.UserId),
                "Name the user to appoint.");

        var now = Clock();

        await using (var db = DalService.GetContext())
        {
            db.UserId = actingUserId;

            RefuseRetired(await RequireCommitteeAsync(db, committeeId));

            var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Value == userId)
                       ?? throw new DataNotFoundException("user", userId.ToString(Invariant));
            if (user.Enabled != true)
                throw new InvalidParameterException(nameof(RiskCommitteeSecretaryAppointRequest.UserId),
                    "A disabled account cannot hold the secretary's seat.");

            await ThirdLineGuard.EnsureNotThirdLineAsync(db, userId, "serve as a committee secretary");

            // One transaction, two writes: the outgoing designation is ended first, so the incoming one never meets it
            // under uq_..._is_serving whatever order EF would give one batch. A fresh context per attempt, so a retry of
            // the execution strategy starts from what the database holds then. The in-memory provider has no transactions.
            if (db.Database.IsRelational())
                await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    await using var attempt = DalService.GetContext();
                    attempt.UserId = actingUserId;
                    await using var transaction = await attempt.Database.BeginTransactionAsync();
                    await ChangeHandsAsync(attempt, committeeId, userId, actingUserId, now);
                    await transaction.CommitAsync();
                });
            else
                await ChangeHandsAsync(db, committeeId, userId, actingUserId, now);
        }

        await using var read = DalService.GetContext();
        return await ReadStateAsync(read, committeeId);
    }

    /// <summary>Ends the serving designation (D2: never deleted) and saves it, then saves the new one. Nothing when the user already serves.</summary>
    private async Task ChangeHandsAsync(AuditableContext db, int committeeId, int userId, int actingUserId, DateTime now)
    {
        const string changed = "The secretary's seat changed while this appointment was being recorded. Read it again.";

        var serving = await db.RiskCommitteeSecretaries
            .FirstOrDefaultAsync(s => s.CommitteeId == committeeId && s.EndedAt == null);
        if (serving is not null && serving.UserId == userId) return;

        if (serving is not null)
        {
            End(serving, now);
            await SaveRacingAsync(db, "risk_committee_secretaries", committeeId, SeatIndexes, changed);
        }

        db.RiskCommitteeSecretaries.Add(new RiskCommitteeSecretary
        {
            CommitteeId = committeeId, UserId = userId, AppointedAt = now, AppointedById = actingUserId,
            IsServing = true, CreatedAt = now
        });
        await SaveRacingAsync(db, "risk_committee_secretaries", committeeId, SeatIndexes, changed);

        Logger.Information("User {Secretary} appointed secretary of risk committee {Committee} by user {User}" +
                           " (replacing {Previous})", userId, committeeId, actingUserId, serving?.UserId);
    }

    public async Task<RiskCommitteeSecretaryStateDto> EndAsync(int committeeId, int actingUserId)
    {
        await using (var db = DalService.GetContext())
        {
            db.UserId = actingUserId;
            await RequireCommitteeAsync(db, committeeId);

            var serving = await db.RiskCommitteeSecretaries
                              .FirstOrDefaultAsync(s => s.CommitteeId == committeeId && s.EndedAt == null)
                          ?? throw new DataNotFoundException("risk_committee_secretaries", committeeId.ToString(Invariant));

            End(serving, Clock());
            await db.SaveChangesAsync();

            Logger.Warning("Secretary designation of user {Secretary} on risk committee {Committee} ENDED by user {User}",
                serving.UserId, committeeId, actingUserId);
        }

        await using var read = DalService.GetContext();
        return await ReadStateAsync(read, committeeId);
    }

    // --- meetings ------------------------------------------------------------------------------------------------

    public async Task<List<RiskCommitteeMeetingDto>> GetMeetingsAsync(int committeeId)
    {
        await using var db = DalService.GetContext();
        await RequireCommitteeAsync(db, committeeId);

        var meetings = await db.RiskCommitteeMeetings.AsNoTracking()
            .Where(m => m.CommitteeId == committeeId)
            .OrderByDescending(m => m.ProposedAt).ThenByDescending(m => m.Id)
            .Take(CommitteeSecretaryLimits.MaxListLimit)
            .ToListAsync();

        return await ToDtosAsync(db, meetings);
    }

    public async Task<RiskCommitteeMeetingDto> GetMeetingAsync(int meetingId)
    {
        await using var db = DalService.GetContext();
        return (await ToDtosAsync(db, [await RequireMeetingAsync(db, meetingId, tracked: false)])).Single();
    }

    public async Task<RiskCommitteeMeetingDto> RequestMeetingAsync(int committeeId, RiskCommitteeMeetingRequest request,
        int actingUserId)
    {
        ArgumentNullException.ThrowIfNull(request);
        var capacity = ValidCapacity(request.ActingCapacity);
        var title = Required(request.Title, CommitteeSecretaryLimits.MaxMeetingTitleLength,
            nameof(RiskCommitteeMeetingRequest.Title), "A meeting needs a title.");
        var agenda = Optional(request.Agenda, CommitteeSecretaryLimits.MaxAgendaLength,
            nameof(RiskCommitteeMeetingRequest.Agenda));
        if (request.ProposedAt is not { } proposed)
            throw new InvalidParameterException(nameof(RiskCommitteeMeetingRequest.ProposedAt),
                "Propose a date for the meeting.");

        var now = Clock();
        int id;

        await using (var db = DalService.GetContext())
        {
            db.UserId = actingUserId;

            RefuseRetired(await RequireCommitteeAsync(db, committeeId));
            await RequireSecretaryActAsync(db, committeeId, actingUserId, capacity, "request a committee meeting");

            var meeting = new RiskCommitteeMeeting
            {
                CommitteeId = committeeId, Title = title, Agenda = agenda, Status = MeetingStatus.Requested,
                ProposedAt = Utc(proposed), RequestedById = actingUserId, ActingCapacity = capacity, CreatedAt = now
            };
            db.RiskCommitteeMeetings.Add(meeting);
            await db.SaveChangesAsync();
            id = meeting.Id;

            Logger.Information("Meeting {Meeting} of risk committee {Committee} requested by user {User} as {Capacity}",
                id, committeeId, actingUserId, capacity);
        }

        return await GetMeetingAsync(id);
    }

    public async Task<RiskCommitteeMeetingDto> UpdateMeetingAsync(int meetingId, RiskCommitteeMeetingUpdateRequest request,
        int actingUserId)
    {
        ArgumentNullException.ThrowIfNull(request);
        var capacity = ValidCapacity(request.ActingCapacity);
        if (request.Action is not { } action || !Enum.IsDefined(action))
            throw new InvalidParameterException(nameof(RiskCommitteeMeetingUpdateRequest.Action),
                "The action is schedule (1), hold (2) or cancel (3).");

        var now = Clock();

        await using (var db = DalService.GetContext())
        {
            db.UserId = actingUserId;

            var meeting = await RequireMeetingAsync(db, meetingId, tracked: true);
            RefuseRetired(meeting.Committee);
            await RequireSecretaryActAsync(db, meeting.CommitteeId, actingUserId, capacity,
                $"{action.ToString().ToLowerInvariant()} a committee meeting");

            var open = meeting.Status is MeetingStatus.Requested or MeetingStatus.Scheduled;
            switch (action)
            {
                case RiskCommitteeMeetingAction.Schedule:
                    if (!open) throw Transition(meeting.Status, MeetingStatus.Scheduled);
                    if (request.ScheduledAt is not { } at)
                        throw new InvalidParameterException(nameof(RiskCommitteeMeetingUpdateRequest.ScheduledAt),
                            "Scheduling needs a date.");
                    meeting.ScheduledAt = Utc(at);
                    meeting.Status = MeetingStatus.Scheduled;
                    break;

                case RiskCommitteeMeetingAction.Hold:
                    if (meeting.Status != MeetingStatus.Scheduled) throw Transition(meeting.Status, MeetingStatus.Held);
                    var held = request.HeldAt is { } h ? Utc(h) : now;
                    if (held > now)
                        throw new InvalidParameterException(nameof(RiskCommitteeMeetingUpdateRequest.HeldAt),
                            "A meeting is held once it took place: the date cannot be in the future.");
                    meeting.HeldAt = held;
                    meeting.Status = MeetingStatus.Held;
                    break;

                default:
                    if (!open) throw Transition(meeting.Status, MeetingStatus.Cancelled);
                    meeting.CancellationReason = Required(request.CancellationReason,
                        CommitteeSecretaryLimits.MaxCancellationReasonLength,
                        nameof(RiskCommitteeMeetingUpdateRequest.CancellationReason), "Say why it is cancelled.");
                    meeting.Status = MeetingStatus.Cancelled;
                    break;
            }

            // Every update changes the version, so a hold and a cancel racing on one meeting collide on the concurrency token:
            // the second write is refused whole and the caller reads the meeting again.
            meeting.UpdatedAt = now;
            meeting.Version++;

            if (BeforeMeetingSaved is { } seam) await seam();

            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException ex)
            {
                Logger.Warning(ex, "Update of meeting {Meeting} by user {User} lost a concurrent write", meetingId,
                    actingUserId);
                throw new DataAlreadyExistsException("local", "risk_committee_meetings", meetingId.ToString(Invariant),
                    "The meeting changed while this was being recorded — another request scheduled, held or cancelled " +
                    "it. Read it again: nothing was changed.");
            }

            Logger.Information("Meeting {Meeting} of risk committee {Committee}: {Action} by user {User} as {Capacity}",
                meetingId, meeting.CommitteeId, action, actingUserId, capacity);
        }

        return await GetMeetingAsync(meetingId);
    }

    // --- minutes (D7) --------------------------------------------------------------------------------------------

    public async Task<List<RiskCommitteeMinutesDto>> GetMinutesAsync(int meetingId)
    {
        await using var db = DalService.GetContext();
        await RequireMeetingAsync(db, meetingId, tracked: false);

        var rows = await db.RiskCommitteeMinutes.AsNoTracking()
            .Where(m => m.MeetingId == meetingId)
            .OrderBy(m => m.RegisteredAt).ThenBy(m => m.Id)
            .Take(CommitteeSecretaryLimits.MaxListLimit)
            .ToListAsync();

        var supersededBy = rows.Where(m => m.SupersedesId != null).ToDictionary(m => m.SupersedesId!.Value, m => m.Id);
        var names = await NamesAsync(db, rows.Select(m => m.RegisteredById));

        return rows.Select(m => new RiskCommitteeMinutesDto
        {
            Id = m.Id, MeetingId = m.MeetingId, Content = m.Content, SupersedesId = m.SupersedesId,
            SupersededById = supersededBy.TryGetValue(m.Id, out var next) ? next : null,
            IsCurrent = !supersededBy.ContainsKey(m.Id), RegisteredById = m.RegisteredById,
            RegisteredByName = m.RegisteredById is { } u ? names.GetValueOrDefault(u) : null,
            ActingCapacity = m.ActingCapacity, RegisteredAt = m.RegisteredAt
        }).ToList();
    }

    public async Task<RiskCommitteeMinutesDto> RegisterMinutesAsync(int meetingId, RiskCommitteeMinutesRequest request,
        int actingUserId)
    {
        ArgumentNullException.ThrowIfNull(request);
        var capacity = ValidCapacity(request.ActingCapacity);
        var content = Required(request.Content, CommitteeSecretaryLimits.MaxMinutesContentLength,
            nameof(RiskCommitteeMinutesRequest.Content), "The minutes have no content.");
        if (request.SupersedesId is <= 0)
            throw new InvalidParameterException(nameof(RiskCommitteeMinutesRequest.SupersedesId),
                "The minutes a correction supersedes is a minutes id.");

        var now = Clock();
        int id;

        await using (var db = DalService.GetContext())
        {
            db.UserId = actingUserId;

            var meeting = await RequireHeldMeetingForActAsync(db, meetingId, actingUserId, capacity,
                "register a meeting's minutes");
            await EnsureNotRecusedFromMeetingAsync(db, meeting, actingUserId);

            if (request.SupersedesId is { } supersedes)
            {
                if (!await db.RiskCommitteeMinutes.AnyAsync(m => m.Id == supersedes && m.MeetingId == meetingId))
                    throw new InvalidParameterException(nameof(RiskCommitteeMinutesRequest.SupersedesId),
                        $"Minutes {supersedes} are not minutes of meeting {meetingId}.");
                if (await db.RiskCommitteeMinutes.AnyAsync(m => m.SupersedesId == supersedes))
                    throw new DataAlreadyExistsException("local", "risk_committee_minutes", supersedes.ToString(Invariant),
                        "Those minutes were already corrected: supersede the version in force.");
            }
            else if (await db.RiskCommitteeMinutes.AnyAsync(m => m.MeetingId == meetingId))
            {
                throw new DataAlreadyExistsException("local", "risk_committee_minutes", meetingId.ToString(Invariant),
                    "This meeting already has minutes: register a correction that supersedes the version in force.");
            }

            // The checks above are read-then-write; the unique indexes on (meeting, is_original) and supersedes_id are
            // what refuse the loser of two registrations racing (409).
            var minutes = new RiskCommitteeMinutes
            {
                MeetingId = meetingId, Content = content, SupersedesId = request.SupersedesId,
                IsOriginal = request.SupersedesId is null ? true : null, RegisteredById = actingUserId,
                ActingCapacity = capacity, RegisteredAt = now, CreatedAt = now
            };
            db.RiskCommitteeMinutes.Add(minutes);
            await SaveRacingAsync(db, "risk_committee_minutes", meetingId, MinutesIndexes,
                "The minutes changed while these were being registered. Read them again.");
            id = minutes.Id;

            Logger.Information("Minutes {Minutes} of meeting {Meeting} registered by user {User} as {Capacity}" +
                               " (supersedes {Supersedes})", id, meetingId, actingUserId, capacity, request.SupersedesId);
        }

        return (await GetMinutesAsync(meetingId)).Single(m => m.Id == id);
    }

    // --- resolutions (D4, D6, D7) --------------------------------------------------------------------------------

    public async Task<List<RiskCommitteeResolutionDto>> GetResolutionsAsync(int meetingId)
    {
        await using var db = DalService.GetContext();
        await RequireMeetingAsync(db, meetingId, tracked: false);

        // The scope filter already hides a resolution about a risk the reader cannot see.
        var rows = await db.RiskCommitteeResolutions.AsNoTracking()
            .Where(r => r.MeetingId == meetingId)
            .OrderBy(r => r.RegisteredAt).ThenBy(r => r.Id)
            .Take(CommitteeSecretaryLimits.MaxListLimit)
            .ToListAsync();

        return await ToDtosAsync(db, rows);
    }

    public async Task<RiskCommitteeResolutionDto> RegisterResolutionAsync(int meetingId,
        RiskCommitteeResolutionRequest request, int actingUserId)
    {
        ArgumentNullException.ThrowIfNull(request);
        var capacity = ValidCapacity(request.ActingCapacity);
        if (request.Kind is not { } kind || !Enum.IsDefined(kind))
            throw new InvalidParameterException(nameof(RiskCommitteeResolutionRequest.Kind),
                "The resolution is a deliberation (1), recommendation (2), directive (3) or acknowledgement (4).");
        var text = Required(request.Text, CommitteeSecretaryLimits.MaxResolutionTextLength,
            nameof(RiskCommitteeResolutionRequest.Text), "A resolution needs its text.");
        if (request.RiskId is <= 0)
            throw new InvalidParameterException(nameof(RiskCommitteeResolutionRequest.RiskId), "The risk is a risk id.");
        if (request.DecisionId is <= 0)
            throw new InvalidParameterException(nameof(RiskCommitteeResolutionRequest.DecisionId),
                "The decision is a committee decision id.");

        var now = Clock();
        RiskCommitteeResolution resolution;

        await using (var db = DalService.GetContext())
        {
            db.UserId = actingUserId;

            var meeting = await RequireHeldMeetingForActAsync(db, meetingId, actingUserId, capacity,
                "register a committee resolution");

            var riskId = request.RiskId;
            if (request.DecisionId is { } decisionId)
            {
                // Read-only (D4): the decision is referenced, never touched — its status and votes stay the members'.
                var decision = await db.RiskCommitteeDecisions.AsNoTracking().FirstOrDefaultAsync(d => d.Id == decisionId)
                               ?? throw new DataNotFoundException("risk_committee_decisions", decisionId.ToString(Invariant));
                if (decision.CommitteeId != meeting.CommitteeId)
                    throw new InvalidParameterException(nameof(RiskCommitteeResolutionRequest.DecisionId),
                        "That decision is before another committee.");
                if (riskId is { } named && named != decision.RiskId)
                    throw new InvalidParameterException(nameof(RiskCommitteeResolutionRequest.RiskId),
                        "The risk is not the one the decision is about.");
                riskId = decision.RiskId;
            }

            if (riskId is { } id)
            {
                var risk = await db.Risks.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id)
                           ?? throw new DataNotFoundException("risks", id.ToString(Invariant));

                if (meeting.Committee.EntityId is { } entity && entity != risk.EntityId)
                    throw new RuleBrokenException("This committee decides the risks of another business entity.",
                        RiskCommitteesService.EntityMismatchRule);

                RefuseIfRecused(risk, actingUserId, meetingId);
                await EnsureMinutesInForceNotRecusedAsync(db, meetingId, risk);
            }

            resolution = new RiskCommitteeResolution
            {
                MeetingId = meetingId, RiskId = riskId, DecisionId = request.DecisionId, Kind = kind, Text = text,
                RegisteredById = actingUserId, ActingCapacity = capacity, RegisteredAt = now, CreatedAt = now
            };
            db.RiskCommitteeResolutions.Add(resolution);
            await db.SaveChangesAsync();

            Logger.Information("Resolution {Resolution} ({Kind}) of meeting {Meeting} registered by user {User} as " +
                               "{Capacity}, risk {Risk}, decision {Decision}", resolution.Id, kind, meetingId,
                actingUserId, capacity, riskId, request.DecisionId);
        }

        await using var read = DalService.GetContext();
        return (await ToDtosAsync(read, [resolution])).Single();
    }

    // --- the rules -----------------------------------------------------------------------------------------------

    /// <summary>
    /// D8 then D5: the caller holds the seat of <paramref name="committeeId"/> now, and acts as the committee. A permission
    /// (or the administrator flag) passes the attribute and still stops here. The third line never acts.
    /// </summary>
    private async Task RequireSecretaryActAsync(AuditableContext db, int committeeId, int userId, ActingCapacity capacity,
        string action)
    {
        if (!await db.RiskCommitteeSecretaries.AnyAsync(s =>
                s.CommitteeId == committeeId && s.UserId == userId && s.EndedAt == null))
        {
            Logger.Warning("Refused '{Action}' on risk committee {Committee} by user {User}: not its serving secretary",
                action, committeeId, userId);
            throw new PermissionInvalidException(NotSecretaryPermission, userId, action);
        }

        if (capacity != ActingCapacity.Committee)
        {
            Logger.Warning("Refused '{Action}' on risk committee {Committee} by user {User}, who declared {Capacity}",
                action, committeeId, userId, capacity);
            throw new RuleBrokenException(
                $"Acting as {capacity} you hold no secretary power — only what that role already gives you. To " +
                $"{action}, act as the committee ({ActingCapacity.Committee}).", CapacityRule);
        }

        await ThirdLineGuard.EnsureNotThirdLineAsync(db, userId, action);
    }

    private async Task<RiskCommitteeMeeting> RequireHeldMeetingForActAsync(AuditableContext db, int meetingId, int userId,
        ActingCapacity capacity, string action)
    {
        var meeting = await RequireMeetingAsync(db, meetingId, tracked: false);
        RefuseRetired(meeting.Committee);
        await RequireSecretaryActAsync(db, meeting.CommitteeId, userId, capacity, action);

        if (meeting.Status != MeetingStatus.Held)
            throw new RuleBrokenException(
                $"Meeting {meetingId} is {meeting.Status.ToString().ToLowerInvariant()}: minutes and resolutions are " +
                "registered once it was held.", MeetingNotHeldRule);

        return meeting;
    }

    /// <summary>
    /// D6 for minutes: they are about every risk the meeting dealt with — <see cref="MeetingRiskIdsAsync"/>, which does not
    /// wait for a resolution, so minutes registered first are checked too. Read without the scope filter (a conflict of
    /// interest does not disappear outside the secretary's scope), and only the three people columns.
    /// </summary>
    private async Task EnsureNotRecusedFromMeetingAsync(AuditableContext db, RiskCommitteeMeeting meeting, int userId)
    {
        var riskIds = await MeetingRiskIdsAsync(db, meeting, Clock());
        if (riskIds.Count == 0) return;

        var risks = await db.Risks.IgnoreQueryFilters().AsNoTracking()
            .Where(r => riskIds.Contains(r.Id))
            .Select(r => new Risk { Id = r.Id, SubmittedBy = r.SubmittedBy, Owner = r.Owner, Manager = r.Manager })
            .ToListAsync();

        foreach (var risk in risks.OrderBy(r => r.Id)) RefuseIfRecused(risk, userId, meeting.Id);
    }

    /// <summary>
    /// The risks a held meeting dealt with, as far as the record shows: those of its resolutions, and those whose committee
    /// decision was before the committee on the day it met (opened by the end of that UTC day, not closed before it began).
    /// The day, not the instant: held_at is when the meeting took place, and a decision may be opened or decided around it.
    /// </summary>
    private static async Task<List<int>> MeetingRiskIdsAsync(AuditableContext db, RiskCommitteeMeeting meeting, DateTime now)
    {
        var resolved = await db.RiskCommitteeResolutions.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.MeetingId == meeting.Id && r.RiskId != null)
            .Select(r => r.RiskId!.Value).ToListAsync();

        var day = (meeting.HeldAt ?? now).Date;
        var next = day.AddDays(1);
        var before = await db.RiskCommitteeDecisions.IgnoreQueryFilters().AsNoTracking()
            .Where(d => d.CommitteeId == meeting.CommitteeId && d.OpenedAt < next && (d.ClosedAt == null || d.ClosedAt >= day))
            .Select(d => d.RiskId).ToListAsync();

        return resolved.Concat(before).Distinct().ToList();
    }

    /// <summary>
    /// D6 from the other side: a resolution on a risk makes the meeting's minutes about that risk too, so it is refused while
    /// the minutes in force were registered by someone recused from it. The remedy is a correction of the minutes by the
    /// serving secretary; the superseded version stays as evidence (D7).
    /// </summary>
    private async Task EnsureMinutesInForceNotRecusedAsync(AuditableContext db, int meetingId, Risk risk)
    {
        var minutes = await db.RiskCommitteeMinutes.IgnoreQueryFilters().AsNoTracking()
            .Where(m => m.MeetingId == meetingId)
            .Select(m => new { m.Id, m.SupersedesId, m.RegisteredById }).ToListAsync();
        var superseded = minutes.Where(m => m.SupersedesId != null).Select(m => m.SupersedesId!.Value).ToHashSet();

        var recused = minutes.Where(m => !superseded.Contains(m.Id) && m.RegisteredById is { } author &&
                                         RiskWorkflowService.SegregationConflicts(risk, author).Count > 0)
            .Select(m => (int?)m.Id).FirstOrDefault();
        if (recused is null) return;

        Logger.Warning("Resolution on risk {Risk} refused for meeting {Meeting}: its minutes {Minutes} were registered by " +
                       "someone recused from that risk", risk.Id, meetingId, recused);
        throw new RuleBrokenException(
            $"The minutes in force for meeting {meetingId} were registered by someone who submitted, owns or manages risk " +
            $"{risk.Id}: a resolution on it would make them a record of the verdict on their own risk. Register a " +
            "correction of the minutes first, then the resolution.", RecusedRule);
    }

    /// <summary>D6 — the S50 D9 rule, through the same <see cref="RiskWorkflowService.SegregationConflicts"/>.</summary>
    private void RefuseIfRecused(Risk risk, int userId, int meetingId)
    {
        var conflicts = RiskWorkflowService.SegregationConflicts(risk, userId);
        if (conflicts.Count == 0) return;

        var relation = RiskWorkflowService.DescribeRelation(conflicts);
        Logger.Warning("Secretary {User} recused on meeting {Meeting}: they {Relation} risk {Risk}", userId, meetingId,
            relation, risk.Id);
        throw new RuleBrokenException(
            $"You cannot record the committee's verdict on risk {risk.Id} because you {relation}: a secretary is " +
            "recused from their own risk. A committee has one secretary, so an administrator must appoint another to " +
            "register this record.", RecusedRule);
    }

    private static ActingCapacity ValidCapacity(ActingCapacity? capacity)
    {
        if (capacity is not { } value || !Enum.IsDefined(value))
            throw new InvalidParameterException("ActingCapacity",
                "Declare the capacity you act in: committee (1), risk manager (2) or risk analyst (3).");
        return value;
    }

    private static InvalidStateTransitionException Transition(MeetingStatus from, MeetingStatus to) =>
        new(from.ToString(), to.ToString(), from is MeetingStatus.Held or MeetingStatus.Cancelled
            ? $"The meeting is {from.ToString().ToLowerInvariant()}: that is final."
            : "A meeting is held only once it was scheduled.");

    private static void End(RiskCommitteeSecretary designation, DateTime now)
    {
        designation.EndedAt = now;
        designation.IsServing = null;
        designation.UpdatedAt = now;
    }

    private static void RefuseRetired(RiskCommittee committee)
    {
        if (committee.RetiredAt is not null)
            throw new RuleBrokenException(
                $"The committee was retired on {committee.RetiredAt:yyyy-MM-dd}: it has no secretary acts.",
                RiskCommitteesService.RetiredRule);
    }

    /// <summary>
    /// A unique index lost to a concurrent write is a 409 the caller can retry after reading again. Only that: a foreign
    /// key, a CHECK or any other failure is not a race and is not dressed up as one.
    /// </summary>
    private async Task SaveRacingAsync(AuditableContext db, string table, int key, string[] indexes, string message)
    {
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (LostRace(ex, indexes))
        {
            Logger.Warning(ex, "Write to {Table} for {Key} lost a concurrent write", table, key);
            throw new DataAlreadyExistsException("local", table, key.ToString(Invariant), message);
        }
    }

    /// <summary>MariaDB's duplicate-key error (1062) on one of <paramref name="indexes"/>, which it names in the message.</summary>
    internal static bool LostRace(DbUpdateException exception, IEnumerable<string> indexes) =>
        indexes.Any(index => ContinuityService.Mentions(exception, index));

    // --- reading -------------------------------------------------------------------------------------------------

    private static async Task<RiskCommittee> RequireCommitteeAsync(AuditableContext db, int committeeId) =>
        await db.RiskCommittees.AsNoTracking().FirstOrDefaultAsync(c => c.Id == committeeId)
        ?? throw new DataNotFoundException("risk_committees", committeeId.ToString(Invariant));

    private static async Task<RiskCommitteeMeeting> RequireMeetingAsync(AuditableContext db, int meetingId, bool tracked)
    {
        var query = tracked ? db.RiskCommitteeMeetings : db.RiskCommitteeMeetings.AsNoTracking();
        return await query.Include(m => m.Committee).FirstOrDefaultAsync(m => m.Id == meetingId)
               ?? throw new DataNotFoundException("risk_committee_meetings", meetingId.ToString(Invariant));
    }

    private static async Task<RiskCommitteeSecretaryStateDto> ReadStateAsync(AuditableContext db, int committeeId)
    {
        var rows = await db.RiskCommitteeSecretaries.AsNoTracking()
            .Where(s => s.CommitteeId == committeeId)
            .OrderByDescending(s => s.AppointedAt).ThenByDescending(s => s.Id)
            .Take(CommitteeSecretaryLimits.MaxListLimit)
            .ToListAsync();

        var names = await NamesAsync(db, rows.Select(s => s.UserId));
        var history = rows.Select(s => new RiskCommitteeSecretaryDto
        {
            Id = s.Id, CommitteeId = s.CommitteeId, UserId = s.UserId,
            UserName = s.UserId is { } holder ? names.GetValueOrDefault(holder) ?? "" : "",
            AppointedAt = s.AppointedAt, AppointedById = s.AppointedById, EndedAt = s.EndedAt, IsServing = s.EndedAt == null
        }).ToList();

        // A seat whose account was deleted is still serving until an administrator appoints or ends — and has nobody to
        // grant a permission to.
        var current = history.FirstOrDefault(s => s.IsServing);
        if (current?.UserId is { } serving) current.MissingPermissions = await MissingPermissionsAsync(db, serving);

        return new RiskCommitteeSecretaryStateDto { CommitteeId = committeeId, Current = current, History = history };
    }

    /// <summary>The secretary acts' permissions the user holds through neither their role nor a direct grant (D8: both are needed).</summary>
    private static async Task<List<string>> MissingPermissionsAsync(AuditableContext db, int userId)
    {
        var user = await db.Users.AsNoTracking().Where(u => u.Value == userId)
            .Select(u => new { u.Admin, u.RoleId, Keys = u.Permissions.Select(p => p.Key).ToList() })
            .FirstOrDefaultAsync();
        if (user is null) return CommitteeSecretaryPermissions.SecretaryActs.ToList();
        if (user.Admin) return [];

        var held = user.Keys.ToHashSet(StringComparer.Ordinal);
        if (user.RoleId > 0)
            held.UnionWith(await db.Roles.AsNoTracking().Where(r => r.Value == user.RoleId)
                .SelectMany(r => r.Permissions).Select(p => p.Key).ToListAsync());

        return CommitteeSecretaryPermissions.SecretaryActs.Where(k => !held.Contains(k)).ToList();
    }

    private static async Task<Dictionary<int, string>> NamesAsync(AuditableContext db, IEnumerable<int?> userIds)
    {
        var ids = userIds.Where(u => u != null).Select(u => u!.Value).Distinct().ToList();
        if (ids.Count == 0) return [];
        return await db.Users.AsNoTracking().Where(u => ids.Contains(u.Value))
            .Select(u => new { u.Value, u.Name }).ToDictionaryAsync(u => u.Value, u => u.Name);
    }

    private static async Task<List<RiskCommitteeMeetingDto>> ToDtosAsync(AuditableContext db,
        List<RiskCommitteeMeeting> meetings)
    {
        var ids = meetings.Select(m => m.Id).ToList();
        var minutes = await db.RiskCommitteeMinutes.AsNoTracking().Where(m => ids.Contains(m.MeetingId))
            .GroupBy(m => m.MeetingId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count);
        var resolutions = await db.RiskCommitteeResolutions.AsNoTracking().Where(r => ids.Contains(r.MeetingId))
            .GroupBy(r => r.MeetingId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count);
        var names = await NamesAsync(db, meetings.Select(m => m.RequestedById));

        return meetings.Select(m => new RiskCommitteeMeetingDto
        {
            Id = m.Id, CommitteeId = m.CommitteeId, Title = m.Title, Agenda = m.Agenda, Status = m.Status,
            ProposedAt = m.ProposedAt, ScheduledAt = m.ScheduledAt, HeldAt = m.HeldAt, RequestedById = m.RequestedById,
            RequestedByName = m.RequestedById is { } u ? names.GetValueOrDefault(u) : null,
            ActingCapacity = m.ActingCapacity, CancellationReason = m.CancellationReason, CreatedAt = m.CreatedAt,
            UpdatedAt = m.UpdatedAt, MinutesCount = minutes.GetValueOrDefault(m.Id),
            ResolutionsCount = resolutions.GetValueOrDefault(m.Id)
        }).ToList();
    }

    private static async Task<List<RiskCommitteeResolutionDto>> ToDtosAsync(AuditableContext db,
        List<RiskCommitteeResolution> rows)
    {
        var riskIds = rows.Where(r => r.RiskId != null).Select(r => r.RiskId!.Value).Distinct().ToList();
        var subjects = await db.Risks.AsNoTracking().Where(r => riskIds.Contains(r.Id))
            .Select(r => new { r.Id, r.Subject }).ToDictionaryAsync(r => r.Id, r => r.Subject);
        var names = await NamesAsync(db, rows.Select(r => r.RegisteredById));

        return rows.Select(r => new RiskCommitteeResolutionDto
        {
            Id = r.Id, MeetingId = r.MeetingId, RiskId = r.RiskId,
            RiskSubject = r.RiskId is { } risk ? subjects.GetValueOrDefault(risk) : null, DecisionId = r.DecisionId,
            Kind = r.Kind, Text = r.Text, RegisteredById = r.RegisteredById,
            RegisteredByName = r.RegisteredById is { } u ? names.GetValueOrDefault(u) : null,
            ActingCapacity = r.ActingCapacity, RegisteredAt = r.RegisteredAt
        }).ToList();
    }

    // --- input ---------------------------------------------------------------------------------------------------

    private static DateTime Utc(DateTime value) => value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value;

    private static string Required(string? text, int max, string parameter, string missing)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new InvalidParameterException(parameter, missing);

        var trimmed = text.Trim();
        if (trimmed.Length > max) throw new InvalidParameterException(parameter, $"At most {max} characters.");

        return trimmed;
    }

    private static string? Optional(string? text, int max, string parameter)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        var trimmed = text.Trim();
        if (trimmed.Length > max) throw new InvalidParameterException(parameter, $"At most {max} characters.");

        return trimmed;
    }
}
