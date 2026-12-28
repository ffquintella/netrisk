using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace GUIClient.Views.Plugins;

/// <summary>One value of a plugin's table or detail (S79 D4.2, T618).</summary>
public partial class PluginCellView : UserControl
{
    public PluginCellView() => AvaloniaXamlLoader.Load(this);
}
