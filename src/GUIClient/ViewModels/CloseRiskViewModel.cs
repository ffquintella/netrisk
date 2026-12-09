using System.Collections.Generic;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Controls;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.Interfaces;
using GUIClient.Tools;
using GUIClient.Validation;
using GUIClient.ViewModels.Dialogs;
using GUIClient.ViewModels.Dialogs.Parameters;
using GUIClient.ViewModels.Dialogs.Results;
using Model.Exceptions;
using MsBox.Avalonia;
using MsBox.Avalonia.Dto;
using MsBox.Avalonia.Enums;
using ReactiveUI;
using ReactiveUI.Binding;
using RxVoid = ReactiveUI.Primitives.RxVoid;
using Serilog;

namespace GUIClient.ViewModels;

/// <summary>
/// Records the closure of a risk. Migrated onto the single dialog stack (IX-2), so Esc/Ctrl+S,
/// owner-centring and the typed result all come from <see cref="DialogWindowBase{TResult}"/>
/// rather than being hand-rolled here.
/// </summary>
public class CloseRiskViewModel
    : ParameterizedDialogViewModelBase<CloseRiskDialogResult, CloseRiskDialogParameter>, ISaveableDialog
{
    #region LANGUAGE

        public string StrCloseRisk { get; } = Localizer["CloseRisk"];
        public string StrReason { get; } = Localizer["Reason"];
        public string StrNotes { get; } = Localizer["Notes"];
        public string StrSupersededBy { get; } = Localizer["RiskSupersededByLabel"];
        public new string StrSave { get; } = Localizer["Save"];
        public new string StrCancel { get; } = Localizer["Cancel"];
        public string StrGovernanceOverride { get; } = Localizer["GovernanceOverride"];
        public string StrGovernanceOverrideHint { get; } = Localizer["GovernanceOverrideHint"];
        public string StrGovernanceOverrideJustification { get; } = Localizer["GovernanceOverrideJustification"];

    #endregion

    #region PROPERTIES

        private List<CloseReason> _closeReasons = new ();
        public List<CloseReason> CloseReasons
        {
            get => _closeReasons;
            set => this.RaiseAndSetIfChanged(ref _closeReasons, value);
        }

        private CloseReason? _selectedCloseReason;
        public CloseReason? SelectedCloseReason
        {
            get => _selectedCloseReason;
            set => this.RaiseAndSetIfChanged(ref _selectedCloseReason, value);
        }

        private bool _saveEnabled;
        public bool SaveEnabled
        {
            get => _saveEnabled;
            set => this.RaiseAndSetIfChanged(ref _saveEnabled, value);
        }

        private string _notes = "";
        public string Notes
        {
            get => _notes;
            set => this.RaiseAndSetIfChanged(ref _notes, value);
        }

        // M72 D6: the optional successor — "none" first, then the open risks of the register other than this one
        // (RiskReviewChoices.SupersedingOptions). The server re-checks every rule (RisksController.CloseRisk).
        private IReadOnlyList<SupersedingRiskOption> _supersedingOptions = [];
        public IReadOnlyList<SupersedingRiskOption> SupersedingOptions
        {
            get => _supersedingOptions;
            set => this.RaiseAndSetIfChanged(ref _supersedingOptions, value);
        }

        private SupersedingRiskOption? _selectedSupersedingOption;
        public SupersedingRiskOption? SelectedSupersedingOption
        {
            get => _selectedSupersedingOption;
            set => this.RaiseAndSetIfChanged(ref _selectedSupersedingOption, value);
        }

        // T496 (S66): the governance override, shown only to a user whose own permissions hold risk_administrator
        // (GovernanceOverrideChoices.IsOffered — never the administrator shortcut). The server decides.
        public bool GovernanceOverrideOffered { get; }

        /// <summary>Taller when the override section is shown: the dialog is pinned to its opening size (IX-1).</summary>
        public double DialogHeight => GovernanceOverrideOffered ? 520 : 330;

        private bool _bypassGovernance;
        public bool BypassGovernance
        {
            get => _bypassGovernance;
            set => this.RaiseAndSetIfChanged(ref _bypassGovernance, value);
        }

        private string _bypassJustification = "";
        public string BypassJustification
        {
            get => _bypassJustification;
            set => this.RaiseAndSetIfChanged(ref _bypassJustification, value);
        }

    #endregion

    #region COMMANDS

        public ReactiveCommand<RxVoid, RxVoid> BtSaveClicked { get; }
        public ReactiveCommand<RxVoid, RxVoid> BtCancelClicked { get; }

        /// <inheritdoc />
        public ICommand? SaveCommand => BtSaveClicked;

    #endregion

    #region INTERNAL FIELDS

        private Risk? _risk;
        private readonly IRisksService _risksService;
        private readonly IAuthenticationService _authenticationService;

    #endregion

    #region CONSTRUCTOR

    public CloseRiskViewModel()
    {
        _risksService = GetService<IRisksService>();
        _authenticationService = GetService<IAuthenticationService>();
        GovernanceOverrideOffered = GovernanceOverrideChoices.IsOffered(_authenticationService.AuthenticatedUserInfo);

        CloseReasons = _risksService.GetRiskCloseReasons();

        BtSaveClicked = ReactiveCommand.CreateFromTask(ExecuteSaveAsync,
            this.WhenAnyValue(x => x.SaveEnabled));
        BtCancelClicked = ReactiveCommand.Create(ExecuteCancel);

        this.ValidationRule(
            viewModel => viewModel.SelectedCloseReason,
            val => val != null,
            Localizer["PleaseSelectOneMSG"]);

        this.IsValid()
            .Subscribe(isValid => { SaveEnabled = isValid; });
    }

    #endregion

    #region METHODS

    public override void Activate(CloseRiskDialogParameter parameter)
    {
        _risk = parameter.Risk;

        SupersedingOptions = RiskReviewChoices.SupersedingOptions(parameter.Register, _risk?.Id ?? 0,
            Localizer["RiskSupersededByNone"]);
        SelectedSupersedingOption = SupersedingOptions[0];
    }

    private async Task ExecuteSaveAsync()
    {
        if (_risk == null || SelectedCloseReason == null) return;

        try
        {
            var closure = RiskReviewChoices.NewClosure(_risk.Id,
                _authenticationService.AuthenticatedUserInfo!.UserId!.Value, SelectedCloseReason.Value, Notes,
                SelectedSupersedingOption);

            // T496: the opt-in is sent only from here, after the justification and an explicit confirmation naming the
            // rules it lifts. The dialog stays open, with its input, when either is missing.
            if (GovernanceOverrideOffered && BypassGovernance)
            {
                if (!GovernanceOverrideChoices.IsJustificationValid(BypassJustification))
                {
                    await ShowErrorAsync(string.Format(Localizer["GovernanceOverrideJustificationMSG"],
                        Model.Entities.RiskAdministratorPermission.JustificationMinLength));
                    return;
                }

                if (!await ConfirmGovernanceOverrideAsync()) return;
                GovernanceOverrideChoices.Apply(closure, BypassJustification);
            }

            _risksService.CloseRisk(closure);

            Close(new CloseRiskDialogResult { Action = ResultActions.Ok });
        }
        catch (RuleBrokenException ex) when (RiskReviewChoices.IsSupersedingRefusal(ex.RuleName))
        {
            // The server refused the successor (itself, gone or not visible, or closed). The screen says it in its own
            // words; the dialog stays open so another successor, or none, can be chosen.
            Log.Warning("Refused closing risk by rule {Rule}", ex.RuleName);

            await MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Error"],
                    ContentMessage = Localizer["RiskClosingErrorMSG"] + "\n" + Localizer["RiskSupersededByInvalidMSG"],
                    Icon = Icon.Error,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                })
                .ShowAsync();
        }
        catch (RuleBrokenException ex)
        {
            // Governance refused the close (state machine or Gate A). The server's sentence says why; it is plain
            // text in a message box, never markdown. Only the rule name and message are logged.
            Log.Warning("Refused closing risk by rule {Rule}: {Message}", ex.RuleName, ex.Message);

            await MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Error"],
                    ContentMessage = Localizer["RiskClosingErrorMSG"] + "\n" + ex.Message,
                    Icon = Icon.Error,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                })
                .ShowAsync();
        }
        catch (RestComunicationException ex)
        {
            Log.Warning("Rest error closing risk: {Message}", ex.Message);

            // IX-4: the dialog stays open with the input intact so the user can retry.
            await MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Error"],
                    ContentMessage = Localizer["RiskClosingErrorMSG"] + "\n" + ex.Message,
                    Icon = Icon.Error,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                })
                .ShowAsync();
        }
        catch (Exception ex)
        {
            Log.Error("Unknown error closing risk: {Message}", ex.Message);

            await MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Error"],
                    ContentMessage = Localizer["RiskClosingErrorMSG"] + "\n" + ex.Message,
                    Icon = Icon.Error,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                })
                .ShowAsync();
        }
    }

    /// <summary>T496: the confirmation names every rule the override may lift and says it is recorded. Yes closes.</summary>
    private static async Task<bool> ConfirmGovernanceOverrideAsync()
    {
        var rules = string.Join("\n", GovernanceOverrideChoices.RuleLabelKeys.Select(key => "• " + Localizer[key]));
        var answer = await MessageBoxManager
            .GetMessageBoxStandard(new MessageBoxStandardParams
            {
                ContentTitle = Localizer["GovernanceOverrideConfirmTitle"],
                ContentMessage = string.Format(Localizer["GovernanceOverrideConfirmMSG"], rules),
                ButtonDefinitions = ButtonEnum.YesNo,
                Icon = Icon.Warning,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            })
            .ShowAsync();
        return answer == ButtonResult.Yes;
    }

    private static Task ShowErrorAsync(string message) => MessageBoxManager
        .GetMessageBoxStandard(new MessageBoxStandardParams
        {
            ContentTitle = Localizer["Error"],
            ContentMessage = message,
            Icon = Icon.Error,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        })
        .ShowAsync();

    private void ExecuteCancel() => Close(new CloseRiskDialogResult { Action = ResultActions.Cancel });

    #endregion
}
