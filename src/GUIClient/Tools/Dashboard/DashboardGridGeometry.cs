using System;
using System.Collections.Generic;
using System.Linq;
using GUIClient.Models.Dashboard;

namespace GUIClient.Tools.Dashboard;

/// <summary>A panel's rectangle on the dashboard, in device-independent pixels.</summary>
public readonly record struct DashboardCellRect(double X, double Y, double Width, double Height);

/// <summary>The arranged dashboard: the column count used, its total height and one rectangle per panel, in layout order.</summary>
public sealed record DashboardGridArrangement(int Columns, double Height, IReadOnlyList<DashboardCellRect> Cells);

/// <summary>
/// Where a dragged panel would land (T456, S61 §6.2): the insertion point in layout order, 0 to the panel count — what
/// <see cref="DashboardLayoutEditor.MoveToInsertionPoint"/> takes — and the mark that shows it, in the grid's coordinates.
/// The mark is a bar in the gap beside the panel nearest the pointer: vertical between two panels of a row, horizontal
/// above or below a panel that fills its row (every panel, in one column).
/// </summary>
public sealed record DashboardInsertionTarget(int InsertionIndex, DashboardCellRect Mark);

/// <summary>
/// The arithmetic of <c>Controls/DashboardGrid</c> (S61 §6.1, §9.1): the flow packing turned into rectangles for a width,
/// a row-unit height and the gap between panels. Pure, so the grid only measures and arranges what this returns.
/// </summary>
public static class DashboardGridGeometry
{
    /// <summary>Column width used when the width is unbounded, so a measure pass outside a scroll viewer still has a size.</summary>
    public const double FallbackColumnWidth = 100;

    public static DashboardGridArrangement Arrange(IReadOnlyList<DashboardPanelSize> sizes, double width, double rowHeight,
        double spacing)
    {
        ArgumentNullException.ThrowIfNull(sizes);
        ArgumentOutOfRangeException.ThrowIfNegative(rowHeight);
        ArgumentOutOfRangeException.ThrowIfNegative(spacing);

        var columns = DashboardFlowLayout.ColumnsForWidth(width);
        var flow = DashboardFlowLayout.Pack(sizes, columns);
        var columnWidth = double.IsFinite(width) && width > 0
            ? Math.Max(0, (width - (columns - 1) * spacing) / columns)
            : FallbackColumnWidth;

        var cells = flow.Placements.Select(p => new DashboardCellRect(
            p.Column * (columnWidth + spacing),
            p.Row * (rowHeight + spacing),
            p.ColSpan * columnWidth + (p.ColSpan - 1) * spacing,
            p.RowSpan * rowHeight + (p.RowSpan - 1) * spacing)).ToList();

        var height = flow.RowCount == 0 ? 0 : flow.RowCount * rowHeight + (flow.RowCount - 1) * spacing;
        return new DashboardGridArrangement(columns, height, cells);
    }

    /// <summary>The thickness of the insertion mark, in device-independent pixels.</summary>
    public const double InsertionMarkThickness = 4;

    /// <summary>
    /// The insertion point under (x, y) in the grid's coordinates (T456): the side of the nearest panel the point is on.
    /// Left or right of its centre when it shares its row; above or below when it fills it (one column, a 12-wide
    /// panel). <paramref name="width"/> not finite means the widest row. Null outside the grid: a drop there cancels.
    /// </summary>
    public static DashboardInsertionTarget? InsertionAt(DashboardGridArrangement arrangement, double width, double spacing,
        double x, double y, double thickness = InsertionMarkThickness)
    {
        ArgumentNullException.ThrowIfNull(arrangement);
        ArgumentOutOfRangeException.ThrowIfNegative(spacing);
        ArgumentOutOfRangeException.ThrowIfNegative(thickness);

        var cells = arrangement.Cells;
        if (cells.Count == 0 || !double.IsFinite(x) || !double.IsFinite(y)) return null;

        var right = double.IsFinite(width) && width > 0 ? width : cells.Max(c => c.X + c.Width);
        var bottom = arrangement.Height;
        if (x < 0 || x > right || y < 0 || y > bottom) return null;

        // The panel under the point, or the closest one across a gap or a row's empty end; a tie keeps the earlier.
        var nearest = 0;
        var nearestDistance = double.PositiveInfinity;
        for (var i = 0; i < cells.Count; i++)
        {
            var distance = DistanceSquared(cells[i], x, y);
            if (distance >= nearestDistance) continue;
            nearest = i;
            nearestDistance = distance;
        }

        var cell = cells[nearest];
        var half = spacing / 2;
        bool after;
        DashboardCellRect mark;
        if (cell.Width >= right - FullRowTolerance)
        {
            after = y > cell.Y + cell.Height / 2;
            var edge = after ? cell.Y + cell.Height + half : cell.Y - half;
            mark = new DashboardCellRect(cell.X, Clamp(edge - thickness / 2, bottom - thickness), cell.Width, thickness);
        }
        else
        {
            after = x > cell.X + cell.Width / 2;
            var edge = after ? cell.X + cell.Width + half : cell.X - half;
            mark = new DashboardCellRect(Clamp(edge - thickness / 2, right - thickness), cell.Y, thickness, cell.Height);
        }

        return new DashboardInsertionTarget(after ? nearest + 1 : nearest, mark);
    }

    /// <summary>How much narrower than the grid a panel may be and still count as filling its row (rounding).</summary>
    private const double FullRowTolerance = 0.5;

    private static double DistanceSquared(DashboardCellRect cell, double x, double y)
    {
        var dx = x < cell.X ? cell.X - x : x > cell.X + cell.Width ? x - (cell.X + cell.Width) : 0;
        var dy = y < cell.Y ? cell.Y - y : y > cell.Y + cell.Height ? y - (cell.Y + cell.Height) : 0;
        return dx * dx + dy * dy;
    }

    /// <summary>Keeps a mark inside the grid: from 0 to <paramref name="max"/>, or 0 when the grid is thinner than the mark.</summary>
    private static double Clamp(double value, double max) => Math.Max(0, Math.Min(value, max));
}
