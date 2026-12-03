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
/// current password or an enrolment code when the server asks for one — open it in the browser, and wait until the
/// confirmation ends the session or the requirement is lifted. Signing out is the only other way out.
/// </summary>
public class SecurityKeyEnrolmentViewModel : ViewModelBase
{
    private readonly ISecurityKeysService _keys;
    private CancellationTokenSource? _watch;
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
                EnrolmentCode = string.IsNullOrWhiteSpace(EnrolmentCode) ? null : EnrolmentCode.Trim()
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

        // The ticket URL is a bearer credential while it lives: opened, never logged.
        if (!SystemBrowser.TryOpen(ticket.Url))
        {
            Status = Localizer["ErrorOpeningExternalBrowserMSG"];
            return;
        }

        Status = Localizer["SecurityKeyEnrolmentWaitingMSG"];
        if (!IsWaiting) _ = WatchAsync();
    }

    private async Task WatchAsync()
    {
        _watch?.Dispose();
        _watch = new CancellationTokenSource();
        IsWaiting = true;
        try
        {
            var outcome = await new SecurityKeyEnrolmentMonitor(AuthenticationService, _keys).WaitAsync(_watch.Token);
            Close?.Invoke(outcome == EnrolmentWatchOutcome.Released
                ? SecurityKeyEnrolmentResult.Released
                : SecurityKeyEnrolmentResult.SessionEnded);
        }
        catch (OperationCanceledException)
        {
            // Signed out or closed.
        }
        finally
        {
            IsWaiting = false;
        }
    }

    private async Task ExecuteSignOutAsync()
    {
        _watch?.Cancel();
        await AuthenticationService.SignOutAsync();
        Close?.Invoke(SecurityKeyEnrolmentResult.SignedOut);
    }

    /// <summary>Stops the watch when the window goes away by any route.</summary>
    public void StopWatching() => _watch?.Cancel();

    public override void Dispose()
    {
        _watch?.Cancel();
        _watch?.Dispose();
        base.Dispose();
    }
}
