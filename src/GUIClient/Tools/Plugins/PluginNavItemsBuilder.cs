using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using Material.Icons;
using Model.Plugins;

namespace GUIClient.Tools.Plugins;

/// <summary>One plugin item of the navigation bar (S79 D4.3). The label is the plugin's text, drawn as plain text.</summary>
public sealed class PluginNavItemViewModel(PluginWindowKey window, string label, string tooltip, MaterialIconKind icon, ICommand open)
{
    public PluginWindowKey Window { get; } = window;

    public string Label { get; } = label;

    /// <summary>The label and the plugin's name in the host's own sentence, so the item says it is not a NetRisk module.</summary>
    public string Tooltip { get; } = tooltip;

    public MaterialIconKind Icon { get; } = icon;

    public ICommand Open { get; } = open;
}

/// <summary>
/// Turns the catalogue into the navigation bar's plugin section (S79 D4.3, T617): the server's order, one button per item,
/// or a single menu once there are more than <see cref="MaxButtons"/>. Pure; proven by <c>PluginNavItemsBuilderTest</c>.
/// </summary>
public static class PluginNavItemsBuilder
{
    /// <summary>The most plugin buttons the bar shows, over every plugin; one more and all of them move into the menu.</summary>
    public const int MaxButtons = 6;

    public static IReadOnlyList<PluginNavItemViewModel> Build(PluginUiCatalogView catalog, string tooltipFormat,
        Func<PluginWindowKey, ICommand> open)
    {
        var windows = catalog.Windows.Select(w => new PluginWindowKey(w.PluginKey, w.WindowId)).ToHashSet();

        return catalog.Items
            .Select(item => (Item: item, Key: new PluginWindowKey(item.PluginKey, item.WindowId)))
            .Where(i => windows.Contains(i.Key)) // an item that opens nothing is not shown
            .Select(i => new PluginNavItemViewModel(i.Key, i.Item.Label,
                string.Format(CultureInfo.CurrentCulture, tooltipFormat, i.Item.Label, i.Item.PluginName),
                IconOf(i.Item.Icon), open(i.Key)))
            .ToList();
    }

    public static bool Overflows(IReadOnlyCollection<PluginNavItemViewModel> items) => items.Count > MaxButtons;

    /// <summary>The allowlist again, on this side: a server answer cannot make a plugin item wear a host module's icon.</summary>
    public static MaterialIconKind IconOf(string? name) => Enum.Parse<MaterialIconKind>(PluginUiIcons.Resolve(name));
}
