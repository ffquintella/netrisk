using System;
using System.Reactive;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Tools.SecurityKeys;
using Model.Authentication.SecurityKeys;
using Model.Exceptions;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.ViewModels;

public enum SecurityKeyEnrolmentResult
{
    SignedOut,
    SessionEnded,
    Released
}

/// <summary>
/// The one screen an account that must enrol a key sees (S60 "Forced at next sign-in", T440): request a ticket — with the
/// current password or an enrolment code when the server asks for one — and register the key in this window (T446). The
/// confirmation ends the session, so the user signs in again with the key. Signing out is the only other way out.
/// </summary>
public class SecurityKeyEnrolmentViewModel : ViewModelBase
{
    private readonly ISecurityKeysService _keys;
    private string? _currentPassword;
    private string? _enrolmentCode;
    private bool _isProofVisible;
    private bool _isWaiting;
    private string _status = string.Empty;

    public SecurityKeyEnrolmentViewModel()
    {
        _keys = GetService<ISecurityKeysService>();
        BtRegisterClicked = ReactiveCommand.CreateFromTask(ExecuteRegisterAsync);
        BtSignOutClicked = ReactiveCommand.CreateFromTask(ExecuteSignOutAsync);
    }

    public string StrTitle => Localizer["SecurityKeyEnrolmentTitle"];
    public string StrExplanation => Localizer["SecurityKeyEnrolmentExplanationMSG"];
    public string StrRegisterKey => Localizer["SecurityKeyRegister"];
    public string StrSignOut => Localizer["SignOut"];
    public string StrCurrentPassword => Localizer["CurrentPassword"];
    public string StrEnrolmentCode => Localizer["EnrolmentCode"];

    /// <summary>Set by the window: closes it with the result.</summary>
    public Action<SecurityKeyEnrolmentResult>? Close { get; set; }

    public ReactiveCommand<RxVoid, RxVoid> BtRegisterClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtSignOutClicked { get; }

    public string? CurrentPassword
    {
        get => _currentPassword;
        set => this.RaiseAndSetIfChanged(ref _currentPassword, value);
    }

    public string? EnrolmentCode
    {
        get => _enrolmentCode;
        set => this.RaiseAndSetIfChanged(ref _enrolmentCode, value);
    }

    /// <summary>Shown after the server refused a ticket without proof (403 <c>security_key_proof_refused</c>).</summary>
    public bool IsProofVisible
    {
        get => _isProofVisible;
        set => this.RaiseAndSetIfChanged(ref _isProofVisible, value);
    }

    public bool IsWaiting
    {
        get => _isWaiting;
        set => this.RaiseAndSetIfChanged(ref _isWaiting, value);
    }

    public string Status
    {
        get => _status;
        set => this.RaiseAndSetIfChanged(ref _status, value);
    }

    private async Task ExecuteRegisterAsync()
    {
        EnrolmentTicketResponse ticket;
        try
        {
            ticket = await _keys.RequestEnrolmentTicketAsync(new EnrolmentTicketRequest
            {
                CurrentPassword = string.IsNullOrEmpty(CurrentPassword) ? null : CurrentPassword,
                EnrolmentCode = string.IsNullOrWhiteSpace(EnrolmentCode) ? null : EnrolmentCode.Trim(),
                Native = true
            });
        }
        catch (SecurityKeyProofRefusedException)
        {
            IsProofVisible = true;
            Status = Localizer["SecurityKeyProofNeededMSG"];
            return;
        }
        catch (Exception ex) when (ex is InvalidHttpRequestException or RestComunicationException or RuleBrokenException)
        {
            Status = ExplainError(ex);
            return;
        }
        finally
        {
            CurrentPassword = null;
            EnrolmentCode = null;
        }

        // The ticket is a bearer capability while it lives: handed to the ceremony, never logged.
        IsWaiting = true;
        NativeCeremonyResult result;
        try
        {
            result = await SecurityKeyCeremonyViewModel.EnrolAsync(null, ticket.Ticket ?? string.Empty);
        }
        finally
        {
            IsWaiting = false;
        }

        if (result.Outcome == NativeCeremonyOutcome.Succeeded)
        {
            // Confirming the key ended this enrolment-only session (S60): the user signs in again with the key.
            Close?.Invoke(SecurityKeyEnrolmentResult.SessionEnded);
            return;
        }

        var message = SecurityKeyMessages.ForResult(result, enrolment: true);
        Status = message == null ? string.Empty : Localizer[message];
    }

    private async Task ExecuteSignOutAsync()
    {
        await AuthenticationService.SignOutAsync();
        Close?.Invoke(SecurityKeyEnrolmentResult.SignedOut);
    }
}
