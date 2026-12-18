using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;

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

    /// <summary>The title band: in the customise mode, what the panel is dragged by (T456, S61 §6.2).</summary>
    public Control DragHandle => this.FindControl<TextBlock>("PanelTitle")!;

    /// <summary>Whether a pointer event from <paramref name="source"/> is on the title band, never the panel's content.</summary>
    public bool IsOnDragHandle(Visual source) =>
        ReferenceEquals(source, DragHandle) || DragHandle.IsVisualAncestorOf(source);

    /// <summary>Dims the frame while it is dragged; the insertion mark shows where it will land.</summary>
    public void SetDragSource(bool dragged) => Frame.Classes.Set("dragSource", dragged);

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
