using System;
using System.Collections.Generic;
using System.Linq;
using GUIClient.Models.Dashboard;
using Model.Layouts;

namespace GUIClient.Tools.Dashboard;

/// <summary>
/// T455 (S61 §7.2, §8.1): the wire contract of <c>/DashboardLayouts</c> and the client's layout model, both ways. A
/// conversion only: it neither validates nor repairs. What the server sent is read as it came — an entry it cannot hold
/// (a null id, an unknown property) shows up as a shape violation of <see cref="DashboardLayoutRules"/>, which the caller
/// decides on — and what the client saves is every entry, unknown types included (§6.6, preserved as they came).
/// </summary>
public static class DashboardLayoutConversion
{
    /// <summary>The layout the server stored. A missing panel list is an empty layout; a null panel is skipped.</summary>
    public static DashboardLayout FromDto(DashboardLayoutDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);
        var panels = (dto.Panels ?? []).Where(p => p is not null).Select(FromDto);
        return new DashboardLayout(panels, dto.Schema);
    }

    /// <summary>One stored entry. A null id or type reads as empty text, which the shape rules refuse.</summary>
    public static DashboardPanel FromDto(DashboardPanelDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);
        return new DashboardPanel(dto.Id ?? "", dto.Type ?? "", dto.ColSpan, dto.RowSpan, dto.Settings);
    }

    public static DashboardPanelDto ToDto(DashboardPanel panel)
    {
        ArgumentNullException.ThrowIfNull(panel);
        return new DashboardPanelDto(panel.Id, panel.Type, panel.ColSpan, panel.RowSpan,
            new Dictionary<string, string>(panel.Settings, StringComparer.Ordinal));
    }

    /// <summary>
    /// The body of a save: every entry in display order, in the only format this version writes, naming the
    /// <paramref name="revision"/> last read — null to create, which the server refuses as stale when one exists (§8.1).
    /// </summary>
    public static DashboardLayoutSaveRequest ToSaveRequest(DashboardLayout layout, int? revision)
    {
        ArgumentNullException.ThrowIfNull(layout);
        return new DashboardLayoutSaveRequest(DashboardLayout.CurrentSchema, revision, layout.Panels.Select(ToDto).ToList());
    }
}
