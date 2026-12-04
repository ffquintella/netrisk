using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Tools;
using Model.Exceptions;
using Model.ExploitationSignals;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.ViewModels;

/// <summary>What an <see cref="AttackTechniquesPanelViewModel"/> edits the techniques of.</summary>
public enum AttackTechniqueTarget
{
    /// <summary>A finding — writes need <c>vulnerabilities_create</c>.</summary>
    Finding = 1,

    /// <summary>A risk scenario — reads and writes need <c>RequireRiskmanagement</c>.</summary>
    Risk = 2
}

/// <summary>
/// One linked technique as the editor lists it, with the seal the loaded catalogue gives it (S62 §10): revoked,
/// deprecated or outside the catalogue. The seal arrives after the row — the catalogue is asked once the list is
/// shown — so it is observable.
/// </summary>
public sealed class AttackTechniqueRow(AttackTechniqueDto technique, string linkedOnFormat) : ReactiveObject
{
    public AttackTechniqueDto Technique { get; } = technique;

    public string Text { get; } = ExploitationSignalsSummary.TechniqueText(technique);

    public string LinkedOnText { get; } = string.Format(CultureInfo.CurrentCulture, linkedOnFormat,
        ExploitationSignalsSummary.Instant(technique.CreatedAt, string.Empty));

    private AttackTechniqueSeal _seal;
    public AttackTechniqueSeal Seal => _seal;

    private string _sealText = string.Empty;
    public string SealText { get => _sealText; private set => this.RaiseAndSetIfChanged(ref _sealText, value); }

    private string _sealTooltip = string.Empty;
    public string SealTooltip { get => _sealTooltip; private set => this.RaiseAndSetIfChanged(ref _sealTooltip, value); }

    public bool HasSeal => _seal != AttackTechniqueSeal.None;
    public bool IsSealRevoked => _seal == AttackTechniqueSeal.Revoked;
    public bool IsSealDeprecated => _seal == AttackTechniqueSeal.Deprecated;
    public bool IsSealOutside => _seal == AttackTechniqueSeal.OutsideCatalogue;

    /// <summary>Sets what the catalogue says about this link; <see cref="AttackTechniqueSeal.None"/> clears it.</summary>
    public void ApplySeal(AttackTechniqueSeal seal, string? replacementId, Func<string, string> localize)
    {
        this.RaiseAndSetIfChanged(ref _seal, seal, nameof(Seal));
        SealText = AttackCatalogueChoices.SealText(seal, replacementId, localize) ?? string.Empty;
        SealTooltip = AttackCatalogueChoices.SealTooltip(seal, replacementId, localize) ?? string.Empty;

        foreach (var name in new[] { nameof(HasSeal), nameof(IsSealRevoked), nameof(IsSealDeprecated), nameof(IsSealOutside) })
            this.RaisePropertyChanged(name);
    }
}

/// <summary>A catalogue entry offered by the technique search: "T1059.001 — PowerShell" and its tactics.</summary>
public sealed class AttackCatalogueSuggestion(AttackCatalogueTechniqueDto entry)
{
    public AttackCatalogueTechniqueDto Entry { get; } = entry;

    public string Text { get; } = AttackCatalogueChoices.EntryText(entry);

    public string Tactics { get; } = string.Join(", ", entry.Tactics);

    public bool HasTactics => Tactics.Length > 0;

    public override string ToString() => Text;
}

/// <summary>
/// The MITRE ATT&amp;CK technique editor (Stage 9.4, T302, S45 §7.3), one for both targets: on a finding it
/// sits inside the exploitation-signals panel; on a risk it is the "Scenario ATT&amp;CK techniques" block of
/// the risk detail. Lists the linked techniques, links one by identifier (validated by shape, as the
/// server does) with an optional name, and unlinks the selected one after a confirmation.
///
/// Writes are enabled by <see cref="ExploitationSignalsAccess"/> — that is not the control: the server
/// decides, and its refusal (400, 403, 409) is shown as the sentence it wrote, through
/// <see cref="ViewModelBase.RunAsync"/>. Techniques do not change the priority tier (S45 D7), so a write
/// reloads only this list.
///
/// With the MITRE ATT&amp;CK catalogue loaded (S62 §10, T467) the identifier is <b>chosen</b> from a search of the
/// catalogue — typed text is never sent — and each link carries a seal when the catalogue calls it revoked,
/// deprecated or unknown. Without one the panel works as before and says so. The decisions are pure and live in
/// <see cref="AttackCatalogueChoices"/>.
/// </summary>
public class AttackTechniquesPanelViewModel : ViewModelBase
{
    #region LANGUAGE

    public string StrTitle { get; }
    public string StrTechniqueId { get; } = Localizer["AttackTechniqueId"];
    public string StrTechniqueName { get; } = Localizer["AttackTechniqueName"];
    public string StrAdd { get; } = Localizer["AddAttackTechnique"];
    public string StrRemove { get; } = Localizer["RemoveAttackTechnique"];
    public string StrNone { get; } = Localizer["AttackTechniquesNone"];
    public string StrReadOnly { get; } = Localizer["AttackTechniquesReadOnly"];

    public string StrSearchPlaceholder { get; } = Localizer["AttackCatalogueSearchPlaceholderMSG"];
    public string StrOpenTechnique { get; } = Localizer["AttackTechniqueOpenMSG"];
    public string StrTermsLink { get; } = Localizer["AttackCatalogueTermsLinkMSG"];
    public string StrAttribution { get; } = Localizer["AttackCatalogueAttributionMSG"];

    private string StrVersionFormat { get; } = Localizer["AttackCatalogueVersionMSG"];
    private string StrCatalogueMissing { get; } = Localizer["AttackCatalogueMissingMSG"];
    private string StrLinkedOnFormat { get; } = Localizer["AttackTechniqueLinkedOn"];
    private string StrLinked { get; } = Localizer["AttackTechniqueLinked"];
    private string StrUnlinked { get; } = Localizer["AttackTechniqueUnlinked"];

    #endregion

    private IExploitationSignalsService SignalsService { get; } = GetService<IExploitationSignalsService>();

    public AttackTechniqueTarget Target { get; }

    #region PROPERTIES

    private int? _targetId;

    private bool _isVisible;
    public bool IsVisible { get => _isVisible; private set => this.RaiseAndSetIfChanged(ref _isVisible, value); }

    public ObservableCollection<AttackTechniqueRow> Items { get; } = [];

    private AttackTechniqueRow? _selectedItem;
    public AttackTechniqueRow? SelectedItem
    {
        get => _selectedItem;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedItem, value);
            this.RaisePropertyChanged(nameof(IsRemoveEnabled));
            this.RaisePropertyChanged(nameof(IsOpenEnabled));
        }
    }

    #region CATALOGUE

    /// <summary>MITRE's terms of use, where the attribution this panel shows comes from.</summary>
    private const string TermsUrl = "https://attack.mitre.org/resources/legal-and-branding/terms-of-use/";

    private AttackCatalogueStatusDto? _catalogue;

    /// <summary>The catalogue has at least one applied run (S62 D5): the server then refuses ids outside it.</summary>
    public bool CatalogueLoaded => _catalogue?.Loaded == true;

    /// <summary>Choosing from the catalogue (loaded) rather than typing an identifier (not loaded).</summary>
    public bool IsFreeEntry => !CatalogueLoaded;

    /// <summary>The catalogue version, or — discreetly — the notice that none is loaded and the free rule applies.</summary>
    public string VersionText => AttackCatalogueChoices.VersionLine(_catalogue, StrVersionFormat, StrCatalogueMissing);

    public TimeSpan SearchDelay => AttackCatalogueChoices.SearchDelay;

    public int SearchMinimumLength => AttackCatalogueChoices.MinQueryLength;

    /// <summary>What the search box asks the catalogue; bound to <c>AutoCompleteBox.AsyncPopulator</c>.</summary>
    public Func<string?, CancellationToken, Task<IEnumerable<object>>> SearchPopulator => SearchAsync;

    private string? _searchText;

    /// <summary>The text of the search box. Never sent: only <see cref="ChosenEntry"/> is.</summary>
    public string? SearchText
    {
        get => _searchText;
        set
        {
            this.RaiseAndSetIfChanged(ref _searchText, value);
            RaiseInput();
        }
    }

    private AttackCatalogueSuggestion? _selectedSuggestion;

    public AttackCatalogueSuggestion? SelectedSuggestion
    {
        get => _selectedSuggestion;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedSuggestion, value);
            RaiseInput();
        }
    }

    /// <summary>
    /// The chosen entry — only while the box still shows it. Text edited after a choice is a different, unchosen
    /// thing, so a stale selection can never travel with it.
    /// </summary>
    private AttackCatalogueTechniqueDto? ChosenEntry =>
        SelectedSuggestion is { } suggestion
        && string.Equals(SearchText?.Trim(), suggestion.Text, StringComparison.Ordinal)
            ? suggestion.Entry
            : null;

    private readonly ConcurrentDictionary<string, (AttackCatalogueTechniqueDto? Entry, bool Failed)> _lookups =
        new(StringComparer.Ordinal);

    #endregion

    private string? _newTechniqueId;
    public string? NewTechniqueId
    {
        get => _newTechniqueId;
        set
        {
            this.RaiseAndSetIfChanged(ref _newTechniqueId, value);
            RaiseInput();
        }
    }

    private string? _newTechniqueName;
    public string? NewTechniqueName
    {
        get => _newTechniqueName;
        set
        {
            this.RaiseAndSetIfChanged(ref _newTechniqueName, value);
            RaiseInput();
        }
    }

    private bool _canWrite;

    /// <summary>The user is in the audience of the target's write policy (for enabling only).</summary>
    public bool CanWrite
    {
        get => _canWrite;
        private set
        {
            this.RaiseAndSetIfChanged(ref _canWrite, value);
            this.RaisePropertyChanged(nameof(IsReadOnly));
            RaiseInput();
            this.RaisePropertyChanged(nameof(IsRemoveEnabled));
        }
    }

    public bool IsReadOnly => !CanWrite;

    public bool IsEmpty => Items.Count == 0;

    private IEnumerable<string> Linked => Items.Select(i => i.Technique.TechniqueId);

    private string? InputErrorKey =>
        AttackCatalogueChoices.InputErrorKey(CatalogueLoaded, ChosenEntry, CatalogueTypedId, NewTechniqueName, Linked);

    /// <summary>The text the input rules read: the free identifier, or what the search box shows.</summary>
    private string? CatalogueTypedId => CatalogueLoaded ? SearchText : NewTechniqueId;

    /// <summary>Why the typed technique cannot be linked, in words — empty when it can or nothing is typed.</summary>
    public string InputErrorText => InputErrorKey is { } key ? Localizer[key] : string.Empty;

    public bool HasInputError => CanWrite && InputErrorKey is not null;

    public bool IsAddEnabled => CanWrite && _targetId is not null
                                         && AttackCatalogueChoices.CanSubmit(CatalogueLoaded, ChosenEntry,
                                             CatalogueTypedId, NewTechniqueName, Linked);

    public bool IsRemoveEnabled => CanWrite && _targetId is not null && SelectedItem is not null;

    public bool IsOpenEnabled => SelectedItem is { } row
                                 && AttackCatalogueChoices.TechniqueUrl(row.Technique.TechniqueId) is not null;

    #endregion

    public ReactiveCommand<RxVoid, RxVoid> BtAddTechniqueClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtRemoveTechniqueClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtOpenTechniqueClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtOpenTermsClicked { get; }

    public AttackTechniquesPanelViewModel(AttackTechniqueTarget target)
    {
        Target = target;
        // Two literal lookups rather than one computed key, so LocalizationCoverageTest sees both.
        StrTitle = target == AttackTechniqueTarget.Risk
            ? Localizer["ScenarioAttackTechniques"]
            : Localizer["AttackTechniques"];

        BtAddTechniqueClicked = ReactiveCommand.CreateFromTask(AddAsync);
        BtRemoveTechniqueClicked = ReactiveCommand.CreateFromTask(RemoveAsync);

        // The address is computed from the identifier and checked by ExternalUrlPolicy inside OpenExternalUrl.
        BtOpenTechniqueClicked = ReactiveCommand.Create(() =>
            OpenExternalUrl(SelectedItem is { } row ? AttackCatalogueChoices.TechniqueUrl(row.Technique.TechniqueId) : null));
        BtOpenTermsClicked = ReactiveCommand.Create(() => OpenExternalUrl(TermsUrl));

        Items.CollectionChanged += (_, _) =>
        {
            this.RaisePropertyChanged(nameof(IsEmpty));
            RaiseInput();
        };
    }

    /// <summary>Design-time and XAML previewer constructor.</summary>
    public AttackTechniquesPanelViewModel() : this(AttackTechniqueTarget.Finding)
    {
    }

    /// <summary>
    /// Shows the techniques a finding's signals already carried — the panel of S45 §7.2 reads them in its
    /// own call, so the finding side costs no second request.
    /// </summary>
    public void Show(int findingId, IEnumerable<AttackTechniqueDto> techniques)
    {
        RetargetTo(findingId);
        CanWrite = ExploitationSignalsAccess.CanWriteFindingTechniques(AuthenticationService.AuthenticatedUserInfo);
        Fill(techniques);
        IsVisible = true;
        _ = RefreshCatalogueAsync();
    }

    /// <summary>
    /// Reads the target's techniques. A risk is read only by the <c>RequireRiskmanagement</c> audience; for
    /// anyone else, and on any failed read, the block is hidden rather than claiming "no technique".
    /// </summary>
    public async Task LoadAsync(int? targetId)
    {
        RetargetTo(targetId);
        var user = AuthenticationService.AuthenticatedUserInfo;

        if (targetId is not { } id
            || (Target == AttackTechniqueTarget.Risk && !ExploitationSignalsAccess.CanReadRiskTechniques(user)))
        {
            Clear();
            return;
        }

        CanWrite = Target == AttackTechniqueTarget.Risk
            ? ExploitationSignalsAccess.CanWriteRiskTechniques(user)
            : ExploitationSignalsAccess.CanWriteFindingTechniques(user);

        try
        {
            var techniques = await ReadAsync(id);

            // A later selection wins over a slow earlier answer.
            if (_targetId != id) return;

            Fill(techniques);
            IsVisible = true;
            _ = RefreshCatalogueAsync();
        }
        catch (Exception ex)
        {
            Logger.Warning("Could not load the ATT&CK techniques of {Target} {Id}: {Message}", Target, id, ex.Message);
            if (_targetId == id) Clear();
        }
    }

    /// <summary>
    /// Asks whether the catalogue is loaded and, if so, seals the linked techniques. A failed read is "unknown", not
    /// "not loaded" in the server's sense — the panel then falls back to the free rule and the server decides: if a
    /// catalogue is in fact loaded its refusal arrives as a typed, translated sentence.
    /// </summary>
    private async Task RefreshCatalogueAsync()
    {
        AttackCatalogueStatusDto? status = null;

        try
        {
            status = await SignalsService.GetAttackCatalogueStatusAsync();
        }
        catch (Exception ex)
        {
            Logger.Warning("Could not read the ATT&CK catalogue status: {Message}", ex.Message);
        }

        if (!string.Equals(_catalogue?.Version, status?.Version, StringComparison.Ordinal)) _lookups.Clear();

        var wasLoaded = CatalogueLoaded;
        _catalogue = status;

        foreach (var name in new[] { nameof(CatalogueLoaded), nameof(IsFreeEntry), nameof(VersionText) })
            this.RaisePropertyChanged(name);

        // Switching mode drops what was typed for the other one: it would not be what is sent.
        if (wasLoaded != CatalogueLoaded)
        {
            SearchText = null;
            SelectedSuggestion = null;
            NewTechniqueId = null;
            NewTechniqueName = null;
        }

        RaiseInput();
        await SealItemsAsync();
    }

    /// <summary>
    /// Seals each linked technique from the catalogue, <see cref="AttackCatalogueChoices.LookupConcurrency"/> reads at
    /// a time (a risk holds up to 100). A 404 is "outside the catalogue"; any other failure leaves the row unsealed.
    /// </summary>
    private async Task SealItemsAsync()
    {
        var rows = Items.ToList();
        var loaded = CatalogueLoaded;

        if (!loaded)
        {
            foreach (var row in rows) row.ApplySeal(AttackTechniqueSeal.None, null, Localize);
            return;
        }

        using var gate = new SemaphoreSlim(AttackCatalogueChoices.LookupConcurrency);

        await Task.WhenAll(rows.Select(async row =>
        {
            var id = row.Technique.TechniqueId;

            (AttackCatalogueTechniqueDto? Entry, bool Failed) lookup;
            if (!_lookups.TryGetValue(id, out lookup))
            {
                await gate.WaitAsync();
                try
                {
                    lookup = await LookUpAsync(id);
                }
                finally
                {
                    gate.Release();
                }

                if (!lookup.Failed) _lookups[id] = lookup;
            }

            // The list may have been replaced while the catalogue answered; a stale row is not shown anyway.
            var seal = AttackCatalogueChoices.SealFor(CatalogueLoaded, lookup.Entry, lookup.Failed);
            row.ApplySeal(seal, lookup.Entry?.RevokedByTechniqueId, Localize);
        }));
    }

    private async Task<(AttackCatalogueTechniqueDto? Entry, bool Failed)> LookUpAsync(string techniqueId)
    {
        try
        {
            return (await SignalsService.GetAttackTechniqueAsync(techniqueId), false);
        }
        catch (DataNotFoundException)
        {
            return (null, false);
        }
        catch (Exception ex)
        {
            Logger.Warning("Could not read {Technique} from the ATT&CK catalogue: {Message}", techniqueId, ex.Message);
            return (null, true);
        }
    }

    /// <summary>The suggestions for what the search box holds: one page, never an error to the box.</summary>
    private async Task<IEnumerable<object>> SearchAsync(string? typed, CancellationToken cancellationToken)
    {
        if (AttackCatalogueChoices.SearchQuery(typed) is not { } query) return [];

        try
        {
            var page = await SignalsService.SearchAttackTechniquesAsync(query, includeRevoked: false, page: 1,
                pageSize: AttackCatalogueChoices.SuggestionPageSize);
            cancellationToken.ThrowIfCancellationRequested();

            return page.Items.Select(entry => (object)new AttackCatalogueSuggestion(entry)).ToList();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.Warning("The ATT&CK catalogue search failed: {Message}", ex.Message);
            return [];
        }
    }

    private static string Localize(string key) => Localizer[key];

    /// <summary>
    /// Points the editor at another record. What was typed for the previous one is dropped: left in place, a
    /// technique typed on one finding would be linked to the next one selected.
    /// </summary>
    private void RetargetTo(int? targetId)
    {
        if (_targetId != targetId)
        {
            NewTechniqueId = null;
            NewTechniqueName = null;
            SearchText = null;
            SelectedSuggestion = null;
        }

        _targetId = targetId;
    }

    /// <summary>Hides the block and forgets the target.</summary>
    public void Clear()
    {
        _targetId = null;
        Items.Clear();
        SelectedItem = null;
        NewTechniqueId = null;
        NewTechniqueName = null;
        SearchText = null;
        SelectedSuggestion = null;
        IsVisible = false;
    }

    private Task<List<AttackTechniqueDto>> ReadAsync(int id) => Target == AttackTechniqueTarget.Risk
        ? SignalsService.GetRiskTechniquesAsync(id)
        : SignalsService.GetVulnerabilityTechniquesAsync(id);

    private void Fill(IEnumerable<AttackTechniqueDto> techniques)
    {
        Items.Clear();
        foreach (var technique in techniques.OrderBy(t => t.TechniqueId, StringComparer.Ordinal))
            Items.Add(new AttackTechniqueRow(technique, StrLinkedOnFormat));
        SelectedItem = null;

        // Once the catalogue is known a refreshed list is sealed from the cache; before that, the first
        // RefreshCatalogueAsync seals it.
        if (_catalogue is not null) _ = SealItemsAsync();
    }

    private async Task ReloadAsync(int id)
    {
        var techniques = await ReadAsync(id);
        if (_targetId == id) Fill(techniques);
    }

    private async Task AddAsync()
    {
        if (!IsAddEnabled || _targetId is not { } id) return;
        if (AttackCatalogueChoices.RequestFor(CatalogueLoaded, ChosenEntry, NewTechniqueId, NewTechniqueName) is not { } request)
            return;

        // The refusal of a catalogue-checked write is a typed exception (S62 §8), not the generic one RunAsync
        // explains: it is translated here, so the toast names the technique and its replacement.
        await RunAsync(string.Empty, async () =>
        {
            try
            {
                if (Target == AttackTechniqueTarget.Risk) await SignalsService.AddRiskTechniqueAsync(id, request);
                else await SignalsService.AddVulnerabilityTechniqueAsync(id, request);
            }
            catch (AttackTechniqueRejectedException refusal)
            {
                Logger.Warning("The ATT&CK technique {Technique} was refused: {Code}", refusal.TechniqueId, refusal.Code);
                Toasts.Error(AttackCatalogueChoices.RefusalText(refusal, Localize));

                // The catalogue may have changed under the panel (or been loaded since it last asked).
                _lookups.Clear();
                _ = RefreshCatalogueAsync();
                return;
            }

            NewTechniqueId = null;
            NewTechniqueName = null;
            SearchText = null;
            SelectedSuggestion = null;
            await ReloadAsync(id);
            Toasts.Success(StrLinked);
        });
    }

    private async Task RemoveAsync()
    {
        if (!IsRemoveEnabled || _targetId is not { } id || SelectedItem is not { } row) return;
        if (!await ConfirmationDialog.ConfirmDeleteAsync(row.Text)) return;

        var associationId = row.Technique.Id;

        await RunAsync(StrUnlinked, async () =>
        {
            if (Target == AttackTechniqueTarget.Risk) await SignalsService.DeleteRiskTechniqueAsync(id, associationId);
            else await SignalsService.DeleteVulnerabilityTechniqueAsync(id, associationId);

            await ReloadAsync(id);
        });
    }

    private void RaiseInput()
    {
        this.RaisePropertyChanged(nameof(InputErrorText));
        this.RaisePropertyChanged(nameof(HasInputError));
        this.RaisePropertyChanged(nameof(IsAddEnabled));
    }
}
