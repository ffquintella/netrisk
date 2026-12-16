using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive;
using System.Text.Json;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Agents;
using GUIClient.Tools;
using Model.Assessments;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.ViewModels.Assessments;

/// <summary>
/// One question card in the inline assessment builder. Shows a compact summary when
/// collapsed and an in-place editor (text, page, order, rich-text explanation, answer
/// options and a structured show/hide rule) when expanded — no modal dialog.
/// </summary>
public class AssessmentQuestionCardViewModel : ReactiveObject, IPlacedQuestion
{
    private readonly AssessmentBuilderViewModel _parent;

    public int Id { get; private set; }
    public int AssessmentId { get; }

    public AssessmentQuestionCardViewModel(AssessmentBuilderViewModel parent, int assessmentId, AssessmentQuestion? question,
        IEnumerable<AssessmentAnswer>? answers, IReadOnlyList<AnswerTypeOption> answerTypeOptions)
    {
        _parent = parent;
        AssessmentId = assessmentId;
        AnswerTypeOptions = answerTypeOptions;
        _answerTypeOption = answerTypeOptions.FirstOrDefault(o => o.Type == (question?.AnswerType ?? AssessmentAnswerType.MultipleChoice))
                            ?? answerTypeOptions[0];
        StoredAnswerType = question?.AnswerType ?? AssessmentAnswerType.MultipleChoice;
        PreviewFilterCommand = ReactiveCommand.CreateFromTask(() => _parent.PreviewEntityFilterAsync(this));
        ValidateFilterCommand = ReactiveCommand.CreateFromTask(() => _parent.ValidateEntityFilterAsync(this));
        RemoveFilterTypeCommand = ReactiveCommand.Create<string>(RemoveFilterType);
        FilterTypes.CollectionChanged += (_, _) =>
        {
            this.RaisePropertyChanged(nameof(FilterTypesText));
            this.RaisePropertyChanged(nameof(HasFilterTypes));
        };

        EditCommand = ReactiveCommand.Create(() => _parent.BeginEdit(this));
        SaveCommand = ReactiveCommand.CreateFromTask(() => _parent.SaveCardAsync(this));
        CancelCommand = ReactiveCommand.Create(() => _parent.CancelEdit(this));
        DeleteCommand = ReactiveCommand.CreateFromTask(() => _parent.DeleteCardAsync(this));
        MoveUpCommand = ReactiveCommand.Create(() => _parent.MoveUp(this));
        MoveDownCommand = ReactiveCommand.Create(() => _parent.MoveDown(this));
        AddOptionCommand = ReactiveCommand.Create(AddOption);
        RemoveOptionCommand = ReactiveCommand.Create<AssessmentAnswerEditViewModel>(RemoveOption);
        ReloadCommand = ReactiveCommand.CreateFromTask(() => _parent.ReloadCardAsync(this));

        if (question is not null)
        {
            Id = question.Id;
            _questionText = question.Question;
            _page = question.PageNumber;
            _order = question.Order;
            _explanation = question.ExplanationMarkdown ?? string.Empty;
            _minValue = question.MinValue;
            _maxValue = question.MaxValue;
            string storedTypes;
            (_pendingFilterRootId, _filterIncludeRoot, storedTypes, _filterText) =
                AssessmentAnswerTypeChoices.EntityFilterFields(question.EntityFilterJson);
            foreach (var t in storedTypes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                FilterTypes.Add(t);
        }

        LoadCondition(question?.ConditionJson);
        // T558: what the server stored, to send back for the rule and filter this card never rebuilt (see CompleteRow).
        _loadedRow = question is null ? AssessmentQuestionLoadedRow.None
            : new AssessmentQuestionLoadedRow(question, RuleFingerprint(), FilterFingerprint());

        if (answers is not null)
            foreach (var a in answers.OrderBy(a => a.Order))
                Options.Add(new AssessmentAnswerEditViewModel(a));

        Options.CollectionChanged += (_, _) => this.RaisePropertyChanged(nameof(HasOptions));
        _baseline = new AssessmentCardBaseline(RowFingerprint(), OptionsFingerprint());
    }

    #region AGENT CO-WORK (M87, T554)

    /// <summary>When the server copy this card was built from was read: an agent's change after it makes its write refused.</summary>
    public DateTimeOffset CopyLoadedAt { get; init; }

    // The editable values as built from the server — question row and options apart — to tell unsaved edits.
    private readonly AssessmentCardBaseline _baseline;

    /// <summary>Whether the user changed anything the server does not hold (an agent's refresh then keeps the card as it is).</summary>
    public bool IsDirty => Id == 0 || _baseline.IsDirty(RowFingerprint(), OptionsFingerprint(), RemovedOptions.Count);

    /// <summary>Review #2: the server took this card's question row as it stands (a saved reorder sends it whole).</summary>
    public void AcceptRowAsSaved() => _baseline.AcceptRow(RowFingerprint());

    private string RowFingerprint() => AssessmentBuilderCowork.Fingerprint(QuestionText, Page, Order, Explanation, (int)AnswerType,
        MinValue, MaxValue, ConditionEnabled, ConditionSourceId, ConditionOperator?.Token, ConditionValue,
        FilterRoot?.Id ?? (FilterRootChoices.Count == 0 ? _pendingFilterRootId : null), FilterIncludeRoot, FilterTypesText,
        FilterText);

    // The rule and the filter as the form fields read them. Opening a card only fills its pickers, so neither changes by it.
    private string RuleFingerprint() =>
        AssessmentBuilderCowork.Fingerprint(ConditionEnabled, ConditionSourceId, ConditionOperator?.Token, ConditionValue);

    private string FilterFingerprint() => AssessmentBuilderCowork.Fingerprint((int)AnswerType,
        FilterRoot?.Id ?? _pendingFilterRootId, FilterIncludeRoot, FilterTypesText, FilterText);

    private readonly AssessmentQuestionLoadedRow _loadedRow;

    /// <summary>
    /// T558: the row to write for this card — <paramref name="row"/> as the builder built it from the card, with the rule
    /// and entity filter the server stored kept wherever the user did not change them. A card never opened has no source
    /// question picked for its rule, so built from the card alone its row carries no rule and the update would clear it.
    /// </summary>
    public AssessmentQuestion CompleteRow(AssessmentQuestion row) => _loadedRow.Complete(row, RuleFingerprint(), FilterFingerprint());

    private string OptionsFingerprint() =>
        string.Join('\u001e', Options.Select(o => AssessmentBuilderCowork.Fingerprint(o.Id, o.Answer, o.Risk, o.Subject)));

    private bool _isAgentChanged;
    /// <summary>An agent changed this question, one of its options or its rule, and the user has not marked it as seen.</summary>
    public bool IsAgentChanged
    {
        get => _isAgentChanged;
        private set => this.RaiseAndSetIfChanged(ref _isAgentChanged, value);
    }

    private string? _agentChangedTip;
    /// <summary>The tooltip naming the agent, on a lit card only.</summary>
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

    private AgentItemChange? _agentStaleBy;
    /// <summary>
    /// The agent change after which this card's copy was read, once known: its save, deletion and any reorder moving it are
    /// refused until it is reloaded — even after presence is cleared (review #1). Only a reload (a new card) ends it.
    /// </summary>
    public AgentItemChange? AgentStaleBy
    {
        get => _agentStaleBy;
        private set
        {
            this.RaiseAndSetIfChanged(ref _agentStaleBy, value);
            this.RaisePropertyChanged(nameof(IsAgentStale));
        }
    }

    public bool IsAgentStale => AgentStaleBy is not null;

    /// <summary>The server copy a write of this card would send, as the agent guard weighs it.</summary>
    public AssessmentBuilderCopy Copy => new(CopyLoadedAt, AgentStaleBy);

    private string _agentStaleNotice = string.Empty;
    public string AgentStaleNotice
    {
        get => _agentStaleNotice;
        private set => this.RaiseAndSetIfChanged(ref _agentStaleNotice, value);
    }

    public void MarkAgentStale(AgentItemChange change, string notice)
    {
        AgentStaleNotice = notice;
        AgentStaleBy = change;
    }

    /// <summary>Discards this card's edits and rebuilds it from the server (the agent's version).</summary>
    public ReactiveCommand<RxVoid, RxVoid> ReloadCommand { get; }

    #endregion

    #region COMMANDS

    public ReactiveCommand<RxVoid, RxVoid> EditCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> SaveCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> CancelCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> DeleteCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> MoveUpCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> MoveDownCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> AddOptionCommand { get; }
    public ReactiveCommand<AssessmentAnswerEditViewModel, RxVoid> RemoveOptionCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> PreviewFilterCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> ValidateFilterCommand { get; }

    public ReactiveCommand<string, RxVoid> RemoveFilterTypeCommand { get; }

    #endregion

    #region ANSWER TYPE (M85, S71)

    /// <summary>The types the picker offers, labelled by the builder; one list shared by every card.</summary>
    public IReadOnlyList<AnswerTypeOption> AnswerTypeOptions { get; }

    /// <summary>The type the question has on the server; a change from it is checked against other questions' rules.</summary>
    public AssessmentAnswerType StoredAnswerType { get; private set; }

    private AnswerTypeOption _answerTypeOption;

    /// <summary>
    /// The picked type. A null write is ignored: the ComboBox writes null whenever it cannot resolve the current value,
    /// and that must not change the question's type.
    /// </summary>
    public AnswerTypeOption? SelectedAnswerTypeOption
    {
        get => _answerTypeOption;
        set
        {
            if (value is null) return;
            this.RaiseAndSetIfChanged(ref _answerTypeOption, value);
            this.RaisePropertyChanged(nameof(AnswerType));
            this.RaisePropertyChanged(nameof(ShowsOptions));
            this.RaisePropertyChanged(nameof(IsNumber));
            this.RaisePropertyChanged(nameof(IsEntity));
            this.RaisePropertyChanged(nameof(TypeLabel));
        }
    }

    public AssessmentAnswerType AnswerType => _answerTypeOption.Type;

    /// <summary>Whether the options editor is shown: multiple choice and drop-down only.</summary>
    public bool ShowsOptions => AssessmentAnswerTypeRules.HasOptions(AnswerType);

    public bool IsNumber => AnswerType == AssessmentAnswerType.Number;

    public bool IsEntity => AnswerType == AssessmentAnswerType.Entity;

    /// <summary>The type's label, for the collapsed summary.</summary>
    public string TypeLabel => _answerTypeOption.Label;

    private decimal? _minValue;
    public decimal? MinValue
    {
        get => _minValue;
        set => this.RaiseAndSetIfChanged(ref _minValue, value);
    }

    private decimal? _maxValue;
    public decimal? MaxValue
    {
        get => _maxValue;
        set => this.RaiseAndSetIfChanged(ref _maxValue, value);
    }

    /// <summary>The lowest and highest values the range boxes accept: what the stored column holds.</summary>
    public decimal NumberLimit => AssessmentAnswerValue.MaxNumberMagnitude;

    public decimal NegativeNumberLimit => -AssessmentAnswerValue.MaxNumberMagnitude;

    /// <summary>The entities the subtree picker offers (filled by the builder when an entity card is edited).</summary>
    public ObservableCollection<EntityRefItem> FilterRootChoices { get; } = new();

    private int? _pendingFilterRootId;

    private EntityRefItem? _filterRoot;
    public EntityRefItem? FilterRoot
    {
        get => _filterRoot;
        set => this.RaiseAndSetIfChanged(ref _filterRoot, value);
    }

    private bool _filterIncludeRoot;
    public bool FilterIncludeRoot
    {
        get => _filterIncludeRoot;
        set => this.RaiseAndSetIfChanged(ref _filterIncludeRoot, value);
    }

    /// <summary>The entity types the combobox offers (the definitions of the entity configuration, filled by the builder).</summary>
    public ObservableCollection<string> TypeChoices { get; } = new();

    /// <summary>The types the answer is limited to; empty for every type.</summary>
    public ObservableCollection<string> FilterTypes { get; } = new();

    /// <summary>The stored form of <see cref="FilterTypes"/>: names joined by commas.</summary>
    public string FilterTypesText => string.Join(", ", FilterTypes);

    private string? _typeToAdd;
    /// <summary>The combobox's selection: choosing a type adds it to <see cref="FilterTypes"/> and clears the box.</summary>
    public string? TypeToAdd
    {
        get => _typeToAdd;
        set
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            AddFilterType(value);
            this.RaiseAndSetIfChanged(ref _typeToAdd, value);
            // Back to empty so the same type can be chosen again after it is removed.
            _typeToAdd = null;
            this.RaisePropertyChanged(nameof(TypeToAdd));
        }
    }

    public bool HasFilterTypes => FilterTypes.Count > 0;

    public void AddFilterType(string type)
    {
        type = type.Trim();
        if (type.Length == 0 || FilterTypes.Any(t => string.Equals(t, type, StringComparison.OrdinalIgnoreCase))) return;
        FilterTypes.Add(type);
    }

    public void RemoveFilterType(string type) => FilterTypes.Remove(type);

    /// <summary>Fills the type combobox, keeping the types already chosen.</summary>
    public void SetTypeChoices(IEnumerable<string> types)
    {
        TypeChoices.Clear();
        foreach (var t in types) TypeChoices.Add(t);
    }

    private string _filterText = string.Empty;
    public string FilterText
    {
        get => _filterText;
        set => this.RaiseAndSetIfChanged(ref _filterText, value);
    }

    private string _filterPreviewText = string.Empty;
    /// <summary>The last preview's result: how many entities match, or why the filter is refused.</summary>
    public string FilterPreviewText
    {
        get => _filterPreviewText;
        set => this.RaiseAndSetIfChanged(ref _filterPreviewText, value);
    }

    /// <summary>Fills the subtree picker and restores the stored root, keeping the current choice when refilled.</summary>
    public void SetFilterRootChoices(IEnumerable<EntityRefItem> choices)
    {
        var keep = FilterRoot?.Id ?? _pendingFilterRootId;
        FilterRootChoices.Clear();
        foreach (var choice in choices) FilterRootChoices.Add(choice);
        FilterRoot = FilterRootChoices.FirstOrDefault(c => c.Id == keep);
    }

    /// <summary>The filter the form describes, as stored; null for none, or with the reason it is refused.</summary>
    public string? BuildEntityFilterJson(out string? error)
    {
        error = null;
        if (!IsEntity) return null;
        var rootId = FilterRoot?.Id ?? (FilterRootChoices.Count == 0 ? _pendingFilterRootId : null);
        return AssessmentAnswerTypeChoices.EntityFilterJson(rootId is > 0 ? rootId : null, FilterIncludeRoot, FilterTypesText,
            FilterText, out error);
    }

    /// <summary>Records the type the server now holds, after a save.</summary>
    public void MarkSaved() => StoredAnswerType = AnswerType;

    #endregion

    #region EDITABLE STATE

    private string _questionText = string.Empty;
    public string QuestionText
    {
        get => _questionText;
        set
        {
            this.RaiseAndSetIfChanged(ref _questionText, value);
            this.RaisePropertyChanged(nameof(DisplayText));
        }
    }

    private int _page = 1;
    public int Page
    {
        get => _page;
        set
        {
            this.RaiseAndSetIfChanged(ref _page, value < 1 ? 1 : value);
            this.RaisePropertyChanged(nameof(PageBadge));
            this.RaisePropertyChanged(nameof(PageHeader));
        }
    }

    private bool _isFirstOnPage;
    /// <summary>True for the first question of a page: the list shows the page's heading above it.</summary>
    public bool IsFirstOnPage
    {
        get => _isFirstOnPage;
        set => this.RaiseAndSetIfChanged(ref _isFirstOnPage, value);
    }

    public string PageHeader => $"{_parent.StrPage} {Page}";

    private int _order;
    public int Order
    {
        get => _order;
        set => this.RaiseAndSetIfChanged(ref _order, value < 0 ? 0 : value);
    }

    private string _explanation = string.Empty;
    public string Explanation
    {
        get => _explanation;
        set
        {
            this.RaiseAndSetIfChanged(ref _explanation, value);
            this.RaisePropertyChanged(nameof(HasExplanation));
        }
    }

    public ObservableCollection<AssessmentAnswerEditViewModel> Options { get; } = new();

    public bool HasOptions => Options.Count > 0;

    /// <summary>Existing options removed during editing, deleted from the server on save.</summary>
    public List<AssessmentAnswerEditViewModel> RemovedOptions { get; } = new();

    #endregion

    #region CONDITION (show/hide rule)

    private bool _conditionEnabled;
    public bool ConditionEnabled
    {
        get => _conditionEnabled;
        set
        {
            this.RaiseAndSetIfChanged(ref _conditionEnabled, value);
            this.RaisePropertyChanged(nameof(HasCondition));
        }
    }

    private QuestionRefItem? _conditionSource;
    public QuestionRefItem? ConditionSource
    {
        get => _conditionSource;
        set => this.RaiseAndSetIfChanged(ref _conditionSource, value);
    }

    public ObservableCollection<ConditionOperatorOption> Operators { get; } = new()
    {
        new ConditionOperatorOption("equals", "="),
        new ConditionOperatorOption("gt", ">"),
        new ConditionOperatorOption("lt", "<"),
        new ConditionOperatorOption("in", "is one of (comma separated)"),
        new ConditionOperatorOption("notempty", "is answered")
    };

    private ConditionOperatorOption? _conditionOperator;
    public ConditionOperatorOption? ConditionOperator
    {
        get => _conditionOperator;
        set => this.RaiseAndSetIfChanged(ref _conditionOperator, value);
    }

    private string _conditionValue = string.Empty;
    public string ConditionValue
    {
        get => _conditionValue;
        set => this.RaiseAndSetIfChanged(ref _conditionValue, value);
    }

    /// <summary>The other questions a show/hide rule can reference (populated by the parent on edit).</summary>
    public ObservableCollection<QuestionRefItem> ConditionSourceQuestions { get; } = new();

    private int _pendingConditionSourceId;

    private void LoadCondition(string? conditionJson)
    {
        _conditionOperator = Operators[0];
        if (string.IsNullOrWhiteSpace(conditionJson)) return;
        try
        {
            var cond = JsonSerializer.Deserialize<StoredCondition>(conditionJson,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (cond is null || cond.QuestionId <= 0) return;

            _conditionEnabled = true;
            _pendingConditionSourceId = cond.QuestionId;
            _conditionOperator = Operators.FirstOrDefault(o =>
                string.Equals(o.Token, cond.Operator, StringComparison.OrdinalIgnoreCase)) ?? Operators[0];
            _conditionValue = cond.Value ?? string.Empty;
        }
        catch
        {
            // Leave the rule disabled if the stored condition is unreadable.
        }
    }

    /// <summary>Rebuilds the reference-question list (other questions) and restores any saved selection.</summary>
    public void RefreshConditionSources(IEnumerable<AssessmentQuestionCardViewModel> allCards)
    {
        ConditionSourceQuestions.Clear();
        // M85 (S71 D6): only a multiple-choice or drop-down question, as saved, can show or hide another.
        foreach (var c in allCards.Where(c => !ReferenceEquals(c, this) && c.Id > 0 &&
                                              AssessmentAnswerTypeRules.CanControlCondition(c.StoredAnswerType)))
            ConditionSourceQuestions.Add(new QuestionRefItem(c.Id, c.RefLabel));

        var targetId = ConditionSource?.Id ?? _pendingConditionSourceId;
        ConditionSource = ConditionSourceQuestions.FirstOrDefault(q => q.Id == targetId);
    }

    /// <summary>The question this card's rule names, or null when it has none.</summary>
    public int? ConditionSourceId => ConditionEnabled ? ConditionSource?.Id ?? (_pendingConditionSourceId > 0 ? _pendingConditionSourceId : null) : null;

    /// <summary>Serializes the rule to the ConditionJson the server expects, or null when disabled.</summary>
    public string? BuildConditionJson()
    {
        if (!ConditionEnabled || ConditionSource is null) return null;
        var op = ConditionOperator?.Token ?? "equals";
        var value = op == "notempty" ? null : ConditionValue;
        return JsonSerializer.Serialize(new StoredCondition
        {
            QuestionId = ConditionSource.Id,
            Operator = op,
            Value = value
        });
    }

    public bool HasCondition => ConditionEnabled && ConditionSource is not null;

    #endregion

    #region DISPLAY (collapsed summary)

    private bool _isEditing;
    public bool IsEditing
    {
        get => _isEditing;
        set => this.RaiseAndSetIfChanged(ref _isEditing, value);
    }

    public string DisplayText => string.IsNullOrWhiteSpace(QuestionText) ? "(untitled question)" : QuestionText;
    public string RefLabel => $"P{Page} · {(QuestionText.Length > 50 ? QuestionText[..50] + "…" : QuestionText)}";
    public string PageBadge => $"P{Page}";
    public bool HasExplanation => !string.IsNullOrWhiteSpace(Explanation);

    public void SetId(int id) => Id = id;

    #endregion

    private void AddOption() => Options.Add(new AssessmentAnswerEditViewModel());

    private void RemoveOption(AssessmentAnswerEditViewModel option)
    {
        if (option.Id > 0) RemovedOptions.Add(option);
        Options.Remove(option);
    }

    private class StoredCondition
    {
        public int QuestionId { get; set; }
        public string Operator { get; set; } = "equals";
        public string? Value { get; set; }
    }
}

public record QuestionRefItem(int Id, string Label);

/// <summary>One answer type in the builder's picker (M85, S71), with its localized label.</summary>
public record AnswerTypeOption(AssessmentAnswerType Type, string Label);

/// <summary>An entity the entity filter's subtree picker offers (M85, S71).</summary>
public record EntityRefItem(int Id, string Label)
{
    public override string ToString() => Label;
}

public record ConditionOperatorOption(string Token, string Label);
