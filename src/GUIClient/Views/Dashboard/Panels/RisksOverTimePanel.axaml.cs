using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace GUIClient.Views.Dashboard.Panels;

public partial class RisksOverTimePanel : UserControl
{
    public RisksOverTimePanel()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
