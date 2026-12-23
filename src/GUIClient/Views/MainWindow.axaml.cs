using GUIClient.Behaviors;
using GUIClient.Interfaces;
using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using ClientServices.Interfaces;
using GUIClient.Exceptions;
using GUIClient.Tools.ServerConnection;
using GUIClient.ViewModels;
using Microsoft.Extensions.Localization;
using Model.Configuration;
using MsBox.Avalonia;
using MsBox.Avalonia.Dto;
using MsBox.Avalonia.Enums;
using Serilog;
using Microsoft.Extensions.DependencyInjection;

namespace GUIClient.Views
{
    public partial class MainWindow : Window, IDimmableWindow
    {

        protected IStringLocalizer _localizer;
        public IStringLocalizer Localizer
        {
            get => _localizer;
            set => _localizer = value;
        }

        // A token that expires mid-session (e.g. across a machine sleep/hibernate) used to leave the
        // app stuck resending a rejected token with no way back short of quitting. This re-shows the
        // login dialog in place instead. Guarded because every REST service that gets a 401 calls
        // DiscardAuthenticationToken independently, so several can fire in a short burst.
        private bool _showingSessionExpiredLogin = false;

        public MainWindow()
        {
            var localizationService = GetService<ILocalizationService>();
            var logger = Log.Logger;
            var localizer = localizationService.GetLocalizer(typeof(ViewModelBase).Assembly);
            if (localizer == null)
            {
                logger.Error("Error getting localizer service");
                throw new DIException("Error getting localizer service");
            }
            _localizer = localizer;

            DataContext = new MainWindowViewModel();

            InitializeComponent();

            var authenticationService = GetService<IAuthenticationService>();
            authenticationService.SessionExpired += OnSessionExpired;
            Closed += (_, _) => authenticationService.SessionExpired -= OnSessionExpired;

            #if DEBUG
            #endif

        }

        private void OnSessionExpired(object? sender, EventArgs e)
        {
            Dispatcher.UIThread.Post(async () => await SignInAsync(tryStoredSession: false));
        }

        /// <summary>
        /// The one way into the application. Guarded by <see cref="_showingSessionExpiredLogin"/>: the enrolment screen's
        /// session ends on purpose when the key is confirmed, and that 401 must not open a second login on top of it.
        /// An account that must enrol a key (S60 D11, T440) sees only the enrolment screen, never the main window; when
        /// the screen ends the session, the user signs in again with the new key.
        /// </summary>
        private async Task SignInAsync(bool tryStoredSession)
        {
            if (_showingSessionExpiredLogin) return;
            _showingSessionExpiredLogin = true;
            try
            {
                var authenticationService = GetService<IAuthenticationService>();
                if (tryStoredSession && !authenticationService.IsAuthenticated)
                    await authenticationService.TryAuthenticateAsync();

                while (true)
                {
                    if (!authenticationService.IsAuthenticated)
                    {
                        var dialog = new LoginWindow();
                        await dialog.ShowDialog(this);
                        if (!authenticationService.IsAuthenticated) return;
                    }

                    if (authenticationService.AuthenticatedUserInfo?.MustEnrolSecurityKey != true) return;

                    var enrolment = new SecurityKeyEnrolmentWindow();
                    await enrolment.ShowDialog(this);

                    if (enrolment.Result == SecurityKeyEnrolmentResult.Released)
                    {
                        authenticationService.NotifyAuthenticationSucceeded();
                        return;
                    }

                    if (authenticationService.IsAuthenticated) await authenticationService.SignOutAsync();

                    if (enrolment.Result == SecurityKeyEnrolmentResult.SessionEnded)
                        await MessageBoxManager.GetMessageBoxStandard(new MessageBoxStandardParams
                        {
                            ContentTitle = Localizer["SecurityKeyEnrolmentTitle"],
                            ContentMessage = Localizer["SecurityKeyEnrolledSignInAgainMSG"],
                            Icon = MsBox.Avalonia.Enums.Icon.Info,
                            WindowStartupLocation = WindowStartupLocation.CenterOwner
                        }).ShowAsync();
                }
            }
            finally
            {
                _showingSessionExpiredLogin = false;
            }
        }
        
        public void InitializeComponent()
        {
            AvaloniaXamlLoader.Load(this);
        }

        /// <summary>Set once the user agreed to discard unsaved changes, so the second close is not asked again.</summary>
        private bool _closeConfirmed;

        /// <summary>
        /// S61 §6.2: closing the window with an unsaved dashboard customisation asks first. The close is cancelled,
        /// the question posted, and the window closed again only on "yes". An OS shutdown is never held up.
        /// </summary>
        protected override void OnClosing(WindowClosingEventArgs e)
        {
            base.OnClosing(e);
            if (e.Cancel || _closeConfirmed || e.CloseReason == WindowCloseReason.OSShutdown) return;
            if (DataContext is not MainWindowViewModel { HasUnsavedChanges: true } shell) return;

            e.Cancel = true;
            Dispatcher.UIThread.Post(async () =>
            {
                if (!await shell.CanCloseAsync()) return;
                _closeConfirmed = true;
                Close();
            });
        }

        protected override void OnOpened(EventArgs e)
        {
            base.OnOpened(e);

            // IX-7: the shell restores its size, position and maximised state across runs.
            WindowGeometryPersistence.Attach(this);
            
            if (OperatingSystem.IsWindows())
            {
                if (Environment.OSVersion.Version.Build >= 22000)
                {
                    TransparencyLevelHint = new[] { WindowTransparencyLevel.Mica };
                }
                else
                {
                    TransparencyLevelHint = new[] { WindowTransparencyLevel.AcrylicBlur };
                }
            }
            else if (OperatingSystem.IsMacOS())
            {
                TransparencyLevelHint = new[] { WindowTransparencyLevel.AcrylicBlur };
            }
            else
            {
                TransparencyLevelHint = new[] { WindowTransparencyLevel.None };
                var border = this.FindControl<ExperimentalAcrylicBorder>("AcrylicBorderCtrl");
                if (border != null)
                {
                    border.IsVisible = false;
                }
                Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#282928"));
            }
        }

        private async Task<bool> UpgradeCheck()
        {
            var systemsService = GetService<ISystemService>();
            if (await StartupUpgradeCheck.NeedsUpgradeAsync(systemsService))
            {
                // macOS on Intel is no longer released (T341), so there is nothing to upgrade to.
                // Starting the upgrade anyway ends in an exception out of this async void handler;
                // say so once instead and carry on with the client that is installed.
                if (!systemsService.IsCurrentPlatformSupported())
                {
                    Log.Warning("An upgrade is available but this client platform is no longer supported; skipping it");

                    var msgUnsupported = MessageBoxManager
                        .GetMessageBoxStandard(new MessageBoxStandardParams
                        {
                            ContentTitle = Localizer["Upgrade"],
                            ContentMessage = Localizer["UpgradeUnsupportedPlatformMSG"],
                            Icon = MsBox.Avalonia.Enums.Icon.Warning,
                            WindowStartupLocation = WindowStartupLocation.CenterOwner
                        });

                    await msgUnsupported.ShowAsync();
                    return false;
                }

                var msgUpgrade = MessageBoxManager
                    .GetMessageBoxStandard(   new MessageBoxStandardParams
                    {
                        ContentTitle = Localizer["Upgrade"],
                        ContentMessage = Localizer["UpgradeNeededMSG"]  ,
                        Icon = MsBox.Avalonia.Enums.Icon.Warning,
                        WindowStartupLocation = WindowStartupLocation.CenterOwner
                    });

                await msgUpgrade.ShowAsync();
                
                var dialog = new UpgradeWindow();
                dialog.DataContext = new UpgradeViewModel();
                
                _ = dialog.ShowDialog(this);
                
                ((UpgradeViewModel)dialog.DataContext).StartUpgrade();
                return true;
            }

            return false;
        }
        
        private async void LoadCheckAsync(object? sender, EventArgs eventArgs)
        {
            var upgrading = await UpgradeCheck();

            if (!upgrading)
            {
                var authenticationService = GetService<IAuthenticationService>();
                if (authenticationService.IsAuthenticated == false)
                    await SignInAsync(tryStoredSession: true);
            }

        } 
        
        private Grid OverlayGrid => this.FindControl<Grid>("OverlayGridCtrl")!;
        
        public void ShowOverlay() => OverlayGrid.ZIndex = 1000;

        public void HideOverlay() => OverlayGrid.ZIndex = -1;


        private static T GetService<T>()
        {
            var result = Program.ServiceProvider.GetService<T>();
            if (result == null) throw new Exception("Could not find service of class: " + typeof(T).Name);
            return result;
        } 
    }
}