using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using RxVoid = ReactiveUI.Primitives.RxVoid;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Tools;
using Model.Assessments;
using ReactiveUI;

namespace GUIClient.ViewModels.Assessments;

/// <summary>
/// Row view-model for a single question inside the paged assessment-run viewer.
/// Wraps the question, the list of predefined answers a respondent may pick, the
/// currently selected answer and the rich-text explanation. Selecting an answer
/// raises <see cref="AnswerChanged"/> so the parent viewer can debounce-save the draft.
///
/// Since GitHub #80 (S44) it also carries the assessor's comment on the answer, raising
/// <see cref="CommentChanged"/> for the same debounced save, and the answer's evidence files.
/// </summary>
public class AssessmentRunQuestionViewModel : ReactiveObject
{
    public AssessmentQuestion Question { get; }

    public int QuestionId => Question.Id;

    public string QuestionText => Question.Question;

    public string? ExplanationMarkdown => Question.ExplanationMarkdown;

    public bool HasExplanation => !string.IsNullOrWhiteSpace(Question.ExplanationMarkdown);

    public bool IsNested => Question.ParentQuestionId is not null;

    public ObservableCollection<AssessmentAnswer> AvailableAnswers { get; }

    #region ANSWER TYPE (M85, S71)

    public AssessmentAnswerType AnswerType => Question.AnswerType;

    public bool IsMultipleChoice => AnswerType == AssessmentAnswerType.MultipleChoice;
    public bool IsDropdown => AnswerType == AssessmentAnswerType.Dropdown;
    public bool IsText => AnswerType == AssessmentAnswerType.Text;
    public bool IsDate => AnswerType == AssessmentAnswerType.Date;
    public bool IsNumber => AnswerType == AssessmentAnswerType.Number;
    public bool IsFile => AnswerType == AssessmentAnswerType.File;
    public bool IsEntity => AnswerType == AssessmentAnswerType.Entity;

    /// <summary>Whether the answer is one of the question's options (and so scored).</summary>
    public bool HasOptions => AssessmentAnswerTypeRules.HasOptions(AnswerType);

    /// <summary>Whether a typed value (text, date, number, entity) can be cleared with the clear button.</summary>
    public bool CanClearValue => IsDate || IsNumber || IsEntity;

    public int TextMaxLength => AssessmentAnswerValue.MaxTextLength;

    private string? _textValue;
    /// <summary>The free-text answer; every change is debounce-saved trimmed.</summary>
    public string? TextValue
    {
        get => _textValue;
        set
        {
            if (string.Equals(_textValue, value, StringComparison.Ordinal)) return;
            this.RaiseAndSetIfChanged(ref _textValue, value);
            RaiseAnswered();
            Notify(AssessmentAnswerValue.Encode(value?.Trim()));
        }
    }

    private DateTimeOffset? _dateValue;
    /// <summary>The date answer as the date picker holds it; stored as its calendar date.</summary>
    public DateTimeOffset? DateValue
    {
        get => _dateValue;
        set
        {
            if (Nullable.Equals(_dateValue, value)) return;
            this.RaiseAndSetIfChanged(ref _dateValue, value);
            RaiseAnswered();
            Notify(AssessmentAnswerTypeChoices.DateContent(value));
        }
    }

    private decimal? _numberValue;
    /// <summary>The number answer, typed in the screen's culture and stored culture-free.</summary>
    public decimal? NumberValue
    {
        get => _numberValue;
        set
        {
            if (_numberValue == value) return;
            this.RaiseAndSetIfChanged(ref _numberValue, value);
            RaiseAnswered();
            Notify(AssessmentAnswerTypeChoices.NumberContent(value));
        }
    }

    /// <summary>The bounds the number box enforces: the question's range, else what the stored column holds.</summary>
    public decimal NumberMinimum => Question.MinValue ?? -AssessmentAnswerValue.MaxNumberMagnitude;

    public decimal NumberMaximum => Question.MaxValue ?? AssessmentAnswerValue.MaxNumberMagnitude;

    /// <summary>The range hint under the number box (localized by the viewer); empty when the question has none.</summary>
    public string NumberRangeText { get; set; } = string.Empty;

    public bool HasNumberRange => !string.IsNullOrEmpty(NumberRangeText);

    private int? _entityId;
    /// <summary>The entity chosen; null when none is, or when the one chosen was deleted (its label stays).</summary>
    public int? EntityId => _entityId;

    private string? _entityLabel;
    /// <summary>The label of the entity chosen, as recorded with the answer.</summary>
    public string? EntityLabel => _entityLabel;

    private string? _entitySearchText;
    /// <summary>The picker's text: the chosen entity's label, or what the assessor is typing to find one.</summary>
    public string? EntitySearchText
    {
        get => _entitySearchText;
        set => this.RaiseAndSetIfChanged(ref _entitySearchText, value);
    }

    private AssessmentEntityOption? _selectedEntity;
    /// <summary>
    /// The suggestion picked. A null write — the box does it whenever its text matches no suggestion — keeps the answer:
    /// only the clear button clears it.
    /// </summary>
    public AssessmentEntityOption? SelectedEntity
    {
        get => _selectedEntity;
        set
        {
            if (value is null) return;
            this.RaiseAndSetIfChanged(ref _selectedEntity, value);
            _entityId = value.Id;
            _entityLabel = value.Label;
            RaiseAnswered();
            Notify(AssessmentAnswerValue.Encode(value.Label));
        }
    }

    /// <summary>What the entity picker asks the server; set by the viewer, which owns the services.</summary>
    public Func<string?, CancellationToken, Task<IEnumerable<object>>>? EntityPopulator { get; private set; }

    public TimeSpan EntitySearchDelay => TimeSpan.FromMilliseconds(300);

    /// <summary>Clears a date, number or entity answer (a text answer is cleared by emptying the box).</summary>
    public ReactiveCommand<RxVoid, RxVoid> ClearValueCommand { get; }

    private bool _isEntityRedacted;
    /// <summary>
    /// The answer names an entity outside this reader's scope (S71 D16): the server withheld it, so it shows as answered
    /// with a note, and it cannot be changed or cleared from here.
    /// </summary>
    public bool IsEntityRedacted => _isEntityRedacted;

    public string EntityRedactedText { get; private set; } = string.Empty;

    /// <summary>Whether the value controls take changes; false only for a withheld entity.</summary>
    public bool CanChangeValue => !_isEntityRedacted;

    public void MarkEntityRedacted(string text)
    {
        _isEntityRedacted = true;
        EntityRedactedText = text;
        this.RaisePropertyChanged(nameof(IsEntityRedacted));
        this.RaisePropertyChanged(nameof(EntityRedactedText));
        this.RaisePropertyChanged(nameof(CanChangeValue));
        RaiseAnswered();
    }

    /// <summary>Raised when the attached files change, which is what answers a file question.</summary>
    public void RaiseEvidenceChanged() => RaiseAnswered();

    /// <summary>The decoded value of the answer as it would be stored, for the viewer's answered and progress state.</summary>
    public string? CurrentValue => AnswerType switch
    {
        AssessmentAnswerType.MultipleChoice or AssessmentAnswerType.Dropdown => _selectedAnswer?.Answer,
        AssessmentAnswerType.Text => _textValue?.Trim(),
        AssessmentAnswerType.Date => _dateValue is null ? null : AssessmentAnswerLink.DecodeText(AssessmentAnswerTypeChoices.DateContent(_dateValue)),
        AssessmentAnswerType.Number => _numberValue is null ? null : AssessmentAnswerLink.DecodeText(AssessmentAnswerTypeChoices.NumberContent(_numberValue)),
        AssessmentAnswerType.Entity => _entityLabel,
        _ => null
    };

    /// <summary>Restores a saved answer of any type without raising the auto-save event (used when loading drafts).</summary>
    public void RestoreValueSilently(string? decodedValue, AssessmentAnswer? option, int? entityId)
    {
        _suppressNotify = true;
        try
        {
            switch (AnswerType)
            {
                case AssessmentAnswerType.MultipleChoice:
                case AssessmentAnswerType.Dropdown:
                    SelectedAnswer = option;
                    break;
                case AssessmentAnswerType.Text:
                    TextValue = decodedValue;
                    break;
                case AssessmentAnswerType.Date:
                    DateValue = AssessmentAnswerTypeChoices.DateOf(decodedValue);
                    break;
                case AssessmentAnswerType.Number:
                    NumberValue = AssessmentAnswerTypeChoices.NumberOf(decodedValue);
                    break;
                case AssessmentAnswerType.Entity:
                    _entityId = entityId;
                    _entityLabel = string.IsNullOrWhiteSpace(decodedValue) ? null : decodedValue;
                    EntitySearchText = _entityLabel;
                    RaiseAnswered();
                    break;
            }
        }
        finally
        {
            _suppressNotify = false;
        }
    }

    /// <summary>Wires the entity picker to the viewer's search.</summary>
    public void ConfigureEntitySearch(Func<AssessmentRunQuestionViewModel, string?, CancellationToken, Task<IEnumerable<object>>> search)
    {
        EntityPopulator = (text, ct) => search(this, text, ct);
        this.RaisePropertyChanged(nameof(EntityPopulator));
    }

    private void ClearValue()
    {
        switch (AnswerType)
        {
            case AssessmentAnswerType.Date:
                DateValue = null;
                break;
            case AssessmentAnswerType.Number:
                NumberValue = null;
                break;
            case AssessmentAnswerType.Entity:
                if (_isEntityRedacted || (_entityId is null && _entityLabel is null)) return;
                _entityId = null;
                _entityLabel = null;
                _selectedEntity = null;
                this.RaisePropertyChanged(nameof(SelectedEntity));
                EntitySearchText = null;
                RaiseAnswered();
                Notify(AssessmentAnswerValue.Encode(null));
                break;
        }
    }

    private void Notify(string contentJson)
    {
        if (_suppressNotify) return;
        AnswerChanged?.Invoke(this, contentJson);
    }

    private void RaiseAnswered() => this.RaisePropertyChanged(nameof(IsAnswered));

    #endregion

    /// <summary>Raised when the selected answer changes; the argument is the answer content JSON.</summary>
    public event Action<AssessmentRunQuestionViewModel, string>? AnswerChanged;

    /// <summary>Raised when the assessor edits the comment; the argument is the comment as typed.</summary>
    public event Action<AssessmentRunQuestionViewModel, string?>? CommentChanged;

    private bool _suppressNotify;

    private AssessmentAnswer? _selectedAnswer;
    public AssessmentAnswer? SelectedAnswer
    {
        get => _selectedAnswer;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedAnswer, value);
            this.RaisePropertyChanged(nameof(IsAnswered));
            if (_suppressNotify) return;
            // The server stores the answer text JSON-encoded; it trims the surrounding
            // quotes when evaluating conditional logic, so a plain JSON string is enough.
            var content = JsonSerializer.Serialize(value?.Answer ?? string.Empty);
            AnswerChanged?.Invoke(this, content);
        }
    }

    private bool _isAgentChanged;
    /// <summary>M88 (T566): an agent answered, commented or gave evidence to this question and the user has not seen it yet.</summary>
    public bool IsAgentChanged
    {
        get => _isAgentChanged;
        private set => this.RaiseAndSetIfChanged(ref _isAgentChanged, value);
    }

    private string? _agentChangedTip;
    /// <summary>M88 (T566): who changed it, so colour is never the only signal.</summary>
    public string? AgentChangedTip
    {
        get => _agentChangedTip;
        private set => this.RaiseAndSetIfChanged(ref _agentChangedTip, value);
    }

    public void SetAgentHighlight(bool lit, string? tip)
    {
        IsAgentChanged = lit;
        AgentChangedTip = lit ? tip : null;
    }

    /// <summary>Whether the question is answered: its value, or for a file question its attached files (S71 D7).</summary>
    public bool IsAnswered => _isEntityRedacted || AssessmentAnswerTypeChoices.IsAnswered(AnswerType, CurrentValue, Evidence.Count);

    private bool _suppressCommentNotify;

    private string? _comment;
    /// <summary>The assessor's comment on this answer.</summary>
    public string? Comment
    {
        get => _comment;
        set
        {
            if (string.Equals(_comment, value, StringComparison.Ordinal)) return;
            this.RaiseAndSetIfChanged(ref _comment, value);
            if (_suppressCommentNotify) return;
            CommentChanged?.Invoke(this, value);
        }
    }

    /// <summary>The comment box's length cap, the same bound the server enforces.</summary>
    public int CommentMaxLength => AssessmentEvidencePolicy.MaxCommentLength;

    private bool _canEditComment = true;
    public bool CanEditComment
    {
        get => _canEditComment;
        set => this.RaiseAndSetIfChanged(ref _canEditComment, value);
    }

    /// <summary>The evidence files attached to this answer.</summary>
    public ObservableCollection<AssessmentEvidenceItemViewModel> Evidence { get; } = new();

    private bool _canAttachEvidence;
    /// <summary>Whether the attach button is offered: a real, open run.</summary>
    public bool CanAttachEvidence
    {
        get => _canAttachEvidence;
        private set => this.RaiseAndSetIfChanged(ref _canAttachEvidence, value);
    }

    /// <summary>Opens the file picker and attaches the chosen file; a no-op until the viewer configures it.</summary>
    public ReactiveCommand<RxVoid, RxVoid> AttachEvidenceCommand { get; private set; }

    private GUIClient.Tools.AssessmentRiskLinks.AssessmentRiskLinksPanelViewModel? _risks;
    /// <summary>
    /// M86 (T546, S72): the answer's "Risks" row, kept by the viewer per question so it survives page changes. Null in
    /// a preview and when the run's links could not be read (the run's own panel says so).
    /// </summary>
    public GUIClient.Tools.AssessmentRiskLinks.AssessmentRiskLinksPanelViewModel? Risks
    {
        get => _risks;
        set
        {
            this.RaiseAndSetIfChanged(ref _risks, value);
            this.RaisePropertyChanged(nameof(HasRisks));
        }
    }

    public bool HasRisks => _risks is not null;

    public AssessmentRunQuestionViewModel(AssessmentQuestion question, ObservableCollection<AssessmentAnswer> availableAnswers)
    {
        Question = question;
        AvailableAnswers = availableAnswers;
        AttachEvidenceCommand = ReactiveCommand.Create(() => { });
        ClearValueCommand = ReactiveCommand.Create(ClearValue);
    }

    /// <summary>Sets the selected answer without raising the auto-save event (used when loading drafts).</summary>
    public void SetSelectedAnswerSilently(AssessmentAnswer? answer)
    {
        _suppressNotify = true;
        SelectedAnswer = answer;
        _suppressNotify = false;
    }

    /// <summary>Sets the comment without raising the auto-save event (used when loading drafts).</summary>
    public void SetCommentSilently(string? comment)
    {
        _suppressCommentNotify = true;
        Comment = comment;
        _suppressCommentNotify = false;
    }

    /// <summary>
    /// Wires the attach command to the viewer, which owns the file picker and the services, and says
    /// whether attaching is offered at all.
    /// </summary>
    public void ConfigureEvidence(bool canAttach, Func<AssessmentRunQuestionViewModel, Task> attach)
    {
        CanAttachEvidence = canAttach;
        AttachEvidenceCommand = ReactiveCommand.CreateFromTask(() => attach(this));
        this.RaisePropertyChanged(nameof(AttachEvidenceCommand));
    }
}
