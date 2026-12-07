using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Enums;
using GUIClient.Tools.Track9;
using GUIClient.ViewModels.Dialogs;
using GUIClient.ViewModels.Dialogs.Parameters;
using GUIClient.ViewModels.Dialogs.Results;
using Model.DecisionCycle;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.ViewModels.Track9;

/// <summary>One designation of the committee's secretary, serving or ended (S65 D2).</summary>
public sealed class SecretaryDesignationRow(RiskCommitteeSecretaryDto item, string stateLabel)
{
    public RiskCommitteeSecretaryDto Item { get; } = item;
    public string UserName => Item.UserName;
    public string AppointedAt { get; } = Track9CommitteeSecretary.Display(item.AppointedAt);
    public string EndedAt { get; } = Track9CommitteeSecretary.Display(item.EndedAt);
    public string StateLabel { get; } = stateLabel;
}

public sealed class CommitteeMeetingRow(RiskCommitteeMeetingDto item, string statusLabel, string capacityLabel)
{
    public RiskCommitteeMeetingDto Item { get; } = item;
    public int Id => Item.Id;
    public string Title => Item.Title;
    public string Agenda => Item.Agenda ?? string.Empty;
    public MeetingStatus Status => Item.Status;
    public string StatusLabel { get; } = statusLabel;
    public string CapacityLabel { get; } = capacityLabel;
    public string ProposedAt { get; } = Track9CommitteeSecretary.Display(item.ProposedAt);
    public string ScheduledAt { get; } = Track9CommitteeSecretary.Display(item.ScheduledAt);
    public string HeldAt { get; } = Track9CommitteeSecretary.Display(item.HeldAt);
    public string RequestedBy => Item.RequestedByName ?? string.Empty;
    public string CancellationReason => Item.CancellationReason ?? string.Empty;
    public int MinutesCount => Item.MinutesCount;
    public int ResolutionsCount => Item.ResolutionsCount;
}

/// <summary>A version of a meeting's minutes. Read-only: a correction is a new version (D7).</summary>
public sealed class CommitteeMinutesRow(RiskCommitteeMinutesDto item, string stateLabel, string capacityLabel)
{
    public RiskCommitteeMinutesDto Item { get; } = item;
    public int Id => Item.Id;
    public string Version => $"#{Item.Id}";
    public string Supersedes => Item.SupersedesId is { } id ? $"#{id}" : string.Empty;
    public bool IsCurrent => Item.IsCurrent;
    public string StateLabel { get; } = stateLabel;
    public string CapacityLabel { get; } = capacityLabel;
    public string RegisteredAt { get; } = Track9CommitteeSecretary.Display(item.RegisteredAt);
    public string RegisteredBy => Item.RegisteredByName ?? string.Empty;
    public string Content => Item.Content;
}

public sealed class CommitteeResolutionRow(RiskCommitteeResolutionDto item, string kindLabel, string capacityLabel)
{
    public RiskCommitteeResolutionDto Item { get; } = item;
    public int Id => Item.Id;
    public string KindLabel { get; } = kindLabel;
    public string CapacityLabel { get; } = capacityLabel;
    public string Risk => Item.RiskId is { } id ? $"#{id} {Item.RiskSubject}".TrimEnd() : string.Empty;
    public string Decision => Item.DecisionId is { } id ? $"#{id}" : string.Empty;
    public string Text => Item.Text;
    public string RegisteredAt { get; } = Track9CommitteeSecretary.Display(item.RegisteredAt);
    public string RegisteredBy => Item.RegisteredByName ?? string.Empty;
}

/// <summary>
/// The "Committee secretary" area of the risk-committee screen (S65, T491): the designation, the meetings, and each held
/// meeting's minutes and resolutions, with the acting capacity declared on every secretary act. Insert-only (D7): there is
/// no edit path — a correction registers a new version superseding the one in force. A refusal is kept on screen.
/// </summary>
public sealed class CommitteeSecretaryViewModel : ViewModelBase
{
    private readonly ICommitteeSecretaryService _secretary = GetService<ICommitteeSecretaryService>();
    private readonly IDecisionCycleService _decisions = GetService<IDecisionCycleService>();
    private readonly IDialogService _dialogs = GetService<IDialogService>();
    private readonly Track9MonitoringLoadGate _committeeGate = new();
    private readonly Track9MonitoringLoadGate _meetingGate = new();
    private int? _committeeId;
    private string _committeeName = string.Empty;
    private bool _committeeRetired;
    private RiskCommitteeSecretaryStateDto? _state;
    private List<RiskCommitteeMinutesDto> _minutes = [];
    private CommitteeMeetingRow? _selectedMeeting;
    private CommitteeMinutesRow? _selectedMinutes;
    private Track9Choice<ActingCapacity>? _selectedCapacity;
    private Track9LookupItem? _selectedAppointee;
    private Track9Choice<ResolutionKind>? _resolutionKind;
    private Track9LookupItem? _resolutionRisk;
    private Track9LookupItem? _resolutionDecision;
    private DateTimeOffset? _meetingDate = DateTimeOffset.Now.Date.AddDays(7);
    private TimeSpan? _meetingTime = new(14, 0, 0);
    private string _cancellationReason = string.Empty;
    private string _minutesDraft = string.Empty;
    private string _resolutionText = string.Empty;
    private string _loadError = string.Empty;
    private string _refusal = string.Empty;

    public string StrTitle { get; } = Localizer["Track9CommitteeSecretary"];
    public string StrNoCommittee { get; } = Localizer["Track9SecretaryNoCommittee"];
    public string StrCurrent { get; } = Localizer["Track9SecretaryCurrent"];
    public string StrUser { get; } = Localizer["Track9SecretaryUser"];
    public string StrAppoint { get; } = Localizer["Track9SecretaryAppoint"];
    public string StrEnd { get; } = Localizer["Track9SecretaryEnd"];
    public string StrHistory { get; } = Localizer["Track9SecretaryHistory"];
    public string StrAppointedAt { get; } = Localizer["Track9SecretaryAppointedAt"];
    public string StrEndedAt { get; } = Localizer["Track9SecretaryEndedAt"];
    public string StrState { get; } = Localizer["Status"];
    public string StrActingCapacity { get; } = Localizer["Track9SecretaryActingCapacity"];
    public string StrCapacityHint { get; } = Localizer["Track9SecretaryCapacityHint"];
    public string StrOnlySecretaryActs { get; } = Localizer["Track9SecretaryOnlySecretaryActs"];
    public string StrMeetings { get; } = Localizer["Track9SecretaryMeetings"];
    public string StrRequestMeeting { get; } = Localizer["Track9SecretaryRequestMeeting"];
    public string StrMeetingTitle { get; } = Localizer["Track9SecretaryMeetingTitle"];
    public string StrAgenda { get; } = Localizer["Track9SecretaryAgenda"];
    public string StrStatus { get; } = Localizer["Status"];
    public string StrProposedAt { get; } = Localizer["Track9SecretaryProposedAt"];
    public string StrScheduledAt { get; } = Localizer["Track9SecretaryScheduledAt"];
    public string StrHeldAt { get; } = Localizer["Track9SecretaryHeldAt"];
    public string StrRequestedBy { get; } = Localizer["Track9SecretaryRequestedBy"];
    public string StrMeetingDate { get; } = Localizer["Track9SecretaryMeetingDate"];
    public string StrTime { get; } = Localizer["Track9SecretaryMeetingTime"];
    public string StrSchedule { get; } = Localizer["Track9SecretarySchedule"];
    public string StrHold { get; } = Localizer["Track9SecretaryHold"];
    public string StrCancelMeeting { get; } = Localizer["Track9SecretaryCancelMeeting"];
    public string StrCancellationReason { get; } = Localizer["Track9SecretaryCancellationReason"];
    public string StrRecordsNeedHeld { get; } = Localizer["Track9SecretaryRecordsNeedHeld"];
    public string StrMinutes { get; } = Localizer["Track9SecretaryMinutes"];
    public string StrInsertOnly { get; } = Localizer["Track9SecretaryInsertOnly"];
    public string StrVersion { get; } = Localizer["Track9SecretaryVersion"];
    public string StrSupersedes { get; } = Localizer["Track9SecretarySupersedes"];
    public string StrRegisteredAt { get; } = Localizer["Track9SecretaryRegisteredAt"];
    public string StrRegisteredBy { get; } = Localizer["Track9SecretaryRegisteredBy"];
    public string StrContent { get; } = Localizer["Track9SecretaryContent"];
    public string StrNewMinutes { get; } = Localizer["Track9SecretaryNewMinutes"];
    public string StrRegisterMinutes { get; } = Localizer["Track9SecretaryRegisterMinutes"];
    public string StrRegisterCorrection { get; } = Localizer["Track9SecretaryRegisterCorrection"];
    public string StrResolutions { get; } = Localizer["Track9SecretaryResolutions"];
    public string StrResolutionNote { get; } = Localizer["Track9SecretaryResolutionNote"];
    public string StrKind { get; } = Localizer["Track9SecretaryResolutionKind"];
    public string StrRisk { get; } = Localizer["Track9SecretaryRisk"];
    public string StrDecision { get; } = Localizer["Track9SecretaryDecision"];
    public string StrText { get; } = Localizer["Track9SecretaryText"];
    public string StrRegisterResolution { get; } = Localizer["Track9SecretaryRegisterResolution"];

    public ObservableCollection<Track9Choice<ActingCapacity>> CapacityChoices { get; } =
        new(Enum.GetValues<ActingCapacity>().Select(capacity =>
            new Track9Choice<ActingCapacity>(capacity, Localizer[Track9CommitteeSecretary.ActingCapacityKey(capacity)])));

    public ObservableCollection<Track9Choice<ResolutionKind>> ResolutionKinds { get; } =
        new(Enum.GetValues<ResolutionKind>().Select(kind =>
            new Track9Choice<ResolutionKind>(kind, Localizer[Track9CommitteeSecretary.ResolutionKindKey(kind)])));

    public ObservableCollection<Track9LookupItem> AppointeeChoices { get; } = [];
    public ObservableCollection<Track9LookupItem> RiskChoices { get; } = [];
    public ObservableCollection<Track9LookupItem> DecisionChoices { get; } = [];
    public ObservableCollection<SecretaryDesignationRow> Designations { get; } = [];
    public ObservableCollection<CommitteeMeetingRow> Meetings { get; } = [];
    public ObservableCollection<CommitteeMinutesRow> MinutesHistory { get; } = [];
    public ObservableCollection<CommitteeResolutionRow> Resolutions { get; } = [];

    public bool HasCommittee => _committeeId is not null;
    public bool HasNoCommittee => !HasCommittee;

    public string CurrentSecretary => _state?.Current is { IsServing: true } current
        ? string.Format(Localizer["Track9SecretaryServingSince"], current.UserName,
            Track9CommitteeSecretary.Display(current.AppointedAt))
        : Localizer["Track9SecretaryNone"];

    /// <summary>The secretary keys the serving secretary does not hold yet; appointing grants none of them.</summary>
    public string MissingPermissionsNote
    {
        get
        {
            var missing = Track9CommitteeSecretary.MissingPermissions(_state);
            return missing.Count == 0
                ? string.Empty
                : string.Format(Localizer["Track9SecretaryMissingPermissions"], string.Join(", ", missing));
        }
    }

    public bool HasMissingPermissions => Track9CommitteeSecretary.MissingPermissions(_state).Count > 0;

    public Track9LookupItem? SelectedAppointee
    {
        get => _selectedAppointee;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedAppointee, value);
            this.RaisePropertyChanged(nameof(IsAppointEnabled));
        }
    }

    public Track9Choice<ActingCapacity>? SelectedCapacity
    {
        get => _selectedCapacity;
        set
        {
            // The ComboBox writes null when it cannot resolve the value; that never clears a declared capacity.
            if (value is null && _selectedCapacity is not null) return;
            this.RaiseAndSetIfChanged(ref _selectedCapacity, value);
            this.RaisePropertyChanged(nameof(IsCapacityWithoutPowers));
        }
    }

    /// <summary>A visible note, never a block: the server decides, and its refusal is kept on screen.</summary>
    public bool IsCapacityWithoutPowers =>
        SelectedCapacity is { } capacity && !Track9CommitteeSecretary.GrantsSecretaryPowers(capacity.Value);

    public CommitteeMeetingRow? SelectedMeeting
    {
        get => _selectedMeeting;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedMeeting, value);
            _minutes = [];
            MinutesHistory.Clear();
            Resolutions.Clear();
            SelectedMinutes = null;
            RaiseEnablement();
            if (value is null) _meetingGate.DiscardOutstanding();
            else _ = LoadMeetingAsync(value.Id);
        }
    }

    public CommitteeMinutesRow? SelectedMinutes
    {
        get => _selectedMinutes;
        set => this.RaiseAndSetIfChanged(ref _selectedMinutes, value);
    }

    public DateTimeOffset? MeetingDate
    {
        get => _meetingDate;
        set
        {
            this.RaiseAndSetIfChanged(ref _meetingDate, value);
            this.RaisePropertyChanged(nameof(IsScheduleEnabled));
        }
    }

    public TimeSpan? MeetingTime
    {
        get => _meetingTime;
        set => this.RaiseAndSetIfChanged(ref _meetingTime, value);
    }

    public string CancellationReason
    {
        get => _cancellationReason;
        set
        {
            this.RaiseAndSetIfChanged(ref _cancellationReason, value);
            this.RaisePropertyChanged(nameof(IsCancelMeetingEnabled));
        }
    }

    public string MinutesDraft
    {
        get => _minutesDraft;
        set
        {
            this.RaiseAndSetIfChanged(ref _minutesDraft, value);
            this.RaisePropertyChanged(nameof(IsRegisterMinutesEnabled));
            this.RaisePropertyChanged(nameof(IsRegisterCorrectionEnabled));
        }
    }

    public Track9Choice<ResolutionKind>? SelectedResolutionKind
    {
        get => _resolutionKind;
        set
        {
            this.RaiseAndSetIfChanged(ref _resolutionKind, value);
            this.RaisePropertyChanged(nameof(IsRegisterResolutionEnabled));
        }
    }

    public Track9LookupItem? SelectedResolutionRisk
    {
        get => _resolutionRisk;
        set => this.RaiseAndSetIfChanged(ref _resolutionRisk, value);
    }

    public Track9LookupItem? SelectedResolutionDecision
    {
        get => _resolutionDecision;
        set => this.RaiseAndSetIfChanged(ref _resolutionDecision, value);
    }

    public string ResolutionText
    {
        get => _resolutionText;
        set
        {
            this.RaiseAndSetIfChanged(ref _resolutionText, value);
            this.RaisePropertyChanged(nameof(IsRegisterResolutionEnabled));
        }
    }

    public string LoadError
    {
        get => _loadError;
        private set
        {
            this.RaiseAndSetIfChanged(ref _loadError, value);
            this.RaisePropertyChanged(nameof(HasLoadError));
        }
    }

    public bool HasLoadError => !string.IsNullOrWhiteSpace(LoadError);

    /// <summary>The server's sentence for the last refused act, kept until the next act succeeds.</summary>
    public string Refusal
    {
        get => _refusal;
        private set
        {
            this.RaiseAndSetIfChanged(ref _refusal, value);
            this.RaisePropertyChanged(nameof(HasRefusal));
        }
    }

    public bool HasRefusal => !string.IsNullOrWhiteSpace(Refusal);

    // --- enablement: a mirror of the API (D8 and the permission); the server decides -------------

    private Model.Authentication.AuthenticatedUserInfo? User => AuthenticationService.AuthenticatedUserInfo;

    private bool CanAct(string permission) =>
        HasCommittee && Track9CommitteeSecretary.CanAct(User, _state, _committeeRetired, permission);

    public bool IsServingSecretary => Track9CommitteeSecretary.IsServingSecretary(User, _state);

    public bool ShowsOnlySecretaryActs => HasCommittee && !IsServingSecretary;

    public bool IsAppointEnabled => HasCommittee && SelectedAppointee?.Id is not null
                                                 && Track9CommitteeSecretary.CanAppoint(User, _committeeRetired);

    public bool IsEndEnabled => HasCommittee && Track9CommitteeSecretary.CanEnd(User, _state);

    public bool IsRequestMeetingEnabled => CanAct(CommitteeSecretaryPermissions.MeetingRequest);

    public bool IsScheduleEnabled => SelectedMeeting is { } meeting && MeetingDate is not null
                                     && Track9CommitteeSecretary.CanSchedule(meeting.Status)
                                     && CanAct(CommitteeSecretaryPermissions.MeetingRequest);

    public bool IsHoldEnabled => SelectedMeeting is { } meeting && Track9CommitteeSecretary.CanHold(meeting.Status)
                                 && CanAct(CommitteeSecretaryPermissions.MeetingRequest);

    public bool IsCancelMeetingEnabled => SelectedMeeting is { } meeting && !string.IsNullOrWhiteSpace(CancellationReason)
                                          && Track9CommitteeSecretary.CanCancel(meeting.Status)
                                          && CanAct(CommitteeSecretaryPermissions.MeetingRequest);

    public bool TakesRecords => SelectedMeeting is { } meeting && Track9CommitteeSecretary.TakesRecords(meeting.Status);

    public bool ShowsRecordsNeedHeld => SelectedMeeting is not null && !TakesRecords;

    public bool IsRegisterMinutesEnabled => TakesRecords && !string.IsNullOrWhiteSpace(MinutesDraft)
                                            && Track9CommitteeSecretary.CanRegisterOriginal(_minutes)
                                            && CanAct(CommitteeSecretaryPermissions.MinutesRegister);

    public bool IsRegisterCorrectionEnabled => TakesRecords && !string.IsNullOrWhiteSpace(MinutesDraft)
                                               && Track9CommitteeSecretary.CanRegisterCorrection(_minutes)
                                               && CanAct(CommitteeSecretaryPermissions.MinutesRegister);

    public bool IsRegisterResolutionEnabled => TakesRecords && SelectedResolutionKind is not null
                                               && !string.IsNullOrWhiteSpace(ResolutionText)
                                               && CanAct(CommitteeSecretaryPermissions.ResolutionRegister);

    public ReactiveCommand<RxVoid, RxVoid> BtAppointClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtEndClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtRequestMeetingClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtScheduleClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtHoldClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtCancelMeetingClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtRegisterMinutesClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtRegisterCorrectionClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtRegisterResolutionClicked { get; }

    public CommitteeSecretaryViewModel()
    {
        _selectedCapacity = CapacityChoices.First(c => c.Value == ActingCapacity.Committee);
        _resolutionKind = ResolutionKinds.First();
        BtAppointClicked = ReactiveCommand.CreateFromTask(AppointAsync);
        BtEndClicked = ReactiveCommand.CreateFromTask(EndAsync);
        BtRequestMeetingClicked = ReactiveCommand.CreateFromTask(RequestMeetingAsync);
        BtScheduleClicked = ReactiveCommand.CreateFromTask(ScheduleAsync);
        BtHoldClicked = ReactiveCommand.CreateFromTask(HoldAsync);
        BtCancelMeetingClicked = ReactiveCommand.CreateFromTask(CancelMeetingAsync);
        BtRegisterMinutesClicked = ReactiveCommand.CreateFromTask(() => RegisterMinutesAsync(correction: false));
        BtRegisterCorrectionClicked = ReactiveCommand.CreateFromTask(() => RegisterMinutesAsync(correction: true));
        BtRegisterResolutionClicked = ReactiveCommand.CreateFromTask(RegisterResolutionAsync);
    }

    /// <summary>The users and risks the parent screen already loaded, for the appointment and resolution pickers.</summary>
    public void UseLookups(IEnumerable<Track9LookupItem> users, IEnumerable<Track9LookupItem> risks)
    {
        var appointee = SelectedAppointee?.Id;
        Replace(AppointeeChoices, users);
        SelectedAppointee = AppointeeChoices.FirstOrDefault(x => x.Id == appointee);

        var risk = SelectedResolutionRisk?.Id;
        Replace(RiskChoices, [new Track9LookupItem(null, Localizer["Track9SecretaryNoRisk"]), .. risks]);
        SelectedResolutionRisk = RiskChoices.FirstOrDefault(x => x.Id == risk) ?? RiskChoices[0];
    }

    /// <summary>Points the area at <paramref name="committee"/> (or at nothing) and reads its secretary and meetings.</summary>
    public Task ShowCommitteeAsync(RiskCommitteeDto? committee)
    {
        var changed = committee?.Id != _committeeId;
        _committeeId = committee?.Id;
        _committeeName = committee?.Name ?? string.Empty;
        _committeeRetired = committee?.RetiredAt is not null;
        if (changed)
        {
            Refusal = string.Empty;
            _state = null;
            Designations.Clear();
            Meetings.Clear();
            DecisionChoices.Clear();
            SelectedMeeting = null;
        }

        RaiseState();
        if (committee is null)
        {
            _committeeGate.DiscardOutstanding();
            LoadError = string.Empty;
            return Task.CompletedTask;
        }

        return LoadCommitteeAsync(committee.Id);
    }

    private async Task LoadCommitteeAsync(int committeeId)
    {
        var token = _committeeGate.Begin();
        try
        {
            await WithBusyAsync(async () =>
            {
                var stateTask = _secretary.GetSecretaryAsync(committeeId);
                var meetingsTask = _secretary.GetMeetingsAsync(committeeId);
                await Task.WhenAll(stateTask, meetingsTask);
                if (!_committeeGate.IsCurrent(token)) return;

                ApplyState(await stateTask);
                var selected = SelectedMeeting?.Id;
                Replace(Meetings, (await meetingsTask).Select(MeetingRow));
                LoadError = string.Empty;
                SelectedMeeting = Meetings.FirstOrDefault(x => x.Id == selected);
            });
        }
        catch (Exception ex)
        {
            if (!_committeeGate.IsCurrent(token)) return;
            Logger.Error(ex, "Error loading the secretary of risk committee {Committee}", committeeId);
            LoadError = ExplainError(ex);
            return;
        }

        await LoadDecisionsAsync(committeeId, token);
    }

    /// <summary>The decisions a resolution may refer to. Optional: without them a resolution names no decision.</summary>
    private async Task LoadDecisionsAsync(int committeeId, long token)
    {
        var none = new Track9LookupItem(null, Localizer["Track9SecretaryNoDecision"]);
        try
        {
            var decisions = await _decisions.GetCommitteeDecisionsAsync(committeeId);
            if (!_committeeGate.IsCurrent(token)) return;
            Replace(DecisionChoices, [none, .. decisions.Select(d => new Track9LookupItem(d.Id, $"#{d.Id} {d.RiskSubject}"))]);
        }
        catch (Exception ex)
        {
            if (!_committeeGate.IsCurrent(token)) return;
            Logger.Warning(ex, "The decisions of risk committee {Committee} could not be read", committeeId);
            Replace(DecisionChoices, [none]);
        }

        SelectedResolutionDecision = DecisionChoices[0];
    }

    private async Task LoadMeetingAsync(int meetingId)
    {
        var token = _meetingGate.Begin();
        try
        {
            var minutesTask = _secretary.GetMinutesAsync(meetingId);
            var resolutionsTask = _secretary.GetResolutionsAsync(meetingId);
            await Task.WhenAll(minutesTask, resolutionsTask);
            if (!_meetingGate.IsCurrent(token)) return;

            _minutes = await minutesTask;
            Replace(MinutesHistory, _minutes.Select(MinutesRow));
            Replace(Resolutions, (await resolutionsTask).Select(ResolutionRow));
            SelectedMinutes = MinutesHistory.LastOrDefault(x => x.IsCurrent);
            RaiseEnablement();
        }
        catch (Exception ex)
        {
            if (!_meetingGate.IsCurrent(token)) return;
            Logger.Error(ex, "Error loading the records of committee meeting {Meeting}", meetingId);
            LoadError = ExplainError(ex);
        }
    }

    // --- the acts -----------------------------------------------------------------------------

    private ActingCapacity Capacity => SelectedCapacity?.Value ?? ActingCapacity.Committee;

    private Task AppointAsync() => !IsAppointEnabled || _committeeId is not { } committee
                                   || SelectedAppointee?.Id is not { } user
        ? Task.CompletedTask
        : ActAsync(Localizer["Track9SecretaryAppointed"], async () =>
            ApplyState(await _secretary.AppointSecretaryAsync(committee, user)));

    private Task EndAsync() => !IsEndEnabled || _committeeId is not { } committee
        ? Task.CompletedTask
        : ActAsync(Localizer["Track9SecretaryDesignationEnded"], async () =>
            ApplyState(await _secretary.EndSecretaryAsync(committee)));

    private async Task RequestMeetingAsync()
    {
        if (!IsRequestMeetingEnabled || _committeeId is not { } committee) return;

        var result = await _dialogs.ShowDialogAsync<RequestCommitteeMeetingDialogResult,
            RequestCommitteeMeetingDialogParameter>(nameof(RequestCommitteeMeetingDialogViewModel),
            new RequestCommitteeMeetingDialogParameter
            {
                CommitteeId = committee, CommitteeName = _committeeName, ActingCapacity = Capacity
            });

        if (result is not { Action: ResultActions.Ok, Meeting: { } meeting }) return;
        Refusal = string.Empty;
        await LoadCommitteeAsync(committee);
        SelectedMeeting = Meetings.FirstOrDefault(x => x.Id == meeting.Id);
    }

    private Task ScheduleAsync() => !IsScheduleEnabled || SelectedMeeting is not { } meeting
        ? Task.CompletedTask
        : UpdateMeetingAsync(meeting.Id, new RiskCommitteeMeetingUpdateRequest
        {
            Action = RiskCommitteeMeetingAction.Schedule,
            ScheduledAt = Track9CommitteeSecretary.ToUtc(MeetingDate, MeetingTime),
            ActingCapacity = Capacity
        });

    private Task HoldAsync() => !IsHoldEnabled || SelectedMeeting is not { } meeting
        ? Task.CompletedTask
        : UpdateMeetingAsync(meeting.Id, new RiskCommitteeMeetingUpdateRequest
        {
            Action = RiskCommitteeMeetingAction.Hold,
            HeldAt = Track9CommitteeSecretary.HeldAt(meeting.Item, DateTime.UtcNow),
            ActingCapacity = Capacity
        });

    private Task CancelMeetingAsync() => !IsCancelMeetingEnabled || SelectedMeeting is not { } meeting
        ? Task.CompletedTask
        : UpdateMeetingAsync(meeting.Id, new RiskCommitteeMeetingUpdateRequest
        {
            Action = RiskCommitteeMeetingAction.Cancel,
            CancellationReason = CancellationReason,
            ActingCapacity = Capacity
        });

    private async Task UpdateMeetingAsync(int meetingId, RiskCommitteeMeetingUpdateRequest request)
    {
        if (!await ActAsync(Localizer["Track9SecretaryMeetingUpdated"],
                () => _secretary.UpdateMeetingAsync(meetingId, request))) return;

        CancellationReason = string.Empty;
        if (_committeeId is { } committee) await LoadCommitteeAsync(committee);
    }

    private async Task RegisterMinutesAsync(bool correction)
    {
        var enabled = correction ? IsRegisterCorrectionEnabled : IsRegisterMinutesEnabled;
        if (!enabled || SelectedMeeting is not { } meeting) return;

        var request = Track9CommitteeSecretary.MinutesRequest(MinutesDraft, correction, _minutes, Capacity);
        if (!await ActAsync(Localizer["Track9SecretaryMinutesRegistered"],
                () => _secretary.RegisterMinutesAsync(meeting.Id, request))) return;

        MinutesDraft = string.Empty;
        await ReloadMeetingAsync(meeting.Id);
    }

    private async Task RegisterResolutionAsync()
    {
        if (!IsRegisterResolutionEnabled || SelectedMeeting is not { } meeting || SelectedResolutionKind is not { } kind) return;

        var request = Track9CommitteeSecretary.ResolutionRequest(kind.Value, ResolutionText, SelectedResolutionRisk?.Id,
            SelectedResolutionDecision?.Id, Capacity);
        if (!await ActAsync(Localizer["Track9SecretaryResolutionRegistered"],
                () => _secretary.RegisterResolutionAsync(meeting.Id, request))) return;

        ResolutionText = string.Empty;
        await ReloadMeetingAsync(meeting.Id);
    }

    /// <summary>The meeting's counts change with a registration, so the list is read again and the meeting kept.</summary>
    private async Task ReloadMeetingAsync(int meetingId)
    {
        if (_committeeId is { } committee) await LoadCommitteeAsync(committee);
        if (SelectedMeeting?.Id != meetingId) SelectedMeeting = Meetings.FirstOrDefault(x => x.Id == meetingId);
    }

    /// <summary>
    /// Runs one secretary act. A refusal keeps the server's sentence on screen (and in a toast) until the next act
    /// succeeds; a transport failure says so without pretending to be a refusal.
    /// </summary>
    private async Task<bool> ActAsync(string success, Func<Task> act)
    {
        try
        {
            await WithBusyAsync(act);
        }
        catch (Exception ex) when (ex is Model.Exceptions.InvalidHttpRequestException
                                       or Model.Exceptions.DataNotFoundException)
        {
            Logger.Warning("Committee secretary act refused: {Message}", ex.Message);
            Refusal = ExplainError(ex);
            Toasts.Error(Refusal);
            return false;
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Unexpected failure during a committee secretary act");
            Refusal = Localizer["Track9SecretaryActFailed"];
            Toasts.Error(Refusal);
            return false;
        }

        Refusal = string.Empty;
        Toasts.Success(success);
        return true;
    }

    // --- presentation ---------------------------------------------------------------------------

    private void ApplyState(RiskCommitteeSecretaryStateDto? state)
    {
        _state = state;
        Replace(Designations, (state?.History ?? []).Select(x => new SecretaryDesignationRow(x,
            x.IsServing ? Localizer["Track9SecretaryServing"] : Localizer["Track9SecretaryEnded"])));
        RaiseState();
    }

    private CommitteeMeetingRow MeetingRow(RiskCommitteeMeetingDto meeting) =>
        new(meeting, Localizer[Track9CommitteeSecretary.MeetingStatusKey(meeting.Status)],
            Localizer[Track9CommitteeSecretary.ActingCapacityKey(meeting.ActingCapacity)]);

    private CommitteeMinutesRow MinutesRow(RiskCommitteeMinutesDto minutes) =>
        new(minutes,
            minutes.IsCurrent
                ? Localizer["Track9SecretaryInForce"]
                : string.Format(Localizer["Track9SecretarySupersededBy"], minutes.SupersededById),
            Localizer[Track9CommitteeSecretary.ActingCapacityKey(minutes.ActingCapacity)]);

    private CommitteeResolutionRow ResolutionRow(RiskCommitteeResolutionDto resolution) =>
        new(resolution, Localizer[Track9CommitteeSecretary.ResolutionKindKey(resolution.Kind)],
            Localizer[Track9CommitteeSecretary.ActingCapacityKey(resolution.ActingCapacity)]);

    private void RaiseState()
    {
        foreach (var property in new[] { nameof(HasCommittee), nameof(HasNoCommittee), nameof(CurrentSecretary),
                     nameof(MissingPermissionsNote), nameof(HasMissingPermissions), nameof(IsServingSecretary),
                     nameof(ShowsOnlySecretaryActs), nameof(IsAppointEnabled), nameof(IsEndEnabled),
                     nameof(IsRequestMeetingEnabled) })
            this.RaisePropertyChanged(property);
        RaiseEnablement();
    }

    private void RaiseEnablement()
    {
        foreach (var property in new[] { nameof(IsScheduleEnabled), nameof(IsHoldEnabled),
                     nameof(IsCancelMeetingEnabled), nameof(TakesRecords), nameof(ShowsRecordsNeedHeld),
                     nameof(IsRegisterMinutesEnabled), nameof(IsRegisterCorrectionEnabled),
                     nameof(IsRegisterResolutionEnabled) })
            this.RaisePropertyChanged(property);
    }

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> values)
    {
        target.Clear();
        foreach (var value in values) target.Add(value);
    }
}
