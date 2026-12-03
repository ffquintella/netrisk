using Avalonia.Controls;

namespace GUIClient.Views.Admin;

/// <summary>
/// Code-behind for the connectors tab (T30). Empty by design: every interaction is a bound command on
/// <see cref="ViewModels.Admin.ConnectorsViewModel"/>.
/// </summary>
public partial class ConnectorsView : UserControl
{
    public ConnectorsView()
    {
        InitializeComponent();
    }
}
