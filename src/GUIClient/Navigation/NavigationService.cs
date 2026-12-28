using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using Avalonia.Controls;
using ClientServices.Interfaces;
using GUIClient.Models;
using GUIClient.Notifications;
using GUIClient.Tools;
using GUIClient.Tools.Navigation;
using GUIClient.Tools.Plugins;
using GUIClient.ViewModels;
using GUIClient.ViewModels.Plugins;
using GUIClient.Views.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Model.Plugins;
using Serilog;

namespace GUIClient.Navigation;

/// <inheritdoc cref="INavigationService" />
public sealed class NavigationService : INavigationService
{
    private readonly IMainWindowProvider _windowProvider;
    private readonly IServiceProvider? _services;

    /// <summary>
    /// The one live instance of each auxiliary window type. IX-1 requires auxiliary windows to be
    /// singletons; Reports and Notifications previously opened a fresh unparented window per click.
    /// </summary>
    private readonly Dictionary<Type, Window> _auxiliaryWindows = new();

    /// <summary>The one live instance of each plugin window (S79 D4.3), which are all the one type <see cref="PluginWindow"/>.</summary>
    private readonly Dictionary<PluginWindowKey, PluginWindow> _pluginWindows = new();

    /// <param name="services">Where the record navigation finds the user, the modules and the toasts; the app's by default.</param>
    public NavigationService(IMainWindowProvider windowProvider, IServiceProvider? services = null)
    {
        _windowProvider = windowProvider;
        _services = services;
    }

    private IServiceProvider Services => _services ?? Program.ServiceProvider;

    public void NavigateTo(AvaliableViews view) => _ = ShowAsync(view);

    /// <summary>False when the module being left kept its unsaved changes and the user stayed there (S61 §6.2).</summary>
    private Task<bool> ShowAsync(AvaliableViews view) =>
        _windowProvider.GetMainWindow().DataContext is MainWindowViewModel shell
            ? shell.NavigateToAsync(view)
            : Task.FromResult(true);

    public void NavigateTo(NavigationTarget target) => _ = NavigateToAsync(target);

    /// <summary>
    /// S40 §10.3: the navigation bar's rule decides (defence in depth behind the disabled button); the shell shows the
    /// module and the module — found through <see cref="SelectableModules"/>, never the visual tree (IX-7) — selects the
    /// record. Incidents behind face verification are refused: only the navigation bar runs that check.
    /// </summary>
    private async Task NavigateToAsync(NavigationTarget target)
    {
        try
        {
            var user = Services.GetRequiredService<IAuthenticationService>().AuthenticatedUserInfo;
            var faceId = target.View == AvaliableViews.Incidents &&
                         await Services.GetRequiredService<PluginManager>().IsFaceIdEnabledAsync();
            var toasts = Services.GetRequiredService<INotificationService>();
            switch (RecordNavigation.Decide(target, user, faceId))
            {
                case RecordNavigationDecision.NotAllowed:
                    Log.Warning("Refusing to open {View} record {Id}: the module is not allowed", target.View, target.RecordId);
                    toasts.Warning(string.Format(CultureInfo.CurrentCulture, ViewModelBase.Localizer[RecordNavigation.NotAllowedKey],
                        ViewModelBase.Localizer[ModuleAccess.NameKey(target.View)].Value));
                    return;
                case RecordNavigationDecision.RequiresFaceVerification:
                    toasts.Warning(ViewModelBase.Localizer[RecordNavigation.FaceVerificationKey]);
                    return;
            }

            if (!await ShowAsync(target.View)) return;
            if (Services.GetRequiredService<SelectableModules>().Find(target.View) is { } module)
                await module.SelectRecordAsync(target.RecordId, target.SubView);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not open {View} record {Id}", target.View, target.RecordId);
        }
    }

    public void ShowAuxiliaryWindow<TWindow>(Func<object> dataContextFactory)
        where TWindow : Window, new()
    {
        if (_auxiliaryWindows.TryGetValue(typeof(TWindow), out var existing))
        {
            existing.Activate();
            return;
        }

        var window = new TWindow { DataContext = dataContextFactory() };

        _auxiliaryWindows[typeof(TWindow)] = window;
        window.Closed += (_, _) => _auxiliaryWindows.Remove(typeof(TWindow));

        // Parented, so it stays with the shell and inherits its position on screen.
        window.Show(_windowProvider.GetMainWindow());
    }

    public void ShowPluginWindow(PluginWindowKey key, IReadOnlyDictionary<string, string>? parameters) =>
        _ = ShowPluginWindowAsync(key, parameters);

    private async Task ShowPluginWindowAsync(PluginWindowKey key, IReadOnlyDictionary<string, string>? parameters)
    {
        try
        {
            var definition = Services.GetRequiredService<PluginUiCatalog>().Find(key);
            var face = new FaceVerification(_windowProvider, Services.GetRequiredService<PluginManager>());
            switch (await PluginWindowAdmission.DecideAsync(definition, face.ConfirmAsync))
            {
                case PluginWindowAdmissionResult.NotOffered:
                    Log.Warning("Refusing to open plugin window {Window}: it is not offered to this user", key);
                    Services.GetRequiredService<INotificationService>().Warning(ViewModelBase.Localizer["PluginWindowNotOfferedMSG"]);
                    return;
                case PluginWindowAdmissionResult.FaceNotVerified:
                    return;
            }

            // Looked up only now: the verification may have taken a while, and a second click must not open a second window.
            if (_pluginWindows.TryGetValue(key, out var open))
            {
                open.Activate();
                if (open.DataContext is PluginWindowViewModel shown) await shown.ReopenAsync(parameters);
                return;
            }

            var window = new PluginWindow { DataContext = new PluginWindowViewModel(definition!, parameters) };
            _pluginWindows[key] = window;
            window.Closed += (_, _) => _pluginWindows.Remove(key);

            if (definition!.Presentation == PluginUiPresentation.Modal)
                await window.ShowDialog(_windowProvider.GetActiveWindow());
            else
                window.Show(_windowProvider.GetMainWindow());
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not open plugin window {Window}", key);
        }
    }

    public void ShowModalWindow<TWindow>(Func<object> dataContextFactory)
        where TWindow : Window, new()
    {
        var window = new TWindow
        {
            DataContext = dataContextFactory(),
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };

        window.ShowDialog(_windowProvider.GetActiveWindow());
    }
}
