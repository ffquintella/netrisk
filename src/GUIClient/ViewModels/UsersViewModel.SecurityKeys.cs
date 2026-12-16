using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Enums;
using GUIClient.Tools;
using GUIClient.Tools.SecurityKeys;
using Model.Authentication.SecurityKeys;
using Model.Authentication.WebAuthn;
using Model.Exceptions;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.ViewModels;

/// <summary>
/// The administrator's half of the security-key sign-in on the user screen (S60 "Managing keys", T440): the user's method
/// and keys, the next-sign-in requirement, a key registered on their behalf, an enrolment code shown once, revocation and
/// the return to a password. The server decides every rule; this half shows its refusals. T495: for a single sign-on
/// (SAML) account the key is an additional verification after the identity provider, never its credential, so the return
/// to a password and enrolment codes are not offered.
/// </summary>
public partial class UsersViewModel
{
    public string StrSecurityKeys => Localizer["SecurityKeys"];
    public string StrSignInMethod => Localizer["SignInMethod"];
    public string StrRequireSecurityKey => Localizer["SecurityKeyRequireAtNextSignIn"];
    public string StrRegisterKeyForUser => Localizer["SecurityKeyRegisterForUser"];
    public string StrIssueEnrolmentCode => Localizer["SecurityKeyIssueEnrolmentCode"];
    public string StrReturnToPassword => Localizer["SecurityKeyReturnToPassword"];
    public string StrRevokeKey => Localizer["SecurityKeyRevoke"];
    public string StrIssuedCodeHint => Localizer["SecurityKeyIssuedCodeHintMSG"];
    public string StrYourCurrentPassword => Localizer["SecurityKeyYourCurrentPassword"];
    public string StrFederatedKeyNote => Localizer["SecurityKeyFederatedNoteMSG"];

    private readonly ISecurityKeysService _securityKeys = GetService<ISecurityKeysService>();
    private List<WebAuthnCredentialView> _selectedUserKeys = [];
    private WebAuthnCredentialView? _selectedUserKey;
    private bool _securityKeyEnrolmentRequired;
    private string? _issuedEnrolmentCode;
    private string? _adminCurrentPassword;
    private bool _isAdminProofVisible;
    private string _securityKeyStatus = string.Empty;
    private ReactiveCommand<RxVoid, RxVoid>? _btRegisterKeyForUser, _btIssueEnrolmentCode, _btReturnToPassword, _btRevokeKey;

    public bool IsSecurityKeyAccount => User?.SignInMethod == SignInMethod.SecurityKey;

    /// <summary>T495: a single sign-on account. Its identity provider keeps the credential; a key only adds to it.</summary>
    public bool IsFederatedAccount => string.Equals(User?.Type, "saml", StringComparison.OrdinalIgnoreCase);

    /// <summary>The return to a password and the enrolment code apply to a local account only (the server refuses both).</summary>
    public bool IsLocalAccount => !IsFederatedAccount;

    /// <summary>A federated account with a confirmed key: its single sign-on asks for the key afterwards.</summary>
    private bool HasConfirmedKey => _selectedUserKeys.Any(k => k.RevokedAt == null && !k.IsPending);

    public string SelectedUserSignInMethod => IsFederatedAccount
        ? Localizer[HasConfirmedKey ? "SignInMethodFederatedWithKey" : "SignInMethodFederated"]
        : Localizer[IsSecurityKeyAccount ? "SignInMethodSecurityKey" : "SignInMethodPassword"];

    /// <summary>A saved user the screen is showing: the placeholder of a new user has no keys yet.</summary>
    public bool IsSecurityKeyManageable => User is { Id: > 0 };

    /// <summary>The server refuses an administrator's flag on their own account (422 <c>security_key_enrolment_own_account</c>).</summary>
    public bool CanChangeEnrolmentRequirement =>
        IsSecurityKeyManageable && User!.Id != _authenticationService.AuthenticatedUserInfo?.UserId;

    public List<WebAuthnCredentialView> SelectedUserKeys
    {
        get => _selectedUserKeys;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedUserKeys, value);
            this.RaisePropertyChanged(nameof(SelectedUserSignInMethod));
        }
    }

    public WebAuthnCredentialView? SelectedUserKey
    {
        get => _selectedUserKey;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedUserKey, value);
            this.RaisePropertyChanged(nameof(IsUserKeySelected));
        }
    }

    public bool IsUserKeySelected => _selectedUserKey is { RevokedAt: null };

    /// <summary>Bound to the check box: a change the user makes is sent at once; a refusal puts the box back.</summary>
    public bool SecurityKeyEnrolmentRequired
    {
        get => _securityKeyEnrolmentRequired;
        set
        {
            if (_securityKeyEnrolmentRequired == value) return;
            this.RaiseAndSetIfChanged(ref _securityKeyEnrolmentRequired, value);
            if (User is { Id: > 0 } user && user.SecurityKeyEnrolmentRequired != value)
                _ = ApplyEnrolmentRequiredAsync(user.Id, value);
        }
    }

    /// <summary>The code just issued, shown once: never stored beyond this screen, never logged, gone on the next selection.</summary>
    public string? IssuedEnrolmentCode
    {
        get => _issuedEnrolmentCode;
        set
        {
            this.RaiseAndSetIfChanged(ref _issuedEnrolmentCode, value);
            this.RaisePropertyChanged(nameof(IsIssuedCodeVisible));
        }
    }

    public bool IsIssuedCodeVisible => !string.IsNullOrEmpty(_issuedEnrolmentCode);

    public string? AdminCurrentPassword
    {
        get => _adminCurrentPassword;
        set => this.RaiseAndSetIfChanged(ref _adminCurrentPassword, value);
    }

    /// <summary>A password administrator proves themselves to register a key on someone's behalf.</summary>
    public bool IsAdminProofVisible
    {
        get => _isAdminProofVisible;
        set => this.RaiseAndSetIfChanged(ref _isAdminProofVisible, value);
    }

    public string SecurityKeyStatus
    {
        get => _securityKeyStatus;
        set => this.RaiseAndSetIfChanged(ref _securityKeyStatus, value);
    }

    public ReactiveCommand<RxVoid, RxVoid> BtRegisterKeyForUserClicked =>
        _btRegisterKeyForUser ??= ReactiveCommand.CreateFromTask(ExecuteRegisterKeyForUserAsync);

    public ReactiveCommand<RxVoid, RxVoid> BtIssueEnrolmentCodeClicked =>
        _btIssueEnrolmentCode ??= ReactiveCommand.CreateFromTask(ExecuteIssueEnrolmentCodeAsync);

    public ReactiveCommand<RxVoid, RxVoid> BtReturnToPasswordClicked =>
        _btReturnToPassword ??= ReactiveCommand.CreateFromTask(ExecuteReturnToPasswordAsync);

    public ReactiveCommand<RxVoid, RxVoid> BtRevokeKeyClicked =>
        _btRevokeKey ??= ReactiveCommand.CreateFromTask(ExecuteRevokeKeyAsync);

    /// <summary>Called whenever another user is selected: forgets the last user's code and state before loading.</summary>
    private void ResetSecurityKeySection()
    {
        IssuedEnrolmentCode = null;
        AdminCurrentPassword = null;
        SecurityKeyStatus = string.Empty;
        SelectedUserKeys = [];
        SelectedUserKey = null;
        _securityKeyEnrolmentRequired = false;
        RaiseSecurityKeyState();
    }

    private void RaiseSecurityKeyState()
    {
        this.RaisePropertyChanged(nameof(SecurityKeyEnrolmentRequired));
        this.RaisePropertyChanged(nameof(IsSecurityKeyAccount));
        this.RaisePropertyChanged(nameof(IsFederatedAccount));
        this.RaisePropertyChanged(nameof(IsLocalAccount));
        this.RaisePropertyChanged(nameof(SelectedUserSignInMethod));
        this.RaisePropertyChanged(nameof(IsSecurityKeyManageable));
        this.RaisePropertyChanged(nameof(CanChangeEnrolmentRequirement));
        IsAdminProofVisible = _authenticationService.AuthenticatedUserInfo?.SignInMethod == SignInMethod.Password;
    }

    private async Task LoadSecurityKeysAsync(int userId, int loadVersion)
    {
        _securityKeyEnrolmentRequired = User?.SecurityKeyEnrolmentRequired ?? false;
        RaiseSecurityKeyState();

        try
        {
            var keys = await _securityKeys.GetUserKeysAsync(userId, includeRevoked: true);
            if (IsUserLoadStale(loadVersion, userId)) return;
            SelectedUserKeys = keys.OrderBy(k => k.RevokedAt != null).ThenBy(k => k.Name).ToList();
        }
        catch (Exception ex) when (ex is InvalidHttpRequestException or RestComunicationException)
        {
            if (!IsUserLoadStale(loadVersion, userId)) SecurityKeyStatus = ExplainError(ex);
        }
    }

    private async Task ReloadSecurityKeysAsync()
    {
        if (SelectedUser is not { Id: > 0 } selected) return;
        await GetUserDataAsync(selected.Id);
    }

    private async Task ApplyEnrolmentRequiredAsync(int userId, bool required)
    {
        try
        {
            var state = await _securityKeys.SetEnrolmentRequiredAsync(userId, required);
            if (User?.Id == userId) User.SecurityKeyEnrolmentRequired = state.EnrolmentRequired;
            Toasts.Success(Localizer[required ? "SecurityKeyRequirementSetMSG" : "SecurityKeyRequirementClearedMSG"]);
        }
        catch (Exception ex) when (ex is InvalidHttpRequestException or RestComunicationException or RuleBrokenException
                                       or DataNotFoundException)
        {
            SecurityKeyStatus = ExplainError(ex);
            if (User?.Id != userId) return;
            _securityKeyEnrolmentRequired = User.SecurityKeyEnrolmentRequired;
            this.RaisePropertyChanged(nameof(SecurityKeyEnrolmentRequired));
        }
    }

    private async Task ExecuteRegisterKeyForUserAsync()
    {
        if (User is not { Id: > 0 } user) return;

        EnrolmentTicketResponse ticket;
        try
        {
            ticket = await _securityKeys.RequestEnrolmentTicketAsync(new EnrolmentTicketRequest
            {
                UserId = user.Id,
                CurrentPassword = string.IsNullOrEmpty(AdminCurrentPassword) ? null : AdminCurrentPassword,
                Native = true
            });
        }
        catch (SecurityKeyProofRefusedException)
        {
            IsAdminProofVisible = true;
            SecurityKeyStatus = Localizer["SecurityKeyProofNeededMSG"];
            return;
        }
        catch (Exception ex) when (ex is InvalidHttpRequestException or RestComunicationException or RuleBrokenException
                                       or DataNotFoundException)
        {
            SecurityKeyStatus = ExplainError(ex);
            return;
        }
        finally
        {
            AdminCurrentPassword = null;
        }

        // T446: the user's key, plugged in here, answers the ceremonies in this window. The ticket is never logged.
        var result = await SecurityKeyCeremonyViewModel.EnrolAsync(null, ticket.Ticket ?? string.Empty);
        if (result.Outcome != NativeCeremonyOutcome.Succeeded)
        {
            var message = SecurityKeyMessages.ForResult(result, enrolment: true);
            SecurityKeyStatus = message == null ? string.Empty : Localizer[message];
            return;
        }

        SecurityKeyStatus = string.Empty;
        Toasts.Success(Localizer["SecurityKeyRegisteredMSG"]);
        if (User?.Id == user.Id) await ReloadSecurityKeysAsync();
    }

    private async Task ExecuteIssueEnrolmentCodeAsync()
    {
        if (User is not { Id: > 0 } user) return;

        try
        {
            var issued = await _securityKeys.IssueEnrolmentCodeAsync(user.Id);
            if (User?.Id != user.Id) return;
            IssuedEnrolmentCode = issued.Code;
            SecurityKeyStatus = string.Format(Localizer["SecurityKeyCodeValidForMSG"], issued.ValidForMinutes);
            User.SecurityKeyEnrolmentRequired = true;
            _securityKeyEnrolmentRequired = true;
            this.RaisePropertyChanged(nameof(SecurityKeyEnrolmentRequired));
        }
        catch (Exception ex) when (ex is InvalidHttpRequestException or RestComunicationException or RuleBrokenException
                                       or DataNotFoundException)
        {
            SecurityKeyStatus = ExplainError(ex);
        }
    }

    private async Task ExecuteReturnToPasswordAsync()
    {
        if (User is not { Id: > 0 } user) return;
        if (!await ConfirmationDialog.ConfirmAsync(Localizer["Warning"],
                string.Format(Localizer["SecurityKeyReturnToPasswordConfirmMSG"], user.Name))) return;

        await RunRefusableAsync(Localizer["SecurityKeyReturnedToPasswordMSG"],
            () => _securityKeys.ReturnToPasswordAsync(user.Id));
    }

    private async Task ExecuteRevokeKeyAsync()
    {
        if (SelectedUserKey is not { RevokedAt: null } key) return;
        var lastKey = SelectedUserKeys.Count(k => k.RevokedAt == null && !k.IsPending) == 1 && !key.IsPending;
        var message = string.Format(Localizer["SecurityKeyRevokeConfirmMSG"], key.Name);
        if (lastKey) message += "\n\n" + Localizer["SecurityKeyRevokeLastKeyMSG"];
        if (!await ConfirmationDialog.ConfirmAsync(Localizer["Warning"], message)) return;

        await RunRefusableAsync(Localizer["SecurityKeyRevokedMSG"], () => _securityKeys.RevokeKeyAsync(key.Id));
    }

    /// <summary>Like <c>RunAsync</c>, but a 422 rule shows the server's sentence rather than a generic failure.</summary>
    private async Task RunRefusableAsync(string success, Func<Task> operation)
    {
        try
        {
            await WithBusyAsync(operation);
            Toasts.Success(success);
            await ReloadSecurityKeysAsync();
        }
        catch (Exception ex) when (ex is InvalidHttpRequestException or RestComunicationException or RuleBrokenException
                                       or DataNotFoundException)
        {
            SecurityKeyStatus = ExplainError(ex);
        }
    }
}
