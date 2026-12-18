using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;

namespace GUIClient.Views.Dashboard;

public partial class DashboardPanelHost : UserControl
{
    public DashboardPanelHost()
    {
        InitializeComponent();

        // In the customise mode the frame is a tab stop (S61 §6.2); a click on it takes focus too, so the keys apply.
        Frame.PointerPressed += (_, _) =>
        {
            if (Frame.Focusable) Frame.Focus(NavigationMethod.Pointer);
        };
    }

    private Border Frame => this.FindControl<Border>("PanelFrame")!;

    /// <summary>Moves keyboard focus to the panel's frame and scrolls it into view (§9.2).</summary>
    public void FocusFrame()
    {
        if (!Frame.Focusable) return;
        Frame.Focus(NavigationMethod.Tab);
        Frame.BringIntoView();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
