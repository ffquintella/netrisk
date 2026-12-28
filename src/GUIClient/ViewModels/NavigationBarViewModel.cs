using GUIClient.Navigation;
using System;
using System.Collections.ObjectModel;
using System.Reactive;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using ClientServices.Interfaces;
using GUIClient.Views;
using GUIClient.Models;
using GUIClient.Tools;
using GUIClient.Tools.Navigation;
using GUIClient.Tools.Plugins;
using Microsoft.AspNetCore.Authentication;
using Model.Authentication;
using Model.Configuration;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.ViewModels;

public class NavigationBarViewModel: ViewModelBase
{

    #region LANGUAGE

    public string StrDashboard { get; set; }
    public string StrRiskOverview => Localizer["NavRiskOverview"];
    public string StrAssessment { get; set; }
    public string StrEntities { get; set; }
    public string StrRisks { get; set; }
    public string StrUsers { get; set; }
    public string StrDevices { get; set; }
    public string StrAdministration { get; set; }

    private INavigationService Navigation { get; } = GetService<INavigationService>();
    private IMainWindowProvider MainWindowProvider { get; } = GetService<IMainWindowProvider>();
    public string StrReports { get; set; }
    public string StrVulnerabilities { get; set; }
    
    public string StrIncidents => Localizer["Incidents"];
    public string StrTrack9Workspace => Localizer["Track9Workspace"];
    public bool CanOpenTrack9 => IsEnabled && GUIClient.Tools.Track9.Track9WorkspaceAccess.CanOpen(AuthenticationService.AuthenticatedUserInfo);
    public ReactiveCommand<RxVoid, RxVoid> BtTrack9Clicked { get; }

    public string StrNotifications => Localizer["Notifications"];
    public string StrPlugins => Localizer["Plugins"];


    #endregion
    
    #region FIELDS
    
    private ServerConfiguration _configuration;
    private bool _isEnabled = false;
    private bool _isAdmin = false;
    private bool _hasAssessmentPermission = false;
    private bool _hasEntitiesPermission = false;
    private bool _hasRiskPermission = false;
    private bool _hasHostsPermission = false;
    private bool _hasReportsPermission = false;
    private bool _hasRiskIndexViewPermission = false;
    private bool _hasVulnerabilitiesPermission = false;
    private bool _hasIncidentsPermission = false;
    private string? _loggedUser;
    private Timer? timer;
    private Timer? _pluginTimer;
    private CancellationTokenSource _cts = new CancellationTokenSource();
    
    #endregion

    #region PROPERTIES

    public Thickness NameMargin {
        get
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                return new Thickness(5, 0, 0, 0);
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
                return new Thickness(5, 0, 0, 0);
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                return new Thickness(5, 4, 0, 0);
            
            return new Thickness(5, 4, 0, 0);
        }
    }

    
    public Boolean IsAdmin
    {
        get
        {
            if (_isEnabled) return _isAdmin;
            return false;
        }
        set => this.RaiseAndSetIfChanged(ref _isAdmin, value);
    }
    public Boolean IsEnabled
    {
        get => _isEnabled;
        set
        {
            this.RaiseAndSetIfChanged(ref _isEnabled, value);
            this.RaisePropertyChanged(nameof(HasVulnerabilitiesPermission));
            this.RaisePropertyChanged(nameof(HasIncidentsPermission));
        }
    }

    public Boolean HasAssessmentPermission
    {
        get
        {
            if (!_isEnabled) return false;
            return _hasAssessmentPermission;
        }
        set => this.RaiseAndSetIfChanged(ref _hasAssessmentPermission, value);
    }
    public Boolean HasEntitiesPermission
    {
        get
        {
            if (!_isEnabled) return false;
            return _hasEntitiesPermission;
        }
        set => this.RaiseAndSetIfChanged(ref _hasEntitiesPermission, value);
    }
    public Boolean HasRiskPermission
    {
        get
        {
            if (!_isEnabled) return false;
            return _hasRiskPermission;
        }
        set => this.RaiseAndSetIfChanged(ref _hasRiskPermission, value);
    }
    
    public Boolean HasHostsPermission
    {
        get
        {
            if (!_isEnabled) return false;
            return _hasHostsPermission;
        }
        set => this.RaiseAndSetIfChanged(ref _hasHostsPermission, value);
    }
    
    private ObservableCollection<string> _userPermissions = new();
    public ObservableCollection<string> UserPermissions
    {
        get => _userPermissions;
        set => this.RaiseAndSetIfChanged(ref _userPermissions, value);
    }
    
    public Boolean HasReportsPermission
    {
        get
        {
            if (!_isEnabled) return false;
            return _hasReportsPermission;
        }
        set => this.RaiseAndSetIfChanged(ref _hasReportsPermission, value);
    }
    
    /// <summary>
    /// The Cyber Risk Overview's button (S40 §10.2, §5.13): <c>risk_index_view</c> or the administrator claim, the
    /// mirror of the API's policy (<see cref="GUIClient.Tools.RiskIndex.RiskIndexAccess"/>). Disabled, never hidden.
    /// </summary>
    public Boolean HasRiskIndexViewPermission
    {
        get
        {
            if (!_isEnabled) return false;
            return _hasRiskIndexViewPermission;
        }
        set => this.RaiseAndSetIfChanged(ref _hasRiskIndexViewPermission, value);
    }

    private bool _canOpenAdministration;

    /// <summary>
    /// The Administration button (S40 §6.0): an administrator, or a holder of <c>risk_index_configure</c>,
    /// <c>risk_index_approve</c> or <c>entity_risk_context</c>, who reaches only the Risk index pane.
    /// </summary>
    public bool CanOpenAdministration
    {
        get => _isEnabled && _canOpenAdministration;
        set => this.RaiseAndSetIfChanged(ref _canOpenAdministration, value);
    }

    /// <summary>The Vulnerabilities button: <see cref="ModuleAccess"/>, as the record navigation reads it (S40 §10.3).</summary>
    public Boolean HasVulnerabilitiesPermission
    {
        get => _isEnabled && _hasVulnerabilitiesPermission;
        set => this.RaiseAndSetIfChanged(ref _hasVulnerabilitiesPermission, value);
    }

    /// <summary>The Incidents button: <see cref="ModuleAccess"/>, as the record navigation reads it (S40 §10.3).</summary>
    public Boolean HasIncidentsPermission
    {
        get => _isEnabled && _hasIncidentsPermission;
        set => this.RaiseAndSetIfChanged(ref _hasIncidentsPermission, value);
    }

    private AuthenticatedUserInfo? _authenticatedUserInfo;

    public AuthenticatedUserInfo? AuthenticatedUserInfo
    {
        get => _authenticatedUserInfo;
        set => this.RaiseAndSetIfChanged(ref _authenticatedUserInfo, value);
    }
    
    public String? LoggedUser
    {
        get => _loggedUser;
        set => this.RaiseAndSetIfChanged(ref _loggedUser, value);
    }
    
    private int _notificationCount = 0;
    
    public int NotificationCount
    {
        get => _notificationCount;
        set => this.RaiseAndSetIfChanged(ref _notificationCount, value);
    }
    
    private bool _hasUnreadNotifications = false;
    public bool HasUnreadNotifications
    {
        get => _hasUnreadNotifications;
        set => this.RaiseAndSetIfChanged(ref _hasUnreadNotifications, value);
    }

    /// <summary>The items of the plugins this user is offered (S79 D4.3), after the built-in module buttons.</summary>
    public ObservableCollection<PluginNavItemViewModel> PluginNavItems { get; } = new();

    public bool HasPluginNavItems => PluginNavItems.Count > 0;

    /// <summary>Whether the plugin items are one menu instead of one button each.</summary>
    public bool HasPluginNavOverflow => PluginNavItemsBuilder.Overflows(PluginNavItems);

    public bool HasPluginNavButtons => HasPluginNavItems && !HasPluginNavOverflow;
    
    
    #endregion
    
    #region COMMANDS
    
    public ReactiveCommand<RxVoid, RxVoid> BtDashboardClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtRiskOverviewClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtAdministrationClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtDeviceClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtAssessmentClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtRiskClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtAccountClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtEntitiesClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtReportsClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtVulnerabilityClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtNotificationsClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtIncidentsClicked { get; }

    
    #endregion
    
    #region SERVICES

    private IMessagesService MessagesService { get; } = GetService<IMessagesService>();
    private PluginManager PluginManager { get; } = GetService<PluginManager>();
    private PluginUiCatalog PluginUiCatalog { get; } = GetService<PluginUiCatalog>();
    
    #endregion
    
    #region CONSTRUCTOR
    public NavigationBarViewModel(
        ServerConfiguration configuration)
    {
        
        StrDashboard = Localizer["Dashboard"];
        StrAssessment = Localizer["Assessment"];
        StrEntities = Localizer["Entities"];
        StrRisks = Localizer["Risks"];
        StrUsers = Localizer["Users"];
        StrDevices = Localizer["Devices"];
        StrAdministration = Localizer["Administration"];
        StrReports = Localizer["Reports"];
        StrVulnerabilities = Localizer["Vulnerabilities"];
        
        _configuration = configuration;

        AuthenticationService.AuthenticationSucceeded += (obj, args) =>
        {
            Initialize();
            UserPermissions = new ObservableCollection<string>(AuthenticationService.AuthenticatedUserInfo!.UserPermissions!);
        };
        
        BtDashboardClicked = ReactiveCommand.Create(ExecuteOpenDashboard);
        BtRiskOverviewClicked = ReactiveCommand.Create(ExecuteOpenRiskOverview);
        BtAdministrationClicked = ReactiveCommand.Create(ExecuteOpenAdministration);
        BtDeviceClicked = ReactiveCommand.Create(ExecuteOpenDevice);
        BtAssessmentClicked = ReactiveCommand.Create(ExecuteOpenAssessment);
        BtRiskClicked = ReactiveCommand.Create(ExecuteOpenRisk);
        BtAccountClicked = ReactiveCommand.Create(ExecuteOpenAccount);
        BtEntitiesClicked = ReactiveCommand.Create(ExecuteOpenEntities);
        BtReportsClicked = ReactiveCommand.Create(ExecuteOpenReports);
        BtTrack9Clicked = ReactiveCommand.Create(() =>
        {
            if (CanOpenTrack9) Navigation.ShowAuxiliaryWindow<Track9WorkspaceWindow>(() => new Track9WorkspaceViewModel());
        });
        BtVulnerabilityClicked = ReactiveCommand.Create(ExecuteOpenVulnerability);
        BtNotificationsClicked = ReactiveCommand.Create(ExecuteOpenNotification);
        BtIncidentsClicked = ReactiveCommand.CreateFromTask(ExecuteOpenIncidentsAsync);

        BtIncidentsClicked.ThrownExceptions.Subscribe(ex =>
        {
            Logger.Error(ex, "Error while opening incidents flow.");
        });

        PluginUiCatalog.Changed += OnPluginUiChanged;
    }
    
    #endregion

    #region METHODS

    public void Initialize()
    {
        UpdateAuthenticationStatus();
        timer = new Timer(UpdateNotifications, null, 0, 10000); // 10 seconds

        _ = PluginUiCatalog.StartSessionAsync();
        _pluginTimer?.Dispose();
        _pluginTimer = new Timer(_ => _ = PluginUiCatalog.RefreshAsync(), null, PluginUiCatalog.RefreshEvery,
            PluginUiCatalog.RefreshEvery);
    }

    private void OnPluginUiChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        PluginNavItems.Clear();
        foreach (var item in PluginNavItemsBuilder.Build(PluginUiCatalog.Current, Localizer["PluginNavTooltip"],
                     key => ReactiveCommand.Create(() => Navigation.ShowPluginWindow(key, null))))
            PluginNavItems.Add(item);

        this.RaisePropertyChanged(nameof(HasPluginNavItems));
        this.RaisePropertyChanged(nameof(HasPluginNavOverflow));
        this.RaisePropertyChanged(nameof(HasPluginNavButtons));
    });
    
    public async void UpdateAuthenticationStatus()
    {
        try
        {
            AuthenticatedUserInfo = AuthenticationService.AuthenticatedUserInfo;
            IsEnabled = true;
            if (AuthenticationService!.AuthenticatedUserInfo == null) await AuthenticationService.GetAuthenticatedUserInfoAsync();
            this.RaisePropertyChanged(nameof(CanOpenTrack9));
            LoggedUser = AuthenticationService!.AuthenticatedUserInfo!.UserName!;
            //if (AuthenticationService.AuthenticatedUserInfo.UserRole == "Administrator") IsAdmin = true;
            var user = AuthenticationService.AuthenticatedUserInfo;
            if (user.IsAdmin) IsAdmin = true;
            // Every module button reads ModuleAccess, the rule the record navigation also applies (S40 §10.3).
            HasAssessmentPermission = ModuleAccess.CanOpen(AvaliableViews.Assessment, user);
            HasRiskPermission = ModuleAccess.CanOpen(AvaliableViews.Risk, user);
            HasEntitiesPermission = ModuleAccess.CanOpen(AvaliableViews.Entities, user);
            HasHostsPermission = ModuleAccess.CanOpen(AvaliableViews.Devices, user);
            HasVulnerabilitiesPermission = ModuleAccess.CanOpen(AvaliableViews.Vulnerabilities, user);
            HasIncidentsPermission = ModuleAccess.CanOpen(AvaliableViews.Incidents, user);
            HasRiskIndexViewPermission = ModuleAccess.CanOpen(AvaliableViews.RiskOverview, user);
            CanOpenAdministration = user.IsAdmin ||
                GUIClient.Tools.RiskIndex.RiskIndexAdminAccess.CanOpenAdministration(
                    GUIClient.Tools.RiskIndex.RiskIndexAdminRights.From(user));
            if (user.UserPermissions!.Contains("reports") || IsAdmin) HasReportsPermission = true;
        }
        catch (Exception ex)
        {
            Logger.Error("UpdateAuthenticationStatus failed: {Message}", ex.Message);
        }
    }

    private async void UpdateNotifications(object? state)
    {
        if (_cts.IsCancellationRequested) return;
        try
        {
            NotificationCount = await MessagesService.GetCountAsync();
            HasUnreadNotifications = await MessagesService.HasUnreadMessages();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Logger.Warning("UpdateNotifications failed: {Message}", ex.Message);
        }
    }

    public override void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
        timer?.Dispose();
        timer = null;
        PluginUiCatalog.Changed -= OnPluginUiChanged;
        _pluginTimer?.Dispose();
        _pluginTimer = null;
        base.Dispose();
    }
    

    // IX-1: Notifications, Reports and Administration are auxiliary windows — modeless,
    // parented to the shell, and singletons. They previously opened a fresh unparented window
    // per click (Notifications, Reports) or blocked the whole shell modally (Administration).

    public void ExecuteOpenNotification() =>
        Navigation.ShowAuxiliaryWindow<NotificationsWindow>(() => new NotificationsViewModel());

    public void ExecuteOpenReports() =>
        Navigation.ShowAuxiliaryWindow<ReportsWindow>(() => new ReportsViewModel());

    public void ExecuteOpenAdministration() =>
        Navigation.ShowAuxiliaryWindow<AdminWindow>(() => new AdminViewModel());

    public void ExecuteOpenAccount() =>
        Navigation.ShowModalWindow<UserInfo>(() =>
            new UserInfoViewModel(AuthenticationService.AuthenticatedUserInfo!));

    public void ExecuteOpenVulnerability() => Navigation.NavigateTo(AvaliableViews.Vulnerabilities);
    
    
    public void ExecuteOpenDevice() => Navigation.NavigateTo(AvaliableViews.Devices);

    public void ExecuteOpenEntities() => Navigation.NavigateTo(AvaliableViews.Entities);

    public void ExecuteOpenDashboard() => Navigation.NavigateTo(AvaliableViews.Dashboard);

    /// <summary>The Cyber Risk Overview (S40 §10.2), gated by <see cref="HasRiskIndexViewPermission"/>.</summary>
    public void ExecuteOpenRiskOverview()
    {
        if (HasRiskIndexViewPermission) Navigation.NavigateTo(AvaliableViews.RiskOverview);
    }

    public void ExecuteOpenAssessment() => Navigation.NavigateTo(AvaliableViews.Assessment);

    public void ExecuteOpenRisk() => Navigation.NavigateTo(AvaliableViews.Risk);

    public async Task ExecuteOpenIncidentsAsync()
    {
        if (!await new FaceVerification(MainWindowProvider, PluginManager).ConfirmAsync()) return;

        Navigation.NavigateTo(AvaliableViews.Incidents);
    }

    #endregion
}