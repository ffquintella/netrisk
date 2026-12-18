using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace GUIClient.Views.Dashboard.Panels;

public partial class VulnerabilitiesStatsPanel : UserControl
{
    public VulnerabilitiesStatsPanel()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
