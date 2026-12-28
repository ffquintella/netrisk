using System.Collections.Generic;
using Avalonia.Controls;
using GUIClient.Models;
using GUIClient.Tools.Plugins;

namespace GUIClient.Navigation;

/// <summary>
/// The single route into the shell's view stack and its auxiliary windows (IX-7).
///
/// Before this, view-models navigated by casting a <c>Window</c> handed to them through a
/// <c>CommandParameter</c> that walked the visual tree, or by grepping a global window list.
/// Both are forbidden: a view-model asks the service, and the service knows the shell.
/// </summary>
public interface INavigationService
{
    /// <summary>Switches the shell to <paramref name="view"/>.</summary>
    void NavigateTo(AvaliableViews view);

    /// <summary>
    /// Opens a record in its module (S40 §10.3): refused with a toast when the user may not open the module (the navigation
    /// bar's rule, <c>ModuleAccess</c>); otherwise the module selects the record, or says it is not in the user's scope.
    /// </summary>
    void NavigateTo(NavigationTarget target);

    /// <summary>
    /// Shows an auxiliary window (IX-1: modeless, parented to MainWindow, singleton). If one is
    /// already open it is activated rather than duplicated.
    /// </summary>
    /// <param name="dataContextFactory">Builds the view-model, only when a new window is needed.</param>
    void ShowAuxiliaryWindow<TWindow>(System.Func<object> dataContextFactory)
        where TWindow : Window, new();

    /// <summary>
    /// Shows a plugin's window (S79 D4.3), auxiliary or modal as its manifest declares: one live instance per plugin and
    /// window, activated with the new <paramref name="parameters"/> when it is already open. A window the user is not
    /// offered says so in a toast; one that reads incidents opens only after the face verification the Incidents module asks.
    /// </summary>
    void ShowPluginWindow(PluginWindowKey key, IReadOnlyDictionary<string, string>? parameters);

    /// <summary>Shows a modal window owned by the active window.</summary>
    void ShowModalWindow<TWindow>(System.Func<object> dataContextFactory)
        where TWindow : Window, new();
}
