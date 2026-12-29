using Avalonia.Controls;
using GUIClient.ViewModels;

namespace GUIClient.Views;

public partial class SeverityFilterBar : UserControl
{
    public SeverityFilterBar()
    {
        InitializeComponent();

        // The bar owns its view-model: it has no data of its own to receive from the shell's, only the shared filter state.
        if (!Design.IsDesignMode) DataContext = new SeverityFilterBarViewModel();
    }
}
