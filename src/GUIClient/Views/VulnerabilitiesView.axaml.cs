using System;
using System.ComponentModel;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Controls.Selection;
using Avalonia.Controls.Templates;
using Avalonia.Data.Converters;
using Avalonia.Markup.Xaml;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Tools;
using GUIClient.ViewModels;

namespace GUIClient.Views;

public partial class VulnerabilitiesView : UserControl
{
    private VulnerabilitiesViewModel? _viewModel;
    private FlatTreeDataGridSource<Vulnerability>? _source;
    private bool _syncingSelection;

    /// <summary>The banding class defined in Styles/WindowStyles.axaml. Named here because no
    /// <c>Classes="…"</c> attribute references it, so nothing in the view tree keeps the two
    /// spellings in step — <c>VulnerabilitiesGridBandingTests</c> does.</summary>
    private const string AlternateRowClass = "alternate";

    public VulnerabilitiesView()
    {
        InitializeComponent();

        // Row banding. RowPrepared fires every time a row is realized — including when a
        // recycled row is reused at a different index — and is the only hook that knows the
        // index a row is about to show, so the class is toggled rather than set: a row that
        // moves from odd to even has to lose it again.
        VulnerabilitiesTreeGrid.RowPrepared += OnRowPrepared;

        // Owned here rather than bound from MainWindow, matching every other content view.
        // The order matters: OnDataContextChanged builds the TreeDataGrid source, so the named
        // grid has to exist before the DataContext lands — hence after InitializeComponent.
        DataContext = new VulnerabilitiesViewModel();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_viewModel is not null)
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;

        _viewModel = DataContext as VulnerabilitiesViewModel;

        if (_viewModel is null)
            return;

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        BuildSource();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            // The collection is reassigned on paging/reload, so the source must be rebuilt.
            case nameof(VulnerabilitiesViewModel.Vulnerabilities):
                BuildSource();
                break;
            case nameof(VulnerabilitiesViewModel.SelectedVulnerability):
                SyncSelectionToGrid();
                break;
            // The foreign-key labels are resolved asynchronously after the page lands, so the four
            // columns that read them have to be re-rendered once they arrive.
            case nameof(VulnerabilitiesViewModel.RowLabelsVersion):
                BuildSource();
                break;
        }
    }

    /// <summary>The Fix team cell text, out of the view model's prefetched label map.</summary>
    /// <remarks>
    /// Deliberately not a value converter. The four converters these replaced —
    /// <c>TeamIdToTeamNameConverter</c>, <c>HostIdToNameConverter</c>,
    /// <c>AnalystIdToAnalystNameConverter</c> and <c>EntityIdToNameConverter</c> — each resolve
    /// their id with a blocking REST call, which in a grid column means one synchronous round trip
    /// per cell on the UI thread, repeated on every re-render. A page of findings cost roughly
    /// ninety of them and logged an error for each one whenever the server was unreachable.
    /// The view model resolves the whole page up front instead; these just read the answer.
    /// </remarks>
    private string? FixTeamLabel(int? teamId) => _viewModel?.FixTeamLabel(teamId);

    /// <summary>The Host cell text, out of the view model's prefetched label map. See <see cref="FixTeamLabel"/>.</summary>
    private string? HostLabel(int? hostId) => _viewModel?.HostLabel(hostId);

    /// <summary>The Analyst cell text, out of the view model's prefetched label map. See <see cref="FixTeamLabel"/>.</summary>
    private string? AnalystLabel(int? analystId) => _viewModel?.AnalystLabel(analystId);

    /// <summary>The Application cell text, out of the view model's prefetched label map. See <see cref="FixTeamLabel"/>.</summary>
    private string? ApplicationLabel(int? entityId) => _viewModel?.ApplicationLabel(entityId);

    /// <summary>The EPSS cell text (Stage 9.4): a method rather than an inline expression, as the columns above.</summary>
    private string? EpssLabel(double? score) => _viewModel?.EpssCell(score);

    /// <summary>The EPSS percentile cell text (Stage 9.4).</summary>
    private string? EpssPercentileLabel(double? percentile) => _viewModel?.EpssPercentileCell(percentile);

    /// <summary>Applies one of the view's registered <see cref="IValueConverter"/> resources, mirroring the old DataGrid column bindings.</summary>
    private string? ConvertWith(string converterKey, object? value, object? parameter = null)
    {
        if (this.TryFindResource(converterKey, out var resource) && resource is IValueConverter converter)
            return converter.Convert(value, typeof(string), parameter, CultureInfo.CurrentCulture)?.ToString();

        return value?.ToString();
    }

    private void BuildSource()
    {
        if (_viewModel is null)
            return;

        var statusTemplate = this.TryFindResource("VulnStatusCellTemplate", out var resource)
            ? resource as IDataTemplate
            : null;

        var source = new FlatTreeDataGridSource<Vulnerability>(_viewModel.Vulnerabilities);

        if (this.TryFindResource("VulnIdCellTemplate", out var idResource) && idResource is IDataTemplate idTemplate)
            source.Columns.Add(new TemplateColumn<Vulnerability>("ID", idTemplate,
                options: new TemplateColumnOptions<Vulnerability> { CompareAscending = (a, b) => (a?.Id ?? 0).CompareTo(b?.Id ?? 0), CompareDescending = (a, b) => (b?.Id ?? 0).CompareTo(a?.Id ?? 0) }));
        else
            source.Columns.Add(new TextColumn<Vulnerability, int>("ID", x => x.Id));

        if (statusTemplate is not null)
            source.Columns.Add(new TemplateColumn<Vulnerability>(_viewModel.StrStatus, statusTemplate));

        source.Columns.Add(new TextColumn<Vulnerability, string?>(_viewModel.StrTitle, x => x.Title));
        source.Columns.Add(new TextColumn<Vulnerability, string?>(_viewModel.StrScore, x => x.Score == null ? null : x.Score.Value.ToString("F2")));
        // Stage 9.4 (T302, S45 §7.1): the effective EPSS and its percentile. The text is a percentage or
        // "n/a"; the order is numeric with a missing reading last in both directions, so a finding without
        // EPSS never sorts as the least exploitable one.
        source.Columns.Add(new TextColumn<Vulnerability, string?>(_viewModel.StrEpss, x => EpssLabel(x.EpssScore),
            options: new TextColumnOptions<Vulnerability>
            {
                CompareAscending = (a, b) => ExploitationSignalsSummary.CompareNullsLast(a?.EpssScore, b?.EpssScore, false),
                CompareDescending = (a, b) => ExploitationSignalsSummary.CompareNullsLast(a?.EpssScore, b?.EpssScore, true)
            }));
        source.Columns.Add(new TextColumn<Vulnerability, string?>(_viewModel.StrEpssPercentile,
            x => EpssPercentileLabel(x.EpssPercentile),
            options: new TextColumnOptions<Vulnerability>
            {
                CompareAscending = (a, b) => ExploitationSignalsSummary.CompareNullsLast(a?.EpssPercentile, b?.EpssPercentile, false),
                CompareDescending = (a, b) => ExploitationSignalsSummary.CompareNullsLast(a?.EpssPercentile, b?.EpssPercentile, true)
            }));
        source.Columns.Add(new TextColumn<Vulnerability, string?>(_viewModel.StrImpact, x => ConvertWith("StringIdToImpactConverter", x.Severity, "keepId")));
        source.Columns.Add(new TextColumn<Vulnerability, DateTime>(_viewModel.StrFirstDetection, x => x.FirstDetection));
        source.Columns.Add(new TextColumn<Vulnerability, DateTime>(_viewModel.StrLastDetection, x => x.LastDetection));
        source.Columns.Add(new TextColumn<Vulnerability, int>(_viewModel.StrDetectionCount, x => x.DetectionCount));
        source.Columns.Add(new TextColumn<Vulnerability, string?>(_viewModel.StrFixTeam, x => FixTeamLabel(x.FixTeamId)));
        source.Columns.Add(new TextColumn<Vulnerability, string?>(_viewModel.StrAnalyst, x => AnalystLabel(x.AnalystId)));
        source.Columns.Add(new TextColumn<Vulnerability, string?>(_viewModel.StrHost, x => HostLabel(x.HostId)));
        source.Columns.Add(new TextColumn<Vulnerability, string?>(_viewModel.StrApplication, x => ApplicationLabel(x.EntityId)));
        source.Columns.Add(new TextColumn<Vulnerability, string?>(_viewModel.StrTechnology, x => x.Technology));
        source.Columns.Add(new TextColumn<Vulnerability, string?>(_viewModel.StrSource, x => x.ImportSource));
        // T574 (S72): the run an assessment-raised finding came from; empty for every other source.
        source.Columns.Add(new TextColumn<Vulnerability, int?>(_viewModel.StrAssessmentRunOrigin, x => x.AssessmentRunId));

        // Track 3 milestone 3.4.2 — the SLA columns. Sortable like every other column here, and
        // showing the deadline beside the days-overdue count is what makes an aging report readable
        // without leaving the grid.
        // Null-propagation is not allowed in a TreeDataGrid column expression (it becomes an
        // expression tree), so the null case is written out.
        source.Columns.Add(new TextColumn<Vulnerability, string?>(_viewModel.StrSlaDueDate,
            x => x.SlaDueDate == null ? null : x.SlaDueDate.Value.ToString("yyyy-MM-dd")));
        source.Columns.Add(new TextColumn<Vulnerability, int?>(_viewModel.StrDaysOverdue,
            x => x.DaysOverdue(DateTime.UtcNow)));
        // The enum is handed over raw rather than as x.LifecycleStatus.ToString(): TreeDataGrid
        // walks the getter as an expression tree, and its VisitMethodCall admits any call whose
        // *return* type is a reference type while building a Func<TModel, object> over the call's
        // *instance* — so a ToString() on a value type throws "Expression of type
        // 'DAL.Enums.FindingStatus' cannot be used for return type 'System.Object'". TextCell
        // renders via value?.ToString() anyway, so the displayed text is unchanged.
        source.Columns.Add(new TextColumn<Vulnerability, FindingStatus>(_viewModel.StrFindingLifecycle,
            x => x.LifecycleStatus));

        if (_source?.RowSelection is not null)
            _source.RowSelection.SelectionChanged -= OnRowSelectionChanged;

        _source = source;
        if (_source.RowSelection is not null)
        {
            _source.RowSelection.SingleSelect = true;
            _source.RowSelection.SelectionChanged += OnRowSelectionChanged;
        }

        VulnerabilitiesTreeGrid.Source = _source;

        SyncSelectionToGrid();
    }

    private static void OnRowPrepared(object? sender, TreeDataGridRowEventArgs e)
    {
        e.Row.Classes.Set(AlternateRowClass, e.RowIndex % 2 == 1);
    }

    private void OnRowSelectionChanged(object? sender, TreeSelectionModelSelectionChangedEventArgs<Vulnerability> e)
    {
        if (_viewModel is null || _syncingSelection)
            return;

        _syncingSelection = true;
        _viewModel.SelectedVulnerability = _source?.RowSelection?.SelectedItem;
        _syncingSelection = false;
    }

    private void SyncSelectionToGrid()
    {
        if (_viewModel is null || _source?.RowSelection is null || _syncingSelection)
            return;

        _syncingSelection = true;

        var selected = _viewModel.SelectedVulnerability;
        if (selected is null)
        {
            _source.RowSelection.Clear();
        }
        else
        {
            var index = _viewModel.Vulnerabilities.IndexOf(selected);
            _source.RowSelection.SelectedIndex = index >= 0 ? new IndexPath(index) : default;
        }

        _syncingSelection = false;
    }
}
