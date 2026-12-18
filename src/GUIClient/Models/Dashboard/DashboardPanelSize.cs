namespace GUIClient.Models.Dashboard;

/// <summary>
/// A panel's extent on the main dashboard's grid (S61 §6.1): <see cref="ColSpan"/> of the 12 columns by
/// <see cref="RowSpan"/> row units. The values a layout may hold are <c>DashboardLayoutRules.ColSpans</c> and
/// <c>DashboardLayoutRules.RowSpans</c>; which of them a panel type admits is its catalogue entry's choice.
/// </summary>
public readonly record struct DashboardPanelSize(int ColSpan, int RowSpan)
{
    /// <summary>Grid cells covered; the catalogue lists a type's sizes in non-decreasing area, the order Alt+↑ walks.</summary>
    public int Area => ColSpan * RowSpan;

    public override string ToString() => $"{ColSpan}x{RowSpan}";
}
