using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Reactive;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using ClientServices.Interfaces;
using GUIClient.Tools.SecurityKeys;
using Model.Authentication;
using Model.Configuration;
using MsBox.Avalonia;
using MsBox.Avalonia.Dto;
using MsBox.Avalonia.Enums;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;
using Tools;
using Tools.Security;

namespace GUIClient.ViewModels;

public class LoginViewModel : ViewModelBase
{
    #region LANGUAGE
    public string StrTitle => Localizer["Login"];
    public string StrSso => Localizer["SSO"];

    public Window ParentWindow { get; set; }
    public string StrNotAccepted { get; }
    public string StrLogin { get; }
    public string StrUsername { get; }
    public string StrPassword { get; }
    public string StrExit { get; }
    public string StrEnvironment { get; }
    public string StrSecurityKeySignIn => Localizer["SecurityKeySignIn"];
    public string StrEnrolmentCodeSignIn => Localizer["EnrolmentCodeSignIn"];
    public string StrEnrolmentCode => Localizer["EnrolmentCode"];
    public string StrSecurityKeyWaiting => Localizer["SecurityKeySignInWaitingMSG"];
    #endregion
    
    #region PROPERTIES
    
    public AuthenticationMethod? AuthenticationMethod { get; set; }

    public bool ProgressBarVisibility
    {
        get => _progressBarVisibility;
        set
        {
            this.RaiseAndSetIfChanged(ref _progressBarVisibility, value);
        }
    }
    
    public bool EnvironmentVisible
    {
        get => _environmentVisible;
        set
        {
            this.RaiseAndSetIfChanged(ref _environmentVisible, value);
        }
    }

    public int ProgressBarValue
    {
        get => _progressBarValue;
        set
        {
            this.RaiseAndSetIfChanged(ref _progressBarValue, value);
        }
    }

    public int ProgressBarMaxValue { get; set; } = 100;
    private ServerConfiguration _serverConfiguration;
    private IMutableConfigurationService _mutableConfigurationService;

    private ObservableCollection<AuthenticationMethod> _authenticationMethods;

    public ObservableCollection<AuthenticationMethod> AuthenticationMethods
    {
        get => _authenticationMethods;
        set
        {
            if (value.Count > 2)
            {
                ParentWindow.Height = 370;
                
                EnvironmentVisible = true;
            }
            else
            {
                AuthenticationMethod = value.FirstOrDefault(am => am.Name == "Local");
                EnvironmentVisible = false;
            }
            this.RaiseAndSetIfChanged(ref _authenticationMethods, value);
        }
    }

    public ReactiveCommand<Window?, RxVoid> BtSsoClicked { get; }
    public ReactiveCommand<Window?, RxVoid> BtLoginClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtExitClicked { get; }
    public ReactiveCommand<Window?, RxVoid> BtSecurityKeyClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtEnrolmentCodeClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtCancelSecurityKeyClicked { get; }

    /// <summary>"I have an enrolment code": the password row gives way to the code (S60, T439).</summary>
    public bool IsEnrolmentCodeMode
    {
        get => _isEnrolmentCodeMode;
        set
        {
            this.RaiseAndSetIfChanged(ref _isEnrolmentCodeMode, value);
            this.RaisePropertyChanged(nameof(IsPasswordMode));
        }
    }

    public bool IsPasswordMode => !_isEnrolmentCodeMode;

    /// <summary>Typed by the user, sent once, never stored or logged.</summary>
    public string? EnrolmentCode
    {
        get => _enrolmentCode;
        set => this.RaiseAndSetIfChanged(ref _enrolmentCode, value);
    }

    /// <summary>The browser is open and the loopback listener waits for the callback.</summary>
    public bool IsSecurityKeySignInRunning
    {
        get => _isSecurityKeySignInRunning;
        set => this.RaiseAndSetIfChanged(ref _isSecurityKeySignInRunning, value);
    }

    #endregion
    
    public LoginViewModel(Window parentWindow)
    {
        ParentWindow = parentWindow;
        
        StrNotAccepted = Localizer["NotAccepted"];
        StrLogin = Localizer["Login"];
        StrPassword = Localizer["Password"];
        StrUsername = Localizer["Username"];
        StrExit = Localizer["Exit"];
        StrEnvironment = Localizer["Environment"];
        
        BtSsoClicked = ReactiveCommand.CreateFromTask<Window?>(ExecuteSsoLogin);
        BtLoginClicked = ReactiveCommand.CreateFromTask<Window?>(ExecuteLogin);
        BtExitClicked = ReactiveCommand.Create(ExecuteExit);
        BtSecurityKeyClicked = ReactiveCommand.CreateFromTask<Window?>(w => ExecuteSecurityKeySignInAsync(w));
        BtEnrolmentCodeClicked = ReactiveCommand.Create(() => { IsEnrolmentCodeMode = !IsEnrolmentCodeMode; });
        BtCancelSecurityKeyClicked = ReactiveCommand.Create(() => { _keySignInCts?.Cancel(); });

        _serverConfiguration = GetService<ServerConfiguration>();
        _mutableConfigurationService = GetService<IMutableConfigurationService>();

        _authenticationMethods = new ObservableCollection<AuthenticationMethod>(AuthenticationService.GetAuthenticationMethods());
        AuthenticationMethods = _authenticationMethods;


        /*AuthenticationService.AuthenticationSucceeded += (obj, args) =>
        {
            Initialize();
        };*/

    }

    private bool _isAccepted;
    private bool _progressBarVisibility = false;
    private int _progressBarValue = 0;
    private bool _environmentVisible = false;
    private bool _isEnrolmentCodeMode;
    private string? _enrolmentCode;
    private bool _isSecurityKeySignInRunning;
    private CancellationTokenSource? _keySignInCts;

    public bool IsAccepted
    {
        get => _isAccepted;
        set => this.RaiseAndSetIfChanged(ref _isAccepted, value);
    }


    public string? Username { get; set;}
    public string? Password { get; set; }
    
    private CancellationTokenSource _samlCts = new CancellationTokenSource();

    private async Task ExecuteSsoLogin(Window? loginWindow)
    {
        //string target= "http://www.microsoft.com";

        var url = _mutableConfigurationService.GetConfigurationValue("Server");
        
        if(!url!.EndsWith('/')) url += '/';
        
        // Track 7 finding NR-2026-001: the request id is minted by the server, not here. It used to be
        // generated locally and put straight into the browser URL, which meant anyone could choose an
        // id, send a colleague the link, and redeem the colleague's completed sign-in for themselves.
        // The server now issues it only to an approved client registration and will only hand the
        // resulting session token back to that same registration. If minting fails there is no local
        // fallback — falling back is the removed behaviour.
        var requestId = await AuthenticationService.CreateSamlRequestIdAsync();

        if (string.IsNullOrWhiteSpace(requestId))
        {
            Logger.Error("The server refused to start a SAML sign-in for this client");

            var refused = MessageBoxManager.GetMessageBoxStandard(new MessageBoxStandardParams
            {
                ContentTitle = Localizer["Error"],
                ContentMessage = Localizer["SAMLSignInRefusedMSG"],
                Icon = Icon.Error
            });

            await refused.ShowAsync();
            return;
        }

        var target = url + $"Authentication/SAMLRequest?requestId={requestId}";

        // The server URL is operator-configured rather than scan-report data, so this is a much
        // weaker case than VulnerabilitiesViewModel.OpenUrl — but it is still a string being handed
        // to a shell-executing launcher, and the check costs one line.
        if (!ExternalUrlPolicy.IsOpenable(target))
        {
            Logger.Error("Refusing to start SSO: the configured server URL {Url} is not an http(s) URL", url);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(target) {UseShellExecute = true});
        }
        catch (System.Exception other)
        {
            Logger.Error("Error opening browser: {Message}", other.Message);
            await ShowWarningAsync(Localizer["ErrorOpeningExternalBrowserMSG"]);
            return;
        }

        // Reset cancellation source for new SAML attempt, and wire it to the window closing.
        _samlCts.Cancel();
        _samlCts.Dispose();
        _samlCts = new CancellationTokenSource();
        var token = _samlCts.Token;
        if (loginWindow != null)
            loginWindow.Closed += (_, _) => _samlCts.Cancel();

        ProgressBarValue = 1;
        ProgressBarVisibility = true;

        // Polls until the browser approval yields a session or, T495, a request for the account's security key.
        var poll = SamlSignInPoll.Pending;
        try
        {
            for (var second = 1; second <= SamlPollSeconds && !token.IsCancellationRequested; second++)
            {
                ProgressBarValue = Math.Min(99, second * 100 / SamlPollSeconds);
                try
                {
                    poll = await AuthenticationService.PollSamlSignInAsync(requestId, token);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Logger.Warning("SAML auth check failed: {Message}", ex.Message);
                }

                if (poll.State != SamlSignInState.Pending) break;
                await Task.Delay(TimeSpan.FromSeconds(1), token);
            }
        }
        catch (OperationCanceledException)
        {
            // The window closed or a new attempt started: nothing to report.
        }
        finally
        {
            ProgressBarValue = 100;
            ProgressBarVisibility = false;
        }

        switch (poll.State)
        {
            case SamlSignInState.SignedIn:
                CompleteSignIn(loginWindow);
                return;
            case SamlSignInState.SecondFactorRequired:
                await ExecuteSecurityKeySignInAsync(loginWindow, poll.SecondFactorTicket);
                return;
            case SamlSignInState.Failed:
                await ShowWarningAsync(Localizer["SAMLSecondFactorFailedMSG"]);
                return;
        }

        if (token.IsCancellationRequested) return;

        Logger.Error("SAML authentication timed out");
        await ShowWarningAsync(Localizer["SAMLAuthenticationTimeoutMSG"]);
    }

    /// <summary>How long the desktop waits for the browser approval of a SAML sign-in.</summary>
    private const int SamlPollSeconds = 5 * 60;

    public async Task ExecuteLogin(Window? loginWindow)
    {
        ProgressBarValue = 0;
        if (AuthenticationMethod == null)
        {
            var messageBoxStandardWindow = MessageBoxManager
                .GetMessageBoxStandard(   new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Warning"],
                    ContentMessage = Localizer["SelectAuthenticationMSG"]  ,
                    Icon = Icon.Warning,
                });
                        
            await messageBoxStandardWindow.ShowAsync(); 
        }
        else
        {
            if ( AuthenticationMethod.Type == "SAML")
            {
                await ExecuteSsoLogin(loginWindow);
            }
            else if (IsEnrolmentCodeMode)
            {
                await ExecuteEnrolmentCodeSignInAsync(loginWindow);
            }
            else
            {
                ProgressBarVisibility = true;

                var task = Task.Run(() => AuthenticationService.DoServerAuthentication(Username!, Password!));

                int i = 1;
                while(!task.IsCompleted && i < 100)
                {
                    ProgressBarValue = i;
                    i++;
                    await Task.Delay(TimeSpan.FromMilliseconds(20));
                }

                ProgressBarValue = 100;
                ProgressBarVisibility = false;
                
                var result = await task;

                if (result != 0)
                {
                    var messageBoxStandardWindow = MessageBoxManager
                        .GetMessageBoxStandard(   new MessageBoxStandardParams
                        {
                            ContentTitle = Localizer["Warning"],
                            ContentMessage = Localizer["LoginError"]  ,
                            Icon = Icon.Warning
                        });
                            
                    await messageBoxStandardWindow.ShowAsync(); 
                }
                else
                {
                    CompleteSignIn(loginWindow);
                }
            }

        }
    }

    /// <summary>
    /// A session was opened. An account that must enrol a key gets no main window (S60 D11, T440): the login closes
    /// without announcing the sign-in, and <c>MainWindow</c> shows the enrolment screen instead.
    /// </summary>
    private void CompleteSignIn(Window? loginWindow)
    {
        if (AuthenticationService.AuthenticatedUserInfo?.MustEnrolSecurityKey != true)
            AuthenticationService.NotifyAuthenticationSucceeded();

        loginWindow?.Close();
    }

    /// <summary>
    /// The key sign-in, or with <paramref name="secondFactorTicket"/> (T495) the key a SAML sign-in asked for: the identity
    /// provider's sign-in is done, and no session exists until one of this account's keys answers.
    /// </summary>
    private async Task ExecuteSecurityKeySignInAsync(Window? loginWindow, string? secondFactorTicket = null)
    {
        if (IsSecurityKeySignInRunning) return;

        _keySignInCts?.Dispose();
        _keySignInCts = new CancellationTokenSource();
        IsSecurityKeySignInRunning = true;

        KeySignInOutcome outcome;
        try
        {
            var pages = new CallbackPages(Localizer["SecurityKeySignIn"], Localizer["SecurityKeyCallbackAcceptedMSG"],
                Localizer["SecurityKeyCallbackRejectedMSG"]);
            var flow = new SecurityKeySignInFlow(AuthenticationService, SystemBrowser.TryOpen, pages, secondFactorTicket);
            outcome = await flow.RunAsync(_keySignInCts.Token);
        }
        catch (Exception ex)
        {
            // Only the type: the code and the token never reach a log line.
            Logger.Error("The security-key sign-in failed: {Error}", ex.GetType().Name);
            outcome = KeySignInOutcome.Failed;
        }
        finally
        {
            IsSecurityKeySignInRunning = false;
        }

        if (outcome == KeySignInOutcome.Succeeded)
        {
            CompleteSignIn(loginWindow);
            return;
        }

        if (outcome == KeySignInOutcome.Cancelled) return;

        var message = outcome switch
        {
            KeySignInOutcome.StartFailed or KeySignInOutcome.Refused or KeySignInOutcome.Failed
                when secondFactorTicket != null => "SAMLSecondFactorFailedMSG",
            KeySignInOutcome.StartFailed => "SecurityKeySignInStartFailedMSG",
            KeySignInOutcome.BrowserFailed => "ErrorOpeningExternalBrowserMSG",
            KeySignInOutcome.TimedOut => "SecurityKeySignInTimedOutMSG",
            KeySignInOutcome.Refused => "SecurityKeySignInRefusedMSG",
            _ => "SecurityKeySignInFailedMSG"
        };
        await ShowWarningAsync(Localizer[message]);
    }

    private async Task ExecuteEnrolmentCodeSignInAsync(Window? loginWindow)
    {
        if (string.IsNullOrWhiteSpace(Username) || string.IsNullOrWhiteSpace(EnrolmentCode))
        {
            await ShowWarningAsync(Localizer["EnrolmentCodeRequiredMSG"]);
            return;
        }

        ProgressBarVisibility = true;
        int result;
        try
        {
            result = await AuthenticationService.SignInWithEnrolmentCodeAsync(Username.Trim(), EnrolmentCode.Trim());
        }
        finally
        {
            ProgressBarVisibility = false;
            EnrolmentCode = null;
        }

        if (result == 0)
        {
            CompleteSignIn(loginWindow);
            return;
        }

        await ShowWarningAsync(Localizer[result == 1 ? "EnrolmentCodeRefusedMSG" : "SecurityKeySignInFailedMSG"]);
    }

    private static async Task ShowWarningAsync(string message)
    {
        var box = MessageBoxManager.GetMessageBoxStandard(new MessageBoxStandardParams
        {
            ContentTitle = Localizer["Warning"],
            ContentMessage = message,
            Icon = Icon.Warning
        });
        await box.ShowAsync();
    }
    
    public void ExecuteExit()
    {
        Environment.Exit(0);
    }

    public override void Dispose()
    {
        _samlCts.Cancel();
        _samlCts.Dispose();
        _keySignInCts?.Cancel();
        _keySignInCts?.Dispose();
        base.Dispose();
    }
    
    //private static T GetService<T>() =>  Locator.Current.GetService<T>();
    
}