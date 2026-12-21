using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using DAL.Enums;
using Model.Findings;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.ViewModels.Admin;

/// <summary>
/// The Track 3 administration screen: deduplication heuristics per scanner (3.3.3), SLA policy
/// (3.4.1), risk acceptances (3.2.3) and CI API tokens (3.5.1).
///
/// One view model behind four tabs rather than four screens: an administrator setting up scanner
/// ingestion does all four in one sitting, and the alternative is four near-identical view models
/// with the same load/save shape.
/// </summary>
public class FindingsAdminViewModel : ViewModelBase
{
    #region LANGUAGE

    public string StrDeduplication { get; } = Localizer["Deduplication"];
    public string StrSlaPolicy { get; } = Localizer["SlaPolicy"];
    public string StrRiskAcceptances { get; } = Localizer["RiskAcceptances"];
    public string StrStrategyChain { get; } = Localizer["StrategyChain"];
    public string StrHashFields { get; } = Localizer["HashFields"];
    public string StrAutoCloseMissing { get; } = Localizer["AutoCloseMissing"];
    public string StrPreviewMerge { get; } = Localizer["PreviewMerge"];
    public string StrChangeHistory { get; } = Localizer["ChangeHistory"];
    public string StrTriageDays { get; } = Localizer["TriageDays"];
    public string StrRemediationDays { get; } = Localizer["RemediationDays"];
    public string StrBenchmark { get; } = Localizer["Benchmark"];
    public string StrSeverity { get; } = Localizer["Severity"];
    public string StrExpiringWithin30Days { get; } = Localizer["ExpiringWithin30Days"];
    public string StrRevoke { get; } = Localizer["Revoke"];
    public string StrExpiresAt { get; } = Localizer["ExpiresAt"];
    public string StrAuthorizingManager { get; } = Localizer["AuthorizingManager"];
    public string StrName { get; } = Localizer["Name"];
    public string StrStatus { get; } = Localizer["Status"];
    public string StrTitle { get; } = Localizer["Title"];
    public string StrReload { get; } = Localizer["Reload"];
    public string StrSlaAlertThreshold { get; } = Localizer["SlaAlertThreshold"];
    public string StrSlaAlertThresholdHint { get; } = Localizer["SlaAlertThresholdHint"];

    #endregion

    #region SERVICES

    private IFindingsAdminService AdminService { get; } = GetService<IFindingsAdminService>();

    private IVulnerabilitiesService VulnerabilitiesService { get; } = GetService<IVulnerabilitiesService>();

    #endregion

    #region DEDUPLICATION (3.3.3)

    /// <summary>The importers the server knows about, so a plugin's configuration is editable too.</summary>
    public ObservableCollection<string> Importers { get; } = new();

    private string? _selectedImporter;
    public string? SelectedImporter
    {
        get => _selectedImporter;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedImporter, value);
            if (value != null) _ = LoadDedupConfigurationAsync(value);
        }
    }

    private string _strategyChain = "";
    public string StrategyChain
    {
        get => _strategyChain;
        set => this.RaiseAndSetIfChanged(ref _strategyChain, value);
    }

    /// <summary>
    /// The hash field set as a checkbox list. Order matters to the key, so the saved value preserves
    /// the order the options were declared in rather than the order they were clicked.
    /// </summary>
    public ObservableCollection<SelectableOption> HashFieldOptions { get; } = new();

    public ObservableCollection<string> AvailableStrategies { get; } = new();

    private bool _autoCloseMissing;
    public bool AutoCloseMissing
    {
        get => _autoCloseMissing;
        set => this.RaiseAndSetIfChanged(ref _autoCloseMissing, value);
    }

    public ObservableCollection<ScannerDedupConfigurationHistory> DedupHistory { get; } = new();

    // The preview panel's two findings. Plain properties rather than a nested view model: the form
    // is eight fields twice, and a view model per side would be ceremony.
    public PreviewFinding PreviewLeft { get; } = new();

    public PreviewFinding PreviewRight { get; } = new();

    private string _previewVerdict = "";
    public string PreviewVerdict
    {
        get => _previewVerdict;
        set => this.RaiseAndSetIfChanged(ref _previewVerdict, value);
    }

    private string _previewKeys = "";

    /// <summary>Every candidate key both sides produced, so a surprising verdict can be explained.</summary>
    public string PreviewKeys
    {
        get => _previewKeys;
        set => this.RaiseAndSetIfChanged(ref _previewKeys, value);
    }

    #endregion

    #region SLA (3.4.1)

    public ObservableCollection<SlaConfiguration> SlaConfigurations { get; } = new();

    public ObservableCollection<SlaBenchmarkView> SlaBenchmarks { get; } = new();

    private SlaConfiguration? _selectedSla;
    public SlaConfiguration? SelectedSla
    {
        get => _selectedSla;
        set => this.RaiseAndSetIfChanged(ref _selectedSla, value);
    }

    private int _slaSeverity = (int)4;
    public int SlaSeverity
    {
        get => _slaSeverity;
        set => this.RaiseAndSetIfChanged(ref _slaSeverity, value);
    }

    private int _slaTriageDays = 2;
    public int SlaTriageDays
    {
        get => _slaTriageDays;
        set => this.RaiseAndSetIfChanged(ref _slaTriageDays, value);
    }

    private int _slaRemediationDays = 15;
    public int SlaRemediationDays
    {
        get => _slaRemediationDays;
        set => this.RaiseAndSetIfChanged(ref _slaRemediationDays, value);
    }

    /// <summary>The deadline alert choices (T666): off, every severity, or a minimum level.</summary>
    public ObservableCollection<SlaAlertOption> SlaAlertOptions { get; } = new()
    {
        new SlaAlertOption(SlaAlertThreshold.Off, Localizer["SlaAlertOff"]),
        new SlaAlertOption(SlaAlertThreshold.All, Localizer["SlaAlertAll"]),
        new SlaAlertOption(SlaAlertThreshold.Low, Localizer["SlaAlertLowAndAbove"]),
        new SlaAlertOption(SlaAlertThreshold.Medium, Localizer["SlaAlertMediumAndAbove"]),
        new SlaAlertOption(SlaAlertThreshold.High, Localizer["SlaAlertHighAndAbove"]),
        new SlaAlertOption(SlaAlertThreshold.Critical, Localizer["SlaAlertCriticalOnly"])
    };

    private SlaAlertOption? _selectedSlaAlertOption;
    public SlaAlertOption? SelectedSlaAlertOption
    {
        get => _selectedSlaAlertOption;
        set => this.RaiseAndSetIfChanged(ref _selectedSlaAlertOption, value);
    }

    private string _slaAlertStatus = "";
    public string SlaAlertStatus
    {
        get => _slaAlertStatus;
        set => this.RaiseAndSetIfChanged(ref _slaAlertStatus, value);
    }

    #endregion

    #region RISK ACCEPTANCES (3.2.3)

    public ObservableCollection<RiskAcceptance> Acceptances { get; } = new();

    private RiskAcceptance? _selectedAcceptance;
    public RiskAcceptance? SelectedAcceptance
    {
        get => _selectedAcceptance;
        set => this.RaiseAndSetIfChanged(ref _selectedAcceptance, value);
    }

    private bool _onlyExpiringSoon;

    /// <summary>
    /// The spec's headline filter. Defaults off so the view opens on the full register; an
    /// administrator who wants the deadline list asks for it.
    /// </summary>
    public bool OnlyExpiringSoon
    {
        get => _onlyExpiringSoon;
        set
        {
            this.RaiseAndSetIfChanged(ref _onlyExpiringSoon, value);
            _ = LoadAcceptancesAsync();
        }
    }

    private string _revocationReason = "";
    public string RevocationReason
    {
        get => _revocationReason;
        set => this.RaiseAndSetIfChanged(ref _revocationReason, value);
    }

    #endregion

    #region COMMANDS

    public ReactiveCommand<RxVoid, RxVoid> BtSaveDedupClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtPreviewDedupClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtSaveSlaClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtSaveSlaAlertClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtRevokeAcceptanceClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtReloadClicked { get; }

    #endregion

    public FindingsAdminViewModel()
    {
        BtSaveDedupClicked = ReactiveCommand.CreateFromTask(SaveDedupConfigurationAsync);
        BtPreviewDedupClicked = ReactiveCommand.CreateFromTask(PreviewDedupAsync);
        BtSaveSlaClicked = ReactiveCommand.CreateFromTask(SaveSlaConfigurationAsync);
        BtSaveSlaAlertClicked = ReactiveCommand.CreateFromTask(SaveSlaAlertSettingsAsync);
        BtRevokeAcceptanceClicked = ReactiveCommand.CreateFromTask(RevokeAcceptanceAsync);
        BtReloadClicked = ReactiveCommand.CreateFromTask(InitializeAsync);
    }

    public async Task InitializeAsync()
    {
        await LoadImportersAsync();
        await LoadDedupOptionsAsync();
        await LoadSlaAsync();
        await LoadAcceptancesAsync();
    }

    #region DEDUP METHODS

    private async Task LoadImportersAsync()
    {
        Importers.Clear();

        try
        {
            var importers = await VulnerabilitiesService.GetImportersAsync();
            foreach (var importer in importers.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase))
                Importers.Add(importer.Name);
        }
        catch (Exception ex)
        {
            Logger.Error("Could not load the importer list: {Message}", ex.Message);
        }

        SelectedImporter = Importers.FirstOrDefault();
    }

    private async Task LoadDedupOptionsAsync()
    {
        try
        {
            var options = await AdminService.GetDedupOptionsAsync();

            AvailableStrategies.Clear();
            foreach (var strategy in options.Strategies) AvailableStrategies.Add(strategy);

            HashFieldOptions.Clear();
            foreach (var field in options.HashFields)
                HashFieldOptions.Add(new SelectableOption { Name = field });
        }
        catch (Exception ex)
        {
            Logger.Error("Could not load the dedup options: {Message}", ex.Message);
        }
    }

    private async Task LoadDedupConfigurationAsync(string importer)
    {
        try
        {
            var configuration = await AdminService.GetDedupConfigurationAsync(importer);

            StrategyChain = configuration.StrategyChain;
            AutoCloseMissing = configuration.AutoCloseMissing;

            var selected = (configuration.HashFields ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var option in HashFieldOptions) option.IsSelected = selected.Contains(option.Name);

            DedupHistory.Clear();
            foreach (var entry in await AdminService.GetDedupHistoryAsync(importer)) DedupHistory.Add(entry);

            PreviewLeft.Tool = importer;
            PreviewRight.Tool = importer;
        }
        catch (Exception ex)
        {
            Logger.Error("Could not load the dedup configuration for {Importer}: {Message}", importer, ex.Message);
        }
    }

    private async Task SaveDedupConfigurationAsync()
    {
        if (SelectedImporter == null) return;

        try
        {
            // The declared order is preserved rather than the click order: the hash is over the
            // fields in sequence, so two configurations with the same fields in a different order
            // are different heuristics, and an operator ticking boxes does not mean to choose one.
            var fields = string.Join(",", HashFieldOptions.Where(o => o.IsSelected).Select(o => o.Name));

            await AdminService.SaveDedupConfigurationAsync(new ScannerDedupConfiguration
            {
                Importer = SelectedImporter,
                StrategyChain = StrategyChain,
                HashFields = fields,
                AutoCloseMissing = AutoCloseMissing
            });

            await LoadDedupConfigurationAsync(SelectedImporter);
        }
        catch (Exception ex)
        {
            Logger.Error("Could not save the dedup configuration for {Importer}: {Message}", SelectedImporter,
                ex.Message);
            PreviewVerdict = ex.Message;
        }
    }

    private async Task PreviewDedupAsync()
    {
        if (SelectedImporter == null) return;

        try
        {
            var preview = await AdminService.PreviewDedupAsync(SelectedImporter, PreviewLeft, PreviewRight);

            PreviewVerdict = preview.WouldMerge ? Localizer["WouldMerge"] : Localizer["WouldNotMerge"];

            PreviewKeys = string.Join("\n",
                preview.LeftKeys.Select(k => $"A  {k.Strategy}: {k.Key}")
                    .Concat(preview.RightKeys.Select(k => $"B  {k.Strategy}: {k.Key}")));
        }
        catch (Exception ex)
        {
            Logger.Error("Could not preview deduplication for {Importer}: {Message}", SelectedImporter, ex.Message);
            PreviewVerdict = ex.Message;
        }
    }

    #endregion

    #region SLA METHODS

    private async Task LoadSlaAsync()
    {
        try
        {
            SlaConfigurations.Clear();
            foreach (var configuration in await AdminService.GetSlaConfigurationsAsync())
                SlaConfigurations.Add(configuration);

            SlaBenchmarks.Clear();
            foreach (var benchmark in await AdminService.GetSlaBenchmarksAsync()) SlaBenchmarks.Add(benchmark);
        }
        catch (Exception ex)
        {
            Logger.Error("Could not load the SLA policy: {Message}", ex.Message);
        }

        // Loaded on its own: a server that predates T666 answers 404 here, which must not hide the policy rows.
        try
        {
            var alerts = await AdminService.GetSlaAlertSettingsAsync();
            SelectedSlaAlertOption = SlaAlertOptions.FirstOrDefault(o => o.Value == alerts.MinimumSeverity);
        }
        catch (Exception ex)
        {
            Logger.Error("Could not load the SLA alert threshold: {Message}", ex.Message);
        }
    }

    private async Task SaveSlaAlertSettingsAsync()
    {
        if (SelectedSlaAlertOption == null) return;

        try
        {
            var saved = await AdminService.SetSlaAlertSettingsAsync(new SlaAlertSettings
            {
                MinimumSeverity = SelectedSlaAlertOption.Value
            });

            SelectedSlaAlertOption = SlaAlertOptions.FirstOrDefault(o => o.Value == saved.MinimumSeverity);
            SlaAlertStatus = Localizer["SlaAlertSaved"];
        }
        catch (Exception ex)
        {
            Logger.Error("Could not save the SLA alert threshold: {Message}", ex.Message);
            SlaAlertStatus = $"{Localizer["SlaAlertSaveFailed"]} {ex.Message}";
        }
    }

    private async Task SaveSlaConfigurationAsync()
    {
        try
        {
            await AdminService.SetSlaConfigurationAsync(new SlaConfiguration
            {
                Severity = SlaSeverity,
                MaxTriageDays = SlaTriageDays,
                MaxRemediationDays = SlaRemediationDays
            });

            await LoadSlaAsync();
        }
        catch (Exception ex)
        {
            Logger.Error("Could not save the SLA policy: {Message}", ex.Message);
        }
    }

    #endregion

    #region ACCEPTANCE METHODS

    private async Task LoadAcceptancesAsync()
    {
        try
        {
            Acceptances.Clear();
            foreach (var acceptance in await AdminService.GetAcceptancesAsync(OnlyExpiringSoon ? 30 : null))
                Acceptances.Add(acceptance);
        }
        catch (Exception ex)
        {
            Logger.Error("Could not load the risk acceptances: {Message}", ex.Message);
        }
    }

    private async Task RevokeAcceptanceAsync()
    {
        if (SelectedAcceptance == null) return;
        if (string.IsNullOrWhiteSpace(RevocationReason)) return;

        try
        {
            await AdminService.RevokeAcceptanceAsync(SelectedAcceptance.Id, RevocationReason);
            RevocationReason = "";
            await LoadAcceptancesAsync();
        }
        catch (Exception ex)
        {
            Logger.Error("Could not revoke risk acceptance {Id}: {Message}", SelectedAcceptance.Id, ex.Message);
        }
    }

    #endregion

}

/// <summary>One entry of the deadline alert picker (T666): the threshold and its localized label.</summary>
public sealed class SlaAlertOption(SlaAlertThreshold value, string label)
{
    public SlaAlertThreshold Value { get; } = value;

    public string Label { get; } = label;
}

/// <summary>
/// A checkbox in a list — used for the hash field set and for token scopes. Reactive so ticking a
/// box updates the model without a per-list view model.
/// </summary>
public class SelectableOption : ReactiveObject
{
    public string Name { get; set; } = "";

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set => this.RaiseAndSetIfChanged(ref _isSelected, value);
    }
}
