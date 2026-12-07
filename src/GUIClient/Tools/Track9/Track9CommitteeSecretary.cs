using System;
using System.Collections.Generic;
using System.Linq;
using DAL.Enums;
using Model.Authentication;
using Model.DecisionCycle;

namespace GUIClient.Tools.Track9;

/// <summary>
/// The committee secretary area's headless rules (S65, T491): who may press what, which meeting transitions are open, and
/// what a minutes registration supersedes. Enablement mirrors the API — the server stays the authority for every write —
/// and the acting capacity never gates a button: it is sent as declared, so the server's refusal is what the person sees.
/// </summary>
public static class Track9CommitteeSecretary
{
    /// <summary>Appointing needs <c>committee_secretary_manage</c> (or the Admin claim) on a committee still in office.</summary>
    public static bool CanAppoint(AuthenticatedUserInfo? user, bool committeeRetired) =>
        !committeeRetired && Holds(user, CommitteeSecretaryPermissions.Manage);

    /// <summary>Ending a designation works on a retired committee too; it needs someone serving.</summary>
    public static bool CanEnd(AuthenticatedUserInfo? user, RiskCommitteeSecretaryStateDto? state) =>
        state?.Current is { IsServing: true } && Holds(user, CommitteeSecretaryPermissions.Manage);

    /// <summary>D8: the permission says the verb is allowed, the designation says this person holds the seat.</summary>
    public static bool IsServingSecretary(AuthenticatedUserInfo? user, RiskCommitteeSecretaryStateDto? state) =>
        user?.UserId is { } id && state?.Current is { IsServing: true } current && current.UserId == id;

    /// <summary>A secretary act: the serving secretary, holding <paramref name="permission"/>, on a committee in office.</summary>
    public static bool CanAct(AuthenticatedUserInfo? user, RiskCommitteeSecretaryStateDto? state, bool committeeRetired,
        string permission) =>
        !committeeRetired && IsServingSecretary(user, state) && Holds(user, permission);

    /// <summary>D5: only acting as the committee carries secretary powers; the other capacities carry none.</summary>
    public static bool GrantsSecretaryPowers(ActingCapacity capacity) => capacity == ActingCapacity.Committee;

    /// <summary>The secretary keys the serving secretary still lacks, as <c>GET …/Secretary</c> reports them.</summary>
    public static IReadOnlyList<string> MissingPermissions(RiskCommitteeSecretaryStateDto? state) =>
        state?.Current is { IsServing: true } current ? current.MissingPermissions : [];

    // --- meetings: the transitions RiskCommitteeSecretaryService accepts ----------------------

    public static bool CanSchedule(MeetingStatus status) => status is MeetingStatus.Requested or MeetingStatus.Scheduled;

    public static bool CanHold(MeetingStatus status) => status == MeetingStatus.Scheduled;

    public static bool CanCancel(MeetingStatus status) => status is MeetingStatus.Requested or MeetingStatus.Scheduled;

    /// <summary>Minutes and resolutions are registered once the meeting was held.</summary>
    public static bool TakesRecords(MeetingStatus status) => status == MeetingStatus.Held;

    /// <summary>When it was held: its scheduled time if that has passed, otherwise left to the server (now).</summary>
    public static DateTime? HeldAt(RiskCommitteeMeetingDto meeting, DateTime utcNow) =>
        meeting.ScheduledAt is { } scheduled && AsUtc(scheduled) <= utcNow ? AsUtc(scheduled) : null;

    /// <summary>The server stores UTC and answers it without an offset, so an unspecified kind is UTC, not local.</summary>
    public static DateTime AsUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Local => value.ToUniversalTime(),
        DateTimeKind.Utc => value,
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };

    /// <summary>A stored instant in the reader's local time; empty when there is none.</summary>
    public static string Display(DateTime? value) =>
        value is { } instant
            ? AsUtc(instant).ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)
            : string.Empty;

    /// <summary>A picked local date and time as the UTC instant the server stores; null without a date.</summary>
    public static DateTime? ToUtc(DateTimeOffset? date, TimeSpan? time)
    {
        if (date is not { } day) return null;

        var local = DateTime.SpecifyKind(day.Date + (time ?? TimeSpan.Zero), DateTimeKind.Local);
        return local.ToUniversalTime();
    }

    /// <summary>The request dialog's minimum: a title within bounds and a proposed date (the server checks it again).</summary>
    public static bool IsMeetingRequestComplete(string? title, DateTimeOffset? proposedDate) =>
        !string.IsNullOrWhiteSpace(title)
        && title.Trim().Length <= CommitteeSecretaryLimits.MaxMeetingTitleLength
        && proposedDate is not null;

    public static RiskCommitteeMeetingRequest MeetingRequest(string title, string? agenda, DateTimeOffset? date,
        TimeSpan? time, ActingCapacity capacity) => new()
    {
        Title = title.Trim(),
        Agenda = string.IsNullOrWhiteSpace(agenda) ? null : agenda.Trim(),
        ProposedAt = ToUtc(date, time),
        ActingCapacity = capacity
    };

    // --- minutes: insert-only (D7) -------------------------------------------------------------

    /// <summary>The version nothing supersedes yet — what a correction must name.</summary>
    public static RiskCommitteeMinutesDto? VersionInForce(IEnumerable<RiskCommitteeMinutesDto> history) =>
        history.Where(m => m.IsCurrent).OrderBy(m => m.RegisteredAt).ThenBy(m => m.Id).LastOrDefault();

    /// <summary>The first minutes of a meeting: only while it has none.</summary>
    public static bool CanRegisterOriginal(IReadOnlyCollection<RiskCommitteeMinutesDto> history) => history.Count == 0;

    /// <summary>A correction: only once a version is in force, which it then supersedes.</summary>
    public static bool CanRegisterCorrection(IReadOnlyCollection<RiskCommitteeMinutesDto> history) =>
        VersionInForce(history) is not null;

    /// <summary>
    /// The registration to send. A correction names the version in force as <c>supersedesId</c>; an original names nothing.
    /// There is deliberately no request that changes an existing version.
    /// </summary>
    public static RiskCommitteeMinutesRequest MinutesRequest(string content, bool correction,
        IReadOnlyCollection<RiskCommitteeMinutesDto> history, ActingCapacity capacity) => new()
    {
        Content = content,
        SupersedesId = correction ? VersionInForce(history)?.Id : null,
        ActingCapacity = capacity
    };

    public static RiskCommitteeResolutionRequest ResolutionRequest(ResolutionKind kind, string text, int? riskId,
        int? decisionId, ActingCapacity capacity) => new()
    {
        Kind = kind,
        Text = text,
        // Both as picked: a decision about another risk is the server's to refuse, never silently dropped here.
        RiskId = riskId,
        DecisionId = decisionId,
        ActingCapacity = capacity
    };

    // --- the resource keys of the enum labels ---------------------------------------------------

    public static string MeetingStatusKey(MeetingStatus status) => $"Track9{nameof(MeetingStatus)}{status}";

    public static string ActingCapacityKey(ActingCapacity capacity) => $"Track9{nameof(ActingCapacity)}{capacity}";

    public static string ResolutionKindKey(ResolutionKind kind) => $"Track9{nameof(ResolutionKind)}{kind}";

    // --- the user ------------------------------------------------------------------------------

    /// <summary>
    /// <c>[PermissionAuthorize]</c> admits the Admin claim or the key; the third line writes nothing, administrators
    /// included (<c>ThirdLineReadOnlyRequirement</c>).
    /// </summary>
    private static bool Holds(AuthenticatedUserInfo? user, string permission) =>
        user is not null
        && !Track9MonitoringPermissions.IsThirdLine(user)
        && (AdminRoleClaim.IsHeldBy(user) || user.UserPermissions?.Contains(permission) == true);
}
