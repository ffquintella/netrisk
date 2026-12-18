using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace GUIClient.Views.Dashboard.Panels;

public partial class RisksStatsPanel : UserControl
{
    public RisksStatsPanel()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
