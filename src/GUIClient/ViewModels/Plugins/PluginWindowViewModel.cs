using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Navigation;
using GUIClient.Tools.Plugins;
using Model.Plugins;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.ViewModels.Plugins;

/// <summary>
/// A plugin's window (S79 D4, T618): the host's strings and commands around <see cref="PluginWindowState"/>, which holds what
/// the plugin declared and answered. The plugin's texts are bound as plain text and never go through the localizer.
/// </summary>
public class PluginWindowViewModel : ViewModelBase
{
    private readonly PluginUiWindowView _window;

    public PluginWindowViewModel(PluginUiWindowView window, IReadOnlyDictionary<string, string>? parameters)
    {
        _window = window;
        Sizing = PluginWindowSizing.For(window.Size);
        State = new PluginWindowState(window, parameters, GetService<IPluginsService>(),
            new PluginTextContext(key => Localizer[key], CultureInfo.CurrentCulture, TimeZoneInfo.Local));

        BtRefreshClicked = ReactiveCommand.CreateFromTask(State.LoadAsync);
        BtClearClicked = ReactiveCommand.CreateFromTask(State.ClearFiltersAsync);
        BtOpenLinkClicked = ReactiveCommand.Create<PluginLinkState>(OpenLink);
        BtOpenRowClicked = ReactiveCommand.Create<PluginTableState>(table => OpenRow(table, table.Selected));

        foreach (var failures in new[] { BtRefreshClicked.ThrownExceptions, BtClearClicked.ThrownExceptions })
            failures.Subscribe(ex => Logger.Error(ex, "Plugin window {Plugin}/{Window} failed", window.PluginKey, window.WindowId));
    }

    public PluginWindowState State { get; }

    public PluginWindowSizing Sizing { get; }

    /// <summary>The plugin's title.</summary>
    public string Title => _window.Title;

    /// <summary>The host's badge, always there: a plugin window cannot pass for one of NetRisk's (S79 D4.3).</summary>
    public string StrPluginBadge => string.Format(CultureInfo.CurrentCulture, Localizer["PluginWindowBadge"], _window.PluginName);

    /// <summary>The operating system's title bar draws no badge, so the title carries it.</summary>
    public string WindowTitle => $"{Title} — {StrPluginBadge}";

    public string StrRefresh { get; } = Localizer["Refresh"];
    public string StrApply { get; } = Localizer["Apply"];
    public string StrClear { get; } = Localizer["Clear"];
    public string StrOpenRow { get; } = Localizer["PluginWindowOpenRow"];
    public string StrNothingFound { get; } = Localizer["PluginWindowNothingFound"];
    public string StrTable { get; } = Localizer["PluginWindowTable"];
    public string StrChart { get; } = Localizer["PluginWindowChart"];

    public ReactiveCommand<RxVoid, RxVoid> BtRefreshClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtClearClicked { get; }
    public ReactiveCommand<PluginLinkState, RxVoid> BtOpenLinkClicked { get; }
    public ReactiveCommand<PluginTableState, RxVoid> BtOpenRowClicked { get; }

    public bool HasPanes => State.Panes.Count > 0;

    /// <summary>More than one table or chart: each is a tab.</summary>
    public bool HasPaneTabs => State.Panes.Count > 1;

    public PluginComponentState? OnlyPane => State.Panes.Count == 1 ? State.Panes[0] : null;

    public Task ReopenAsync(IReadOnlyDictionary<string, string>? parameters) => State.ReopenAsync(parameters);

    /// <summary>Opens the window the table's row action names, with that row's value (S79 D4.2).</summary>
    public void OpenRow(PluginTableState table, PluginTableRow? row)
    {
        if (table.OpenedBy(row) is not { } target) return;
        GetService<INavigationService>().ShowPluginWindow(new PluginWindowKey(_window.PluginKey, target.WindowId), target.Parameters);
    }

    /// <summary>Asked again at the click: the granted hosts, then the host-wide rule for any address that leaves the app.</summary>
    private void OpenLink(PluginLinkState link)
    {
        if (PluginLinkPolicy.Admit(link.Url, _window.LinkHosts) is { } url) OpenExternalUrl(url);
    }

    public override void Dispose()
    {
        State.Dispose();
        base.Dispose();
    }
}
