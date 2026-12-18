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
}
