using System.Linq;
using Avalonia;
using Avalonia.Controls;
using GUIClient.Models.Dashboard;
using GUIClient.Tools.Dashboard;

namespace GUIClient.Controls;

/// <summary>
/// The main dashboard's grid (S61 §6.1, §9.1): 12 columns, 6 below 1100 px and one below 700 px, panels flowing left to
/// right in order and wrapping when the next does not fit. Each child says its extent through <see cref="ColSpanProperty"/>
/// and <see cref="RowSpanProperty"/>; the arithmetic is <see cref="DashboardGridGeometry"/>, tested without a window.
/// </summary>
public class DashboardGrid : Panel
{
    public static readonly AttachedProperty<int> ColSpanProperty =
        AvaloniaProperty.RegisterAttached<DashboardGrid, Control, int>("ColSpan", DashboardFlowLayout.WideColumns);

    public static readonly AttachedProperty<int> RowSpanProperty =
        AvaloniaProperty.RegisterAttached<DashboardGrid, Control, int>("RowSpan", 1);

    /// <summary>The height of one row unit.</summary>
    public static readonly StyledProperty<double> RowHeightProperty =
        AvaloniaProperty.Register<DashboardGrid, double>(nameof(RowHeight), 180);

    /// <summary>The gap between two panels, across and down.</summary>
    public static readonly StyledProperty<double> SpacingProperty =
        AvaloniaProperty.Register<DashboardGrid, double>(nameof(Spacing), 6);

    static DashboardGrid()
    {
        AffectsParentMeasure<DashboardGrid>(ColSpanProperty, RowSpanProperty);
        AffectsMeasure<DashboardGrid>(RowHeightProperty, SpacingProperty);
    }

    public double RowHeight
    {
        get => GetValue(RowHeightProperty);
        set => SetValue(RowHeightProperty, value);
    }

    public double Spacing
    {
        get => GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    public static int GetColSpan(Control element) => element.GetValue(ColSpanProperty);

    public static void SetColSpan(Control element, int value) => element.SetValue(ColSpanProperty, value);

    public static int GetRowSpan(Control element) => element.GetValue(RowSpanProperty);

    public static void SetRowSpan(Control element, int value) => element.SetValue(RowSpanProperty, value);

    protected override Size MeasureOverride(Size availableSize)
    {
        var arrangement = Arrange(availableSize.Width);
        for (var i = 0; i < Children.Count; i++)
        {
            var cell = arrangement.Cells[i];
            Children[i].Measure(new Size(cell.Width, cell.Height));
        }

        var width = double.IsFinite(availableSize.Width)
            ? availableSize.Width
            : arrangement.Cells.Select(c => c.X + c.Width).DefaultIfEmpty(0).Max();
        return new Size(width, arrangement.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var arrangement = Arrange(finalSize.Width);
        for (var i = 0; i < Children.Count; i++)
        {
            var cell = arrangement.Cells[i];
            Children[i].Arrange(new Rect(cell.X, cell.Y, cell.Width, cell.Height));
        }

        return new Size(finalSize.Width, arrangement.Height);
    }

    /// <summary>The panels' rectangles at the grid's current width: what a drag hit-tests against (T456).</summary>
    public DashboardGridArrangement CurrentArrangement() => Arrange(Bounds.Width);

    private DashboardGridArrangement Arrange(double width) =>
        DashboardGridGeometry.Arrange(
            Children.Select(c => new DashboardPanelSize(GetColSpan(c), GetRowSpan(c))).ToList(), width, RowHeight, Spacing);
}
