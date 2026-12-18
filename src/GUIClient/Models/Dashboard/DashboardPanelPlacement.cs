namespace GUIClient.Models.Dashboard;

/// <summary>
/// Where the flow packing put one panel (S61 §6.1, §9.1): the panel's position in the layout, its top row and first
/// column (both 0-based, in grid units) and the extent it actually occupies at the current column count, which may be
/// narrower than the stored <c>ColSpan</c> (limited to 6 below 1100 px, to 1 below 700 px).
/// </summary>
public sealed record DashboardPanelPlacement(int Index, int Row, int Column, int ColSpan, int RowSpan)
{
    public int RowEnd => Row + RowSpan;

    public int ColumnEnd => Column + ColSpan;

    /// <summary>Whether the two placements share at least one grid cell.</summary>
    public bool Overlaps(DashboardPanelPlacement other) =>
        Row < other.RowEnd && other.Row < RowEnd && Column < other.ColumnEnd && other.Column < ColumnEnd;
}
