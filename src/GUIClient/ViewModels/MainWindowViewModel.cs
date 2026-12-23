using GUIClient.Tools;
using System.Threading.Tasks;
using GUIClient.ViewModels.Dialogs.Results;
using GUIClient.ViewModels.Dialogs.Parameters;
using GUIClient.ViewModels.Dialogs;
using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using ClientServices.Interfaces;
using GUIClient.Helpers;
using GUIClient.Models;
using GUIClient.Views;
using Model.Configuration;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;
using System.Reactive;
using DAL.Entities;
using Serilog;
using Microsoft.Extensions.DependencyInjection;

namespace GUIClient.ViewModels
{
    public class MainWindowViewModel : ViewModelBase
    {

        #region FIELDS

        private bool _viewDashboardIsVisible = true;
        private bool _hostsIsVisible = false;
        private bool _assessmentIsVisible = false;
        private bool _riskIsVisible = false;
        private bool _entitiesIsVisible = false;
        private bool _vulnerabilitiesIsVisible = false;

        #endregion

        #region LANGUAGE
        public string StrTitle => Localizer["NetRiskApplication"];


        public string StrApplicationMn { get; }
        public string StrExitMn { get; }
        public string StrAbout { get; } = Localizer["About"];
        public string StrAgentsMn { get; } = Localizer["AgentsMenu"];
        public string StrToolsMn { get; } = Localizer["ToolsMenu"];
        public string StrToolsConnectAgentMn { get; } = Localizer["ToolsConnectAgentMenu"];
        public string StrToolsConnectionMn { get; } = Localizer["ConnDiagMenu"];
        public string StrDebug { get; } = Localizer["Debug"];

        #endregion

        #region PROPERTIES

        /// <summary>The shell window, from the window provider (IX-7).</summary>
        private MainWindow? ParentWindow =>
            GetService<IMainWindowProvider>().GetMainWindow() as MainWindow;
        
         public bool ViewDashboardIsVisible
        {
            get => _viewDashboardIsVisible;
            set => this.RaiseAndSetIfChanged(ref _viewDashboardIsVisible, value);
        }

        private bool _riskOverviewIsVisible;

        /// <summary>The Cyber Risk Overview (S40 §10.2, M54).</summary>
        public bool RiskOverviewIsVisible
        {
            get => _riskOverviewIsVisible;
            set => this.RaiseAndSetIfChanged(ref _riskOverviewIsVisible, value);
        }

        private GUIClient.ViewModels.RiskOverview.RiskOverviewViewModel? _riskOverviewViewModel;

        /// <summary>
        /// Created on first navigation, not at start-up: its first load reads the index API, which only
        /// <c>risk_index_view</c> holders may call. There is no refresh timer — the snapshot changes once a day (§10.2).
        /// </summary>
        public GUIClient.ViewModels.RiskOverview.RiskOverviewViewModel? RiskOverviewViewModel
        {
            get => _riskOverviewViewModel;
            set => this.RaiseAndSetIfChanged(ref _riskOverviewViewModel, value);
        }

        public bool HostsIsVisible
        {
            get => _hostsIsVisible;
            set => this.RaiseAndSetIfChanged(ref _hostsIsVisible, value);
        }
        
        public bool AssessmentIsVisible
        {
            get => _assessmentIsVisible;
            set => this.RaiseAndSetIfChanged(ref _assessmentIsVisible, value);
        }
        
        public bool RiskIsVisible
        {
            get => _riskIsVisible;
            set => this.RaiseAndSetIfChanged(ref _riskIsVisible, value);
        }
        
        public bool EntitiesIsVisible
        {
            get => _entitiesIsVisible;
            set => this.RaiseAndSetIfChanged(ref _entitiesIsVisible, value);
        }
        
        public bool VulnerabilitiesIsVisible
        {
            get => _vulnerabilitiesIsVisible;
            set => this.RaiseAndSetIfChanged(ref _vulnerabilitiesIsVisible, value);
        }

        private bool _incidentsIsVisble;
        
        public bool IncidentsIsVisble
        {
            get => _incidentsIsVisble;
            set => this.RaiseAndSetIfChanged(ref _incidentsIsVisble, value);
        }
        
        private Thickness _appMenuMargin;
        public Thickness AppMenuMargin
        {
            get => _appMenuMargin;
            set => this.RaiseAndSetIfChanged(ref _appMenuMargin, value);
        }

        /// <summary>True when running under Apple Darwin – the in-window menu is then
        /// suppressed in favour of the macOS global menu bar (see MainWindow.axaml NativeMenu).</summary>
        public bool IsMacOS => PlatformInfo.IsMacOS;

        /// <summary>True on every platform except macOS – drives the in-window <c>Menu</c> visibility.</summary>
        public bool IsNotMacOS => PlatformInfo.IsNotMacOS;

        /// <summary>
        /// Navigation-bar inset. On macOS the in-window menu is hidden and its row collapses,
        /// so the navigation bar rises to the top of the title bar; we inset its left edge to
        /// clear the native traffic-light window controls (which Darwin renders top-left).
        /// </summary>
        public Thickness NavBarMargin => PlatformInfo.IsMacOS
            ? new Thickness(80, 2, 0, 2)
            : new Thickness(0, 2, 0, 2);
        
        private DeviceViewModel _deviceViewModel = 
            new DeviceViewModel();

        public DeviceViewModel DeviceViewModel
        {
            get => _deviceViewModel;
            set =>  this.RaiseAndSetIfChanged(ref _deviceViewModel, value);
        }

        // VulnerabilitiesView owns its own VulnerabilitiesViewModel (see its constructor), so the
        // shell deliberately holds no reference: a second instance here would subscribe to
        // AuthenticationSucceeded again and duplicate every load.

        private IncidentsViewModel? _incidentsViewModel;
        public IncidentsViewModel? IncidentsViewModel
        {
            get => _incidentsViewModel;
            set => this.RaiseAndSetIfChanged(ref _incidentsViewModel, value);
        }
        
        private bool _isDebug = false;
        
        public bool IsDebug
        {
            get => _isDebug;
            set => this.RaiseAndSetIfChanged(ref _isDebug, value);
        }
        

        #endregion

        #region BUTTONS

        public ReactiveCommand<String, RxVoid> BtDebugWindowClicked { get; }

        /// <summary>Global <c>Ctrl+P</c> hot-key: opens the reporting/export surface.</summary>
        public ReactiveCommand<RxVoid, RxVoid> HotKeyOpenReportsCommand { get; }

        #endregion
       
        #region CONSTRUCTOR
        public MainWindowViewModel()
        {
            
            StrApplicationMn = Localizer["ApplicationMN"];
            StrExitMn = Localizer["ExitMN"];

            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                AppMenuMargin = new Thickness(60, 0, 0, 0);
            }
            else
            {
                AppMenuMargin = new Thickness(0, 0, 0, 0);
            }
            
            #if DEBUG
            IsDebug = true;
            #endif
            
            BtDebugWindowClicked = ReactiveCommand.CreateFromTask<String>(ExecuteDebugCommandAsync);
            HotKeyOpenReportsCommand = ReactiveCommand.Create(ExecuteOpenReports);

        }
        #endregion
        
        #region METHODS
        public void OnMenuExitCommand() => _ = ExitAsync();

        /// <summary>File → Exit: a module with unsaved changes asks first (S61 §6.2); "no" keeps the application open.</summary>
        private async Task ExitAsync()
        {
            if (!await CanCloseAsync()) return;
            GetService<GUIClient.Agents.AgentCoworkService>().Exit();
            Environment.Exit(0);
        }

        /// <summary>Whether the application may close: every module holding unsaved changes is asked first (T455).</summary>
        public async Task<bool> CanCloseAsync()
        {
            try
            {
                return LeaveGuards is not { } guards || await guards.CanCloseAsync();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Could not ask whether to discard unsaved changes before closing");
                return false;
            }
        }

        /// <summary>Whether a module holds changes a close would discard.</summary>
        public bool HasUnsavedChanges => LeaveGuards?.HasUnsavedChanges == true;

        /// <summary>A host without the registry (design time, a test container) has no module to ask.</summary>
        private static GUIClient.Navigation.ModuleLeaveGuards? LeaveGuards =>
            Program.ServiceProvider?.GetService<GUIClient.Navigation.ModuleLeaveGuards>();

        /// <summary>The Agents window (Track 11, T347): the agent server switch, registrations and leases.</summary>
        public void OnMenuAgentsCommand()
        {
            GetService<GUIClient.Navigation.INavigationService>()
                .ShowAuxiliaryWindow<GUIClient.Views.Agents.AgentsWindow>(() => new GUIClient.ViewModels.Agents.AgentsViewModel());
        }
        
        /// <summary>
        /// Tools → connect Claude (Code and Desktop), GitHub Copilot and Codex/ChatGPT to the NetRisk MCP server: opens the
        /// "Connect an agent" window (M65), which previews and writes the merge-only <c>netrisk</c> entry in each client's file.
        /// </summary>
        public void OnMenuConnectAgentCommand()
        {
            GetService<GUIClient.Navigation.INavigationService>()
                .ShowAuxiliaryWindow<GUIClient.Views.Agents.AgentConnectWindow>(() => new GUIClient.ViewModels.Agents.AgentConnectViewModel());
        }

        /// <summary>Tools → Connection diagnostics (T700): the same window an unreachable server opens by itself.</summary>
        public void OnMenuConnectionDiagnosticsCommand()
        {
            GetService<GUIClient.Tools.ServerConnection.IConnectionDiagnosticsOpener>().Open();
        }

        private void ExecuteOpenReports()
        {
            var parent = ParentWindow;
            if (parent == null) return;

            var repoWin = new ReportsWindow()
            {
                DataContext = new ReportsViewModel(),
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            repoWin.Show(parent);
        }

        public void OnMenuAboutCommand()
        {
            ServerConfiguration configuration = GetService<ServerConfiguration>();
            
            var dialog = new AboutWindow()
            {
                DataContext = new AboutWindowViewModel(configuration),
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            dialog.ShowDialog( ParentWindow! );
        }
        
        private async Task ExecuteDebugCommandAsync(string command)
        {
            switch (command)
            {
                case "IRP-Create":

                    var risk = new Risk()
                    {
                        Id = 0,
                        Subject = "Debug Risk"
                    };

                    await _dialogService.ShowDialogAsync<IrpDialogResult, IrpDialogParameter>(
                        nameof(IncidentResponsePlanViewModel),
                        new IrpDialogParameter
                        {
                            Operation = OperationType.Create,
                            RelatedRisk = risk,
                            TestOnly = true
                        });

                    break;

                case "IRP-Task-Create":

                    var plan = new IncidentResponsePlan()
                    {
                        Id = 99,
                        Name = "Debug IRP"
                    };

                    await _dialogService.ShowDialogAsync<IrpTaskDialogResult, IrpTaskDialogParameter>(
                        nameof(IncidentResponsePlanTaskViewModel),
                        new IrpTaskDialogParameter
                        {
                            Operation = OperationType.Create,
                            Plan = plan
                        });

                    break;

                default:
                    Log.Warning("Unknown command clicked: {command}", command);
                    break;
            }
        }


        private IDialogService _dialogService => GetService<IDialogService>();

        /// <summary>The module on screen: the one a switch leaves, and so the one asked about unsaved changes.</summary>
        private AvaliableViews _currentView = AvaliableViews.Dashboard;

        public void NavigateTo(AvaliableViews view) => _ = NavigateToAsync(view);

        /// <summary>
        /// Shows <paramref name="view"/> once the module being left agrees to discard its unsaved changes (S61 §6.2);
        /// false when the user chose to stay. With nothing unsaved it completes at once, as before T455.
        /// </summary>
        public async Task<bool> NavigateToAsync(AvaliableViews view)
        {
            try
            {
                if (LeaveGuards is { } guards && !await guards.CanLeaveAsync(_currentView, view)) return false;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Could not ask whether to discard unsaved changes before leaving {View}", _currentView);
                return false;
            }

            Show(view);
            return true;
        }

        private void Show(AvaliableViews view)
        {
            HideAllViews();
            _currentView = view;
            switch (view)
            {
                case AvaliableViews.Dashboard:
                    ViewDashboardIsVisible = true;
                    break;
                case AvaliableViews.Devices:
                    HostsIsVisible = true;
                    break;
                case AvaliableViews.Assessment:
                    AssessmentIsVisible = true;
                    break;
                case AvaliableViews.Risk:
                    RiskIsVisible = true;
                    break;
                case AvaliableViews.Entities:
                    EntitiesIsVisible = true;
                    break;
                case AvaliableViews.Incidents:
                    if(IncidentsViewModel == null)
                    {
                        IncidentsViewModel = new IncidentsViewModel(ParentWindow!);
                    }
                    IncidentsIsVisble = true;
                    break;
                case AvaliableViews.Vulnerabilities:
                    VulnerabilitiesIsVisible = true;
                    break;
                case AvaliableViews.RiskOverview:
                    // Defence in depth behind the disabled navigation button: the API refuses anyway.
                    if (!GUIClient.Tools.RiskIndex.RiskIndexAccess.CanView(AuthenticationService.AuthenticatedUserInfo))
                    {
                        Log.Warning("Refusing to open the Cyber Risk Overview without risk_index_view");
                        ViewDashboardIsVisible = true;
                        _currentView = AvaliableViews.Dashboard;
                        break;
                    }

                    if (RiskOverviewViewModel is null)
                    {
                        RiskOverviewViewModel = new GUIClient.ViewModels.RiskOverview.RiskOverviewViewModel();
                        _ = RiskOverviewViewModel.InitializeAsync();
                    }

                    RiskOverviewIsVisible = true;
                    break;
            }
        }

        private void HideAllViews()
        {
            ViewDashboardIsVisible = false;
            HostsIsVisible = false;
            AssessmentIsVisible = false;
            RiskIsVisible = false;
            EntitiesIsVisible = false;
            VulnerabilitiesIsVisible = false;
            IncidentsIsVisble = false;
            RiskOverviewIsVisible = false;
        }

        #endregion
        
    }
}