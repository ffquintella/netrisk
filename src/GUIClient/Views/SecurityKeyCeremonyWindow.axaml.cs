using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace GUIClient.Views;

/// <summary>The security-key dialog (T446). Opened and closed by <c>SecurityKeyCeremonyViewModel.ShowAsync</c>.</summary>
public partial class SecurityKeyCeremonyWindow : Window
{
    public SecurityKeyCeremonyWindow() => InitializeComponent();

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
