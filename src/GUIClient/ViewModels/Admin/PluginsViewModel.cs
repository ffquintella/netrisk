using System;
using System.Collections.ObjectModel;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ClientServices.Interfaces;
using Contracts;
using GUIClient.Tools;
using GUIClient.Tools.Plugins;
using GUIClient.ViewModels.Dialogs;
using GUIClient.ViewModels.Dialogs.Parameters;
using GUIClient.ViewModels.Dialogs.Results;
using Model.Plugins;
using MsBox.Avalonia;
using MsBox.Avalonia.Dto;
using MsBox.Avalonia.Enums;
using ReactiveUI;
using ReactiveUI.Binding;


namespace GUIClient.ViewModels.Admin;

public class PluginsViewModel: ViewModelBase
{
    #region LANGUAGE
    public string StrTitle { get;  } = Localizer["Plugins"];
    public string StrName { get;  } = Localizer["Name"];
    public string StrDescription { get;  } = Localizer["Description"];
    public string StrEnabled { get;  } = Localizer["Enabled"];
    public string StrVersion { get;  } = Localizer["Version"];
    public string StrUploadPlugin { get;  } = Localizer["UploadPlugin"];
    public string StrSelectPluginPackage { get;  } = Localizer["SelectPluginPackageMSG"];
    public string StrPluginPackages { get;  } = Localizer["PluginPackages"];
    public string StrPackage { get;  } = Localizer["Package"];
    public string StrDeletePlugin { get;  } = Localizer["DeletePlugin"];
    public string StrPendingHeader { get; } = Localizer["PluginApprovalPendingHeader"];
    public string StrReview { get; } = Localizer["PluginApprovalReview"];
    public string StrHistory { get; } = Localizer["History"];
    public string StrKey { get; } = Localizer["PluginApprovalKey"];
    public string StrWithoutManifestHeader { get; } = Localizer["PluginManifestPolicyHeader"];
    public string StrStatus { get; } = Localizer["Status"];
    #endregion
    
    #region PROPERTIES
    private ObservableCollection<PluginInfo> _pluginsList = new();
    
    public ObservableCollection<PluginInfo> PluginsList
    {
        get => _pluginsList;
        set => this.RaiseAndSetIfChanged(ref _pluginsList, value);
    }

    private bool _isUploading;

    /// <summary>
    /// Drives the upload button's enabled state. An install unpacks an archive and reloads every
    /// plugin in the API process, so a second one started on top of the first is worth preventing
    /// in the UI rather than only on the server.
    /// </summary>
    public bool IsUploading
    {
        get => _isUploading;
        set => this.RaiseAndSetIfChanged(ref _isUploading, value);
    }

    public bool IsNotUploading => !IsUploading;

    private bool _isDeleting;

    /// <summary>
    /// Drives the delete buttons' enabled state. A removal deletes a directory and reloads every
    /// plugin in the API process, so two of them running over each other is worth preventing here as
    /// well as on the server.
    /// </summary>
    public bool IsDeleting
    {
        get => _isDeleting;
        set => this.RaiseAndSetIfChanged(ref _isDeleting, value);
    }

    public bool IsNotDeleting => !IsDeleting;

    private ObservableCollection<PluginApprovalRequestView> _pendingApprovals = new();

    /// <summary>Manifest plugins waiting for an administrator's decision (S79 D2.3): uploaded, or found on disk by the API.</summary>
    public ObservableCollection<PluginApprovalRequestView> PendingApprovals
    {
        get => _pendingApprovals;
        set
        {
            this.RaiseAndSetIfChanged(ref _pendingApprovals, value);
            this.RaisePropertyChanged(nameof(HasPendingApprovals));
        }
    }

    public bool HasPendingApprovals => PendingApprovals.Count > 0;

    private PluginsWithoutManifestView _withoutManifest = new();

    /// <summary>The plugins <c>plugins_require_manifest</c> refuses, or would refuse if it were turned on (S79 D2.9, T619).</summary>
    public IReadOnlyList<PluginWithoutManifestRow> PluginsWithoutManifest =>
        PluginManifestPolicyText.Rows(_withoutManifest, key => Localizer[key]);

    public bool HasPluginsWithoutManifest => _withoutManifest.Plugins.Count > 0;

    public string WithoutManifestHint => Localizer[PluginManifestPolicyText.HintKey(_withoutManifest.RequireManifest)];

    private void ShowPluginsWithoutManifest(PluginsWithoutManifestView view)
    {
        _withoutManifest = view;
        this.RaisePropertyChanged(nameof(PluginsWithoutManifest));
        this.RaisePropertyChanged(nameof(HasPluginsWithoutManifest));
        this.RaisePropertyChanged(nameof(WithoutManifestHint));
    }

    #endregion

    #region SERVICES
    private IPluginsService _pluginsService = null!;
    public IPluginsService PluginsService
    {
        get => _pluginsService;
        set => this.RaiseAndSetIfChanged(ref _pluginsService, value);
    }

    

    #endregion
    
    #region CONSTRUCTOR
    public PluginsViewModel(IPluginsService pluginsService)
    {
        PluginsService = pluginsService;

        this.WhenAnyValue(x => x.IsUploading)
            .Subscribe(_ => this.RaisePropertyChanged(nameof(IsNotUploading)));

        this.WhenAnyValue(x => x.IsDeleting)
            .Subscribe(_ => this.RaisePropertyChanged(nameof(IsNotDeleting)));
    }
    #endregion
    
    #region EVENTS
    
    
    #endregion
    
    #region BUTTONS

    public async Task ReloadPluginsCommand()
    {
        await PluginsService.RequestPluginsReloadAsync();
        await LoadPluginsAsync();
    }

    /// <summary>
    /// Picks a plugin package (.zip) and hands it to the server, which unpacks it into its plugins
    /// directory and reloads.
    /// </summary>
    public async Task UploadPluginCommand()
    {
        if (IsUploading) return;

        var storageProvider = StorageProviderAccessor.Current;
        if (storageProvider == null) return;

        var files = await storageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = StrSelectPluginPackage,
            AllowMultiple = false,
            FileTypeFilter = new List<FilePickerFileType>
            {
                new(StrPluginPackages) { Patterns = new[] { "*.zip" } }
            }
        });

        if (files.Count == 0) return;

        await UploadPluginAsync(files[0].Path.LocalPath);
    }

    #endregion
    
    #region METHODS

    public void Initialize()
    {
        _ = LoadPluginsAsync();
    }
    
    private  Task LoadPluginsAsync()
    {
        return Task.Run(async () =>
        {
            var plugins = await PluginsService.GetPluginsAsync();
            PluginsList = new ObservableCollection<PluginInfo>(plugins);

            try
            {
                PendingApprovals = new ObservableCollection<PluginApprovalRequestView>(await PluginsService.GetPendingApprovalsAsync());
            }
            catch (Exception ex)
            {
                Logger.Warning("Reading the plugins waiting for approval failed: {Message}", ex.Message);
                PendingApprovals = new ObservableCollection<PluginApprovalRequestView>();
            }

            try
            {
                ShowPluginsWithoutManifest(await PluginsService.GetPluginsWithoutManifestAsync() ?? new PluginsWithoutManifestView());
            }
            catch (Exception ex)
            {
                // An older server has no such list; the section is hidden rather than shown empty.
                Logger.Warning("Reading the plugins without a manifest failed: {Message}", ex.Message);
                ShowPluginsWithoutManifest(new PluginsWithoutManifestView());
            }

            // Every change made here — approve, reject, upload, delete, reload — ends in this read (S79 D4.4).
            await GetService<PluginUiCatalog>().RefreshAsync();
        });
    }

    /// <summary>Opens the approval dialog for one pending manifest plugin, then refreshes both lists (S79 D2.3, T608).</summary>
    public async Task ReviewApprovalAsync(PluginApprovalRequestView request)
    {
        await Dispatcher.UIThread.InvokeAsync(() => GetService<IDialogService>()
            .ShowDialogAsync<DialogResultBase, PluginApprovalDialogParameter>(
                nameof(PluginApprovalDialogViewModel), new PluginApprovalDialogParameter { Request = request }));
        await LoadPluginsAsync();
    }

    /// <summary>Opens the approval history of one plugin key (S79 D2.11, T608).</summary>
    public Task ShowApprovalHistoryAsync(string pluginKey, string pluginName)
    {
        return Dispatcher.UIThread.InvokeAsync(() => GetService<IDialogService>()
            .ShowDialogAsync<DialogResultBase, PluginHistoryDialogParameter>(
                nameof(PluginHistoryDialogViewModel), new PluginHistoryDialogParameter { PluginKey = pluginKey, PluginName = pluginName }));
    }

    /// <summary>
    /// Sends one package and reports the outcome.
    /// </summary>
    /// <remarks>
    /// The server's own message is shown verbatim on refusal. Every rejection it produces names
    /// something the operator can change — the archive has no <c>*Plugin.dll</c> at its top level,
    /// it ships <c>Contracts.dll</c>, the file name gives no usable directory name — and replacing
    /// those with a house error string would leave nothing to act on.
    /// </remarks>
    public async Task UploadPluginAsync(string filePath)
    {
        IsUploading = true;

        try
        {
            var result = await PluginsService.UploadPluginAsync(filePath);

            if (!result.Success)
            {
                await ShowMessageAsync(Localizer["Error"],
                    Localizer["ErrorUploadingPluginMSG"] + "\n\n" + result.Message, Icon.Error);
                return;
            }

            await LoadPluginsAsync();

            // A manifest plugin waits for a decision: the dialog opens from the upload itself (S79 D2.3).
            if (result.ApprovalRequest is { } approval)
            {
                await ReviewApprovalAsync(approval);
                return;
            }

            await ShowMessageAsync(Localizer["Information"],
                Localizer["PluginInstalledMSG"] + "\n\n" + result.Message, Icon.Info);
        }
        catch (Exception ex)
        {
            Logger.Error("Error uploading plugin: {Message}", ex.Message);
            await ShowMessageAsync(Localizer["Error"],
                Localizer["ErrorUploadingPluginMSG"] + "\n\n" + ex.Message, Icon.Error);
        }
        finally
        {
            IsUploading = false;
        }
    }

    /// <summary>
    /// Removes one plugin from the server, after confirmation.
    /// </summary>
    /// <remarks>
    /// The confirmation names the plugin and its version because the row is the only place the
    /// operator sees which installation they are deleting, and the server's own message is shown
    /// afterwards: a removal whose files are still locked by the API process succeeds but leaves them
    /// on disk until the next restart, and that is not something to hide behind "Deleted".
    /// </remarks>
    public async Task DeletePluginAsync(PluginInfo plugin)
    {
        if (IsDeleting) return;

        var confirm = await Dispatcher.UIThread.InvokeAsync(() => MessageBoxManager
            .GetMessageBoxStandard(new MessageBoxStandardParams
            {
                ContentTitle = Localizer["Warning"],
                ContentMessage = string.Format(Localizer["DeletePluginConfirmMSG"], plugin.Name, plugin.Version),
                Icon = Icon.Warning,
                ButtonDefinitions = ButtonEnum.YesNo
            })
            .ShowAsync());

        if (confirm != ButtonResult.Yes) return;

        IsDeleting = true;

        try
        {
            var result = await PluginsService.UninstallPluginAsync(plugin.Name);

            await LoadPluginsAsync();

            if (!result.Success)
            {
                await ShowMessageAsync(Localizer["Error"],
                    Localizer["ErrorDeletingPluginMSG"] + "\n\n" + result.Message, Icon.Error);
                return;
            }

            await ShowMessageAsync(Localizer["Information"],
                Localizer["PluginDeletedMSG"] + "\n\n" + result.Message, Icon.Info);
        }
        catch (Exception ex)
        {
            Logger.Error("Error deleting plugin: {Message}", ex.Message);
            await ShowMessageAsync(Localizer["Error"],
                Localizer["ErrorDeletingPluginMSG"] + "\n\n" + ex.Message, Icon.Error);
        }
        finally
        {
            IsDeleting = false;
        }
    }

    private static Task ShowMessageAsync(string title, string message, Icon icon)
    {
        return Dispatcher.UIThread.InvokeAsync(async () =>
        {
            await MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = title,
                    ContentMessage = message,
                    Icon = icon
                })
                .ShowAsync();
        });
    }

    public void SetPluginEnabledStatus(string pluginName, bool enabled) => _ = SetPluginEnabledAsync(pluginName, enabled);

    private async Task SetPluginEnabledAsync(string pluginName, bool enabled)
    {
        try
        {
            await PluginsService.SetPluginEnabledAsync(pluginName, enabled);
            await GetService<PluginUiCatalog>().RefreshAsync();
        }
        catch (Exception ex)
        {
            Logger.Error("Error switching plugin {Plugin}: {Message}", pluginName, ex.Message);
        }
    }
    #endregion
}
