using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using RxVoid = ReactiveUI.Primitives.RxVoid;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using Microsoft.Extensions.Localization;
using Model.Authentication;
using Model.Findings;
using ReactiveUI;
using ReactiveUI.Binding;
using Serilog;

namespace GUIClient.Tools.Filtering;

/// <summary>
/// The filter helper (M81, T526–T529, S69): search box, quick filters, chips, add-filter popover, query mode, saved views
/// and the match count. Chips are the source of truth and the Sieve text is derived from them. Avalonia-free, so
/// <c>GUIClient.Tests</c> drives it headless; the screen hosting it listens to <see cref="FilterApplied"/> and reloads.
/// </summary>
public sealed partial class FilterHelperViewModel : ReactiveObject
{
    private readonly IFilterHelperBackend _backend;
    private readonly IMutableConfigurationService _configuration;
    private readonly string _stateKey;
    private readonly string _readPermission;
    private readonly Func<DateTime> _utcNow;
    private readonly List<FilterTerm> _terms = [];
    private string _appliedSearch = string.Empty;

    /// <param name="stateKey">The config key the last filter is kept under (<c>vulnerabilityFilter</c>); visibility uses it plus "Visible".</param>
    /// <param name="readPermission">The permission that reads the list; saving a personal view needs nothing more (S69).</param>
    public FilterHelperViewModel(IStringLocalizer localizer, FilterFieldCatalog catalog,
        IReadOnlyList<QuickFilterDefinition> quickFilters, IFilterHelperBackend backend,
        IMutableConfigurationService configuration, string stateKey, string readPermission,
        Func<DateTime>? utcNow = null)
    {
        Localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
        Catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _stateKey = stateKey;
        _readPermission = readPermission;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        Labels = new FilterHelperLabels(localizer, catalog);

        QuickFilters = quickFilters
            .Select(q => new QuickFilterPill(q, QuickFilterLabel(q.Key), Localizer["FilterHelperQuickTip"], ApplyQuickFilter))
            .ToList();
        FieldOptions = catalog.Offered.Select(f => new FilterFieldOption(f, Labels.Field(f.Name))).ToList();

        BtApplySearchClicked = ReactiveCommand.Create(ApplySearch);
        BtClearAllClicked = ReactiveCommand.Create(ClearAll);
        BtToggleQueryModeClicked = ReactiveCommand.Create(ToggleQueryMode);
        BtApplyQueryClicked = ReactiveCommand.Create(ApplyQueryText);
        BtAddTermClicked = ReactiveCommand.Create(AddPickedTerm, this.WhenAnyValue(x => x.CanAddTerm));
        BtDatePresetClicked = ReactiveCommand.Create<string>(ApplyDatePreset);
        BtSaveViewClicked = ReactiveCommand.CreateFromTask(SaveViewAsync, this.WhenAnyValue(x => x.CanSaveViews));
        BtCancelRenameClicked = ReactiveCommand.Create(CancelRename);
    }

    public IStringLocalizer Localizer { get; }

    public FilterFieldCatalog Catalog { get; }

    public FilterHelperLabels Labels { get; }

    /// <summary>Raised with <see cref="EffectiveFilter"/> after the user changed the filter; the stored state is already saved.</summary>
    public event EventHandler<string>? FilterApplied;

    #region Strings

    public string StrSearchWatermark => Localizer["FilterHelperSearchWatermark"];
    public string StrSearchTip => Localizer["FilterHelperSearchTip"];
    public string StrAddFilter => Localizer["FilterHelperAddFilter"];
    public string StrClearAll => Localizer["FilterHelperClearAll"];
    public string StrFields => Localizer["FilterHelperFields"];
    public string StrValues => Localizer["FilterHelperValues"];
    public string StrOperator => Localizer["FilterHelperOperator"];
    public string StrValue => Localizer["FilterHelperValue"];
    public string StrOtherValue => Localizer["FilterHelperOtherValue"];
    public string StrAddTerm => Localizer["FilterHelperAddTerm"];
    public string StrCountsLoading => Localizer["FilterHelperCountsLoading"];
    public string StrCountsUnavailable => Localizer["FilterHelperCountsUnavailable"];
    public string StrNoValues => Localizer["FilterHelperNoValues"];
    public string StrPickField => Localizer["FilterHelperPickField"];
    public string StrLast7Days => Localizer["FilterHelperLast7Days"];
    public string StrLast30Days => Localizer["FilterHelperLast30Days"];
    public string StrLast90Days => Localizer["FilterHelperLast90Days"];
    public string StrQueryHint => Localizer["FilterHelperQueryHint"];
    public string StrApplyQuery => Localizer["FilterHelperApplyQuery"];
    public string StrQueryModeTip => Localizer["FilterHelperQueryModeTip"];
    public string StrViews => Localizer["FilterHelperViews"];
    public string StrViewsTip => Localizer["FilterHelperViewsTip"];
    public string StrNoViews => Localizer["FilterHelperNoViews"];
    public string StrViewName => Localizer["FilterHelperViewName"];
    public string StrViewShared => Localizer["FilterHelperViewShared"];
    public string StrViewDefault => Localizer["FilterHelperViewDefault"];
    public string StrSaveView => Localizer["FilterHelperSaveView"];
    public string StrCancelRename => Localizer["FilterHelperCancelRename"];
    public string StrShareNeedsPermission => Localizer["FilterHelperShareNeedsPermission"];

    #endregion

    /// <summary>The current terms, in order; raw ones included.</summary>
    public IReadOnlyList<FilterTerm> Terms => _terms;

    public ObservableCollection<FilterChipViewModel> Chips { get; } = [];

    public bool HasChips => _terms.Count > 0;

    public IReadOnlyList<QuickFilterPill> QuickFilters { get; }

    /// <summary>The chips as Sieve — what a saved view stores beside its search text (S69).</summary>
    public string Filter => SieveFilterSyntax.ToSieve(_terms);

    /// <summary>The applied search text.</summary>
    public string AppliedSearchText => _appliedSearch;

    /// <summary>What the list is loaded with: the chips plus the search clause, Sieve only.</summary>
    public string EffectiveFilter => SieveFilterSyntax.ToSieve(WithSearch(_terms));

    /// <summary>Something narrows the list: a chip that is sent, or a search.</summary>
    public bool HasFilter => EffectiveFilter.Length > 0;

    /// <summary>There is something to clear: a chip (inert ones included) or an applied search.</summary>
    public bool CanClearAll => _terms.Count > 0 || _appliedSearch.Length > 0;

    /// <summary>
    /// What is kept under the config key: every clause — inert ones too, so a legacy term the helper could not convert
    /// survives until the user removes it (T529) — plus the search clause, which goes back to the box on reload.
    /// </summary>
    public string StoredText => string.Join(",", WithSearch(_terms).Select(SieveFilterSyntax.Clause));

    private string _searchText = string.Empty;

    /// <summary>The search box. Applied on Enter, so typing costs no round trip.</summary>
    public string SearchText
    {
        get => _searchText;
        set => this.RaiseAndSetIfChanged(ref _searchText, value ?? string.Empty);
    }

    private int? _matchCount;

    /// <summary>How many findings the applied filter matches, as the last list load reported; null before one.</summary>
    public int? MatchCount
    {
        get => _matchCount;
        private set
        {
            this.RaiseAndSetIfChanged(ref _matchCount, value);
            this.RaisePropertyChanged(nameof(StrMatchCount));
            this.RaisePropertyChanged(nameof(HasMatchCount));
        }
    }

    public bool HasMatchCount => MatchCount is not null;

    public string StrMatchCount => MatchCount switch
    {
        null => string.Empty,
        1 => Localizer["FilterHelperMatchCountOne"],
        { } n => string.Format(CultureInfo.CurrentCulture, Localizer["FilterHelperMatchCount"],
            n.ToString("N0", CultureInfo.CurrentCulture))
    };

    private bool _isVisible;
    private bool _restoringVisibility;

    /// <summary>Whether the helper row is shown (Ctrl+F toggles it); kept under the state key plus "Visible".</summary>
    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            if (_isVisible == value) return;
            this.RaiseAndSetIfChanged(ref _isVisible, value);
            if (!_restoringVisibility) Write(_stateKey + "Visible", value ? "true" : "false");
        }
    }

    public ReactiveCommand<RxVoid, RxVoid> BtApplySearchClicked { get; }

    public ReactiveCommand<RxVoid, RxVoid> BtClearAllClicked { get; }

    /// <summary>
    /// Restores the helper when the screen opens: the user's default view if they have one, otherwise the stored last
    /// filter, read by <see cref="LegacyFilterMigration"/> so an old free-text filter opens as chips (T529). Never throws:
    /// a server that cannot list views leaves the stored filter in force.
    /// </summary>
    public async Task InitializeAsync(AuthenticatedUserInfo? user)
    {
        CanSaveViews = PermissionGate.Allows(user, _readPermission);
        CanShareViews = PermissionGate.Allows(user, FindingFilterViewRules.SharePermission);

        var views = await LoadViewsAsync();
        if (views.FirstOrDefault(v => v.IsDefault) is { } defaultView)
            SetState(LegacyFilterMigration.Read(defaultView.View.Filter, Catalog), defaultView.View.SearchText ?? string.Empty);
        else
            SetState(LegacyFilterMigration.Read(await ReadAsync(_stateKey), Catalog), null);

        var visible = await ReadAsync(_stateKey + "Visible");
        _restoringVisibility = true;
        try { IsVisible = string.Equals(visible, "true", StringComparison.OrdinalIgnoreCase) || HasChips || HasFilter; }
        finally { _restoringVisibility = false; }
    }

    /// <summary>
    /// Replaces the filter without raising <see cref="FilterApplied"/> — for the host's own navigation (a host's or an
    /// entity's findings). The text is read as a stored one, so a legacy form still opens as chips. Call <see cref="Persist"/>.
    /// </summary>
    public void Load(string? filter) => SetState(LegacyFilterMigration.Read(filter, Catalog), null);

    /// <summary>The list was loaded; its total is the live match count.</summary>
    public void ReportMatchCount(int? total) => MatchCount = total;

    /// <summary>The server refused the filter: clear it on screen without overwriting what is stored.</summary>
    public void ResetAfterRejectedFilter() => SetState([], string.Empty);

    /// <summary>Keeps the current state under the config key.</summary>
    public void Persist() => Write(_stateKey, StoredText);

    public void ToggleVisibility() => IsVisible = !IsVisible;

    /// <summary>Applies the search box.</summary>
    public void ApplySearch()
    {
        SetState(_terms.ToList(), SearchText);
        Apply();
    }

    /// <summary>Removes one chip and applies.</summary>
    public void RemoveTerm(FilterTerm term)
    {
        var remaining = _terms.ToList();
        var at = remaining.FindIndex(t => ReferenceEquals(t, term));
        if (at < 0) at = remaining.IndexOf(term);
        if (at < 0) return;

        remaining.RemoveAt(at);
        SetState(remaining, _appliedSearch);
        Apply();
    }

    /// <summary>A pill replaces the whole filter — chips and search — and never merges with it (S69 §Design 2).</summary>
    public void ApplyQuickFilter(QuickFilterPill pill)
    {
        ArgumentNullException.ThrowIfNull(pill);
        SetState(pill.Definition.Terms(_utcNow()), string.Empty);
        Apply();
    }

    /// <summary>Clears every chip and the search, and applies.</summary>
    public void ClearAll()
    {
        SetState([], string.Empty);
        Apply();
    }

    /// <summary>
    /// Adds a term and applies. A choice field holds one chip (a second pick replaces it, values are "any of"); a number,
    /// date or text field holds one per operator, so <c>Score ≥ 7</c> and <c>Score ≤ 9</c> make a range.
    /// </summary>
    public void AddTerm(FilterTerm term)
    {
        ArgumentNullException.ThrowIfNull(term);
        var kind = Catalog.Find(term.Field)?.Kind;
        var terms = _terms.ToList();
        var at = terms.FindIndex(t => !t.IsRaw && t.Field == term.Field
                                      && (kind == FilterFieldKind.Choice || t.Operator == term.Operator));

        if (at >= 0) terms[at] = term;
        else terms.Add(term);

        SetState(terms, _appliedSearch);
        Apply();
    }

    private void Apply()
    {
        Persist();
        FilterApplied?.Invoke(this, EffectiveFilter);
    }

    /// <summary>
    /// The one place the state changes. With <paramref name="search"/> null, a search clause among the terms (from the
    /// stored text or a navigation filter) goes back to the search box instead of becoming a chip.
    /// </summary>
    private void SetState(IEnumerable<FilterTerm> terms, string? search)
    {
        var list = terms.ToList();

        if (search is null)
        {
            search = string.Empty;
            if (Catalog.Search is { } searchField
                && list.FirstOrDefault(t => !t.IsRaw && t.Field == searchField.Name) is { } clause)
            {
                list.Remove(clause);
                search = clause.Values.FirstOrDefault() ?? string.Empty;
            }
        }

        _terms.Clear();
        _terms.AddRange(list);
        _appliedSearch = search.Trim();
        SearchText = _appliedSearch;

        Chips.Clear();
        foreach (var term in _terms) Chips.Add(ChipFor(term));

        var now = _utcNow();
        foreach (var pill in QuickFilters)
            pill.IsActive = _terms.Count > 0 && _appliedSearch.Length == 0 && pill.Definition.Terms(now).SequenceEqual(_terms);

        if (IsQueryMode)
        {
            QueryText = Filter;
            QueryMessage = null;
        }

        this.RaisePropertyChanged(nameof(HasChips));
        this.RaisePropertyChanged(nameof(Filter));
        this.RaisePropertyChanged(nameof(EffectiveFilter));
        this.RaisePropertyChanged(nameof(HasFilter));
        this.RaisePropertyChanged(nameof(CanClearAll));
        this.RaisePropertyChanged(nameof(AppliedSearchText));
    }

    private FilterChipViewModel ChipFor(FilterTerm term)
    {
        var tip = term.IsInert ? Localizer["FilterHelperInertChipTip"]
            : term.IsRaw ? Localizer["FilterHelperRawChipTip"]
            : null;

        return new FilterChipViewModel(term, Labels.Chip(term), tip, Localizer["FilterHelperRemoveChip"], RemoveTerm);
    }

    private IEnumerable<FilterTerm> WithSearch(IEnumerable<FilterTerm> terms) =>
        _appliedSearch.Length == 0 || Catalog.Search is not { } search
            ? terms
            : terms.Append(FilterTerm.Of(search.Name, FilterOperator.ContainsIgnoreCase, _appliedSearch));

    private string QuickFilterLabel(string key) => key switch
    {
        FindingQuickFilters.CriticalAndOpen => Localizer["FilterHelperQuickCriticalOpen"],
        FindingQuickFilters.LikelyExploited => Localizer["FilterHelperQuickLikelyExploited"],
        FindingQuickFilters.Unassigned => Localizer["FilterHelperQuickUnassigned"],
        FindingQuickFilters.NewInSevenDays => Localizer["FilterHelperQuickNewInSevenDays"],
        _ => key
    };

    private async Task<string?> ReadAsync(string key)
    {
        try
        {
            return await _configuration.GetConfigurationValueAsync(key);
        }
        catch (Exception ex)
        {
            Log.Warning("The filter state {Key} could not be read: {Message}", key, ex.Message);
            return null;
        }
    }

    private void Write(string key, string value)
    {
        try
        {
            _configuration.SetConfigurationValue(key, value);
        }
        catch (Exception ex)
        {
            Log.Warning("The filter state {Key} could not be saved: {Message}", key, ex.Message);
        }
    }
}
