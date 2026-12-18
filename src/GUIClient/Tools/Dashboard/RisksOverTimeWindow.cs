using System.Collections.Generic;
using System.Globalization;

namespace GUIClient.Tools.Dashboard;

/// <summary>
/// T455 (S61 §6.3, §6.4): the <c>windowDays</c> setting of <c>risks.overtime</c> as the panel reads it. The 90-day window
/// is the default, so a user who never configured the panel sees what the dashboard showed before it was customisable;
/// it also keeps that view's axis, which opened past the first 20 days. The other windows show every day they read.
/// </summary>
public static class RisksOverTimeWindow
{
    public const int DefaultDays = 90;

    /// <summary>Where the 90-day view's axis opened (before T454, and since).</summary>
    public const int DefaultAxisStart = 20;

    /// <summary>The window in days: the effective setting when it is a positive integer, else <see cref="DefaultDays"/>.</summary>
    public static int Days(IReadOnlyDictionary<string, string?> settings) =>
        settings.TryGetValue(DashboardPanelSetting.WindowDaysKey, out var value) &&
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var days) && days > 0
            ? days
            : DefaultDays;

    /// <summary>The first day the axis shows.</summary>
    public static int AxisStart(int days) => days == DefaultDays ? DefaultAxisStart : 0;
}
