using System.Globalization;
using System.Linq;
using RxVoid = ReactiveUI.Primitives.RxVoid;
using ReactiveUI;

namespace GUIClient.Tools.Filtering;

/// <summary>
/// Query mode (M81, T527, S69 §Design 5): the chips as the Sieve text the server receives, editable. Chips → text
/// always; text → chips only when every term maps to a known field and operator — otherwise the helper stays in text
/// and says why in one line. A clause the server would drop (no Sieve operator) is refused, never sent.
/// </summary>
public sealed partial class FilterHelperViewModel
{
    public ReactiveCommand<RxVoid, RxVoid> BtToggleQueryModeClicked { get; }

    public ReactiveCommand<RxVoid, RxVoid> BtApplyQueryClicked { get; }

    private bool _isQueryMode;

    public bool IsQueryMode
    {
        get => _isQueryMode;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isQueryMode, value);
            this.RaisePropertyChanged(nameof(IsChipMode));
            this.RaisePropertyChanged(nameof(StrQueryToggle));
        }
    }

    public bool IsChipMode => !IsQueryMode;

    /// <summary>The toggle names what it switches to.</summary>
    public string StrQueryToggle => IsQueryMode ? Localizer["FilterHelperShowChips"] : Localizer["FilterHelperEditAsText"];

    private string _queryText = string.Empty;

    public string QueryText
    {
        get => _queryText;
        set => this.RaiseAndSetIfChanged(ref _queryText, value ?? string.Empty);
    }

    private string? _queryMessage;

    /// <summary>The one-line explanation of why the text stays text, or why it was not applied.</summary>
    public string? QueryMessage
    {
        get => _queryMessage;
        private set
        {
            this.RaiseAndSetIfChanged(ref _queryMessage, value);
            this.RaisePropertyChanged(nameof(HasQueryMessage));
        }
    }

    public bool HasQueryMessage => !string.IsNullOrEmpty(QueryMessage);

    /// <summary>
    /// Into query mode: the text is the chips. Out of it: the text must parse into chips; an edit not yet applied is
    /// applied on the way. A text that does not parse keeps the helper in query mode with the reason.
    /// </summary>
    public void ToggleQueryMode()
    {
        if (!IsQueryMode)
        {
            QueryText = Filter;
            QueryMessage = null;
            IsQueryMode = true;
            return;
        }

        var parsed = SieveFilterSyntax.Parse(QueryText, Catalog);
        if (!parsed.IsFullyStructured)
        {
            QueryMessage = NotChipsMessage(parsed);
            return;
        }

        if (SieveFilterSyntax.ToSieve(parsed.Terms) != Filter)
        {
            SetState(parsed.Terms, _appliedSearch);
            Apply();
        }

        IsQueryMode = false;
        QueryMessage = null;
    }

    /// <summary>
    /// Applies the edited text. Unmapped Sieve terms are kept (as raw chips) and sent; a clause with no Sieve operator
    /// stops the apply, because the server would drop it and answer with a list filtered by less than the text says.
    /// </summary>
    public void ApplyQueryText()
    {
        var parsed = SieveFilterSyntax.Parse(QueryText, Catalog);
        if (parsed.HasInert)
        {
            var inert = parsed.Terms.First(t => t.IsInert);
            QueryMessage = string.Format(CultureInfo.CurrentCulture, Localizer["FilterHelperQueryInert"],
                inert.RawText!.Trim());
            return;
        }

        SetState(parsed.Terms, _appliedSearch);
        Apply();
        QueryMessage = parsed.IsFullyStructured ? null : NotChipsMessage(parsed);
    }

    private string NotChipsMessage(FilterParseResult parsed) =>
        parsed.HasInert
            ? string.Format(CultureInfo.CurrentCulture, Localizer["FilterHelperQueryInert"],
                parsed.Terms.First(t => t.IsInert).RawText!.Trim())
            : string.Format(CultureInfo.CurrentCulture, Localizer["FilterHelperQueryNotChips"],
                parsed.FirstRaw!.RawText!.Trim());
}
