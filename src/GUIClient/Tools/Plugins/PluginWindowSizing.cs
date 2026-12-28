using Model.Plugins;

namespace GUIClient.Tools.Plugins;

/// <summary>
/// A window's size by its declared word (S79 D4.3): ui-standard §5.4's standard dialog or large edit window. A plugin names
/// no number. <paramref name="Height"/> is null when the content decides it.
/// </summary>
/// <param name="HeadMaxHeight">How tall the forms, tiles and texts above the panes grow before they scroll.</param>
/// <param name="PaneMaxHeight">How tall a table or chart is when the window's height follows its content.</param>
public sealed record PluginWindowSizing(double Width, double? Height, double MinWidth, double MinHeight, double HeadMaxHeight,
    double PaneMaxHeight)
{
    private static readonly PluginWindowSizing Standard = new(500, null, 400, 200, 420, 300);
    private static readonly PluginWindowSizing Large = new(1000, 700, 800, 600, 300, double.PositiveInfinity);

    public static PluginWindowSizing For(PluginUiWindowSize size) => size == PluginUiWindowSize.Large ? Large : Standard;
}
