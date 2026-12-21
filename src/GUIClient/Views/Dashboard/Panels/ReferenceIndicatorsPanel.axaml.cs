using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace GUIClient.Views.Dashboard.Panels;

public partial class ReferenceIndicatorsPanel : UserControl
{
    public ReferenceIndicatorsPanel()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
