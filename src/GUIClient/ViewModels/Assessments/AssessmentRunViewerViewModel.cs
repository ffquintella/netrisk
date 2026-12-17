using GUIClient.Tools;
using GUIClient.Tools.AssessmentRiskLinks;
using GUIClient.Agents;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ClientServices.Interfaces;
using DAL.Entities;
using DAL.EntitiesDto;
using GUIClient.ViewModels.Dialogs;
using GUIClient.ViewModels.Dialogs.Parameters;
using GUIClient.ViewModels.Dialogs.Results;
using Mapster;
using Model;
using Model.Assessments;
using Model.DTO;
using MsBox.Avalonia;
using MsBox.Avalonia.Dto;
using MsBox.Avalonia.Enums;
using ReactiveUI;
using ReactiveUI.Binding;
using RxVoid = ReactiveUI.Primitives.RxVoid;
using Tools.Security;

namespace GUIClient.ViewModels.Assessments;

public class AssessmentRunViewerViewModel : ParameterizedDialogViewModelBaseAsync<AssessmentRunViewerResult,
    AssessmentRunViewerParameter>
{
    #region LANGUAGE

    public string StrTitle => IsPreview ? Localizer["Preview"] : Localizer["AssessmentRunViewer"];
    public string StrPages => Localizer["Pages"];
    public string StrPrevious => Localizer["Previous"];
    public string StrNext => Localizer["Next"];
    public string StrReview => Localizer["Review"];
    public string StrProgress => Localizer["Progress"];
    public string StrExplanation => Localizer["Explanation"];
    public string StrAnswer => Localizer["Answer"];
    public string StrUnansweredItems => Localizer["UnansweredRequiredItemsMSG"];
    public string StrAllAnswered => Localizer["AllRequiredAnsweredMSG"];
    public string StrGoToPage => Localizer["GoToPage"];
    public string StrPage => Localizer["Page"];
    public string StrSubmit => Localizer["Commit"];
    public string StrPreview => Localizer["Preview"];
    public string StrComment => Localizer["Comment"];
    public string StrCommentWatermark => Localizer["AnswerCommentWatermark"];
    public string StrEvidence => Localizer["Evidence"];
    public string StrAttachEvidence => Localizer["AttachEvidence"];
    public string StrTextAnswerWatermark => Localizer["TextAnswerWatermark"];
    public string StrEntitySearchWatermark => Localizer["EntitySearchWatermark"];
    public string StrFileAnswerHint => Localizer["FileAnswerHintMSG"];
    private string StrEntityAnswerRedacted => Localizer["EntityAnswerRedactedMSG"];

    /// <summary>M88 (T566): the tooltip of a question an agent changed, naming the agent.</summary>
    private static string? AgentQuestionTip(string? agentName) =>
        agentName is null ? null : string.Format(Localizer[AssessmentRunCowork.QuestionChangedTipKey], agentName);

    /// <summary>M86 (T546, S72): every string of the run's and the answers' risk-link panels.</summary>
    private static AssessmentRiskLinkStrings RiskLinkStrings() => new()
    {
        RunRisks = Localizer["AssessmentRunRisksTitle"],
        Risks = Localizer["Risks"],
        LinkRisk = Localizer["AssessmentRiskLinkAction"],
        CreateRisk = Localizer["AssessmentRiskCreateAction"],
        ConfirmLink = Localizer["AssessmentRiskLinkConfirm"],
        Unlink = Localizer["AssessmentRiskUnlinkAction"],
        SearchWatermark = Localizer["AssessmentRiskSearchWatermark"],
        None = Localizer["AssessmentRiskLinksNone"],
        HiddenOne = Localizer["AssessmentRiskLinksHiddenOneMSG"],
        HiddenManyFormat = Localizer["AssessmentRiskLinksHiddenManyMSG"],
        NeedsAnswer = Localizer["AssessmentRiskLinksNeedsAnswerMSG"],
        Subject = Localizer["Subject"],
        Category = Localizer["Category"],
        Source = Localizer["Source"],
        Create = Localizer["Create"],
        Cancel = Localizer["Cancel"],
        LoadFailed = Localizer["AssessmentRiskLinksLoadFailedMSG"],
        NotLinkable = Localizer["AssessmentRiskNotLinkableMSG"],
        OutsideScope = Localizer["AssessmentRiskOutsideScopeMSG"],
        NotFound = Localizer["AssessmentRiskLinkNotFoundMSG"],
        Forbidden = Localizer["AssessmentRiskLinkForbiddenMSG"],
        InvalidCreate = Localizer["AssessmentRiskCreateInvalidMSG"],
        Failed = Localizer["AssessmentRiskLinkFailedMSG"],
        CreatedNotLinkedFormat = Localizer["AssessmentRiskCreatedNotLinkedMSG"]
    };

    #endregion

    #region SERVICES

    private IAssessmentsService AssessmentsService { get; } = GetService<IAssessmentsService>();
    private IRisksService RisksService { get; } = GetService<IRisksService>();
    private IDialogService DialogService { get; } = GetService<IDialogService>();
    private IVulnerabilitiesService VulnerabilitiesService { get; } = GetService<IVulnerabilitiesService>();
    private IAssessmentEvidenceService EvidenceService { get; } = GetService<IAssessmentEvidenceService>();
    private IFilesService FilesService { get; } = GetService<IFilesService>();

    #endregion

    #region PROPERTIES

    private ObservableCollection<AssessmentRunPageViewModel> _pages = new();
    public ObservableCollection<AssessmentRunPageViewModel> Pages
    {
        get => _pages;
        set => this.RaiseAndSetIfChanged(ref _pages, value);
    }

    private ObservableCollection<AssessmentRunQuestionViewModel> _currentQuestions = new();
    public ObservableCollection<AssessmentRunQuestionViewModel> CurrentQuestions
    {
        get => _currentQuestions;
        set => this.RaiseAndSetIfChanged(ref _currentQuestions, value);
    }

    private ObservableCollection<AssessmentRunReviewItem> _reviewItems = new();
    public ObservableCollection<AssessmentRunReviewItem> ReviewItems
    {
        get => _reviewItems;
        set => this.RaiseAndSetIfChanged(ref _reviewItems, value);
    }

    private string _currentPageTitle = string.Empty;
    public string CurrentPageTitle
    {
        get => _currentPageTitle;
        set => this.RaiseAndSetIfChanged(ref _currentPageTitle, value);
    }

    private bool _isReviewPage;
    public bool IsReviewPage
    {
        get => _isReviewPage;
        set => this.RaiseAndSetIfChanged(ref _isReviewPage, value);
    }

    private double _progress;
    public double Progress
    {
        get => _progress;
        set => this.RaiseAndSetIfChanged(ref _progress, value);
    }

    private string _progressText = "0%";
    public string ProgressText
    {
        get => _progressText;
        set => this.RaiseAndSetIfChanged(ref _progressText, value);
    }

    private string _savedAtText = string.Empty;
    public string SavedAtText
    {
        get => _savedAtText;
        set => this.RaiseAndSetIfChanged(ref _savedAtText, value);
    }

    private bool _canGoPrevious;
    public bool CanGoPrevious
    {
        get => _canGoPrevious;
        set => this.RaiseAndSetIfChanged(ref _canGoPrevious, value);
    }

    private bool _canGoNext;
    public bool CanGoNext
    {
        get => _canGoNext;
        set => this.RaiseAndSetIfChanged(ref _canGoNext, value);
    }

    private bool _isReadOnly;
    public bool IsReadOnly
    {
        get => _isReadOnly;
        set => this.RaiseAndSetIfChanged(ref _isReadOnly, value);
    }

    private bool _isPreview;
    public bool IsPreview
    {
        get => _isPreview;
        set => this.RaiseAndSetIfChanged(ref _isPreview, value);
    }

    private AssessmentRiskLinksPanelViewModel? _runRisks;
    /// <summary>M86 (T546, S72 D5): the run's own risk links; null in a preview, where there is no run.</summary>
    public AssessmentRiskLinksPanelViewModel? RunRisks
    {
        get => _runRisks;
        private set => this.RaiseAndSetIfChanged(ref _runRisks, value);
    }

    private GUIClient.ViewModels.Agents.AgentItemWatcher? _agentWatch;
    /// <summary>M88 (T566): agent presence on this run — "an agent is reading / editing / just changed it" — and its highlights.</summary>
    public GUIClient.ViewModels.Agents.AgentItemWatcher? AgentWatch
    {
        get => _agentWatch;
        private set => this.RaiseAndSetIfChanged(ref _agentWatch, value);
    }

    private string _agentDraftNotice = string.Empty;
    /// <summary>M88 (T566): which drafts were not saved because an agent answered those questions meanwhile.</summary>
    public string AgentDraftNotice
    {
        get => _agentDraftNotice;
        private set
        {
            this.RaiseAndSetIfChanged(ref _agentDraftNotice, value);
            this.RaisePropertyChanged(nameof(HasAgentDraftNotice));
            this.RaisePropertyChanged(nameof(HasAgentNotice));
        }
    }

    public bool HasAgentDraftNotice => !string.IsNullOrEmpty(AgentDraftNotice);

    /// <summary>Whether the co-work banner shows: presence, an agent's change, or a draft not saved over an agent's answer.</summary>
    public bool HasAgentNotice => AgentWatch?.HasNotice == true || HasAgentDraftNotice;

    /// <summary>True only on the Review page of an editable (non-preview, non-submitted) run.</summary>
    private bool _isSubmitVisible;
    public bool IsSubmitVisible
    {
        get => _isSubmitVisible;
        set => this.RaiseAndSetIfChanged(ref _isSubmitVisible, value);
    }

    #endregion

    #region COMMANDS

    public ReactiveCommand<RxVoid, RxVoid> PreviousCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> NextCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> CloseViewerCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> SubmitCommand { get; }
    public ReactiveCommand<int, RxVoid> JumpToPageCommand { get; }
    public ReactiveCommand<AssessmentRunPageViewModel, RxVoid> GoToPageItemCommand { get; }

    #endregion

    #region FIELDS

    private Assessment? _assessment;
    private AssessmentRun? _run;

    private readonly List<AssessmentQuestion> _allQuestions = new();
    private List<AssessmentQuestion> _requiredQuestions = new();
    private readonly Dictionary<int, ObservableCollection<AssessmentAnswer>> _answersByQuestion = new();
    private readonly Dictionary<int, string> _selectedAnswerText = new();   // questionId -> answer text
    // M58, T280 (S39 D-16): the option each answer names, by id — the link the server stores and scores by.
    private readonly Dictionary<int, int> _selectedAnswerId = new();        // questionId -> option id
    // M85 (S71 D9): the entity an entity answer names, by id — null once the entity was deleted (its label stays).
    private readonly Dictionary<int, int> _selectedEntityId = new();        // questionId -> entity id
    // S71 D16: entity answers the server withheld because the entity is outside this reader's scope.
    private readonly HashSet<int> _redactedEntityQuestions = new();
    private readonly HashSet<int> _answeredQuestions = new();

    // GitHub #80 (S44): the comment and evidence of each answer, kept here because the question rows
    // are rebuilt on every page change.
    private readonly Dictionary<int, string?> _commentByQuestion = new();   // questionId -> comment
    private readonly Dictionary<int, List<AssessmentAnswerEvidence>> _evidenceByQuestion = new();

    private readonly object _pendingLock = new();
    private readonly Dictionary<int, (string Content, int? OptionId, int? EntityId)> _pendingSaves = new(); // questionId -> content json, option, entity
    private readonly Dictionary<int, string?> _pendingComments = new();     // questionId -> comment
    private readonly Subject<Unit> _saveSignal = new();
    private IDisposable? _saveSubscription;

    private int _currentIndex;
    private bool _runChanged;

    // M86 (T546, S72): the risk links. The answer panels are kept per question because the question rows are rebuilt
    // on every page change; an answer is written to by its run answer id, known once a row exists for the question.
    private AssessmentRiskLinkContext? _riskLinkContext;
    private bool _riskLinksLoaded;
    private readonly Dictionary<int, AssessmentRiskLinkList> _answerRiskLinks = new();       // questionId -> links
    private readonly Dictionary<int, AssessmentRiskLinksPanelViewModel> _answerRiskPanels = new(); // questionId -> panel
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, int> _runAnswerIds = new(); // questionId -> run answer id
    // Read once per viewer; a failed read is read again on the next use (RetryOnFailureCache).
    private RetryOnFailureCache<IReadOnlyList<AssessmentRiskCandidate>>? _riskCatalogue;
    private RetryOnFailureCache<AssessmentRiskLookups>? _riskLookups;

    // M88 (T566): co-work with agents — the server's answers as last read, the questions an agent changed (lit until seen
    // or edited), and the rows the last read returned (what a refresh restores the agent's answers from).
    private AssessmentRunCowork? _cowork;
    private readonly HashSet<int> _agentChangedQuestions = new();
    private List<AssessmentRunAnswer> _lastDrafts = new();
    private List<AssessmentAnswerEvidence> _lastEvidence = new();

    #endregion

    #region CONSTRUCTOR

    public AssessmentRunViewerViewModel()
    {
        PreviousCommand = ReactiveCommand.CreateFromTask(GoPreviousAsync);
        NextCommand = ReactiveCommand.CreateFromTask(GoNextAsync);
        CloseViewerCommand = ReactiveCommand.CreateFromTask(CloseViewerAsync);
        SubmitCommand = ReactiveCommand.CreateFromTask(SubmitAsync);
        JumpToPageCommand = ReactiveCommand.CreateFromTask<int>(JumpToPageAsync);
        GoToPageItemCommand = ReactiveCommand.CreateFromTask<AssessmentRunPageViewModel>(GoToPageItemAsync);

        // Debounced draft auto-save: ~2s after the last change, flush every pending answer.
        _saveSubscription = _saveSignal
            .Throttle(TimeSpan.FromSeconds(2))
            .Subscribe(_ =>
            {
                FlushPendingAsync().ConfigureAwait(false);
            });
    }

    #endregion

    #region ACTIVATION

    public override async Task ActivateAsync(AssessmentRunViewerParameter parameter, CancellationToken cancellationToken = default)
    {
        _assessment = parameter.Assessment;
        _run = parameter.AssessmentRun;
        if (_run is not null)
            _agentGuard = GUIClient.ViewModels.Agents.AgentEditGuard.For(GUIClient.Agents.AgentItemKinds.AssessmentRun, _run.Id);
        IsPreview = parameter.IsPreview;
        this.RaisePropertyChanged(nameof(StrTitle));

        // A preview only needs an assessment; a real viewer needs both an assessment and a run.
        if (_assessment is null || (!IsPreview && _run is null))
        {
            Logger.Error("Assessment{0} required to open the run viewer", IsPreview ? string.Empty : " and run are");
            Close();
            return;
        }

        IsReadOnly = !IsPreview && _run!.Status == (int)AssessmentStatus.Submitted;

        // Load the question catalogue and predefined answers.
        var questions = AssessmentsService.GetAssessmentQuestions(_assessment.Id) ?? new List<AssessmentQuestion>();
        _allQuestions.Clear();
        _allQuestions.AddRange(questions);
        _requiredQuestions = _allQuestions.Where(q => string.IsNullOrEmpty(q.ConditionJson)).ToList();

        var answers = AssessmentsService.GetAssessmentAnswers(_assessment.Id) ?? new List<AssessmentAnswer>();
        _answersByQuestion.Clear();
        foreach (var group in answers.GroupBy(a => a.QuestionId))
            _answersByQuestion[group.Key] = new ObservableCollection<AssessmentAnswer>(group.OrderBy(a => a.Order));

        // Resume any previously saved draft answers (preview starts blank — nothing persisted).
        if (!IsPreview)
        {
            // M88 (T566): heard before the read, so an agent's write landing meanwhile makes this copy stale.
            _cowork = new AssessmentRunCowork(AssessmentBuilderViewModel.AgentPresenceOrNull(), _run!.Id);
            var heard = _cowork.Heard;
            var drafts = await AssessmentsService.GetDraftAnswersAsync(_run!.Id) ?? new List<AssessmentRunAnswer>();
            foreach (var draft in drafts) RestoreRow(draft);

            await LoadEvidenceAsync();
            _cowork.Load(AssessmentRunCowork.Snapshot(drafts, _evidenceByQuestion.Values.SelectMany(files => files)), heard);
            foreach (var file in _evidenceByQuestion.Values.SelectMany(files => files))
                RecordRunAnswerId(file.QuestionId, file.AssessmentRunAnswerId);

            // M85 (S71 D7): a file question is answered by its attached files.
            foreach (var question in _allQuestions.Where(q => AssessmentAnswerTypeRules.IsFile(q.AnswerType)))
                if (_evidenceByQuestion.TryGetValue(question.Id, out var files) && files.Count > 0)
                    _answeredQuestions.Add(question.Id);

            await LoadRiskLinksAsync();

            // T566: presence on this run, a refresh when an agent's write to it lands, and the questions it changed lit.
            AgentWatch = new GUIClient.ViewModels.Agents.AgentItemWatcher(GUIClient.Agents.AgentItemKinds.AssessmentRun,
                () => _run?.Id, OnAgentChangedAsync);
            AgentWatch.WhenAnyValue(w => w.Highlights).Subscribe(_ => ApplyAgentHighlights());
            AgentWatch.WhenAnyValue(w => w.HasNotice).Subscribe(_ => this.RaisePropertyChanged(nameof(HasAgentNotice)));
            AgentWatch.Refresh();
        }

        BuildPages();
        RecalculateProgress();

        // Resume at the last visited page if it still exists, otherwise the first.
        var resumePage = _run?.CurrentPageIndex ?? 0;
        var startIndex = Pages.ToList().FindIndex(p => !p.IsReview && p.PageNumber == resumePage);
        if (startIndex < 0) startIndex = 0;

        await LoadPageAtAsync(startIndex);
    }

    private void BuildPages()
    {
        var pageNumbers = _allQuestions.Select(q => q.PageNumber).Distinct().OrderBy(n => n).ToList();
        if (pageNumbers.Count == 0) pageNumbers.Add(1);

        var pages = new ObservableCollection<AssessmentRunPageViewModel>();
        foreach (var pn in pageNumbers)
        {
            pages.Add(new AssessmentRunPageViewModel
            {
                PageNumber = pn,
                Title = $"{Localizer["Page"]} {pn}",
                IsComplete = IsPageComplete(pn)
            });
        }

        pages.Add(new AssessmentRunPageViewModel { IsReview = true, Title = Localizer["Review"] });
        Pages = pages;
    }

    #endregion

    #region NAVIGATION

    private async Task LoadPageAtAsync(int index)
    {
        if (index < 0 || index >= Pages.Count) return;

        // Persist anything pending before switching pages so conditional logic sees fresh answers.
        await FlushPendingAsync();

        _currentIndex = index;
        var page = Pages[index];

        foreach (var p in Pages)
            p.IsCurrent = ReferenceEquals(p, page);

        CanGoPrevious = index > 0;
        CanGoNext = index < Pages.Count - 1;

        // Submit (commit) is offered only on the Review page of an editable run — never in
        // preview, never for an already-submitted (read-only) run.
        IsSubmitVisible = page.IsReview && !IsPreview && !IsReadOnly;

        if (page.IsReview)
        {
            IsReviewPage = true;
            CurrentPageTitle = Localizer["Review"];
            CurrentQuestions = new ObservableCollection<AssessmentRunQuestionViewModel>();
            BuildReviewItems();
        }
        else
        {
            IsReviewPage = false;
            CurrentPageTitle = page.Title;
            if (_run is not null) _run.CurrentPageIndex = page.PageNumber;
            await LoadQuestionsForPageAsync(page.PageNumber);
        }
    }

    private async Task LoadQuestionsForPageAsync(int pageNumber)
    {
        // In preview there is no run to evaluate server-side conditional visibility against, so the same rule is
        // evaluated here on the answers given so far in the preview.
        var visible = (IsPreview || _run is null
                          ? null
                          : await AssessmentsService.GetVisibleQuestionsForPageAsync(_run.Id, pageNumber))
                      ?? _allQuestions.Where(q => q.PageNumber == pageNumber)
                          .Where(q => AssessmentQuestionVisibility.IsVisible(q.ConditionJson,
                              id => _selectedAnswerText.GetValueOrDefault(id)))
                          .OrderBy(q => q.Order).ToList();

        var items = new ObservableCollection<AssessmentRunQuestionViewModel>();
        foreach (var question in visible)
        {
            if (!_answersByQuestion.TryGetValue(question.Id, out var availableAnswers))
                availableAnswers = new ObservableCollection<AssessmentAnswer>();

            var item = new AssessmentRunQuestionViewModel(question, availableAnswers);

            // Restore the saved answer (silently, so it does not trigger a redundant save), whatever its type (M85).
            if (_selectedAnswerText.TryGetValue(question.Id, out var savedText))
            {
                // The linked option first (T280); the text only for an answer saved without one.
                var match = item.HasOptions
                    ? (_selectedAnswerId.TryGetValue(question.Id, out var savedId)
                          ? availableAnswers.FirstOrDefault(a => a.Id == savedId)
                          : null)
                      ?? availableAnswers.FirstOrDefault(a =>
                          string.Equals(a.Answer, savedText, StringComparison.OrdinalIgnoreCase))
                    : null;
                item.RestoreValueSilently(savedText, match,
                    _selectedEntityId.TryGetValue(question.Id, out var savedEntity) ? savedEntity : null);
            }

            if (AssessmentAnswerTypeChoices.RangeHint(question.MinValue, question.MaxValue, CultureInfo.CurrentCulture) is { } hint)
                item.NumberRangeText = string.Format(Localizer[hint.Key], hint.Args.Cast<object>().ToArray());
            if (item.IsEntity) item.ConfigureEntitySearch(SearchEntitiesAsync);
            if (_redactedEntityQuestions.Contains(question.Id)) item.MarkEntityRedacted(StrEntityAnswerRedacted);

            // The comment and evidence of the answer (GitHub #80, S44).
            if (_commentByQuestion.TryGetValue(question.Id, out var savedComment))
                item.SetCommentSilently(savedComment);
            item.CanEditComment = AssessmentEvidenceSummary.CanEditComment(IsReadOnly);
            item.ConfigureEvidence(AssessmentEvidenceSummary.CanAttach(IsPreview, IsReadOnly), AttachEvidenceAsync);
            if (_evidenceByQuestion.TryGetValue(question.Id, out var evidence))
                foreach (var file in evidence)
                    item.Evidence.Add(NewEvidenceItem(file));

            // M86 (T546, S72): the answer's risk links — editable on a submitted run too (D3).
            item.Risks = AnswerRiskPanel(question);

            // M88 (T566): lit while an agent's answer, comment or file on it is not yet seen.
            if (_agentChangedQuestions.Contains(question.Id))
                item.SetAgentHighlight(true, AgentQuestionTip(_cowork?.Unacknowledged()?.AgentName ?? _cowork?.LastChange?.AgentName));

            item.AnswerChanged += OnAnswerChanged;
            item.CommentChanged += OnCommentChanged;
            items.Add(item);
        }

        CurrentQuestions = items;
    }

    private async Task GoPreviousAsync()
    {
        if (_currentIndex > 0) await LoadPageAtAsync(_currentIndex - 1);
    }

    private async Task GoNextAsync()
    {
        if (_currentIndex < Pages.Count - 1) await LoadPageAtAsync(_currentIndex + 1);
    }

    private async Task JumpToPageAsync(int pageNumber)
    {
        var index = Pages.ToList().FindIndex(p => !p.IsReview && p.PageNumber == pageNumber);
        if (index >= 0) await LoadPageAtAsync(index);
    }

    private async Task GoToPageItemAsync(AssessmentRunPageViewModel? page)
    {
        if (page is null) return;
        var index = Pages.IndexOf(page);
        if (index >= 0) await LoadPageAtAsync(index);
    }

    private async Task CloseViewerAsync()
    {
        await FlushPendingAsync();
        await PersistRunStateAsync();

        Close(new AssessmentRunViewerResult { Action = ResultActions.Ok, RunChanged = _runChanged });
    }

    #endregion

    #region SUBMIT

    /// <summary>
    /// Commits the run: persists any pending drafts, creates a vulnerability for every selected
    /// answer whose risk score is greater than zero, marks the run as Submitted and closes.
    /// Mirrors the legacy flat-dialog "Enviar" behaviour, but driven by the paged viewer's state.
    /// </summary>
    private async Task SubmitAsync()
    {
        if (IsPreview || _run is null || IsReadOnly) return;

        if (!await ConfirmationDialog.ConfirmAsync(Localizer["Warning"], Localizer["ConfirmCommitMSG"])) return;

        // Make sure the latest selections are persisted as drafts before committing.
        await FlushPendingAsync();

        // M88 (T566, S74 D14): never while an agent's write to the run is landing, and the findings come from the answers
        // read now — the viewer's copy may predate an agent's answers. An unreadable run is not submitted.
        if (_cowork?.WriteInFlight() is { } writing)
        {
            await ShowMessageAsync(string.Format(Localizer[AssessmentRunCowork.AgentWritingKey], writing.AgentName));
            return;
        }
        var runId = _run.Id;
        var raised = await AssessmentRunCowork.ReadScoredChoicesAsync(() => AssessmentsService.GetDraftAnswersAsync(runId),
            _allQuestions, _answersByQuestion.Values.SelectMany(options => options));
        if (raised is null)
        {
            await ShowErrorAsync(AssessmentRunCowork.SubmitReadFailedKey);
            return;
        }

        try
        {
            // M85 (S71 D5): only a choice raises a vulnerability, by its option id (T280) or its unique text.
            foreach (var (_, answer) in raised)
            {
                var subject = answer.RiskSubject is { Length: > 0 }
                    ? System.Text.Encoding.UTF8.GetString(answer.RiskSubject)
                    : answer.Answer;

                var vulHashString = answer.Id + answer.AssessmentId + answer.QuestionId + _run.EntityId +
                                    answer.Answer + _run.Id + answer.RiskScore + subject;
                var hash = HashTool.CreateSha1(vulHashString);

                var vuln = new VulnerabilityDto
                {
                    Id = 0,
                    Status = (ushort)IntStatus.New,
                    LastDetection = DateTime.Now,
                    DetectionCount = 1,
                    Title = subject,
                    FirstDetection = DateTime.Now,
                    Severity = Math.Round(answer.RiskScore, 0).ToString(CultureInfo.InvariantCulture),
                    Score = answer.RiskScore,
                    Description = "Created by assessment run: " + _run.Id + " - " + _assessment?.Name + "\n" +
                                  "Answer: " + answer.Answer + "\n" +
                                  "Risk: " + answer.RiskScore + "\n" +
                                  "Subject: " + subject,
                    ImportSource = "assessment",
                    AnalystId = AuthenticationService.AuthenticatedUserInfo!.UserId,
                    ImportHash = hash
                };

                if (_run.HostId != null) vuln.HostId = _run.HostId.Value;

                var nraction = new NrAction
                {
                    DateTime = DateTime.Now,
                    Id = 0,
                    Message = "CREATED BY: " + AuthenticationService.AuthenticatedUserInfo!.UserName,
                    UserId = AuthenticationService.AuthenticatedUserInfo!.UserId,
                    ObjectType = typeof(Vulnerability).Name,
                };

                var newVul = await VulnerabilitiesService.CreateAsync(vuln);
                await VulnerabilitiesService.AddActionAsync(newVul!.Id, nraction.UserId!.Value, nraction);
                Logger.Information("Vulnerability: {Id} created from assessment run {RunId}", newVul.Id, _run.Id);
            }

            _run.Status = (int)AssessmentStatus.Submitted;
            var runDto = new AssessmentRunDto();
            await MergeAgentChangesAsync();
            _run.Adapt(runDto);
            await Task.Run(() => AssessmentsService.UpdateAssessmentRun(runDto));

            Close(new AssessmentRunViewerResult { Action = ResultActions.Submitted, RunChanged = true });
        }
        catch (Exception ex)
        {
            Logger.Error("Error submitting assessment run: {Error}", ex.Message);
            await MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Error"],
                    ContentMessage = Localizer["ErrorCreatingVulnerabilityMSG"] + " : " + ex.Message,
                    Icon = Icon.Error,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen
                }).ShowAsync();
        }
    }

    #endregion

    #region AUTO-SAVE & PROGRESS

    private void OnAnswerChanged(AssessmentRunQuestionViewModel item, string contentJson)
    {
        if (IsReadOnly) return;
        UserEditedQuestion(item);

        var text = DecodeAnswerText(contentJson);
        // M85 (S71): only a choice names an option, only an entity question an entity.
        var optionId = string.IsNullOrEmpty(text) || !item.HasOptions ? null : item.SelectedAnswer?.Id;
        var entityId = string.IsNullOrEmpty(text) || !item.IsEntity ? null : item.EntityId;
        if (string.IsNullOrEmpty(text))
        {
            _selectedAnswerText.Remove(item.QuestionId);
            _answeredQuestions.Remove(item.QuestionId);
        }
        else
        {
            _selectedAnswerText[item.QuestionId] = text;
            _answeredQuestions.Add(item.QuestionId);
        }

        if (optionId is { } id) _selectedAnswerId[item.QuestionId] = id;
        else _selectedAnswerId.Remove(item.QuestionId);
        if (entityId is { } chosenEntity) _selectedEntityId[item.QuestionId] = chosenEntity;
        else _selectedEntityId.Remove(item.QuestionId);

        RecalculateProgress();

        // Preview tracks answers locally so progress/review work, but never persists. It does re-evaluate which
        // questions the answer shows or hides on the current page.
        if (IsPreview)
        {
            ReloadCurrentPageIfGated();
            return;
        }

        lock (_pendingLock)
        {
            _pendingSaves[item.QuestionId] = (contentJson, optionId, entityId);
        }

        _saveSignal.OnNext(Unit.Default);
    }

    private void OnCommentChanged(AssessmentRunQuestionViewModel item, string? comment)
    {
        if (IsReadOnly) return;
        UserEditedQuestion(item);

        _commentByQuestion[item.QuestionId] = comment;

        // Preview keeps what was typed while the page is open, but never persists.
        if (IsPreview) return;

        lock (_pendingLock)
        {
            _pendingComments[item.QuestionId] = comment;
        }

        _saveSignal.OnNext(Unit.Default);
    }

    /// <summary>
    /// Saves the pending comments (GitHub #80, S44). A failure is logged and not retried: the text stays
    /// on screen, and the next edit queues it again.
    /// </summary>
    private async Task<bool> FlushCommentsAsync(Dictionary<int, string?> comments)
    {
        var anySaved = false;
        foreach (var (questionId, comment) in comments.OrderBy(c => c.Key).ToList())
        {
            // M88 (T566): asked right before each request — an agent's write landing now holds the rest back.
            if (_cowork?.MaySave() == false)
            {
                Requeue(new Dictionary<int, (string, int?, int?)>(), comments.Where(c => c.Key >= questionId)
                    .ToDictionary(c => c.Key, c => c.Value));
                break;
            }
            try
            {
                var saved = await EvidenceService.SaveCommentAsync(_run!.Id, questionId, comment);
                RecordRunAnswerId(questionId, saved?.Id ?? 0);
                if (saved is not null) _cowork?.Saved(questionId, AssessmentRunCowork.FromRow(saved, EvidenceCount(questionId)));
                anySaved = true;
            }
            catch (Exception ex)
            {
                Logger.Error("Error saving the comment on assessment run {RunId}, question {QuestionId}: {Error}",
                    _run!.Id, questionId, ex.GetType().Name);
            }
        }

        return anySaved;
    }

    private async Task FlushPendingAsync()
    {
        if (IsPreview || _run is null) return;

        Dictionary<int, (string Content, int? OptionId, int? EntityId)> toSave;
        Dictionary<int, string?> comments;
        lock (_pendingLock)
        {
            if (_pendingSaves.Count == 0 && _pendingComments.Count == 0) return;
            toSave = new Dictionary<int, (string Content, int? OptionId, int? EntityId)>(_pendingSaves);
            _pendingSaves.Clear();
            comments = new Dictionary<int, string?>(_pendingComments);
            _pendingComments.Clear();
        }

        // M88 (T566, S74 D14): never a draft over an agent's answer. While an agent's write to the run lands nothing is
        // sent; after one landed the answers are read again and a draft for a question it answered is dropped (and said).
        if (_cowork is not null)
        {
            var reconciled = await _cowork.ReconcileAsync(toSave.Keys.ToList(), comments.Keys.ToList(), ReadServerStateAsync);
            if (reconciled.Deferred)
            {
                Requeue(toSave, comments);
                await HoldBackAsync(reconciled.Writing);
                return;
            }
            foreach (var questionId in reconciled.DroppedAnswers) toSave.Remove(questionId);
            foreach (var questionId in reconciled.DroppedComments) comments.Remove(questionId);
            if (reconciled.Fresh is not null) await Dispatcher.UIThread.InvokeAsync(() => ApplyReconciliationAsync(reconciled));
            if (toSave.Count == 0 && comments.Count == 0) return;
        }

        // Both writes upsert the same (run, question) row, so neither order loses the other's value.
        var anySaved = false;
        foreach (var (questionId, (content, optionId, entityId)) in toSave.OrderBy(p => p.Key))
        {
            if (_cowork?.MaySave() == false)
            {
                Requeue(toSave.Where(p => p.Key >= questionId).ToDictionary(p => p.Key, p => p.Value), comments);
                comments.Clear();
                await HoldBackAsync(_cowork.WriteInFlight());
                break;
            }
            var result = await AssessmentsService.SaveDraftAnswerAsync(_run!.Id, questionId, content, optionId, entityId);
            if (result != null)
            {
                anySaved = true;
                RecordRunAnswerId(questionId, result.Id);
                _cowork?.Saved(questionId, AssessmentRunCowork.FromRow(result, EvidenceCount(questionId)));
            }
        }

        var anyCommentSaved = comments.Count > 0 && await FlushCommentsAsync(comments);

        if (!anySaved)
        {
            if (!anyCommentSaved) return;
            _runChanged = true;
            await Dispatcher.UIThread.InvokeAsync(() =>
                SavedAtText = $"{Localizer["SavedAt"]} {DateTime.Now:HH:mm}");
            return;
        }

        _runChanged = true;

        await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            SavedAtText = $"{Localizer["SavedAt"]} {DateTime.Now:HH:mm}";
            foreach (var page in Pages.Where(p => !p.IsReview))
                page.IsComplete = IsPageComplete(page.PageNumber);

            if (IsReviewPage)
            {
                BuildReviewItems();
            }
            else
            {
                // Re-evaluate conditional show/hide for the current page once the answer that
                // may gate another question has been persisted server-side.
                var current = _currentIndex >= 0 && _currentIndex < Pages.Count ? Pages[_currentIndex] : null;
                if (current is { IsReview: false } &&
                    _allQuestions.Any(q => q.PageNumber == current.PageNumber && !string.IsNullOrEmpty(q.ConditionJson)))
                {
                    await LoadQuestionsForPageAsync(current.PageNumber);
                }
            }
        });
    }

    private void ReloadCurrentPageIfGated()
    {
        var current = _currentIndex >= 0 && _currentIndex < Pages.Count ? Pages[_currentIndex] : null;
        if (current is not { IsReview: false }) return;

        var shouldShow = _allQuestions
            .Where(q => q.PageNumber == current.PageNumber &&
                        AssessmentQuestionVisibility.IsVisible(q.ConditionJson, id => _selectedAnswerText.GetValueOrDefault(id)))
            .Select(q => q.Id).ToHashSet();
        if (shouldShow.SetEquals(CurrentQuestions.Select(i => i.QuestionId))) return;

        Dispatcher.UIThread.Post(async () => await LoadQuestionsForPageAsync(current.PageNumber));
    }

    private void RecalculateProgress()
    {
        var total = _requiredQuestions.Count;
        var answered = _requiredQuestions.Count(q => _answeredQuestions.Contains(q.Id));
        var pct = total == 0 ? 0d : Math.Round((double)answered / total * 100d, 0);

        Progress = pct;
        ProgressText = $"{pct:0}% ({answered}/{total})";
        if (_run is not null) _run.ProgressPercentage = (int)pct;
    }

    private bool IsPageComplete(int pageNumber)
    {
        var required = _requiredQuestions.Where(q => q.PageNumber == pageNumber).ToList();
        return required.Count > 0 && required.All(q => _answeredQuestions.Contains(q.Id));
    }

    private void BuildReviewItems()
    {
        var unanswered = _requiredQuestions
            .Where(q => !_answeredQuestions.Contains(q.Id))
            .OrderBy(q => q.PageNumber).ThenBy(q => q.Order)
            .Select(q => new AssessmentRunReviewItem
            {
                QuestionId = q.Id,
                Text = q.Question,
                PageNumber = q.PageNumber
            });

        ReviewItems = new ObservableCollection<AssessmentRunReviewItem>(unanswered);
    }

    private GUIClient.ViewModels.Agents.AgentEditGuard? _agentGuard;

    /// <summary>
    /// T356, review M63 #7: the viewer saves the whole run (status, page) but never edits its comments or analyst — the
    /// fields an agent's <c>comment_assessment_run</c> changes. When an agent wrote to this run after the viewer read it,
    /// those fields are taken from the server first, so the viewer's save keeps the agent's approved change.
    /// </summary>
    private async Task MergeAgentChangesAsync()
    {
        if (_run is null || _agentGuard?.Conflict() is null) return;
        var assessmentId = _run.AssessmentId;
        var runId = _run.Id;
        var fresh = await Task.Run(() => AssessmentsService.GetAssessmentRuns(assessmentId)?.FirstOrDefault(r => r.Id == runId));
        if (fresh is null) return;
        _run.Comments = fresh.Comments;
        _run.AnalystId = fresh.AnalystId;
        _agentGuard.Reset();
    }

    private async Task PersistRunStateAsync()
    {
        if (_run is null || IsReadOnly) return;
        try
        {
            var dto = new AssessmentRunDto();
            await MergeAgentChangesAsync();
            _run.Adapt(dto);
            await Task.Run(() => AssessmentsService.UpdateAssessmentRun(dto));
        }
        catch (Exception ex)
        {
            Logger.Error("Error persisting assessment run state: {0}", ex.Message);
        }
    }

    #endregion

    #region AGENT CO-WORK (M88, T566)

    /// <summary>
    /// One saved row of the run, restored into the viewer's maps: its comment, and its answer unless it carries only a
    /// comment or evidence (S44 D3) — an entity this reader may not see counts as answered (S71 D16).
    /// </summary>
    private void RestoreRow(AssessmentRunAnswer draft)
    {
        // Any row — an answer, a comment or a file — is what an answer's risk link is written to (S72 D10).
        RecordRunAnswerId(draft.AssessmentQuestionId, draft.Id);
        if (!string.IsNullOrEmpty(draft.Comment)) _commentByQuestion[draft.AssessmentQuestionId] = draft.Comment;
        if (draft.EntityRedacted)
        {
            _redactedEntityQuestions.Add(draft.AssessmentQuestionId);
            _answeredQuestions.Add(draft.AssessmentQuestionId);
            return;
        }

        var text = DecodeAnswerText(draft.AnswerContentJson);
        if (string.IsNullOrEmpty(text)) return;
        _selectedAnswerText[draft.AssessmentQuestionId] = text;
        if (draft.AssessmentAnswerId is { } optionId) _selectedAnswerId[draft.AssessmentQuestionId] = optionId;
        if (draft.EntityId is { } entityId) _selectedEntityId[draft.AssessmentQuestionId] = entityId;
        _answeredQuestions.Add(draft.AssessmentQuestionId);
    }

    /// <summary>The run's answers and files as the server holds them now (the rows kept for a refresh); null when unread.</summary>
    private async Task<IReadOnlyDictionary<int, AssessmentRunAnswerState>?> ReadServerStateAsync()
    {
        if (_run is null) return null;
        try
        {
            var drafts = await AssessmentsService.GetDraftAnswersAsync(_run.Id);
            if (drafts is null) return null;
            var evidence = await EvidenceService.GetRunEvidenceAsync(_run.Id);
            _lastDrafts = drafts;
            _lastEvidence = evidence;
            return AssessmentRunCowork.Snapshot(drafts, evidence);
        }
        catch (Exception ex)
        {
            Logger.Warning("Could not read assessment run {RunId} again: {Error}", _run.Id, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>An agent's write to a run landed (the watcher runs this on the UI thread, as the user).</summary>
    private async Task OnAgentChangedAsync(int runId)
    {
        if (_run is null || runId != _run.Id || _cowork is null) return;
        int[] answers, comments;
        lock (_pendingLock)
        {
            answers = _pendingSaves.Keys.ToArray();
            comments = _pendingComments.Keys.ToArray();
        }
        var reconciled = await _cowork.ReconcileAsync(answers, comments, ReadServerStateAsync);
        if (reconciled.Deferred)
        {
            await HoldBackAsync(reconciled.Writing);
            return;
        }
        lock (_pendingLock)
        {
            foreach (var questionId in reconciled.DroppedAnswers) _pendingSaves.Remove(questionId);
            foreach (var questionId in reconciled.DroppedComments) _pendingComments.Remove(questionId);
        }
        if (reconciled.Fresh is not null) await ApplyReconciliationAsync(reconciled);
        await FlushPendingAsync();
    }

    /// <summary>On the UI thread: the agent's answers, comments and files shown and lit, the drafts not saved named.</summary>
    private async Task ApplyReconciliationAsync(AssessmentRunReconciliation reconciled)
    {
        foreach (var questionId in reconciled.AgentChanged) RestoreQuestionFromServer(questionId);
        _agentChangedQuestions.UnionWith(reconciled.AgentChanged);
        var dropped = reconciled.DroppedAnswers.Union(reconciled.DroppedComments).ToList();
        if (dropped.Count > 0)
            AgentDraftNotice = string.Format(Localizer[AssessmentRunCowork.DraftNotSavedKey],
                _cowork?.LastChange?.AgentName ?? string.Empty, AssessmentRunCowork.Summary(dropped));
        _runChanged = true;
        RecalculateProgress();
        foreach (var page in Pages.Where(p => !p.IsReview)) page.IsComplete = IsPageComplete(page.PageNumber);
        var current = _currentIndex >= 0 && _currentIndex < Pages.Count ? Pages[_currentIndex] : null;
        if (current is { IsReview: false }) await LoadQuestionsForPageAsync(current.PageNumber);
        else if (current is { IsReview: true }) BuildReviewItems();
        ApplyAgentHighlights();
    }

    /// <summary>One question's answer, comment and files replaced by what the server holds now.</summary>
    private void RestoreQuestionFromServer(int questionId)
    {
        _selectedAnswerText.Remove(questionId);
        _selectedAnswerId.Remove(questionId);
        _selectedEntityId.Remove(questionId);
        _redactedEntityQuestions.Remove(questionId);
        _answeredQuestions.Remove(questionId);
        _commentByQuestion.Remove(questionId);
        if (_lastDrafts.FirstOrDefault(d => d.AssessmentQuestionId == questionId) is { } row) RestoreRow(row);
        var files = _lastEvidence.Where(e => e.QuestionId == questionId).ToList();
        _evidenceByQuestion[questionId] = files;
        foreach (var file in files) RecordRunAnswerId(file.QuestionId, file.AssessmentRunAnswerId);
        if (files.Count > 0 && _allQuestions.Any(q => q.Id == questionId && AssessmentAnswerTypeRules.IsFile(q.AnswerType)))
            _answeredQuestions.Add(questionId);
    }

    /// <summary>Lights the questions an agent changed while the user has not marked its changes as seen.</summary>
    private void ApplyAgentHighlights()
    {
        var pending = _cowork?.Unacknowledged();
        if (pending is null)
        {
            _agentChangedQuestions.Clear();
            AgentDraftNotice = string.Empty;
        }
        var tip = AgentQuestionTip(pending?.AgentName);
        foreach (var item in CurrentQuestions) item.SetAgentHighlight(_agentChangedQuestions.Contains(item.QuestionId), tip);
    }

    /// <summary>The user changed a lit question: it is theirs again; once none is lit, the agent's changes are seen.</summary>
    private void UserEditedQuestion(AssessmentRunQuestionViewModel item)
    {
        if (!_agentChangedQuestions.Remove(item.QuestionId)) return;
        item.SetAgentHighlight(false, null);
        if (_agentChangedQuestions.Count == 0) AgentWatch?.Acknowledge();
    }

    /// <summary>Drafts held back are pending again, unless the user changed the question meanwhile (that edit is newer).</summary>
    private void Requeue(Dictionary<int, (string Content, int? OptionId, int? EntityId)> answers, Dictionary<int, string?> comments)
    {
        lock (_pendingLock)
        {
            foreach (var (questionId, value) in answers) _pendingSaves.TryAdd(questionId, value);
            foreach (var (questionId, value) in comments) _pendingComments.TryAdd(questionId, value);
        }
    }

    /// <summary>Says an agent's write is landing and tries the held-back drafts again shortly (its landing also does).</summary>
    private async Task HoldBackAsync(AgentItemChange? writing)
    {
        if (writing is not null)
            await Dispatcher.UIThread.InvokeAsync(() =>
                SavedAtText = string.Format(Localizer[AssessmentRunCowork.AgentWritingKey], writing.AgentName));
        _ = Task.Delay(TimeSpan.FromSeconds(2)).ContinueWith(_ =>
        {
            if (!_disposed) _saveSignal.OnNext(Unit.Default);
        }, TaskScheduler.Default);
    }

    private bool _disposed;

    private int EvidenceCount(int questionId) =>
        _evidenceByQuestion.TryGetValue(questionId, out var files) ? files.Count : 0;

    private async Task ShowMessageAsync(string message)
    {
        await MessageBoxManager
            .GetMessageBoxStandard(new MessageBoxStandardParams
            {
                ContentTitle = Localizer["Warning"],
                ContentMessage = message,
                Icon = Icon.Warning,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            }).ShowAsync();
    }

    #endregion

    #region EVIDENCE

    /// <summary>The run's evidence, grouped by question. A failure leaves the lists empty rather than closing the viewer.</summary>
    private async Task LoadEvidenceAsync()
    {
        _evidenceByQuestion.Clear();
        if (_run is null) return;

        try
        {
            var evidence = await EvidenceService.GetRunEvidenceAsync(_run.Id);
            foreach (var group in evidence.GroupBy(e => e.QuestionId))
                _evidenceByQuestion[group.Key] = group.ToList();
        }
        catch (Exception ex)
        {
            Logger.Error("Error loading the evidence of assessment run {RunId}: {Error}", _run.Id, ex.GetType().Name);
        }
    }

    private AssessmentEvidenceItemViewModel NewEvidenceItem(AssessmentAnswerEvidence evidence) =>
        new(evidence, AssessmentEvidenceSummary.CanAttach(IsPreview, IsReadOnly),
            DownloadEvidenceAsync, DeleteEvidenceAsync);

    private async Task AttachEvidenceAsync(AssessmentRunQuestionViewModel question)
    {
        if (_run is null || !AssessmentEvidenceSummary.CanAttach(IsPreview, IsReadOnly)) return;

        var storageProvider = StorageProviderAccessor.Current;
        if (storageProvider == null) return;

        var picked = await storageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Localizer["AttachEvidence"],
            AllowMultiple = false
        });
        if (picked.Count == 0) return;

        var path = picked[0].Path;

        // The same limits the server enforces, checked first so the assessor is told why at once.
        long size;
        try
        {
            size = new FileInfo(path.LocalPath).Length;
        }
        catch (Exception ex)
        {
            Logger.Error("Error reading the picked evidence file: {Error}", ex.GetType().Name);
            await ShowErrorAsync(AssessmentEvidenceSummary.UploadFailedKey);
            return;
        }

        var rejection = AssessmentEvidenceSummary.UploadRejectionKey(size, question.Evidence.Count);
        if (rejection is not null)
        {
            await ShowErrorAsync(rejection);
            return;
        }

        try
        {
            var created = await EvidenceService.UploadEvidenceAsync(_run.Id, question.QuestionId, path);
            RecordRunAnswerId(question.QuestionId, created.AssessmentRunAnswerId);

            if (!_evidenceByQuestion.TryGetValue(question.QuestionId, out var list))
                _evidenceByQuestion[question.QuestionId] = list = new List<AssessmentAnswerEvidence>();
            list.Add(created);
            _cowork?.Saved(question.QuestionId, _cowork.StateOf(question.QuestionId) with { Evidence = list.Count });

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                question.Evidence.Add(NewEvidenceItem(created));
                OnEvidenceChanged(question);
            });
            _runChanged = true;
        }
        catch (Exception ex)
        {
            Logger.Error("Error attaching evidence to assessment run {RunId}, question {QuestionId}: {Error}",
                _run.Id, question.QuestionId, ex.GetType().Name);
            await ShowErrorAsync(AssessmentEvidenceSummary.FailureKey(ex.Message));
        }
    }

    private async Task DownloadEvidenceAsync(AssessmentEvidenceItemViewModel item)
    {
        var storageProvider = StorageProviderAccessor.Current;
        if (storageProvider == null) return;

        var extension = FilesService.ConvertTypeToExtension(item.Type);
        var target = await storageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Localizer["SaveDocumentMSG"],
            DefaultExtension = extension,
            SuggestedFileName = Path.GetFileNameWithoutExtension(item.Name) + extension
        });
        if (target == null) return;

        try
        {
            await FilesService.DownloadFileAsync(item.Evidence.UniqueName, target.Path);
        }
        catch (Exception ex)
        {
            Logger.Error("Error downloading assessment evidence: {Error}", ex.GetType().Name);
            await ShowErrorAsync(AssessmentEvidenceSummary.DownloadFailedKey);
        }
    }

    private async Task DeleteEvidenceAsync(AssessmentEvidenceItemViewModel item)
    {
        if (_run is null || !AssessmentEvidenceSummary.CanAttach(IsPreview, IsReadOnly)) return;
        if (!await ConfirmationDialog.ConfirmDeleteAsync(item.Name)) return;

        var questionId = item.Evidence.QuestionId;
        try
        {
            await EvidenceService.DeleteEvidenceAsync(_run.Id, questionId, item.Evidence.UniqueName);

            if (_evidenceByQuestion.TryGetValue(questionId, out var list))
                list.RemoveAll(e => e.UniqueName == item.Evidence.UniqueName);
            _cowork?.Saved(questionId, _cowork.StateOf(questionId) with { Evidence = EvidenceCount(questionId) });

            var row = CurrentQuestions.FirstOrDefault(q => q.QuestionId == questionId);
            if (row is not null)
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    row.Evidence.Remove(item);
                    OnEvidenceChanged(row);
                });
            _runChanged = true;
        }
        catch (Exception ex)
        {
            Logger.Error("Error deleting evidence from assessment run {RunId}, question {QuestionId}: {Error}",
                _run.Id, questionId, ex.GetType().Name);
            await ShowErrorAsync(AssessmentEvidenceSummary.DeleteFailureKey(ex.Message));
        }
    }

    /// <summary>M85 (S71 D7): a file question is answered while it has files, so its progress follows them.</summary>
    private void OnEvidenceChanged(AssessmentRunQuestionViewModel question)
    {
        question.RaiseEvidenceChanged();
        if (!question.IsFile) return;

        if (question.Evidence.Count > 0) _answeredQuestions.Add(question.QuestionId);
        else _answeredQuestions.Remove(question.QuestionId);

        RecalculateProgress();
        foreach (var page in Pages.Where(p => !p.IsReview))
            page.IsComplete = IsPageComplete(page.PageNumber);
    }

    /// <summary>
    /// The entity picker's search (M85, S71 D10): the server returns only entities inside the assessor's scope and the
    /// question's filter. A failure is an empty list, never an error box while typing.
    /// </summary>
    private async Task<IEnumerable<object>> SearchEntitiesAsync(AssessmentRunQuestionViewModel question, string? text,
        CancellationToken cancellationToken)
    {
        if (_run is null) return [];
        var options = await AssessmentsService.GetEntityOptionsAsync(_run.Id, question.QuestionId, text);
        return cancellationToken.IsCancellationRequested ? [] : options;
    }

    private async Task ShowErrorAsync(string messageKey)
    {
        await MessageBoxManager
            .GetMessageBoxStandard(new MessageBoxStandardParams
            {
                ContentTitle = Localizer["Error"],
                ContentMessage = Localizer[messageKey],
                Icon = Icon.Error,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            }).ShowAsync();
    }

    #endregion

    #region RISK LINKS

    /// <summary>
    /// M86 (T546, S72): the run's links and every answer's in one read (D10), and what this user may do with them (D9,
    /// mirrored by <see cref="AssessmentRiskLinkAccess"/> only to hide buttons the server would refuse). Not on a preview.
    /// A failed read is said on the run's panel; the answers then show no panel rather than "no linked risks".
    /// </summary>
    private async Task LoadRiskLinksAsync()
    {
        if (IsPreview || _run is null) return;

        var user = AuthenticationService.AuthenticatedUserInfo;
        var catalogue = _riskCatalogue ??= new RetryOnFailureCache<IReadOnlyList<AssessmentRiskCandidate>>(ReadRiskCatalogueAsync);
        var lookups = _riskLookups ??= new RetryOnFailureCache<AssessmentRiskLookups>(ReadRiskLookupsAsync);
        _riskLinkContext = new AssessmentRiskLinkContext
        {
            Service = AssessmentsService,
            RunId = _run.Id,
            Strings = RiskLinkStrings(),
            CanLink = AssessmentRiskLinkAccess.CanLink(user),
            CanCreateFromAnswer = AssessmentRiskLinkAccess.CanCreateFromAnswer(user),
            CanCreateForRun = AssessmentRiskLinkAccess.CanCreateForRun(user),
            RiskCatalogue = _ => catalogue.GetAsync(),
            Lookups = lookups.GetAsync,
            RiskCreated = catalogue.Invalidate,
            ConfirmUnlink = row => ConfirmationDialog.ConfirmAsync(Localizer["Warning"],
                string.Format(CultureInfo.CurrentCulture, Localizer["AssessmentRiskUnlinkConfirmMSG"], row.Label)),
            CreateForRun = CreateRiskForRunAsync
        };

        AssessmentRunRiskLinks? links = null;
        try
        {
            links = await AssessmentsService.GetRunRiskLinksAsync(_run.Id);
        }
        catch (Exception ex)
        {
            Logger.Error("Error loading the risk links of assessment run {RunId}: {Error}", _run.Id, ex.GetType().Name);
        }

        _riskLinksLoaded = links is not null;
        _answerRiskLinks.Clear();
        _answerRiskPanels.Clear();
        foreach (var answer in links?.Answers ?? [])
        {
            _answerRiskLinks[answer.QuestionId] = answer;
            RecordRunAnswerId(answer.QuestionId, answer.AnswerId);
        }

        var panel = new AssessmentRiskLinksPanelViewModel(_riskLinkContext, AssessmentRiskLinkTarget.Run);
        panel.Load(links?.Run);
        RunRisks = panel;
    }

    /// <summary>The answer's panel, made once per question and kept across page changes; null without a link read.</summary>
    private AssessmentRiskLinksPanelViewModel? AnswerRiskPanel(AssessmentQuestion question)
    {
        if (_riskLinkContext is null || !_riskLinksLoaded) return null;
        if (_answerRiskPanels.TryGetValue(question.Id, out var existing)) return existing;

        var panel = new AssessmentRiskLinksPanelViewModel(_riskLinkContext, AssessmentRiskLinkTarget.Answer,
            _runAnswerIds.TryGetValue(question.Id, out var answerId) ? answerId : null, question.Id, question.Question);
        panel.Load(_answerRiskLinks.GetValueOrDefault(question.Id) ?? new AssessmentRiskLinkList());
        _answerRiskPanels[question.Id] = panel;
        return panel;
    }

    /// <summary>
    /// A row now exists for the question (an answer, a comment or a file was saved): its risk panel can write to it.
    /// Called from the debounced save too, so the panel is told on the UI thread.
    /// </summary>
    private void RecordRunAnswerId(int questionId, int runAnswerId)
    {
        if (runAnswerId <= 0) return;
        _runAnswerIds[questionId] = runAnswerId;
        Dispatcher.UIThread.Post(() =>
        {
            if (_answerRiskPanels.TryGetValue(questionId, out var panel)) panel.SetAnswerId(runAnswerId);
        });
    }

    /// <summary>
    /// The risks "Link risk" searches: those the server lets this user read (it applies the risk scope), closed ones
    /// included, read once per viewer. A failure is logged and raised: the cache forgets it, so the next search reads
    /// again, and the panel shows the failed search as an empty list.
    /// </summary>
    private async Task<IReadOnlyList<AssessmentRiskCandidate>> ReadRiskCatalogueAsync()
    {
        try
        {
            var risks = await RisksService.GetAllRisksAsync(includeClosed: true);
            return risks.Select(r => new AssessmentRiskCandidate(r.Id, r.Subject)).OrderByDescending(c => c.Id).ToList();
        }
        catch (Exception ex)
        {
            Logger.Warning("Could not read the risks to link: {Error}", ex.GetType().Name);
            throw;
        }
    }

    /// <summary>The categories and sources the answer's "Create risk" form offers — the risk editor's own lists.</summary>
    private async Task<AssessmentRiskLookups> ReadRiskLookupsAsync()
    {
        try
        {
            var categories = await RisksService.GetRiskCategoriesAsync();
            var sources = RisksService.GetRiskSourcesAsync() is { } pending ? await pending : null;
            return new AssessmentRiskLookups(
                categories.Select(c => new AssessmentRiskChoice(c.Value, c.Name)).OrderBy(c => c.Name).ToList(),
                (sources ?? []).Select(s => new AssessmentRiskChoice(s.Value, s.Name)).OrderBy(s => s.Name).ToList());
        }
        catch (Exception ex)
        {
            // Raised: the cache forgets the failure, so the next "Create risk" reads again.
            Logger.Warning("Could not read the risk categories and sources: {Error}", ex.GetType().Name);
            throw;
        }
    }

    /// <summary>
    /// The run's "Create risk": the risk screen's own editor (the existing creation path, S72 D4), whose saved risk the
    /// panel then links to the run. Null when the editor is cancelled.
    /// </summary>
    private async Task<int?> CreateRiskForRunAsync()
    {
        var result = await DialogService.ShowDialogAsync<RiskDialogResult, RiskDialogParameter>(
            nameof(EditRiskViewModel), new RiskDialogParameter { Operation = GUIClient.Models.OperationType.Create });
        if (result?.Action != ResultActions.Ok || result.SavedRisk is null) return null;

        _riskCatalogue?.Invalidate(); // the new risk joins the search
        return result.SavedRisk.Id;
    }

    #endregion

    #region HELPERS

    // Drafts are stored as a JSON-encoded string (e.g. "Yes"); one decoder for the viewer and the server (T280).
    private static string DecodeAnswerText(string? contentJson) => AssessmentAnswerLink.DecodeText(contentJson);

    public override void Dispose()
    {
        _saveSubscription?.Dispose();
        _saveSignal.Dispose();
        _disposed = true;
        AgentWatch?.Dispose();
        _cowork?.Dispose();
        base.Dispose();
    }

    #endregion
}

public class AssessmentRunReviewItem
{
    public int QuestionId { get; init; }
    public string Text { get; init; } = string.Empty;
    public int PageNumber { get; init; }
}
