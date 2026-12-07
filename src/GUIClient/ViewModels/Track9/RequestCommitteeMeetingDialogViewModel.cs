using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using ClientServices.Interfaces;
using DAL.Enums;
using GUIClient.Interfaces;
using GUIClient.Tools.Track9;
using GUIClient.ViewModels.Dialogs;
using GUIClient.ViewModels.Dialogs.Parameters;
using GUIClient.ViewModels.Dialogs.Results;
using Model.DecisionCycle;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.ViewModels.Track9;

/// <summary>
/// The committee secretary's request for a meeting (S65, T491). The dialog sends the request itself and stays open on a
/// refusal, showing the server's sentence — a capacity other than the committee, not the serving secretary — so the person
/// keeps what they typed and can correct the one thing the server named.
/// </summary>
public sealed class RequestCommitteeMeetingDialogViewModel
    : ParameterizedDialogViewModelBaseAsync<RequestCommitteeMeetingDialogResult, RequestCommitteeMeetingDialogParameter>,
        ISaveableDialog
{
    private readonly ICommitteeSecretaryService _secretary = GetService<ICommitteeSecretaryService>();
    private int _committeeId;
    private string _committeeName = string.Empty;
    private string _meetingTitle = string.Empty;
    private string _agenda = string.Empty;
    private DateTimeOffset? _proposedDate = DateTimeOffset.Now.Date.AddDays(7);
    private TimeSpan? _proposedTime = new(14, 0, 0);
    private Track9Choice<ActingCapacity>? _selectedCapacity;
    private string _refusal = string.Empty;

    public string StrTitle { get; } = Localizer["Track9SecretaryRequestMeetingTitle"];
    public string StrMeetingTitle { get; } = Localizer["Track9SecretaryMeetingTitle"];
    public string StrAgenda { get; } = Localizer["Track9SecretaryAgenda"];
    public string StrProposedAt { get; } = Localizer["Track9SecretaryProposedAt"];
    public string StrTime { get; } = Localizer["Track9SecretaryMeetingTime"];
    public string StrActingCapacity { get; } = Localizer["Track9SecretaryActingCapacity"];
    public string StrCapacityHint { get; } = Localizer["Track9SecretaryCapacityHint"];
    public string StrRequest { get; } = Localizer["Track9SecretaryRequestMeeting"];
    public string StrIncomplete { get; } = Localizer["Track9SecretaryRequestIncomplete"];
    public new string StrCancel { get; } = Localizer["Cancel"];

    public ObservableCollection<Track9Choice<ActingCapacity>> CapacityChoices { get; } =
        new(Enum.GetValues<ActingCapacity>().Select(capacity =>
            new Track9Choice<ActingCapacity>(capacity, Localizer[Track9CommitteeSecretary.ActingCapacityKey(capacity)])));

    public string CommitteeName
    {
        get => _committeeName;
        private set => this.RaiseAndSetIfChanged(ref _committeeName, value);
    }

    public string MeetingTitle
    {
        get => _meetingTitle;
        set
        {
            this.RaiseAndSetIfChanged(ref _meetingTitle, value);
            RaiseCompleteness();
        }
    }

    public string Agenda
    {
        get => _agenda;
        set => this.RaiseAndSetIfChanged(ref _agenda, value);
    }

    public DateTimeOffset? ProposedDate
    {
        get => _proposedDate;
        set
        {
            this.RaiseAndSetIfChanged(ref _proposedDate, value);
            RaiseCompleteness();
        }
    }

    public TimeSpan? ProposedTime
    {
        get => _proposedTime;
        set => this.RaiseAndSetIfChanged(ref _proposedTime, value);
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
            this.RaisePropertyChanged(nameof(IsRequestEnabled));
        }
    }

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

    /// <summary>A visible note, never a block: the server decides, and its refusal is shown here.</summary>
    public bool IsCapacityWithoutPowers =>
        SelectedCapacity is { } capacity && !Track9CommitteeSecretary.GrantsSecretaryPowers(capacity.Value);

    public bool IsComplete => Track9CommitteeSecretary.IsMeetingRequestComplete(MeetingTitle, ProposedDate);

    public bool IsIncomplete => !IsComplete;

    public bool IsRequestEnabled => IsComplete && SelectedCapacity is not null && _committeeId > 0;

    public ReactiveCommand<RxVoid, RxVoid> BtRequestClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtCancelClicked { get; }

    /// <summary>Ctrl/Cmd+S sends the request (see <see cref="ISaveableDialog"/>).</summary>
    public ICommand? SaveCommand => BtRequestClicked;

    public RequestCommitteeMeetingDialogViewModel()
    {
        BtRequestClicked = ReactiveCommand.CreateFromTask(RequestAsync);
        BtCancelClicked = ReactiveCommand.Create(() =>
            Close(new RequestCommitteeMeetingDialogResult { Action = ResultActions.Cancel }));
    }

    public override Task ActivateAsync(RequestCommitteeMeetingDialogParameter parameter,
        CancellationToken cancellationToken = default)
    {
        _committeeId = parameter.CommitteeId;
        CommitteeName = parameter.CommitteeName;
        SelectedCapacity = CapacityChoices.FirstOrDefault(c => c.Value == parameter.ActingCapacity)
                           ?? CapacityChoices.First();
        Refusal = string.Empty;
        RaiseCompleteness();
        return Task.CompletedTask;
    }

    private async Task RequestAsync()
    {
        if (!IsRequestEnabled || SelectedCapacity is null) return;

        var request = Track9CommitteeSecretary.MeetingRequest(MeetingTitle, Agenda, ProposedDate, ProposedTime,
            SelectedCapacity.Value);
        RiskCommitteeMeetingDto? meeting = null;

        try
        {
            await WithBusyAsync(async () => meeting = await _secretary.RequestMeetingAsync(_committeeId, request));
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Requesting a meeting of risk committee {Committee} was refused", _committeeId);
            Refusal = ex is Model.Exceptions.InvalidHttpRequestException or Model.Exceptions.DataNotFoundException
                ? ExplainError(ex)
                : Localizer["Track9SecretaryActFailed"];
            return;
        }

        Toasts.Success(Localizer["Track9SecretaryMeetingRequested"]);
        Close(new RequestCommitteeMeetingDialogResult { Action = ResultActions.Ok, Meeting = meeting });
    }

    private void RaiseCompleteness()
    {
        this.RaisePropertyChanged(nameof(IsComplete));
        this.RaisePropertyChanged(nameof(IsIncomplete));
        this.RaisePropertyChanged(nameof(IsRequestEnabled));
    }
}
