using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using GUIClient.Helpers;
using GUIClient.Tools;
using GUIClient.Tools.ServerConnection;
using GUIClient.ViewModels;
using GUIClient.Views;
using ClientServices.Interfaces;
using LiveChartsCore;
using LiveChartsCore.Kernel;
using LiveChartsCore.SkiaSharpView;
using Microsoft.Extensions.Http;
using Model.Configuration;
using Model.Statistics;
using MsBox.Avalonia;
using MsBox.Avalonia.Dto;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
#if DEBUG
using InProcess.DevTools;
#endif

namespace GUIClient
{
    public partial class App : Application
    {
        private TrayIconManager? _trayIconManager;

        /// <summary>
        /// The macOS application menu (the one named after the app): only About and Quit. Setting
        /// <see cref="Application.Name"/> in App.axaml replaces Avalonia's default "Avalonia Application"
        /// title. Windows/Linux ignore this and use the in-window menu.
        /// </summary>
        private void BuildApplicationMenu(MainWindow window)
        {
            if (window.DataContext is not GUIClient.ViewModels.MainWindowViewModel vm) return;

            var about = new NativeMenuItem(vm.StrAbout);
            about.Click += (_, _) => vm.OnMenuAboutCommand();

            var quit = new NativeMenuItem(vm.StrExitMn);
            quit.Click += (_, _) => vm.OnMenuExitCommand();

            NativeMenu.SetMenu(this, new NativeMenu { about, new NativeMenuItemSeparator(), quit });
        }

        public override void Initialize()
        {
            AvaloniaXamlLoader.Load(this);
            ApplyThemeStrings();
            
            LiveCharts.Configure(config => 
                    config 
                        // registers SkiaSharp as the library backend
                        // REQUIRED unless you build your own
                        .AddSkiaSharp() 
                        
                        // adds the default supported types
                        // OPTIONAL but highly recommend
                        .AddDefaultMappers() 

                        // select a theme, default is Light
                        // OPTIONAL
                        .AddDarkTheme()
                        //.AddLightTheme() 

                        // finally register your own mappers
                        // you can learn more about mappers at:
                        /*.HasMap<RisksOnDay>((risks, point) =>
                        {
                            
                            point.Coordinate =   new Coordinate(risks.RisksCreated, risks.Day.Day);
                           
                        })*/
            );
            
            
        }

        /// <summary>
        /// Overrides Semi.Avalonia's built-in control strings (DatePicker placeholders, TextBox menu,
        /// …) with the client's own localization. Application.Resources is looked up before the
        /// theme's dictionaries, so these win over the theme's Locale. See <see cref="ThemeStrings"/>.
        /// </summary>
        private void ApplyThemeStrings()
        {
            var localizer = GetService<ILocalizationService>().GetLocalizer(typeof(App).Assembly);
            foreach (var (key, text) in ThemeStrings.Resolve(resxKey => localizer[resxKey].Value))
                Resources[key] = text;
        }

        public  override void OnFrameworkInitializationCompleted()
        {
            
            var mutableConfigurationService = GetService<IMutableConfigurationService>();
            mutableConfigurationService.Initialize();

            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                if (Program.DiagnosticsRequested)
                    ShowStartupDiagnostics(desktop);
                else if (mutableConfigurationService.GetConfigurationValue(ConnectionSettings.UrlKey) == null)
                    ShowFirstRun(desktop, mutableConfigurationService);
                else
                    // On the dispatcher, so the continuations come back to the UI thread.
                    Dispatcher.UIThread.Post(async () => await OpenWhenServerAnswersAsync(desktop));
            }
            
            //Environment.Exit(0);

           
            base.OnFrameworkInitializationCompleted();

#if DEBUG
            this.AttachDevTools(new DevToolsOptions()
            {
                EnableMcpServer = true,
                McpServer = new McpServerOptions()
                {
                    Host = "127.0.0.1",
                    Port = 43210,
                    Path = "/mcp",
                    EnableDomInspection = true,
                    EnableScreenshots = true,
                    EnableNavigation = true,
                    EnableEvents = true,
                    EnableStateMutation = true,
                    EnableMutationEvents = true,
                    EnableEditing = true,
                    EnableInput = true,
                    EnableSelection = true,
                    EnableValueInspection = true,
                    EnableWaiting = true,
                    EnableCommands = true,
                    EnableFileOutput = true
                }
            });
#endif
        }
        private static T GetService<T>()
        {
            var result = Program.ServiceProvider.GetService<T>();
            if (result == null) throw new Exception("Could not find service of class: " + typeof(T).Name);
            return result;
        }

        /// <summary>Server not configured yet: asks for its address, checks it and saves it.</summary>
        private void ShowFirstRun(IClassicDesktopStyleApplicationLifetime desktop,
            IMutableConfigurationService mutableConfigurationService)
        {
            // Size is declared in XAML only (IX-1) — the launcher no longer overrides it.
            var loadConfigurationWindow = new LoadConfigurationWindow();
            loadConfigurationWindow.Show();

            loadConfigurationWindow.Closed += async (sender, args) =>
            {
                if (loadConfigurationWindow.ServerUrl == "")
                {
                    Environment.Exit(0);
                }

                // Track 7 finding NR-2026-005: the step that decides which server the client will trust
                // validates its certificate like every other client call, and reports a certificate
                // failure as one (milestone 7.4.1). Both sources of the opt-in are read, as RestService
                // reads them: with the persisted store alone, a client facing a self-signed server could
                // never be configured by the setting an administrator deployed for it.
                var settings = ConnectionDiagnosticsLauncher.CurrentSettings() with { Url = loadConfigurationWindow.ServerUrl };

                if (!await ConnectionDiagnosticsLauncher.AnswersAsync(settings))
                {
                    // Nothing is saved: the diagnostics start from the address just typed.
                    ShowStartupDiagnostics(desktop, loadConfigurationWindow.ServerUrl);
                    return;
                }

                mutableConfigurationService.SetConfigurationValue(ConnectionSettings.UrlKey, loadConfigurationWindow.ServerUrl);

                var msgError = MessageBoxManager.GetMessageBoxStandard(
                    new MessageBoxStandardParams
                    {
                        ContentTitle = "INFO",
                        ContentMessage = "Please restart the application",
                        Icon = MsBox.Avalonia.Enums.Icon.Info,
                        WindowStartupLocation = WindowStartupLocation.CenterOwner
                    });

                await msgError.ShowAsync();

                Environment.Exit(0);
            };
        }

        /// <summary>
        /// Asks the server for a sign of life before opening the main window, which can do nothing without it. When it does
        /// not answer in <see cref="ConnectionDiagnostics.ProbeTimeout"/>, the diagnostics open in its place (T700).
        /// </summary>
        private async Task OpenWhenServerAnswersAsync(IClassicDesktopStyleApplicationLifetime desktop)
        {
            var answers = true;
            try
            {
                answers = await ConnectionDiagnosticsLauncher.AnswersAsync(ConnectionDiagnosticsLauncher.CurrentSettings());
            }
            catch (Exception ex)
            {
                // A probe that breaks must not keep the client from starting; the login explains a failure too.
                Log.Error(ex, "Could not check the server before opening the main window");
            }

            if (answers) OpenMainWindow(desktop);
            else ShowStartupDiagnostics(desktop);
        }

        /// <summary>
        /// The diagnostics in the main window's place. No server call was made yet, so what the user saves here applies as
        /// soon as the main window opens, without a restart.
        /// </summary>
        private void ShowStartupDiagnostics(IClassicDesktopStyleApplicationLifetime desktop, string? candidateUrl = null)
        {
            var window = new ConnectionDiagnosticsWindow
            {
                DataContext = new ConnectionDiagnosticsViewModel(ConnectionDiagnosticsMode.Startup, candidateUrl)
            };

            window.Closed += (_, _) =>
            {
                if (window.ContinueRequested) OpenMainWindow(desktop);
                else Environment.Exit(0);
            };
            window.Show();
        }

        private void OpenMainWindow(IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Before the first request: a session or registration saved for another server must not reach this one.
            if (ServerBoundState.Reconcile(GetService<IMutableConfigurationService>()))
                Log.Information("The server address changed: the session and registration saved for the previous one were dropped");

            // Size is declared in MainWindow.axaml and then restored from the persisted
            // geometry (IX-1/IX-7); the launcher no longer forces it.
            var mainWindow = new MainWindow();
            desktop.MainWindow = mainWindow;
            BuildApplicationMenu(mainWindow);

            // System-tray integration (Windows tray / macOS menu-bar extra) with
            // a quick-status preview and minimise-to-tray on Windows.
            _trayIconManager = new TrayIconManager(this, desktop.MainWindow);
            _trayIconManager.Initialize();
            desktop.Exit += (_, _) => _trayIconManager?.Dispose();

            // Every sign-in and every expired session clears the process-wide read caches, so nothing one user
            // read is served to the next (M62 security review; the agent tools and the GUI alike).
            GetService<ClientServices.Services.SessionCacheReset>().Attach(GetService<IAuthenticationService>());

            // Agent co-work (Track 11): starts with the session when enabled; leases end on exit.
            var agents = GetService<GUIClient.Agents.AgentCoworkService>();
            agents.Attach();
            desktop.Exit += (_, _) => agents.Exit();

            // The lifetime only shows a main window that was set before it started.
            mainWindow.Show();
        }
    }
}
