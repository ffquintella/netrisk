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
using GUIClient.ViewModels.Dialogs;
using Mapster;
using MsBox.Avalonia;
using MsBox.Avalonia.Dto;
using MsBox.Avalonia.Enums;
using ReactiveUI;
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
    #endregion

    private IAssessmentsService AssessmentsService { get; } = GetService<IAssessmentsService>();
    private IDialogService DialogService { get; } = GetService<IDialogService>();
    private IEntitiesService EntitiesService { get; } = GetService<IEntitiesService>();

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
        AddQuestionCommand = ReactiveCommand.Create(() => AddCard(NextPage(onNewPage: false)));
        AddPageCommand = ReactiveCommand.Create(() => AddCard(NextPage(onNewPage: true)));
        PreviewCommand = ReactiveCommand.CreateFromTask(PreviewAsync);
        if (_assessment.Id > 0) _ = LoadAsync();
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
            var (questions, answers) = await Task.Run(() =>
            {
                var q = AssessmentsService.GetAssessmentQuestions(_assessment.Id) ?? new List<AssessmentQuestion>();
                var a = AssessmentsService.GetAssessmentAnswers(_assessment.Id) ?? new List<AssessmentAnswer>();
                return (q, a);
            });

            var answersByQuestion = answers.GroupBy(a => a.QuestionId)
                .ToDictionary(g => g.Key, g => g.ToList());

            var cards = questions
                .OrderBy(q => q.PageNumber).ThenBy(q => q.Order)
                .Select(q => new AssessmentQuestionCardViewModel(this, _assessment.Id, q,
                    answersByQuestion.TryGetValue(q.Id, out var qa) ? qa : null, AnswerTypeOptions))
                .ToList();

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                Questions = new ObservableCollection<AssessmentQuestionCardViewModel>(cards);
                ResortInMemory();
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
            IsEditing = true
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
            var success = await Task.Run(() => PersistCard(card));
            if (success) await LoadAsync();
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

    /// <summary>The question a card describes, every authored field included (M85, S71 D15).</summary>
    private AssessmentQuestion ToQuestion(AssessmentQuestionCardViewModel card) => new()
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
    };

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
            var ok = await Task.Run(() => AssessmentsService.DeleteQuestion(_assessment.Id, card.Id) == 0);
            if (ok) await LoadAsync();
            else await ShowErrorAsync(Localizer["ErrorDeletingAssessmentQuestionMSG"]);
        }
        finally
        {
            IsBusy = false;
        }
    }

    #endregion

    #region REORDER

    public void MoveUp(AssessmentQuestionCardViewModel card) => Move(card, -1);
    public void MoveDown(AssessmentQuestionCardViewModel card) => Move(card, +1);

    private void Move(AssessmentQuestionCardViewModel card, int direction)
    {
        // Swap on the page, or cross to the adjacent page at its edge (AssessmentQuestionReorder).
        var changed = AssessmentQuestionReorder.Move(Questions, card, direction).ToList();

        ResortInMemory();

        if (changed.Count == 0) return;
        IsBusy = true;
        _ = Task.Run(() =>
        {
            try
            {
                foreach (var c in changed.Where(c => c.Id > 0))
                {
                    // Since S71 D15 an update writes every field, so the reorder sends the question as saved.
                    var dto = new AssessmentQuestionDto();
                    ToQuestion(c).Adapt(dto);
                    var result = AssessmentsService.UpdateQuestion(_assessment.Id, dto);
                    if (result.Item1 != 0) Logger.Error("Reordering question {0} was refused by the server", c.Id);
                }
            }
            catch (Exception ex)
            {
                Logger.Error("Error reordering questions: {0}", ex.Message);
            }
            finally
            {
                Dispatcher.UIThread.Post(() => IsBusy = false);
            }
        });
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
