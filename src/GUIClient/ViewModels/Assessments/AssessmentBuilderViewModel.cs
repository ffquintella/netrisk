using GUIClient.Tools;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive;
using System.Threading.Tasks;
using Avalonia.Threading;
using ClientServices.Interfaces;
using DAL.Entities;
using DAL.EntitiesDto;
using GUIClient.Agents;
using GUIClient.ViewModels.Dialogs;
using Mapster;
using MsBox.Avalonia;
using MsBox.Avalonia.Dto;
using MsBox.Avalonia.Enums;
using ReactiveUI;
using ReactiveUI.Binding;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.ViewModels.Assessments;

/// <summary>
/// Inline, card-based questionnaire builder for a single assessment. Replaces the
/// grid + modal-dialog authoring flow with a single scrolling column of question cards
/// grouped by page, editable in place — modeled on Google Forms / Jotform builders.
/// </summary>
public class AssessmentBuilderViewModel : ViewModelBase
{
    #region LANGUAGE
    public string StrAddQuestion => Localizer["AddQuestion"];
    public string StrAddPage => Localizer["AddPage"];
    public string StrQuestion => Localizer["Question"];
    public string StrPage => Localizer["Page"];
    public string StrOrder => Localizer["Order"];
    public string StrExplanation => Localizer["Explanation"];
    public string StrAnswers => Localizer["Answers"];
    public string StrAnswer => Localizer["Answer"];
    public string StrRisk => Localizer["Risk"];
    public string StrSubject => Localizer["Subject"];
    public string StrAddOption => Localizer["AddOption"];
    public string StrShowOnlyIf => Localizer["ShowOnlyIfMSG"];
    public string StrPreview => Localizer["Preview"];
    public string StrNoQuestionsMSG => Localizer["NoQuestionsMSG"];
    public string StrAnswerType => Localizer["AnswerType"];
    public string StrNumberRange => Localizer["NumberRange"];
    public string StrMinimum => Localizer["Minimum"];
    public string StrMaximum => Localizer["Maximum"];
    public string StrEntityFilter => Localizer["EntityFilter"];
    public string StrEntityFilterRoot => Localizer["EntityFilterRoot"];
    public string StrEntityFilterIncludeRoot => Localizer["EntityFilterIncludeRoot"];
    public string StrEntityFilterTypes => Localizer["EntityFilterTypes"];
    public string StrEntityFilterExpression => Localizer["EntityFilterExpression"];
    public string StrEntityFilterExpressionHelp => Localizer["EntityFilterExpressionHelpMSG"];
    public string StrEntityFilterPreview => Localizer["EntityFilterPreview"];
    public string StrEntityFilterValidate => Localizer["EntityFilterValidate"];
    public string StrEntityFilterTypesAdd => Localizer["EntityFilterTypesAdd"];
    public string StrConditionSourceChoiceOnly => Localizer["ConditionSourceChoiceOnlyMSG"];
    public string StrReloadCard => Localizer["AssessmentBuilderReloadCard"];
    #endregion

    private IAssessmentsService AssessmentsService { get; } = GetService<IAssessmentsService>();
    private IDialogService DialogService { get; } = GetService<IDialogService>();
    private IEntitiesService EntitiesService { get; } = GetService<IEntitiesService>();

    #region AGENT CO-WORK (M87, T554)

    // The refusal to save over an agent's change, and the decisions behind the refresh and the highlights (Avalonia-free).
    private readonly AssessmentBuilderCowork _cowork;

    // Every option → question pair any load of this builder saw, so a deleted option's row still lights its question.
    private readonly Dictionary<int, int> _optionOwners = new();

    // Every question id any load saw (guarded by itself): a question outside it after an agent's batch is the agent's.
    private readonly HashSet<int> _knownIds = new();

    // Questions an agent's batch created while this builder was open, lit until the user marks the changes as seen.
    private readonly HashSet<int> _agentCreated = new();

    // Review #4: overlapping loads (an agent's refresh, the user's own save) — only the newest may replace the cards.
    private readonly AssessmentBuilderLoads _loads = new();

    /// <summary>T554: agent presence on this assessment — "an agent is reading / editing / just changed it".</summary>
    public GUIClient.ViewModels.Agents.AgentItemWatcher? AgentWatch { get; }

    internal static AgentPresence? AgentPresenceOrNull()
    {
        try
        {
            return GetService<AgentCoworkService>().Runtime.Presence;
        }
        catch (Exception ex)
        {
            // No agent runtime (a test host or the designer): the builder works, and nothing is refused.
            Serilog.Log.Debug("Agent presence unavailable: {Message}", ex.Message);
            return null;
        }
    }

    /// <summary>An agent's write to an assessment landed (the watcher runs this on the UI thread, as the user).</summary>
    private Task OnAgentChangedAsync(int assessmentId) =>
        assessmentId == _assessment.Id ? RefreshFromServerAsync() : Task.CompletedTask;

    /// <summary>
    /// Lights the cards of the questions an agent changed and the user has not marked as seen or saved over: by the rows
    /// the structure tools recorded, plus the questions an agent's batch created while this builder was open.
    /// </summary>
    private void ApplyAgentHighlights()
    {
        var highlights = AgentWatch?.Highlights ?? AgentFieldHighlights.None;
        if (!AssessmentBuilderCowork.CreatesQuestions(highlights.Fields)) _agentCreated.Clear();
        var lit = AssessmentBuilderCowork.ChangedQuestions(highlights.Fields, _optionOwners);
        foreach (var card in Questions)
            card.SetAgentHighlight(card.Id > 0 && (lit.Contains(card.Id) || _agentCreated.Contains(card.Id)), highlights.Tip);
    }

    /// <summary>The user saved this question's card: the highlight of its own rows ends (the rest stays until seen).</summary>
    private void EndAgentHighlights(int questionId)
    {
        _agentCreated.Remove(questionId);
        var fields = AssessmentBuilderCowork.FieldsOfQuestion(_cowork.PendingFields(), questionId, _optionOwners);
        AgentWatch?.UserEdited(fields.ToArray());
    }

    /// <summary>The server copies a card's write would send: none for a card being added, which writes only new rows.</summary>
    private static IEnumerable<AssessmentBuilderCopy> CopiesOf(AssessmentQuestionCardViewModel card) =>
        card.Id > 0 ? new[] { card.Copy } : Array.Empty<AssessmentBuilderCopy>();

    /// <summary>Tells the user why a write was not sent, naming the agent and what it changed; a card's copy becomes stale.</summary>
    private async Task ShowAgentRefusalAsync(AssessmentBuilderConflict conflict, string conflictKey,
        AssessmentQuestionCardViewModel? card = null)
    {
        var message = conflict.InFlight
            ? string.Format(Localizer["AssessmentBuilderAgentWritingMSG"], conflict.Change.AgentName)
            : string.Format(Localizer[conflictKey], conflict.Change.AgentName, AssessmentBuilderCowork.Summary(conflict.Change.Fields));
        if (!conflict.InFlight && card is { Id: > 0 })
            card.MarkAgentStale(conflict.Change, string.Format(Localizer["AssessmentBuilderCardStaleMSG"], conflict.Change.AgentName));
        await MessageBoxManager.GetMessageBoxStandard(new MessageBoxStandardParams
        {
            ContentTitle = Localizer["Warning"],
            ContentMessage = message,
            Icon = Icon.Warning
        }).ShowAsync();
    }

    #endregion

    /// <summary>The answer types the cards' pickers offer (M85, S71), labelled once and shared by every card.</summary>
    public IReadOnlyList<AnswerTypeOption> AnswerTypeOptions { get; } = AssessmentAnswerTypeChoices.Types
        .Select(t => new AnswerTypeOption(t.Type, Localizer[t.LabelKey])).ToList();

    // The entity map for the entity filter's subtree picker, read once when the first entity card is edited.
    private List<EntityRefItem>? _entityChoices;
    private List<string>? _entityTypeChoices;

    private readonly Assessment _assessment;

    private ObservableCollection<AssessmentQuestionCardViewModel> _questions = new();
    public ObservableCollection<AssessmentQuestionCardViewModel> Questions
    {
        get => _questions;
        set => this.RaiseAndSetIfChanged(ref _questions, value);
    }

    public bool HasQuestions => Questions.Count > 0;

    public ReactiveCommand<RxVoid, RxVoid> AddQuestionCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> AddPageCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> PreviewCommand { get; }

    public AssessmentBuilderViewModel() : this(new Assessment { Id = 0, Name = "" }) { }

    public AssessmentBuilderViewModel(Assessment assessment)
    {
        _assessment = assessment;
        _cowork = new AssessmentBuilderCowork(assessment.Id > 0 ? AgentPresenceOrNull() : null, assessment.Id);
        AddQuestionCommand = ReactiveCommand.Create(() => AddCard(NextPage(onNewPage: false)));
        AddPageCommand = ReactiveCommand.Create(() => AddCard(NextPage(onNewPage: true)));
        PreviewCommand = ReactiveCommand.CreateFromTask(PreviewAsync);
        if (_assessment.Id <= 0) return;

        // T554: presence on this assessment, a refresh when an agent's write to it lands, and the cards it changed lit.
        AgentWatch = new GUIClient.ViewModels.Agents.AgentItemWatcher(GUIClient.Agents.AgentItemKinds.Assessment,
            () => _assessment.Id, OnAgentChangedAsync);
        AgentWatch.WhenAnyValue(w => w.Highlights).Subscribe(_ => ApplyAgentHighlights());
        AgentWatch.Refresh();
        _ = LoadAsync();
    }

    /// <summary>The screen replaced this builder: it stops following agent presence.</summary>
    public override void Dispose()
    {
        AgentWatch?.Dispose();
        base.Dispose();
    }

    #region PREVIEW

    /// <summary>
    /// Opens the paged run viewer in read/answer-only preview mode so the author can see how the
    /// questionnaire will render to a respondent. Reflects the currently saved questions — unsaved
    /// edits to an open card are not included until saved.
    /// </summary>
    private async Task PreviewAsync()
    {
        if (_assessment.Id <= 0) return;

        var parameter = new ViewModels.Dialogs.Parameters.AssessmentRunViewerParameter
        {
            Assessment = _assessment,
            IsPreview = true
        };

        await DialogService.ShowDialogAsync<ViewModels.Dialogs.Results.AssessmentRunViewerResult,
            ViewModels.Dialogs.Parameters.AssessmentRunViewerParameter>(
            nameof(AssessmentRunViewerViewModel), parameter);
    }

    #endregion

    #region LOAD

    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            // T554: taken before the reads, so an agent's write landing while they run makes these copies stale.
            var generation = _loads.Begin();
            var loadedAt = DateTimeOffset.UtcNow;
            var (questions, answersByQuestion) = await ReadStructureAsync();
            if (!_loads.IsCurrent(generation)) return;

            var cards = questions
                .Select(q => BuildCard(q, answersByQuestion, loadedAt))
                .ToList();

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                Questions = new ObservableCollection<AssessmentQuestionCardViewModel>(cards);
                ResortInMemory();
                ApplyAgentHighlights();
                this.RaisePropertyChanged(nameof(HasQuestions));
            });
        }
        catch (Exception ex)
        {
            Logger.Error("Error loading assessment builder: {0}", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>The questions in page order and their options, read from the server; both remembered for the highlights.</summary>
    private async Task<(List<AssessmentQuestion> Questions, Dictionary<int, List<AssessmentAnswer>> Options)> ReadStructureAsync()
    {
        var (questions, answers) = await Task.Run(() =>
        {
            var q = AssessmentsService.GetAssessmentQuestions(_assessment.Id) ?? new List<AssessmentQuestion>();
            var a = AssessmentsService.GetAssessmentAnswers(_assessment.Id) ?? new List<AssessmentAnswer>();
            return (q, a);
        });
        foreach (var option in answers) _optionOwners[option.Id] = option.QuestionId;
        return (questions.OrderBy(q => q.PageNumber).ThenBy(q => q.Order).ToList(),
            answers.GroupBy(a => a.QuestionId).ToDictionary(g => g.Key, g => g.ToList()));
    }

    private AssessmentQuestionCardViewModel BuildCard(AssessmentQuestion question,
        IReadOnlyDictionary<int, List<AssessmentAnswer>> options, DateTimeOffset loadedAt)
    {
        lock (_knownIds) _knownIds.Add(question.Id);
        return new AssessmentQuestionCardViewModel(this, _assessment.Id, question,
            options.TryGetValue(question.Id, out var qa) ? qa : null, AnswerTypeOptions) { CopyLoadedAt = loadedAt };
    }

    /// <summary>
    /// T554: follows an agent's write (or reloads one stale card, <paramref name="discard"/>). Every card is rebuilt from the
    /// server but those holding the user's unsaved work — being added, or edited and not saved — which stay as they are,
    /// marked stale when the agent's change makes their copy older: their save is refused until the user reloads them. A
    /// card open without edits reopens on the new copy; the questions an agent's batch created light up.
    /// </summary>
    private async Task RefreshFromServerAsync(AssessmentQuestionCardViewModel? discard = null)
    {
        try
        {
            var generation = _loads.Begin();
            var loadedAt = DateTimeOffset.UtcNow;
            var (questions, options) = await ReadStructureAsync();
            if (!_loads.IsCurrent(generation)) return;
            HashSet<int> known;
            lock (_knownIds) known = new HashSet<int>(_knownIds);
            // A reloaded card counts as holding no edits: the server's copy replaces it, open again if it was open.
            var plan = AssessmentBuilderCowork.PlanRefresh(Questions.ToList(), c => c.Id, c => c.IsEditing,
                c => !ReferenceEquals(c, discard) && c.IsDirty, questions.Select(q => q.Id).ToList(), known);

            var rebuild = plan.Rebuild.ToHashSet();
            var cards = questions.Where(q => rebuild.Contains(q.Id)).Select(q => BuildCard(q, options, loadedAt)).ToList();
            foreach (var stale in plan.Stale)
                if (_cowork.Conflict(new[] { stale.Copy }) is { } conflict)
                    stale.MarkAgentStale(conflict.Change,
                        string.Format(Localizer["AssessmentBuilderCardStaleMSG"], conflict.Change.AgentName));
            if (AssessmentBuilderCowork.CreatesQuestions(_cowork.PendingFields())) _agentCreated.UnionWith(plan.NewIds);

            Questions = new ObservableCollection<AssessmentQuestionCardViewModel>(plan.Kept.Concat(cards));
            ResortInMemory();
            ApplyAgentHighlights();
            this.RaisePropertyChanged(nameof(HasQuestions));
            if (cards.FirstOrDefault(c => c.Id == plan.Reopen) is { } reopened) BeginEdit(reopened);
        }
        catch (Exception ex)
        {
            Logger.Error("Error refreshing the assessment builder: {Error}", ex.GetType().Name);
        }
    }

    /// <summary>T554: the user reloads a card an agent's change made stale; their unsaved edits in it are discarded.</summary>
    public Task ReloadCardAsync(AssessmentQuestionCardViewModel card) => RefreshFromServerAsync(discard: card);

    #endregion

    #region EDIT LIFECYCLE

    public void BeginEdit(AssessmentQuestionCardViewModel card)
    {
        foreach (var c in Questions) c.IsEditing = ReferenceEquals(c, card);
        card.RefreshConditionSources(Questions);
        _ = LoadEntityChoicesAsync(card);
    }

    /// <summary>
    /// Fills a card's subtree picker with the entity map (M85, S71). The map is what every user reads; the server
    /// refuses a root outside the author's scope on save and in the preview.
    /// </summary>
    private async Task LoadEntityChoicesAsync(AssessmentQuestionCardViewModel card)
    {
        try
        {
            _entityChoices ??= (await EntitiesService.GetAllAsync(null, true))
                .Select(e => new EntityRefItem(e.Id, Model.Assessments.AssessmentAnswerValue.EntityLabel(e.Id,
                    e.EntitiesProperties.FirstOrDefault(p => string.Equals(p.Type, "name", StringComparison.OrdinalIgnoreCase))?.Value)))
                .OrderBy(e => e.Label, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            _entityTypeChoices ??= (await EntitiesService.GetEntitiesConfigurationAsync()).Definitions.Keys
                .OrderBy(k => k, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                card.SetFilterRootChoices(_entityChoices);
                card.SetTypeChoices(_entityTypeChoices);
            });
        }
        catch (Exception ex)
        {
            Logger.Error("Error loading the entities for the entity filter: {Error}", ex.GetType().Name);
        }
    }

    /// <summary>The builder's live preview: how many entities the card's filter offers the author (M85, S71 D11).</summary>
    public async Task PreviewEntityFilterAsync(AssessmentQuestionCardViewModel card)
    {
        var json = card.BuildEntityFilterJson(out var error);
        if (error is not null)
        {
            card.FilterPreviewText = string.Format(Localizer[AssessmentAnswerTypeChoices.FilterInvalidKey], error);
            return;
        }

        try
        {
            var preview = await AssessmentsService.PreviewEntityFilterAsync(json);
            card.FilterPreviewText = string.Format(Localizer[AssessmentAnswerTypeChoices.FilterPreviewCountKey], preview.Count);
        }
        catch (Model.Exceptions.InvalidParameterException ex)
        {
            card.FilterPreviewText = string.Format(Localizer[AssessmentAnswerTypeChoices.FilterInvalidKey], ex.Message);
        }
        catch (Exception ex)
        {
            Logger.Error("Error previewing an entity filter: {Error}", ex.GetType().Name);
            card.FilterPreviewText = Localizer[AssessmentAnswerTypeChoices.FilterPreviewFailedKey];
        }
    }

    /// <summary>
    /// Checks the card's advanced filter without offering a count: the structural rules here, then the server's own
    /// check of the fields and operators through the preview endpoint (M85, S71 D11).
    /// </summary>
    public async Task ValidateEntityFilterAsync(AssessmentQuestionCardViewModel card)
    {
        var json = card.BuildEntityFilterJson(out var error);
        if (error is not null)
        {
            card.FilterPreviewText = string.Format(Localizer[AssessmentAnswerTypeChoices.FilterInvalidKey], error);
            return;
        }

        try
        {
            await AssessmentsService.PreviewEntityFilterAsync(json);
            card.FilterPreviewText = Localizer[AssessmentAnswerTypeChoices.FilterValidKey];
        }
        catch (Model.Exceptions.InvalidParameterException ex)
        {
            card.FilterPreviewText = string.Format(Localizer[AssessmentAnswerTypeChoices.FilterInvalidKey], ex.Message);
        }
        catch (Exception ex)
        {
            Logger.Error("Error validating an entity filter: {Error}", ex.GetType().Name);
            card.FilterPreviewText = Localizer[AssessmentAnswerTypeChoices.FilterPreviewFailedKey];
        }
    }

    public void CancelEdit(AssessmentQuestionCardViewModel card)
    {
        // A never-saved card is simply discarded; an edited existing card is reloaded.
        if (card.Id == 0)
        {
            Questions.Remove(card);
            this.RaisePropertyChanged(nameof(HasQuestions));
        }
        else
        {
            _ = LoadAsync();
        }
    }

    private void AddCard(int page)
    {
        var orderOnPage = Questions.Count(q => q.Page == page);
        var card = new AssessmentQuestionCardViewModel(this, _assessment.Id, null, null, AnswerTypeOptions)
        {
            Page = page,
            Order = orderOnPage,
            IsEditing = true,
            CopyLoadedAt = DateTimeOffset.UtcNow
        };
        foreach (var c in Questions) c.IsEditing = false;
        Questions.Add(card);
        ResortInMemory();
        card.RefreshConditionSources(Questions);
        // A new card opens already in edit, so it needs the entity and type choices BeginEdit would have loaded.
        _ = LoadEntityChoicesAsync(card);
        this.RaisePropertyChanged(nameof(HasQuestions));
    }

    private int NextPage(bool onNewPage)
    {
        var maxPage = Questions.Count == 0 ? 0 : Questions.Max(q => q.Page);
        if (onNewPage) return maxPage + 1;
        return maxPage < 1 ? 1 : maxPage;
    }

    #endregion

    #region PERSISTENCE

    public async Task SaveCardAsync(AssessmentQuestionCardViewModel card)
    {
        if (string.IsNullOrWhiteSpace(card.QuestionText))
        {
            await ShowErrorAsync(Localizer["QuestionTextRequiredMSG"]);
            return;
        }

        // M85 (S71): the rules the server enforces, checked first so the author is told why.
        if (card.IsNumber && !Model.Assessments.AssessmentAnswerValue.IsValidRange(card.MinValue, card.MaxValue))
        {
            await ShowErrorAsync(Localizer[AssessmentAnswerTypeChoices.NumberRangeInvalidKey]);
            return;
        }

        if (card.IsEntity)
        {
            card.BuildEntityFilterJson(out var filterError);
            if (filterError is not null)
            {
                await ShowErrorAsync(string.Format(Localizer[AssessmentAnswerTypeChoices.FilterInvalidKey], filterError));
                return;
            }
        }

        if (card.Id > 0 && card.AnswerType != card.StoredAnswerType &&
            !Model.Assessments.AssessmentAnswerTypeRules.CanControlCondition(card.AnswerType) &&
            Questions.Any(q => !ReferenceEquals(q, card) && q.ConditionSourceId == card.Id))
        {
            await ShowErrorAsync(Localizer[AssessmentAnswerTypeChoices.ControlsConditionKey]);
            return;
        }

        IsBusy = true;
        try
        {
            // T554: never sent over an agent's change to this assessment (in flight, or landed after the card was loaded).
            var questionId = card.Id;
            var outcome = await _cowork.SaveAsync(CopiesOf(card), () => Task.Run(() => PersistCard(card)));
            if (outcome.Status == AssessmentBuilderSaveStatus.Refused)
            {
                await ShowAgentRefusalAsync(outcome.Conflict!, "AssessmentBuilderAgentConflictMSG", card);
            }
            else if (outcome.Status == AssessmentBuilderSaveStatus.Saved)
            {
                if (questionId > 0) EndAgentHighlights(questionId);
                await LoadAsync();
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Error saving question: {0}", ex.Message);
            await ShowErrorAsync(Localizer["ErrorSavingQuestionMSG"]);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool PersistCard(AssessmentQuestionCardViewModel card)
    {
        int questionId;

        if (card.Id == 0)
        {
            var entity = ToQuestion(card);
            var result = AssessmentsService.CreateQuestion(_assessment.Id, entity);
            if (result.Item1 != 0 || result.Item2 is null) return false;
            questionId = result.Item2.Id;
            // The user's own new question: never lit as one an agent's batch created.
            lock (_knownIds) _knownIds.Add(questionId);
            card.SetId(questionId);
        }
        else
        {
            var entity = ToQuestion(card);
            var dto = new AssessmentQuestionDto();
            entity.Adapt(dto);
            var result = AssessmentsService.UpdateQuestion(_assessment.Id, dto);
            if (result.Item1 != 0) return false;
            questionId = card.Id;
        }

        card.MarkSaved();
        return PersistOptions(card, questionId);
    }

    /// <summary>
    /// The question a card describes, every authored field included (M85, S71 D15). T558: the rule and entity filter the card
    /// did not change are the server's, never rebuilt from a card whose pickers were not filled.
    /// </summary>
    private AssessmentQuestion ToQuestion(AssessmentQuestionCardViewModel card) => card.CompleteRow(new AssessmentQuestion
    {
        Id = card.Id,
        AssessmentId = _assessment.Id,
        Question = card.QuestionText,
        PageNumber = card.Page,
        Order = card.Order,
        ExplanationMarkdown = string.IsNullOrWhiteSpace(card.Explanation) ? null : card.Explanation,
        ConditionJson = card.BuildConditionJson(),
        AnswerType = card.AnswerType,
        MinValue = card.IsNumber ? card.MinValue : null,
        MaxValue = card.IsNumber ? card.MaxValue : null,
        EntityFilterJson = card.BuildEntityFilterJson(out _)
    });

    private bool PersistOptions(AssessmentQuestionCardViewModel card, int questionId)
    {
        // M85 (S71 D12): a question that is no longer a choice keeps no options — the server refuses new ones, and the
        // ones it had are deleted. The editor keeps them until the save, so switching back before saving loses nothing.
        var keepsOptions = card.ShowsOptions;
        var newOptions = keepsOptions
            ? card.Options.Where(o => o.Id == 0).Select(o => o.ToEntity(_assessment.Id, questionId)).ToList()
            : new List<AssessmentAnswer>();
        var existingOptions = keepsOptions
            ? card.Options.Where(o => o.Id > 0).Select(o => o.ToEntity(_assessment.Id, questionId)).ToList()
            : new List<AssessmentAnswer>();
        var removedOptions = card.RemovedOptions
            .Concat(keepsOptions ? [] : card.Options.Where(o => o.Id > 0))
            .Select(o => o.ToEntity(_assessment.Id, questionId)).ToList();

        if (AssessmentsService.CreateAnswers(_assessment.Id, questionId, newOptions).Item1 != 0) return false;
        if (AssessmentsService.UpdateAnswers(_assessment.Id, questionId, existingOptions).Item1 != 0) return false;
        if (removedOptions.Count > 0 && AssessmentsService.DeleteAnswers(_assessment.Id, questionId, removedOptions) != 0) return false;

        return true;
    }

    public async Task DeleteCardAsync(AssessmentQuestionCardViewModel card)
    {
        if (!await ConfirmationDialog.ConfirmDeleteAsync(card.DisplayText)) return;

        if (card.Id == 0)
        {
            Questions.Remove(card);
            this.RaisePropertyChanged(nameof(HasQuestions));
            return;
        }

        IsBusy = true;
        try
        {
            // T554: a deletion confirmed on an older copy than an agent's change is refused like a save.
            var outcome = await _cowork.SaveAsync(CopiesOf(card), () => Task.Run(() => AssessmentsService.DeleteQuestion(_assessment.Id, card.Id) == 0));
            if (outcome.Status == AssessmentBuilderSaveStatus.Refused)
                await ShowAgentRefusalAsync(outcome.Conflict!, "AssessmentBuilderAgentConflictMSG", card);
            else if (outcome.Status == AssessmentBuilderSaveStatus.Saved) await LoadAsync();
            else await ShowErrorAsync(Localizer["ErrorDeletingAssessmentQuestionMSG"]);
        }
        finally
        {
            IsBusy = false;
        }
    }

    #endregion

    #region REORDER

    public void MoveUp(AssessmentQuestionCardViewModel card) => _ = MoveAsync(card, -1);
    public void MoveDown(AssessmentQuestionCardViewModel card) => _ = MoveAsync(card, +1);

    private async Task MoveAsync(AssessmentQuestionCardViewModel card, int direction)
    {
        // Swap on the page, or cross to the adjacent page at its edge (AssessmentQuestionReorder).
        var before = Questions.ToDictionary(c => c, c => (c.Page, c.Order));
        var changed = AssessmentQuestionReorder.Move(Questions, card, direction).ToList();

        ResortInMemory();

        if (changed.Count == 0) return;
        var moved = changed.Where(c => c.Id > 0).ToList();
        IsBusy = true;
        try
        {
            // T554: the reorder sends each moved question whole (S71 D15), so it is refused over an agent's change too;
            // the positions go back, and the list follows the agent's change.
            var outcome = await _cowork.SaveAsync(moved.Select(c => c.Copy), () => Task.Run(() => PersistPositions(moved)));
            // Review #2: the server holds each moved row as the card does now, so its new position is no unsaved edit.
            if (outcome.Status == AssessmentBuilderSaveStatus.Saved) foreach (var c in moved) c.AcceptRowAsSaved();
            if (outcome.Status == AssessmentBuilderSaveStatus.Refused)
            {
                foreach (var (c, (page, order)) in before) (c.Page, c.Order) = (page, order);
                ResortInMemory();
                await ShowAgentRefusalAsync(outcome.Conflict!, "AssessmentBuilderAgentReorderConflictMSG");
                if (!outcome.Conflict!.InFlight) await RefreshFromServerAsync();
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Error reordering questions: {0}", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Sends the moved questions as the cards hold them; false when the server refused one.</summary>
    private bool PersistPositions(IReadOnlyList<AssessmentQuestionCardViewModel> moved)
    {
        var ok = true;
        foreach (var c in moved)
        {
            // Since S71 D15 an update writes every field, so the reorder sends the question as saved.
            var dto = new AssessmentQuestionDto();
            ToQuestion(c).Adapt(dto);
            var result = AssessmentsService.UpdateQuestion(_assessment.Id, dto);
            if (result.Item1 == 0) continue;
            Logger.Error("Reordering question {0} was refused by the server", c.Id);
            ok = false;
        }
        return ok;
    }

    private void ResortInMemory()
    {
        var ordered = Questions.OrderBy(q => q.Page).ThenBy(q => q.Order).ToList();
        for (var i = 0; i < ordered.Count; i++)
            ordered[i].IsFirstOnPage = i == 0 || ordered[i - 1].Page != ordered[i].Page;
        Questions = new ObservableCollection<AssessmentQuestionCardViewModel>(ordered);
    }

    #endregion

    private static async Task ShowErrorAsync(string message)
    {
        await MessageBoxManager.GetMessageBoxStandard(new MessageBoxStandardParams
        {
            ContentTitle = Localizer["Error"],
            ContentMessage = message,
            Icon = Icon.Error
        }).ShowAsync();
    }
}
