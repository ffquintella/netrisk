using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Tools.Hosts;
using GUIClient.Tools.Plugins;
using GUIClient.ViewModels.Dialogs.Parameters;
using GUIClient.ViewModels.Dialogs.Results;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.ViewModels.Dialogs;

/// <summary>
/// Admin → Plugins history of one plugin key, read-only and newest first, in two tabs: every registration, decision,
/// acknowledgement, switch and revocation as <c>plugin_grant_events</c> recorded it (S79 D2.11, T608), and every read the
/// plugin made or was refused as <c>plugin_data_access_events</c> did (S79 D3.7, T612). The rows are labelled by
/// <see cref="PluginApprovalText"/>, tested headless. The two load apart, so one failing leaves the other readable.
/// </summary>
public class PluginHistoryDialogViewModel
    : ParameterizedDialogViewModelBaseAsync<DialogResultBase, PluginHistoryDialogParameter>
{
    /// <summary>The newest events; the endpoint pages, and this dialog shows one page.</summary>
    private const int PageSize = 200;

    private const int AccessPageSize = 100;

    #region LANGUAGE

    private string _strTitle = Localizer["History"];
    public string StrTitle { get => _strTitle; private set => this.RaiseAndSetIfChanged(ref _strTitle, value); }
    public string StrDate { get; } = Localizer["Date"];
    public string StrEvent { get; } = Localizer["PluginHistoryEvent"];
    public string StrCapability { get; } = Localizer["PluginHistoryCapability"];
    public string StrParameters { get; } = Localizer["PluginHistoryParameters"];
    public string StrActor { get; } = Localizer["Actor"];
    public string StrVersion { get; } = Localizer["Version"];
    public string StrEmpty { get; } = Localizer["PluginHistoryEmpty"];
    public string StrReload { get; } = Localizer["Reload"];
    public string StrApprovalsTab { get; } = Localizer["PluginHistoryApprovalsTab"];
    public string StrAccessTab { get; } = Localizer["PluginAccessTab"];
    public string StrAccessHint { get; } = Localizer["PluginAccessHint"];
    public string StrAccessEmpty { get; } = Localizer["PluginAccessEmpty"];
    public string StrUser { get; } = Localizer["User"];
    public string StrOperation { get; } = Localizer["Operation"];
    public string StrOutcome { get; } = Localizer["PluginAccessOutcome"];
    public string StrRecords { get; } = Localizer["PluginAccessRecords"];
    public string StrHost { get; } = Localizer["PluginAccessHost"];
    public string StrSource { get; } = Localizer["Source"];
    public string StrPrevious { get; } = Localizer["Previous"];
    public string StrNext { get; } = Localizer["Next"];

    #endregion

    private IPluginsService PluginsService { get; } = GetService<IPluginsService>();

    private PluginHistoryDialogParameter? _parameter;

    public PluginHistoryDialogViewModel()
    {
        BtCloseClicked = ReactiveCommand.Create(() => Close());
        BtReloadClicked = ReactiveCommand.CreateFromTask(LoadAsync);
        BtPreviousPageClicked = ReactiveCommand.CreateFromTask(() => LoadAccessAsync(_accessPage - 1));
        BtNextPageClicked = ReactiveCommand.CreateFromTask(() => LoadAccessAsync(_accessPage + 1));
    }

    public ReactiveCommand<RxVoid, RxVoid> BtCloseClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtReloadClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtPreviousPageClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtNextPageClicked { get; }

    private IReadOnlyList<PluginHistoryRow> _rows = [];
    public IReadOnlyList<PluginHistoryRow> Rows { get => _rows; private set => this.RaiseAndSetIfChanged(ref _rows, value); }

    private bool _isEmpty;
    public bool IsEmpty { get => _isEmpty; private set => this.RaiseAndSetIfChanged(ref _isEmpty, value); }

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

    private int _accessPage = 1;

    private IReadOnlyList<PluginAccessRow> _accessRows = [];
    public IReadOnlyList<PluginAccessRow> AccessRows { get => _accessRows; private set => this.RaiseAndSetIfChanged(ref _accessRows, value); }

    private bool _isAccessEmpty;
    public bool IsAccessEmpty { get => _isAccessEmpty; private set => this.RaiseAndSetIfChanged(ref _isAccessEmpty, value); }

    private string? _accessErrorMessage;
    public string? AccessErrorMessage
    {
        get => _accessErrorMessage;
        private set
        {
            this.RaiseAndSetIfChanged(ref _accessErrorMessage, value);
            this.RaisePropertyChanged(nameof(HasAccessError));
        }
    }

    public bool HasAccessError => !string.IsNullOrEmpty(AccessErrorMessage);

    private string _strPageRange = string.Empty;
    public string StrPageRange { get => _strPageRange; private set => this.RaiseAndSetIfChanged(ref _strPageRange, value); }

    private bool _isPreviousPageEnabled;
    public bool IsPreviousPageEnabled { get => _isPreviousPageEnabled; private set => this.RaiseAndSetIfChanged(ref _isPreviousPageEnabled, value); }

    private bool _isNextPageEnabled;
    public bool IsNextPageEnabled { get => _isNextPageEnabled; private set => this.RaiseAndSetIfChanged(ref _isNextPageEnabled, value); }

    public override async Task ActivateAsync(PluginHistoryDialogParameter parameter, CancellationToken cancellationToken = default)
    {
        _parameter = parameter;
        StrTitle = string.Format(CultureInfo.CurrentCulture, Localizer["PluginHistoryTitleFMT"], parameter.PluginName);
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        await LoadApprovalsAsync();
        await LoadAccessAsync(1);
    }

    /// <summary>The server stores UTC; the reader sees their own clock.</summary>
    private static string LocalTime(DateTime at, string format) =>
        DateTime.SpecifyKind(at, DateTimeKind.Utc).ToLocalTime().ToString(format, CultureInfo.CurrentCulture);

    private async Task LoadApprovalsAsync()
    {
        if (_parameter is not { } parameter) return;

        await WithBusyAsync(async () =>
        {
            try
            {
                var page = await PluginsService.GetApprovalHistoryAsync(parameter.PluginKey, 1, PageSize);
                Rows = PluginApprovalText.HistoryRows(page.Items, key => Localizer[key], at => LocalTime(at, "g"));
                ErrorMessage = null;
            }
            catch (Exception ex)
            {
                Logger.Warning("Reading the approval history of plugin {Key} failed: {Message}", parameter.PluginKey, ex.Message);
                Rows = [];
                ErrorMessage = Localizer["PluginHistoryLoadFailed"];
            }

            IsEmpty = !HasError && Rows.Count == 0;
        });
    }

    /// <summary>Loads one page of the access log. A failure empties the tab rather than leaving another page under it.</summary>
    private async Task LoadAccessAsync(int page)
    {
        if (_parameter is not { } parameter) return;

        // Neither direction until this answers, so two pages are never on their way at once.
        IsPreviousPageEnabled = IsNextPageEnabled = false;

        await WithBusyAsync(async () =>
        {
            var total = 0;
            try
            {
                var log = await PluginsService.GetAccessLogAsync(parameter.PluginKey, page, AccessPageSize);
                AccessRows = PluginApprovalText.AccessRows(log.Items, key => Localizer[key], at => LocalTime(at, "G"));
                total = log.Total;
                AccessErrorMessage = null;
            }
            catch (Exception ex)
            {
                Logger.Warning("Reading the access log of plugin {Key} failed: {Message}", parameter.PluginKey, ex.Message);
                AccessRows = [];
                AccessErrorMessage = Localizer["PluginAccessLoadFailed"];
            }

            _accessPage = Math.Max(1, page);
            var range = PageRange.Of(_accessPage, AccessPageSize, total, AccessRows.Count);
            StrPageRange = string.Format(CultureInfo.CurrentCulture, Localizer["HostsPageRangeMSG"], range.First, range.Last, range.Total);
            IsPreviousPageEnabled = range.HasPrevious;
            IsNextPageEnabled = range.HasNext;
            IsAccessEmpty = !HasAccessError && AccessRows.Count == 0;
        });
    }
}
