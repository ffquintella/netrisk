using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Model.DTO.Statistics;

namespace GUIClient.Tools.Dashboard;

/// <summary>One framework of the <c>controls.security</c> panel: how many controls it maps and their mean maturity.</summary>
public sealed record FrameworkControlsRow(string Framework, string ControlsText, string MaturityText);

/// <summary>One control among those with the most open risk: its reference and name, its framework and the summed risk.</summary>
public sealed record ControlRiskRow(string Control, string Framework, string RiskText);

/// <summary>What the <c>controls.security</c> panel shows (S61 §6.3; T459).</summary>
public sealed record SecurityControlsView(IReadOnlyList<FrameworkControlsRow> Frameworks, IReadOnlyList<ControlRiskRow> TopControls)
{
    public bool HasData => Frameworks.Count > 0 || TopControls.Count > 0;

    public bool HasTopControls => TopControls.Count > 0;
}

/// <summary>
/// The security controls by framework (S61 §6.3 <c>controls.security</c>; T459), from <c>/Statistics/SecurityControls</c>:
/// per framework, the controls it maps and their mean maturity against the mean desired one, then the controls whose open
/// risks sum highest. Pure. The maturities are the levels' ids, so they are shown as levels side by side, never as a ratio.
/// </summary>
public static class SecurityControlsFormatter
{
    /// <summary>How many controls the panel lists by open risk.</summary>
    public const int TopControlsLimit = 5;

    public const string NoneKey = "DashboardControlsNoneMSG";
    public const string FrameworkKey = "DashboardControlsFramework";
    public const string ControlsKey = "DashboardControlsCount";
    public const string MaturityKey = "DashboardControlsMaturity";
    public const string TopControlsKey = "DashboardControlsTopRisk";
    public const string ControlKey = "DashboardControlsControl";
    public const string OpenRiskKey = "DashboardControlsOpenRisk";

    /// <summary>Every resource key the panel reads.</summary>
    public static IReadOnlyList<string> AllKeys { get; } =
        [NoneKey, FrameworkKey, ControlsKey, MaturityKey, TopControlsKey, ControlKey, OpenRiskKey];

    public static SecurityControlsView View(SecurityControlsStatistics statistics, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(statistics);
        ArgumentNullException.ThrowIfNull(culture);

        var frameworks = (statistics.FameworkStats ?? [])
            .Where(f => f.Count > 0)
            .OrderBy(f => f.Framework, StringComparer.Create(culture, ignoreCase: true))
            .Select(f => new FrameworkControlsRow(f.Framework, f.Count.ToString("N0", culture),
                string.Format(culture, "{0:0.0} / {1:0.0}", (double)f.TotalMaturity / f.Count, (double)f.TotalDesiredMaturity / f.Count)))
            .ToList();

        var top = (statistics.SecurityControls ?? [])
            .Where(c => !c.Deleted && c.TotalRisk > 0)
            .OrderByDescending(c => c.TotalRisk)
            .ThenBy(c => c.ControlName, StringComparer.Create(culture, ignoreCase: true))
            .Take(TopControlsLimit)
            .Select(c => new ControlRiskRow(ControlLabel(c), c.Framework, c.TotalRisk.ToString("N1", culture)))
            .ToList();

        return new SecurityControlsView(frameworks, top);
    }

    // "A.5.1 Policies": the framework's reference (else the control number) and the control's short name.
    private static string ControlLabel(SecurityControlStatistic control)
    {
        var reference = string.IsNullOrWhiteSpace(control.ReferemceName) ? control.ControlNumber : control.ReferemceName;
        return string.Join(" ", new[] { reference, control.ControlName }.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()));
    }
}
