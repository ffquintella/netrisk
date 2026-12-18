using System;
using System.Collections.Generic;
using System.Linq;
using GUIClient.Models.Dashboard;

namespace GUIClient.Tools.Dashboard;

/// <summary>The result of packing a layout: the column count used, the height in row units and one placement per panel, in layout order.</summary>
public sealed record DashboardFlow(int Columns, int RowCount, IReadOnlyList<DashboardPanelPlacement> Placements);

/// <summary>
/// The main dashboard's flow packing (S61 §6.1): panels go left to right in layout order and wrap to a new line when the
/// next one does not fit. A line is as tall as its tallest panel, and the next line starts below it, so reading order
/// is always layout order and the stored layout stays valid at any width. Pure: the Avalonia panel only applies it.
/// </summary>
public static class DashboardFlowLayout
{
    public const int WideColumns = 12;
    public const int MediumColumns = 6;
    public const int NarrowColumns = 1;

    /// <summary>At or above this usable width the grid has 12 columns; below it, 6 (§6.1).</summary>
    public const double WideMinWidth = 1100;

    /// <summary>At or above this usable width the grid has 6 columns; below it, one.</summary>
    public const double MediumMinWidth = 700;

    /// <summary>The tallest panel a layout may hold (§7.3); a larger stored value is packed as this.</summary>
    public const int MaxRowSpan = 3;

    /// <summary>The column count for a usable width. An unbounded width is wide; a width that is not a number is narrow.</summary>
    public static int ColumnsForWidth(double usableWidth)
    {
        if (double.IsNaN(usableWidth)) return NarrowColumns;
        if (usableWidth >= WideMinWidth) return WideColumns;
        return usableWidth >= MediumMinWidth ? MediumColumns : NarrowColumns;
    }

    /// <summary>The columns a panel occupies at <paramref name="columns"/>: its stored span, limited to the grid.</summary>
    public static int EffectiveColSpan(int colSpan, int columns) => Math.Clamp(colSpan, 1, Math.Max(1, columns));

    public static DashboardFlow Pack(DashboardLayout layout, int columns)
    {
        ArgumentNullException.ThrowIfNull(layout);
        return Pack(layout.Panels.Select(p => p.Size).ToList(), columns);
    }

    public static DashboardFlow PackForWidth(DashboardLayout layout, double usableWidth) =>
        Pack(layout, ColumnsForWidth(usableWidth));

    /// <summary>Packs sizes in order on a grid of <paramref name="columns"/> columns (at least one).</summary>
    public static DashboardFlow Pack(IReadOnlyList<DashboardPanelSize> sizes, int columns)
    {
        ArgumentNullException.ThrowIfNull(sizes);
        ArgumentOutOfRangeException.ThrowIfLessThan(columns, 1);

        var placements = new List<DashboardPanelPlacement>(sizes.Count);
        int lineTop = 0, column = 0, lineHeight = 0;

        for (var index = 0; index < sizes.Count; index++)
        {
            var span = EffectiveColSpan(sizes[index].ColSpan, columns);
            var height = Math.Clamp(sizes[index].RowSpan, 1, MaxRowSpan);

            if (column + span > columns)
            {
                lineTop += lineHeight;
                column = 0;
                lineHeight = 0;
            }

            placements.Add(new DashboardPanelPlacement(index, lineTop, column, span, height));
            column += span;
            lineHeight = Math.Max(lineHeight, height);
        }

        return new DashboardFlow(columns, lineTop + lineHeight, placements);
    }
}
