using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive;
using System.Threading.Tasks;
using Avalonia.Threading;
using ClientServices.Interfaces;
using GUIClient.Tools.SecurityKeys;
using Model.Authentication;
using Model.Authentication.SecurityKeys;
using Model.Authentication.WebAuthn;
using Model.Exceptions;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;
using Tools.Identification;

namespace GUIClient.ViewModels;

public class UserInfoViewModel: ViewModelBase
{
    public string StrTitle => Localizer["UserInfo"];
    public string StrUrl => Localizer["URL"] + ":";

    private AuthenticatedUserInfo _userInfo;
    
    public string StrUserName { get;  }

    public string StrUserAccount { get; }

    public string StrRole { get; }

    public string StrLogout { get; }

    public string StrEmail { get; } = Localizer["Email"];
    public string StrClient { get; } = Localizer["Client"]+ ": ";
    public string StrVersion { get; } = Localizer["Version"]+ ": ";
    public string StrHost { get; } = Localizer["Host"]+ ": ";

    public string StrServer { get; } = Localizer["Server"] + ": ";
    
    private string _url = "http://localhost:5443";
    public string Url
    {
        get => _url;
        set => this.RaiseAndSetIfChanged(ref _url, value);
    }
    
    private string _hostData = "localhost";
    public string HostData
    {
        get => _hostData;
        set => this.RaiseAndSetIfChanged(ref _hostData, value);
    }
    
    private string _version = "1.0.0";
    public string Version
    {
        get => _version;
        set => this.RaiseAndSetIfChanged(ref _version, value);
    }
    
    public ReactiveCommand<RxVoid, RxVoid> BtLogoutClicked { get; }

    #region SECURITY KEYS (S60, T439)

    public string StrSecurityKeys => Localizer["SecurityKeys"];
    public string StrApiTokens => Localizer[GUIClient.Tools.ApiTokens.ApiTokenText.ApiTokens];

    /// <summary>The signed-in user's own API tokens (T592, S77): the list Administration shares, in Own mode.</summary>
    public GUIClient.ViewModels.ApiTokens.ApiTokenListViewModel ApiTokensVM { get; }
    public string StrRegisterKey => Localizer["SecurityKeyRegister"];
    public string StrRename => Localizer["Rename"];
    public string StrRemove => Localizer["Remove"];
    public string StrRefresh => Localizer["Refresh"];
    public string StrKeyName => Localizer["SecurityKeyName"];
    public string StrCurrentPassword => Localizer["CurrentPassword"];
    public string StrEnrolmentCode => Localizer["EnrolmentCode"];
    public string StrOneKeyWarning => Localizer["SecurityKeyOneKeyWarningMSG"];
    public string StrPendingKey => Localizer["SecurityKeyPending"];

    private readonly ISecurityKeysService _keys;
    private List<WebAuthnCredentialView> _keyList = [];
    private WebAuthnCredentialView? _selectedKey;
    private string? _newKeyName;
    private string? _currentPassword;
    private string? _enrolmentCode;
    private bool _isProofVisible;
    private string _keyStatus = string.Empty;

    public List<WebAuthnCredentialView> Keys
    {
        get => _keyList;
        set
        {
            this.RaiseAndSetIfChanged(ref _keyList, value);
            this.RaisePropertyChanged(nameof(IsOneKeyWarningVisible));
        }
    }

    public WebAuthnCredentialView? SelectedKey
    {
        get => _selectedKey;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedKey, value);
            NewKeyName = value?.Name;
            this.RaisePropertyChanged(nameof(IsKeySelected));
        }
    }

    public bool IsKeySelected => _selectedKey != null;

    /// <summary>A second key is the recovery plan (S60 "Managing keys"): warn a key account that has one.</summary>
    public bool IsOneKeyWarningVisible =>
        _userInfo.SignInMethod == DAL.Enums.SignInMethod.SecurityKey && _keyList.Count(k => !k.IsPending) == 1;

    public string? NewKeyName
    {
        get => _newKeyName;
        set => this.RaiseAndSetIfChanged(ref _newKeyName, value);
    }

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

    /// <summary>A password account proves itself with its password (and a code when the server asks); a key account with its key.</summary>
    public bool IsProofVisible
    {
        get => _isProofVisible;
        set => this.RaiseAndSetIfChanged(ref _isProofVisible, value);
    }

    public string KeyStatus
    {
        get => _keyStatus;
        set => this.RaiseAndSetIfChanged(ref _keyStatus, value);
    }

    public ReactiveCommand<RxVoid, RxVoid> BtRegisterKeyClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtRenameKeyClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtRemoveKeyClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtRefreshKeysClicked { get; }

    private async Task LoadKeysAsync()
    {
        try
        {
            var keys = await _keys.GetMyKeysAsync();
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                Keys = keys;
                SelectedKey = null;
            });
        }
        catch (Exception ex) when (ex is InvalidHttpRequestException or RestComunicationException)
        {
            await Dispatcher.UIThread.InvokeAsync(() => KeyStatus = ExplainError(ex));
        }
    }

    private async Task ExecuteRegisterKeyAsync()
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
            KeyStatus = Localizer["SecurityKeyProofNeededMSG"];
            return;
        }
        catch (Exception ex) when (ex is InvalidHttpRequestException or RestComunicationException or RuleBrokenException)
        {
            KeyStatus = ExplainError(ex);
            return;
        }
        finally
        {
            CurrentPassword = null;
            EnrolmentCode = null;
        }

        // T446: the ceremonies run here, with the in-app dialog. The ticket is a bearer capability: never logged.
        var result = await SecurityKeyCeremonyViewModel.EnrolAsync(null, ticket.Ticket ?? string.Empty);
        if (result.Outcome != NativeCeremonyOutcome.Succeeded)
        {
            var message = SecurityKeyMessages.ForResult(result, enrolment: true);
            KeyStatus = message == null ? string.Empty : Localizer[message];
            return;
        }

        // A switch to key sign-in ended this session (S60): the next call asks for a sign-in, with the key.
        if (result.Switched)
        {
            KeyStatus = Localizer["SecurityKeyEnrolledSignInAgainMSG"];
            return;
        }

        Toasts.Success(Localizer["SecurityKeyRegisteredMSG"]);
        await LoadKeysAsync();
    }

    private async Task ExecuteRenameKeyAsync()
    {
        if (SelectedKey == null || string.IsNullOrWhiteSpace(NewKeyName)) return;
        var (id, name) = (SelectedKey.Id, NewKeyName.Trim());
        await RunAsync(Localizer["SecurityKeyRenamedMSG"], async () =>
        {
            await _keys.RenameMyKeyAsync(id, name);
            await LoadKeysAsync();
        });
    }

    private async Task ExecuteRemoveKeyAsync()
    {
        if (SelectedKey == null) return;
        var key = SelectedKey;
        if (!await GUIClient.Tools.ConfirmationDialog.ConfirmDeleteAsync(key.Name,
                Localizer["SecurityKeyRemoveConsequenceMSG"])) return;

        try
        {
            await WithBusyAsync(() => _keys.RemoveMyKeyAsync(key.Id));
            Toasts.Success(Localizer["SecurityKeyRemovedMSG"]);
            await LoadKeysAsync();
        }
        catch (Exception ex) when (ex is InvalidHttpRequestException or RestComunicationException or RuleBrokenException)
        {
            KeyStatus = ExplainError(ex);
        }
    }

    #endregion
    
    public UserInfoViewModel(AuthenticatedUserInfo userInfo)
    {
        _userInfo = userInfo;
        StrUserName = Localizer["Username"];
        StrUserAccount = Localizer["Account"];
        StrRole = Localizer["Role"];
        StrLogout = Localizer["LogoutQuit"];
        
        BtLogoutClicked = ReactiveCommand.Create(ExecuteLogout);

        _keys = GetService<ISecurityKeysService>();
        IsProofVisible = userInfo.SignInMethod == DAL.Enums.SignInMethod.Password;
        BtRegisterKeyClicked = ReactiveCommand.CreateFromTask(ExecuteRegisterKeyAsync);
        BtRenameKeyClicked = ReactiveCommand.CreateFromTask(ExecuteRenameKeyAsync);
        BtRemoveKeyClicked = ReactiveCommand.CreateFromTask(ExecuteRemoveKeyAsync);
        BtRefreshKeysClicked = ReactiveCommand.CreateFromTask(LoadKeysAsync);

        Task.Run(Initialize);
        _ = LoadKeysAsync();

        ApiTokensVM = new GUIClient.ViewModels.ApiTokens.ApiTokenListViewModel(ClientServices.Interfaces.ApiTokenListMode.Own);
        _ = ApiTokensVM.InitializeAsync();
        
    }

    private void ExecuteLogout()
    {
        // Sign-out ends every agent lease and closes the agent server before the process goes (S55).
        GetService<GUIClient.Agents.AgentCoworkService>().SignOut();
        AuthenticationService.Logout();

        Environment.Exit(0);
    }
    
    public AuthenticatedUserInfo UserInfo
    {
        get => _userInfo;
        set => this.RaiseAndSetIfChanged(ref _userInfo, value);
    }
    
    private void Initialize()
    {
        var mutableConfigurationService = GetService<IMutableConfigurationService>();
        
        Url = mutableConfigurationService.GetConfigurationValue("Server")!;
        
        //Url = _userInfo.ServerUrl;
        HostData = ComputerInfo.GetComputerName() ;
        
        var systemService = GetService<ISystemService>();
        Version = systemService.GetClientAssemblyVersion();
    }
    
}