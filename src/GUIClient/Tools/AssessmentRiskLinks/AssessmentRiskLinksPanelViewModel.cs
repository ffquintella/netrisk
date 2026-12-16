using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Model.Assessments;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.Tools.AssessmentRiskLinks;

/// <summary>
/// The "Risks" panel of an assessment run, or the "Risks" row under one of its answers (M86, T546, S72): the linked
/// risks within the reader's scope, how many others there are (never their id or subject, D6), and — for a user the
/// server would let — "Link risk" (search by subject or id) and "Create risk". Links stay editable on a submitted run
/// (D3). Every refusal leaves the list as it was and shows a localized sentence; the server decides every call.
/// Avalonia-free so <c>GUIClient.Tests</c> covers it; the run viewer only wires it to the screen.
/// </summary>
public sealed class AssessmentRiskLinksPanelViewModel : ReactiveObject
{
    /// <summary>The most suggestions the search lists at once.</summary>
    public const int MaxSuggestions = 50;

    private readonly AssessmentRiskLinkContext _context;
    private readonly string? _questionText;

    public AssessmentRiskLinksPanelViewModel(AssessmentRiskLinkContext context, AssessmentRiskLinkTarget target,
        int? answerId = null, int questionId = 0, string? questionText = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        Target = target;
        _answerId = answerId;
        QuestionId = questionId;
        _questionText = questionText;

        BtLinkClicked = ReactiveCommand.Create(ToggleLinking);
        BtConfirmLinkClicked = ReactiveCommand.CreateFromTask(async () => { await LinkSelectedAsync(); });
        BtUnlinkClicked = ReactiveCommand.CreateFromTask<AssessmentRiskLinkRow>(async row => { await UnlinkAsync(row); });
        BtCreateClicked = ReactiveCommand.CreateFromTask(async () => { await StartCreateAsync(); });
        BtConfirmCreateClicked = ReactiveCommand.CreateFromTask(async () => { await CreateAsync(); });
        BtCancelCreateClicked = ReactiveCommand.Create(CancelCreate);
    }

    #region LANGUAGE

    /// <summary>"Risks of this run" on the run's panel, "Risks" under an answer.</summary>
    public string StrTitle => Target == AssessmentRiskLinkTarget.Run ? _context.Strings.RunRisks : _context.Strings.Risks;
    public string StrLinkRisk => _context.Strings.LinkRisk;
    public string StrCreateRisk => _context.Strings.CreateRisk;
    public string StrConfirmLink => _context.Strings.ConfirmLink;
    public string StrUnlink => _context.Strings.Unlink;
    public string StrSearchWatermark => _context.Strings.SearchWatermark;
    public string StrNone => _context.Strings.None;
    public string StrNeedsAnswer => _context.Strings.NeedsAnswer;
    public string StrSubject => _context.Strings.Subject;
    public string StrCategory => _context.Strings.Category;
    public string StrSource => _context.Strings.Source;
    public string StrCreate => _context.Strings.Create;
    public string StrCancel => _context.Strings.Cancel;

    #endregion

    public AssessmentRiskLinkTarget Target { get; }

    public int QuestionId { get; }

    #region LIST

    public ObservableCollection<AssessmentRiskLinkRow> Risks { get; } = [];

    private int _hiddenCount;
    /// <summary>Links whose risk is outside the reader's scope (S72 D6): counted, never shown.</summary>
    public int HiddenCount
    {
        get => _hiddenCount;
        private set
        {
            this.RaiseAndSetIfChanged(ref _hiddenCount, value);
            this.RaisePropertyChanged(nameof(HiddenText));
            this.RaisePropertyChanged(nameof(HasHidden));
            RaiseListShape();
        }
    }

    public string HiddenText => _context.Strings.Hidden(HiddenCount);

    public bool HasHidden => HiddenCount > 0;

    /// <summary>Nothing linked at all, visible or not.</summary>
    public bool IsEmpty => Risks.Count == 0 && HiddenCount == 0;

    /// <summary>The links as the server sent them; a failed read (null) is said, not shown as "no links".</summary>
    public void Load(AssessmentRiskLinkList? links)
    {
        Risks.Clear();
        if (links is null)
        {
            HiddenCount = 0;
            ErrorText = _context.Strings.LoadFailed;
            RaiseListShape();
            return;
        }

        foreach (var risk in links.Risks) Risks.Add(new AssessmentRiskLinkRow(risk));
        HiddenCount = Math.Max(0, links.HiddenCount);
        ErrorText = null;
        RaiseListShape();
    }

    private void RaiseListShape()
    {
        this.RaisePropertyChanged(nameof(IsEmpty));
        this.RaisePropertyChanged(nameof(IsShown));
    }

    /// <summary>
    /// The panel is worth a line: it lists something, offers something or has something to say. An answer with no
    /// links under a reader who cannot add one shows nothing rather than "no linked risks" under every question.
    /// </summary>
    public bool IsShown => !IsEmpty || HasActions || NeedsAnswer || HasError;

    #endregion

    #region TARGET AND PERMISSIONS

    private int? _answerId;
    /// <summary>The run answer (<c>assessment_run_answers.id</c>) an answer panel writes to; null until one is saved.</summary>
    public int? AnswerId => _answerId;

    /// <summary>
    /// The answer row now exists (an answer, a comment or a file was saved): the panel can write to it. An answer
    /// panel before that has nothing to link to, and says so.
    /// </summary>
    public void SetAnswerId(int answerId)
    {
        if (_answerId == answerId) return;
        _answerId = answerId;
        this.RaisePropertyChanged(nameof(AnswerId));
        this.RaisePropertyChanged(nameof(NeedsAnswer));
        this.RaisePropertyChanged(nameof(HasTarget));
        RaiseActions();
    }

    /// <summary>The panel has something to write to: the run, or a saved answer.</summary>
    public bool HasTarget => Target == AssessmentRiskLinkTarget.Run || _answerId is not null;

    /// <summary>An answer panel whose question has no saved answer yet — shown only to someone who could write.</summary>
    public bool NeedsAnswer => !HasTarget && (_context.CanLink || _context.CanCreateFromAnswer);

    public bool CanLink => _context.CanLink && HasTarget;

    public bool CanUnlink => _context.CanLink;

    /// <summary>
    /// "Create risk": on an answer, the server's create-from-answer (RequireSubmitRisk, D9); on the run, the risk
    /// editor followed by a run link (both permissions, <see cref="AssessmentRiskLinkAccess.CanCreateForRun"/>).
    /// </summary>
    public bool CanCreate => Target == AssessmentRiskLinkTarget.Run
        ? _context.CanCreateForRun && _context.CreateForRun is not null
        : _context.CanCreateFromAnswer && HasTarget;

    public bool HasActions => CanLink || CanCreate;

    private void RaiseActions()
    {
        this.RaisePropertyChanged(nameof(CanLink));
        this.RaisePropertyChanged(nameof(CanCreate));
        this.RaisePropertyChanged(nameof(HasActions));
        this.RaisePropertyChanged(nameof(IsShown));
    }

    #endregion

    #region STATE

    private bool _isBusy;
    public bool IsBusy
    {
        get => _isBusy;
        private set => this.RaiseAndSetIfChanged(ref _isBusy, value);
    }

    private string? _errorText;
    public string? ErrorText
    {
        get => _errorText;
        private set
        {
            this.RaiseAndSetIfChanged(ref _errorText, value);
            this.RaisePropertyChanged(nameof(HasError));
            this.RaisePropertyChanged(nameof(IsShown));
        }
    }

    public bool HasError => !string.IsNullOrEmpty(_errorText);

    #endregion

    #region LINK

    public ReactiveCommand<RxVoid, RxVoid> BtLinkClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtConfirmLinkClicked { get; }
    public ReactiveCommand<AssessmentRiskLinkRow, RxVoid> BtUnlinkClicked { get; }

    private bool _isLinking;
    /// <summary>The search box is open.</summary>
    public bool IsLinking
    {
        get => _isLinking;
        private set => this.RaiseAndSetIfChanged(ref _isLinking, value);
    }

    private string? _searchText;
    /// <summary>The search box text. Never sent: only the chosen candidate's id is.</summary>
    public string? SearchText
    {
        get => _searchText;
        set => this.RaiseAndSetIfChanged(ref _searchText, value);
    }

    private AssessmentRiskCandidate? _selectedCandidate;
    /// <summary>The suggestion picked. A null write — the box does it whenever its text matches none — keeps it.</summary>
    public AssessmentRiskCandidate? SelectedCandidate
    {
        get => _selectedCandidate;
        set
        {
            if (value is null && !string.IsNullOrEmpty(_searchText) &&
                string.Equals(_searchText, _selectedCandidate?.Label, StringComparison.Ordinal)) return;
            this.RaiseAndSetIfChanged(ref _selectedCandidate, value);
            this.RaisePropertyChanged(nameof(IsConfirmLinkEnabled));
        }
    }

    public bool IsConfirmLinkEnabled => _selectedCandidate is not null;

    public TimeSpan SearchDelay => TimeSpan.FromMilliseconds(300);

    /// <summary>The search box's populator: the caller's scoped risks matching the text, minus those already linked.</summary>
    public Func<string?, CancellationToken, Task<IEnumerable<object>>> SearchPopulator => SearchAsync;

    private void ToggleLinking()
    {
        IsLinking = !IsLinking && CanLink;
        if (IsLinking) IsCreating = false;
        SearchText = null;
        SelectedCandidate = null;
    }

    public async Task<IEnumerable<object>> SearchAsync(string? text, CancellationToken cancellationToken)
    {
        try
        {
            var catalogue = await _context.RiskCatalogue(cancellationToken);
            if (cancellationToken.IsCancellationRequested) return [];

            var linked = Risks.Select(r => r.RiskId).ToHashSet();
            return catalogue
                .Where(c => !linked.Contains(c.Id) && RiskPickerFilter.Matches(c.Id, c.Subject, text))
                .Take(MaxSuggestions)
                .Cast<object>()
                .ToList();
        }
        catch (Exception)
        {
            // A failed search is an empty list, never an error box while typing.
            return [];
        }
    }

    /// <summary>"Link" next to the search box: links the chosen suggestion and closes the search on success.</summary>
    public async Task<bool> LinkSelectedAsync()
    {
        if (_selectedCandidate is not { } candidate) return false;
        var linked = await LinkAsync(candidate.Id);
        if (linked)
        {
            IsLinking = false;
            SearchText = null;
            SelectedCandidate = null;
        }

        return linked;
    }

    /// <summary>Links an existing risk: adds its row (or refreshes it — the server's link is idempotent, D10).</summary>
    public async Task<bool> LinkAsync(int riskId)
    {
        if (!CanLink || IsBusy) return false;

        return await WriteAsync(async () =>
        {
            var linked = Target == AssessmentRiskLinkTarget.Run
                ? await _context.Service.LinkRunRiskAsync(_context.RunId, riskId)
                : await _context.Service.LinkAnswerRiskAsync(_context.RunId, _answerId!.Value, riskId);
            Upsert(linked);
        });
    }

    /// <summary>Removes a link after the confirmation: its row goes; the risk itself is untouched (S72 D1).</summary>
    public async Task<bool> UnlinkAsync(AssessmentRiskLinkRow? row)
    {
        if (row is null || !CanUnlink || !HasTarget || IsBusy) return false;
        if (!await _context.ConfirmUnlink(row)) return false;

        return await WriteAsync(async () =>
        {
            if (Target == AssessmentRiskLinkTarget.Run)
                await _context.Service.UnlinkRunRiskAsync(_context.RunId, row.RiskId);
            else
                await _context.Service.UnlinkAnswerRiskAsync(_context.RunId, _answerId!.Value, row.RiskId);

            var current = Risks.FirstOrDefault(r => r.RiskId == row.RiskId);
            if (current is not null) Risks.Remove(current);
            RaiseListShape();
        });
    }

    private void Upsert(AssessmentLinkedRisk linked)
    {
        var row = new AssessmentRiskLinkRow(linked);
        var index = Risks.ToList().FindIndex(r => r.RiskId == linked.RiskId);
        if (index >= 0) Risks[index] = row;
        else Risks.Add(row);
        RaiseListShape();
    }

    /// <summary>One write: busy while it runs, the list untouched and the sentence shown when it is refused.</summary>
    private async Task<bool> WriteAsync(Func<Task> write)
    {
        IsBusy = true;
        try
        {
            await write();
            ErrorText = null;
            return true;
        }
        catch (Exception ex)
        {
            ErrorText = _context.Strings.Refusal(ex);
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    #endregion

    #region CREATE

    public ReactiveCommand<RxVoid, RxVoid> BtCreateClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtConfirmCreateClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtCancelCreateClicked { get; }

    public int SubjectMaxLength => AssessmentRiskLinkRules.MaxSubjectLength;

    private bool _isCreating;
    /// <summary>The answer's "Create risk" form is open.</summary>
    public bool IsCreating
    {
        get => _isCreating;
        private set => this.RaiseAndSetIfChanged(ref _isCreating, value);
    }

    private string? _createSubject;
    /// <summary>The new risk's subject: the question's text unless the assessor changes it (S72 D4).</summary>
    public string? CreateSubject
    {
        get => _createSubject;
        set
        {
            this.RaiseAndSetIfChanged(ref _createSubject, value);
            this.RaisePropertyChanged(nameof(IsConfirmCreateEnabled));
        }
    }

    private IReadOnlyList<AssessmentRiskChoice> _categories = [];
    public IReadOnlyList<AssessmentRiskChoice> Categories
    {
        get => _categories;
        private set => this.RaiseAndSetIfChanged(ref _categories, value);
    }

    private IReadOnlyList<AssessmentRiskChoice> _sources = [];
    public IReadOnlyList<AssessmentRiskChoice> Sources
    {
        get => _sources;
        private set => this.RaiseAndSetIfChanged(ref _sources, value);
    }

    private AssessmentRiskChoice? _selectedCategory;
    public AssessmentRiskChoice? SelectedCategory
    {
        get => _selectedCategory;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedCategory, value);
            this.RaisePropertyChanged(nameof(IsConfirmCreateEnabled));
        }
    }

    private AssessmentRiskChoice? _selectedSource;
    public AssessmentRiskChoice? SelectedSource
    {
        get => _selectedSource;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedSource, value);
            this.RaisePropertyChanged(nameof(IsConfirmCreateEnabled));
        }
    }

    /// <summary>A category and a source are chosen (what the risk service requires) and the subject fits.</summary>
    public bool IsConfirmCreateEnabled =>
        _selectedCategory is not null && _selectedSource is not null
        && (_createSubject?.Trim().Length ?? 0) <= AssessmentRiskLinkRules.MaxSubjectLength;

    /// <summary>
    /// "Create risk". On the run: the risk editor, then a run link to what it saved. On an answer: the form, filled
    /// with the question's text and the category and source lists.
    /// </summary>
    public async Task StartCreateAsync()
    {
        if (!CanCreate || IsBusy) return;

        if (Target == AssessmentRiskLinkTarget.Run)
        {
            int? created;
            try
            {
                created = await _context.CreateForRun!();
            }
            catch (Exception ex)
            {
                ErrorText = _context.Strings.Refusal(ex);
                return;
            }

            if (created is { } riskId) await LinkAsync(riskId);
            return;
        }

        try
        {
            var lookups = await _context.Lookups();
            Categories = lookups.Categories;
            Sources = lookups.Sources;
        }
        catch (Exception ex)
        {
            ErrorText = _context.Strings.Refusal(ex);
            return;
        }

        CreateSubject = DefaultSubject(_questionText);
        SelectedCategory = null;
        SelectedSource = null;
        IsLinking = false;
        IsCreating = true;
        ErrorText = null;
    }

    /// <summary>The question's text, cut to what a subject holds (the server cuts it the same way, D11).</summary>
    public static string DefaultSubject(string? questionText)
    {
        var text = questionText?.Trim() ?? string.Empty;
        return text.Length > AssessmentRiskLinkRules.MaxSubjectLength
            ? text[..AssessmentRiskLinkRules.MaxSubjectLength]
            : text;
    }

    /// <summary>
    /// The create-from-answer request (S72 D11): the subject as typed — or none, and the server takes the question's
    /// text — and the chosen category and source.
    /// </summary>
    public AssessmentRiskFromAnswerRequest BuildCreateRequest() => new()
    {
        Subject = string.IsNullOrWhiteSpace(_createSubject) ? null : _createSubject.Trim(),
        CategoryId = _selectedCategory?.Id,
        SourceId = _selectedSource?.Id
    };

    /// <summary>
    /// Creates the risk from the answer and lists it; a refusal keeps the form and the list as they were. When the risk
    /// was created but not linked (S72 D11) the risk exists, so the form closes — sending it again would create a second
    /// risk — the sentence names the risk, and the answer's links are read again from the server.
    /// </summary>
    public async Task<bool> CreateAsync()
    {
        if (Target != AssessmentRiskLinkTarget.Answer || !CanCreate || !IsCreating || !IsConfirmCreateEnabled || IsBusy)
            return false;

        var request = BuildCreateRequest();
        var answerId = _answerId!.Value;
        AssessmentRiskCreatedNotLinkedException? notLinked = null;
        var created = await WriteAsync(async () =>
        {
            try
            {
                var linked = await _context.Service.CreateRiskFromAnswerAsync(_context.RunId, answerId, request);
                Upsert(linked);
            }
            catch (AssessmentRiskCreatedNotLinkedException ex)
            {
                notLinked = ex;
                throw;
            }
        });

        if (created || notLinked is not null)
        {
            IsCreating = false;
            _context.RiskCreated?.Invoke();
        }

        if (notLinked is not null) await RereadAfterCreatedNotLinkedAsync(answerId, notLinked);
        return created;
    }

    /// <summary>
    /// The list as the server now has it, and then the "created but not linked" sentence (a load clears the error, so it
    /// is set after). A failed re-read leaves the list as it was.
    /// </summary>
    private async Task RereadAfterCreatedNotLinkedAsync(int answerId, AssessmentRiskCreatedNotLinkedException notLinked)
    {
        try
        {
            if (await _context.Service.GetAnswerRisksAsync(_context.RunId, answerId) is { } links) Load(links);
        }
        catch (Exception)
        {
            // The sentence below is what matters; the list stays as it was.
        }

        ErrorText = _context.Strings.Refusal(notLinked);
    }

    private void CancelCreate()
    {
        IsCreating = false;
        ErrorText = null;
    }

    #endregion
}
