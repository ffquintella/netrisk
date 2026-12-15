using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Models;
using GUIClient.Navigation;
using GUIClient.Tools;
using GUIClient.Tools.Hosts;
using GUIClient.ViewModels.Dialogs.Parameters;
using GUIClient.ViewModels.Dialogs.Results;
using Model.Findings;
using ReactiveUI;
using ReactiveUI.Binding;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.ViewModels.Dialogs;

/// <summary>A choice of the dialog's combo boxes: the value sent and its localized label.</summary>
public sealed record AffectedHostsChoice(string Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// The Findings screen's affected-servers dialog (M82, T530, S70): the hosts the user can see that show one vulnerability,
/// named by plugin, CVE or exact title. Read-only; the server applies the permission and the entity scope. Open host closes
/// with the host as the result and the Findings screen navigates (IX-2). The labelling is <see cref="AffectedHostsPresentation"/>.
/// </summary>
public class AffectedHostsDialogViewModel
    : ParameterizedDialogViewModelBaseAsync<AffectedHostsDialogResult, AffectedHostsDialogParameter>
{
    #region LANGUAGE

    public string StrTitle { get; } = Localizer["AffectedHosts"];
    public string StrKind { get; } = Localizer["AffectedHostsKind"];
    public string StrValue { get; } = Localizer["AffectedHostsValue"];
    public string StrSource { get; } = Localizer["Source"];
    public string StrSourceWatermark { get; } = Localizer["AffectedHostsSourceWatermark"];
    public string StrIncludeClosed { get; } = Localizer["AffectedHostsIncludeClosed"];
    public string StrSortBy { get; } = Localizer["AffectedHostsSortBy"];
    public string StrSearch { get; } = Localizer["Search"];
    public string StrExport { get; } = Localizer["Export"];
    public string StrOpenHost { get; } = Localizer["AffectedHostsOpenHost"];
    public string StrOpenHostTip { get; } = Localizer["AffectedHostsOpenHostTip"];
    public string StrPrevious { get; } = Localizer["Previous"];
    public string StrNext { get; } = Localizer["Next"];
    public string StrHostName { get; } = Localizer["HostName"];
    public string StrIp { get; } = Localizer["IP"];
    public string StrSeverity { get; } = Localizer["Severity"];
    public string StrLifecycle { get; } = Localizer["AffectedHostsLifecycle"];
    public string StrFindings { get; } = Localizer["AffectedHostsFindings"];
    public string StrFirstDetection { get; } = Localizer["FirstDetection"];
    public string StrLastDetection { get; } = Localizer["LastDetection"];
    public string StrAssignedTo { get; } = Localizer["AffectedHostsAssignees"];
    public string StrEmpty { get; } = Localizer["AffectedHostsEmpty"];

    #endregion

    /// <summary>The most pages Export walks (100 hosts each): a bound, not an expectation.</summary>
    private const int MaxExportPages = 1000;

    private IVulnerabilitiesService VulnerabilitiesService { get; } = GetService<IVulnerabilitiesService>();
    private IMainWindowProvider MainWindowProvider { get; } = GetService<IMainWindowProvider>();

    private AffectedHostsSeed _seed = AffectedHostsSeed.None;
    private AffectedHostsQuery? _searched;

    public AffectedHostsDialogViewModel()
    {
        foreach (var (kind, key) in AffectedHostsPresentation.Kinds) KindOptions.Add(new AffectedHostsChoice(kind, Localizer[key]));
        foreach (var (sort, key) in AffectedHostsPresentation.Sorts) SortOptions.Add(new AffectedHostsChoice(sort, Localizer[key]));
        _selectedSort = SortOptions[0];

        BtSearchClicked = ReactiveCommand.CreateFromTask(() => SearchAsync(1), this.WhenAnyValue(vm => vm.IsSearchEnabled));
        BtPreviousClicked = ReactiveCommand.CreateFromTask(() => SearchAsync(Page - 1), this.WhenAnyValue(vm => vm.IsPreviousEnabled));
        BtNextClicked = ReactiveCommand.CreateFromTask(() => SearchAsync(Page + 1), this.WhenAnyValue(vm => vm.IsNextEnabled));
        BtOpenHostClicked = ReactiveCommand.Create(OpenHost, this.WhenAnyValue(vm => vm.IsOpenHostEnabled));
        BtExportClicked = ReactiveCommand.CreateFromTask(ExportAsync, this.WhenAnyValue(vm => vm.IsExportEnabled));
        BtCloseClicked = ReactiveCommand.Create(() => Close(new AffectedHostsDialogResult()));

        this.WhenAnyValue(vm => vm.SelectedKind).Subscribe(OnKindChanged);
        // Typed: AffectedHostsChoice has a Value too, which makes an untyped second lambda an ambiguous selector.
        this.WhenAnyValue((AffectedHostsDialogViewModel vm) => vm.SelectedKind, (AffectedHostsDialogViewModel vm) => vm.Value)
            .Subscribe(_ => Validate());
        this.WhenAnyValue(vm => vm.SelectedSort, vm => vm.IncludeClosed).Subscribe(_ => ReSearch());
    }

    public ReactiveCommand<RxVoid, RxVoid> BtSearchClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtPreviousClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtNextClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtOpenHostClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtExportClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtCloseClicked { get; }

    #region PROPERTIES

    public ObservableCollection<AffectedHostsChoice> KindOptions { get; } = [];
    public ObservableCollection<AffectedHostsChoice> SortOptions { get; } = [];
    public ObservableCollection<AffectedHostRow> Rows { get; } = [];

    private AffectedHostsChoice? _selectedKind;
    public AffectedHostsChoice? SelectedKind { get => _selectedKind; set => this.RaiseAndSetIfChanged(ref _selectedKind, value); }

    private string _value = string.Empty;
    public string Value { get => _value; set => this.RaiseAndSetIfChanged(ref _value, value); }

    private string _source = string.Empty;
    public string Source { get => _source; set => this.RaiseAndSetIfChanged(ref _source, value); }

    private bool _includeClosed;
    public bool IncludeClosed { get => _includeClosed; set => this.RaiseAndSetIfChanged(ref _includeClosed, value); }

    private AffectedHostsChoice _selectedSort;
    public AffectedHostsChoice SelectedSort { get => _selectedSort; set => this.RaiseAndSetIfChanged(ref _selectedSort, value); }

    private AffectedHostRow? _selectedRow;
    public AffectedHostRow? SelectedRow
    {
        get => _selectedRow;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedRow, value);
            IsOpenHostEnabled = value is not null;
        }
    }

    private string? _validationMessage;
    /// <summary>Why Search is disabled; shown under the form and as the button's tooltip (IX-4).</summary>
    public string? ValidationMessage
    {
        get => _validationMessage;
        private set
        {
            this.RaiseAndSetIfChanged(ref _validationMessage, value);
            this.RaisePropertyChanged(nameof(HasValidationMessage));
            IsSearchEnabled = value is null;
        }
    }

    public bool HasValidationMessage => !string.IsNullOrEmpty(ValidationMessage);

    private string? _errorMessage;
    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            this.RaiseAndSetIfChanged(ref _errorMessage, value);
            this.RaisePropertyChanged(nameof(HasError));
        }
    }

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    private string _summary = string.Empty;
    public string Summary { get => _summary; private set => this.RaiseAndSetIfChanged(ref _summary, value); }

    private string _pageLabel = string.Empty;
    public string PageLabel { get => _pageLabel; private set => this.RaiseAndSetIfChanged(ref _pageLabel, value); }

    private int _page = 1;
    public int Page { get => _page; private set => this.RaiseAndSetIfChanged(ref _page, value); }

    private bool _isEmpty;
    /// <summary>Searched, no error, and no host the user can see has the vulnerability.</summary>
    public bool IsEmpty { get => _isEmpty; private set => this.RaiseAndSetIfChanged(ref _isEmpty, value); }

    private bool _isSearchEnabled;
    public bool IsSearchEnabled { get => _isSearchEnabled; private set => this.RaiseAndSetIfChanged(ref _isSearchEnabled, value); }

    private bool _isPreviousEnabled;
    public bool IsPreviousEnabled { get => _isPreviousEnabled; private set => this.RaiseAndSetIfChanged(ref _isPreviousEnabled, value); }

    private bool _isNextEnabled;
    public bool IsNextEnabled { get => _isNextEnabled; private set => this.RaiseAndSetIfChanged(ref _isNextEnabled, value); }

    private bool _isOpenHostEnabled;
    public bool IsOpenHostEnabled { get => _isOpenHostEnabled; private set => this.RaiseAndSetIfChanged(ref _isOpenHostEnabled, value); }

    private bool _isExportEnabled;
    public bool IsExportEnabled { get => _isExportEnabled; private set => this.RaiseAndSetIfChanged(ref _isExportEnabled, value); }

    #endregion

    public override async Task ActivateAsync(AffectedHostsDialogParameter parameter, CancellationToken cancellationToken = default)
    {
        _seed = parameter.Seed;
        SelectedKind = KindOptions.First(k => k.Value == _seed.Kind);

        // A selected finding opens on its answer; a blank dialog waits for the user's CVE or plugin.
        if (IsSearchEnabled) await SearchAsync(1);
    }

    private void OnKindChanged(AffectedHostsChoice? kind)
    {
        if (kind is null) return;
        Value = _seed.ValueFor(kind.Value);
        Source = _seed.SourceFor(kind.Value) ?? string.Empty;
    }

    private void Validate()
    {
        var key = AffectedHostsPresentation.ProblemKey(SelectedKind?.Value, Value);
        ValidationMessage = key is null ? null : Localizer[key].Value;
    }

    /// <summary>A new sort or the closed-findings switch re-runs the last search from its first page.</summary>
    private void ReSearch()
    {
        if (_searched is null) return;
        _searched.Sort = SelectedSort.Value;
        _searched.IncludeClosed = IncludeClosed;
        _ = LoadAsync(_searched, 1);
    }

    private Task SearchAsync(int page)
    {
        if (page == 1 || _searched is null)
        {
            if (SelectedKind is null || ValidationMessage is not null) return Task.CompletedTask;
            _searched = new AffectedHostsQuery
            {
                Kind = SelectedKind.Value, Value = Value.Trim(),
                Source = string.IsNullOrWhiteSpace(Source) ? null : Source.Trim(),
                IncludeClosed = IncludeClosed, Sort = SelectedSort.Value, PageSize = AffectedHostsRules.DefaultPageSize
            };
        }

        return LoadAsync(_searched, page);
    }

    private async Task LoadAsync(AffectedHostsQuery query, int page)
    {
        await WithBusyAsync(async () =>
        {
            query.Page = Math.Max(1, page);
            try
            {
                var result = await VulnerabilitiesService.GetAffectedHostsAsync(query);
                Rows.Clear();
                foreach (var host in result.Items) Rows.Add(Present(host));

                var pages = AffectedHostsPresentation.PageCount(result.TotalHosts, result.PageSize);
                Page = result.Page;
                PageLabel = string.Format(CultureInfo.CurrentCulture, Localizer["AffectedHostsPageFMT"], Page, pages);
                Summary = string.Format(CultureInfo.CurrentCulture, Localizer["AffectedHostsCountFMT"],
                    result.TotalHosts, result.TotalFindings);
                IsPreviousEnabled = Page > 1;
                IsNextEnabled = Page < pages;
                IsExportEnabled = result.TotalHosts > 0;
                IsEmpty = result.TotalHosts == 0;
                ErrorMessage = null;
            }
            catch (Exception ex)
            {
                Logger.Warning("Listing the hosts affected by a {Kind} failed: {Message}", query.Kind, ex.Message);
                Rows.Clear();
                Summary = string.Empty;
                PageLabel = string.Empty;
                IsPreviousEnabled = IsNextEnabled = IsExportEnabled = IsEmpty = false;
                ErrorMessage = Localizer["AffectedHostsErrorMSG"];
            }

            SelectedRow = null;
        });
    }

    private AffectedHostRow Present(AffectedHostDto host) =>
        AffectedHostsPresentation.Present(host, key => Localizer[key],
            at => at.ToString("g", CultureInfo.CurrentCulture));

    private void OpenHost()
    {
        if (SelectedRow is not { } row) return;
        Close(new AffectedHostsDialogResult
        {
            Action = ResultActions.Ok, Target = new NavigationTarget(AvaliableViews.Devices, row.HostId)
        });
    }

    /// <summary>Every page of the last search, as shown (CSV or XLSX through <see cref="GridDataExporter"/>).</summary>
    private async Task ExportAsync()
    {
        if (_searched is null) return;

        var owner = MainWindowProvider.GetActiveWindow();
        var format = await ExportFileSaver.PickFormatAsync(owner, Localizer["Export"], Localizer["Choose the export format"],
            includePdf: false);
        if (format is null) return;

        var all = new List<AffectedHostRow>();
        await WithBusyAsync(async () =>
        {
            try
            {
                var query = new AffectedHostsQuery
                {
                    Kind = _searched.Kind, Value = _searched.Value, Source = _searched.Source,
                    IncludeClosed = _searched.IncludeClosed, Sort = _searched.Sort, PageSize = AffectedHostsRules.MaxPageSize
                };
                for (var page = 1; page <= MaxExportPages; page++)
                {
                    query.Page = page;
                    var result = await VulnerabilitiesService.GetAffectedHostsAsync(query);
                    all.AddRange(result.Items.Select(Present));
                    if (page >= AffectedHostsPresentation.PageCount(result.TotalHosts, result.PageSize)) break;
                }
            }
            catch (Exception ex)
            {
                Logger.Warning("Exporting the affected hosts failed: {Message}", ex.Message);
                all.Clear();
                ErrorMessage = Localizer["AffectedHostsErrorMSG"];
            }
        });
        if (all.Count == 0) return;

        var data = format == ExportFormat.Csv
            ? GridDataExporter.ToCsv(all)
            : GridDataExporter.ToXlsx(all, "AffectedHosts");
        await ExportFileSaver.SaveAsync(owner, format.Value, data);
    }
}
