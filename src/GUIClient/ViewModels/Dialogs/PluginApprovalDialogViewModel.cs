using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Tools.Plugins;
using GUIClient.Tools.SecurityKeys;
using GUIClient.ViewModels.Dialogs.Parameters;
using GUIClient.ViewModels.Dialogs.Results;
using Model.Plugins;
using ReactiveUI;
using ReactiveUI.Binding;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.ViewModels.Dialogs;

/// <summary>
/// Admin → Plugins approval dialog (S79 D2.3, D2.4, T608): what a pending manifest plugin asks for, in the host's words,
/// with per-capability grant or deny, narrowing, the verified signer beside the declared publisher, the upgrade delta and
/// the two acknowledgements. What it sends is <see cref="PluginApprovalDraft"/>, through <see cref="PluginApprovalSubmission"/>,
/// which asks the administrator's security key (T620); both are tested headless. The server decides.
/// </summary>
public class PluginApprovalDialogViewModel
    : ParameterizedDialogViewModelBaseAsync<DialogResultBase, PluginApprovalDialogParameter>
{
    #region LANGUAGE

    private string _strTitle = Localizer["PluginApprovalReview"];
    public string StrTitle { get => _strTitle; private set => this.RaiseAndSetIfChanged(ref _strTitle, value); }
    public string StrKey { get; } = Localizer["PluginApprovalKey"];
    public string StrVersion { get; } = Localizer["Version"];
    public string StrDeclaredPublisher { get; } = Localizer["PluginApprovalDeclaredPublisher"];
    public string StrVerifiedSigner { get; } = Localizer["PluginApprovalVerifiedSigner"];
    public string StrPackageDigest { get; } = Localizer["PluginApprovalPackageDigest"];
    public string StrCapabilities { get; } = Localizer["PluginApprovalCapabilities"];
    public string StrRequired { get; } = Localizer["PluginApprovalRequired"];
    public string StrGrant { get; } = Localizer["PluginApprovalGrant"];
    public string StrPublisherSays { get; } = Localizer["PluginApprovalPublisherSays"];
    public string StrFieldSet { get; } = Localizer["PluginApprovalFieldSet"];
    public string StrMaxRows { get; } = Localizer["PluginApprovalMaxRows"];
    public string StrWindowReads { get; } = Localizer["PluginApprovalWindowReads"];
    public string StrAckUnsigned { get; } = Localizer["PluginApprovalAckUnsigned"];
    public string StrAckHighRisk { get; } = Localizer["PluginApprovalAckHighRisk"];
    public string StrEnableNow { get; } = Localizer["PluginApprovalEnableNow"];
    public string StrKeyNotice { get; } = Localizer["PluginApprovalKeyNotice"];
    public string StrApprove { get; } = Localizer["Approve"];
    public string StrReject { get; } = Localizer["Reject"];
    public string StrDescription { get; } = Localizer["Description"];

    #endregion

    private IPluginsService PluginsService { get; } = GetService<IPluginsService>();

    private PluginApprovalRequestView _request = new();
    private PluginApprovalDraft _draft = new(new PluginApprovalRequestView());

    public PluginApprovalDialogViewModel()
    {
        BtApproveClicked = ReactiveCommand.CreateFromTask(ApproveAsync, this.WhenAnyValue(vm => vm.CanApprove));
        BtRejectClicked = ReactiveCommand.Create(() => { IsConfirmingReject = true; });
        BtConfirmRejectClicked = ReactiveCommand.CreateFromTask(RejectAsync);
        BtKeepClicked = ReactiveCommand.Create(() => { IsConfirmingReject = false; });
        BtCancelClicked = ReactiveCommand.Create(() => Close(new DialogResultBase { Action = ResultActions.Cancel }));
    }

    public ReactiveCommand<RxVoid, RxVoid> BtApproveClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtRejectClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtConfirmRejectClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtKeepClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtCancelClicked { get; }

    #region PROPERTIES

    public string PluginKey => _request.PluginKey;
    public string PluginVersion => _request.PluginVersion;
    public string Description => _request.Description ?? string.Empty;
    public bool HasDescription => !string.IsNullOrWhiteSpace(_request.Description);
    public string DeclaredPublisher => _request.DeclaredPublisher ?? string.Empty;
    public bool HasDeclaredPublisher => !string.IsNullOrWhiteSpace(_request.DeclaredPublisher);
    public string Signer { get; private set; } = string.Empty;
    public string Thumbprint { get; private set; } = string.Empty;
    public bool HasThumbprint => Thumbprint.Length > 0;
    public bool IsNotTrusted => !_request.Signer.Signed || !_request.Signer.Trusted;
    public string ShortDigest => PluginApprovalText.ShortDigest(_request.PackageSha256);
    public string FullDigest => _request.PackageSha256;
    public string Version { get; private set; } = string.Empty;
    public bool IsVersionChange => _request.UpgradeFromVersion is not null;

    public IReadOnlyList<PluginCapabilityRowViewModel> Capabilities { get; private set; } = [];
    public IReadOnlyList<PluginWindowReadsRow> Windows { get; private set; } = [];
    public bool HasWindows => Windows.Count > 0;

    public bool NeedsUnsignedAcknowledgement => _draft.NeedsUnsignedAcknowledgement;

    public bool AcknowledgeUnsigned
    {
        get => _draft.AcknowledgeUnsigned;
        set { _draft.AcknowledgeUnsigned = value; this.RaisePropertyChanged(); Refresh(); }
    }

    private bool _needsHighRiskAcknowledgement;
    public bool NeedsHighRiskAcknowledgement
    {
        get => _needsHighRiskAcknowledgement;
        private set => this.RaiseAndSetIfChanged(ref _needsHighRiskAcknowledgement, value);
    }

    public bool AcknowledgeHighRisk
    {
        get => _draft.AcknowledgeHighRisk;
        set { _draft.AcknowledgeHighRisk = value; this.RaisePropertyChanged(); Refresh(); }
    }

    private bool _enableNow;
    public bool EnableNow { get => _enableNow; set => this.RaiseAndSetIfChanged(ref _enableNow, value); }

    private string _blockers = string.Empty;
    /// <summary>One sentence per reason Approve is unavailable.</summary>
    public string Blockers { get => _blockers; private set => this.RaiseAndSetIfChanged(ref _blockers, value); }

    private bool _canApprove;
    public bool CanApprove { get => _canApprove; private set => this.RaiseAndSetIfChanged(ref _canApprove, value); }

    private bool _isConfirmingReject;
    public bool IsConfirmingReject
    {
        get => _isConfirmingReject;
        private set => this.RaiseAndSetIfChanged(ref _isConfirmingReject, value);
    }

    private string _rejectQuestion = string.Empty;
    public string RejectQuestion { get => _rejectQuestion; private set => this.RaiseAndSetIfChanged(ref _rejectQuestion, value); }

    private string? _errorMessage;
    /// <summary>Why nothing was saved: the server's refusal as it wrote it, or what the security key said.</summary>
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

    #endregion

    public override Task ActivateAsync(PluginApprovalDialogParameter parameter, CancellationToken cancellationToken = default)
    {
        _request = parameter.Request;
        _draft = new PluginApprovalDraft(_request);
        var culture = CultureInfo.CurrentCulture;

        StrTitle = string.Format(culture, Localizer["PluginApprovalTitleFMT"], _request.PluginName, _request.PluginVersion);
        RejectQuestion = string.Format(culture, Localizer["PluginApprovalRejectConfirmFMT"], _request.PluginName, _request.PluginVersion);
        Signer = Localizer[PluginApprovalText.SignerKey(_request.Signer)];
        Thumbprint = string.IsNullOrEmpty(_request.Signer.Thumbprint)
            ? string.Empty
            : string.Format(culture, Localizer["PluginApprovalThumbprintFMT"], _request.Signer.Thumbprint);
        Version = _request.UpgradeFromVersion is { } from
            ? string.Format(culture, Localizer[_request.IsDowngrade ? "PluginApprovalDowngradeFMT" : "PluginApprovalUpgradeFMT"],
                from, _request.PluginVersion)
            : _request.PluginVersion;

        var isUpgrade = _request.UpgradeFromVersion is not null && !_request.IsDowngrade;
        Capabilities = _draft.Items
            .Select(item => new PluginCapabilityRowViewModel(item, key => Localizer[key], isUpgrade, Refresh))
            .ToList();
        Windows = _request.Windows
            .Select(w => new PluginWindowReadsRow(string.IsNullOrWhiteSpace(w.Title) ? w.WindowId : w.Title!,
                PluginApprovalText.WindowReads(w, key => Localizer[key])))
            .ToList();

        this.RaisePropertyChanged(string.Empty);
        Refresh();
        return Task.CompletedTask;
    }

    private void Refresh()
    {
        NeedsHighRiskAcknowledgement = _draft.NeedsHighRiskAcknowledgement;
        Blockers = string.Join(Environment.NewLine, _draft.Blockers.Select(b => (string)Localizer[PluginApprovalText.BlockerKey(b)]));
        CanApprove = _draft.CanApprove;
    }

    private async Task ApproveAsync()
    {
        var submission = new PluginApprovalSubmission(PluginsService, AskSecurityKeyAsync);
        await SendAsync(() => submission.SendAsync(_request.InstallationId, _draft.ToDecision(EnableNow)));
    }

    /// <summary>The security-key dialog over this one; the challenge and the answer are never logged.</summary>
    private static async Task<PluginApprovalKeyAnswer> AskSecurityKeyAsync(string optionsJson)
    {
        var (serverUrl, allowsInvalidCertificate) = SecurityKeyCeremonyViewModel.ConnectionFacts();
        var authenticator = GetService<ISecurityKeyAuthenticator>();
        var (assertion, result) = await SecurityKeyCeremonyViewModel.ShowAsync(null, (prompts, token) =>
            NativeSecurityKeyStepUp.AnswerAsync(authenticator, optionsJson, serverUrl, allowsInvalidCertificate, prompts, token));
        return new PluginApprovalKeyAnswer(assertion, SecurityKeyMessages.ForStepUp(result));
    }

    private async Task RejectAsync()
    {
        IsConfirmingReject = false;
        await SendAsync(async () =>
            PluginApprovalSubmissionResult.Of(await PluginsService.RejectApprovalAsync(_request.InstallationId)));
    }

    private async Task SendAsync(Func<Task<PluginApprovalSubmissionResult>> call)
    {
        ErrorMessage = null;
        await WithBusyAsync(async () =>
        {
            try
            {
                var sent = await call();
                if (sent.Saved)
                {
                    Close(new DialogResultBase { Action = ResultActions.Ok });
                    return;
                }

                ErrorMessage = sent.MessageKey is { } key ? Localizer[key] : sent.ServerMessage;
            }
            catch (Exception ex)
            {
                Logger.Error("Deciding plugin installation {Id} failed: {Message}", _request.InstallationId, ex.Message);
                ErrorMessage = Localizer[PluginApprovalSubmissionResult.FailedKey];
            }
        });
    }
}
