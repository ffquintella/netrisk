using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace GUIClient.Views.Dashboard.Panels;

public partial class SecurityControlsPanel : UserControl
{
    public SecurityControlsPanel()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
