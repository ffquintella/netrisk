using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Tools.Plugins;
using GUIClient.ViewModels.Dialogs.Parameters;
using GUIClient.ViewModels.Dialogs.Results;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.ViewModels.Dialogs;

/// <summary>
/// Admin → Plugins approval history (S79 D2.11, T608): every registration, decision, acknowledgement, switch and
/// revocation of one plugin key, newest first, as <c>plugin_grant_events</c> recorded it. Read-only; the rows are
/// labelled by <see cref="PluginApprovalText.HistoryRows"/>, tested headless.
/// </summary>
public class PluginHistoryDialogViewModel
    : ParameterizedDialogViewModelBaseAsync<DialogResultBase, PluginHistoryDialogParameter>
{
    /// <summary>The newest events; the endpoint pages, and this dialog shows one page.</summary>
    private const int PageSize = 200;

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

    #endregion

    private IPluginsService PluginsService { get; } = GetService<IPluginsService>();

    private PluginHistoryDialogParameter? _parameter;

    public PluginHistoryDialogViewModel()
    {
        BtCloseClicked = ReactiveCommand.Create(() => Close());
        BtReloadClicked = ReactiveCommand.CreateFromTask(LoadAsync);
    }

    public ReactiveCommand<RxVoid, RxVoid> BtCloseClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtReloadClicked { get; }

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

    public override async Task ActivateAsync(PluginHistoryDialogParameter parameter, CancellationToken cancellationToken = default)
    {
        _parameter = parameter;
        StrTitle = string.Format(CultureInfo.CurrentCulture, Localizer["PluginHistoryTitleFMT"], parameter.PluginName);
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (_parameter is not { } parameter) return;

        await WithBusyAsync(async () =>
        {
            try
            {
                var page = await PluginsService.GetApprovalHistoryAsync(parameter.PluginKey, 1, PageSize);
                Rows = PluginApprovalText.HistoryRows(page.Items, key => Localizer[key],
                    at => DateTime.SpecifyKind(at, DateTimeKind.Utc).ToLocalTime().ToString("g", CultureInfo.CurrentCulture));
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
}
