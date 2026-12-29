using System;
using Model.Governance;
using Tools.Risks;

namespace GUIClient.Tools.Severity;

/// <summary>
/// The one place that knows how the two "how bad" scales line up (docs/ui-card-severity-mono-proposal.md, S83).
/// A finding's severity runs <c>s0</c> (none) to <c>s4</c> (critical); a host's business criticality runs <c>c1</c>
/// (very low) to <c>c5</c> (critical). The pills in WindowStyles already pair them — Critical is the same red in
/// both — so criticality <c>c</c> maps to severity <c>c - 1</c>. No screen may do that arithmetic itself, or two
/// screens will one day disagree about what "High and above" means.
/// </summary>
public static class SeverityScale
{
    public const int Min = 0;
    public const int Max = 4;

    /// <summary>The severity (0..4) a criticality (1..5) stands for; 0 and anything unset is "none".</summary>
    public static int FromCriticality(int? criticality)
    {
        if (criticality is null or < 1) return Min;
        return Math.Min(criticality.Value, Max + 1) - 1;
    }

    /// <summary>The severity of a finding stored as its digit string (<c>"0"</c>..<c>"4"</c>); anything else is "none".</summary>
    public static int FromFindingSeverity(string? stored) =>
        int.TryParse(stored, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var v)
            ? Clamp(v)
            : Min;

    /// <summary>An incident's severity (<c>Low</c>=1..<c>Critical</c>=4) is already on the scale; "not assessed" (null) is none.</summary>
    public static int FromIncidentSeverity(int? stored) => stored is null ? Min : Clamp(stored.Value);

    /// <summary>Clamps any stored value onto the severity scale.</summary>
    public static int Clamp(int severity) => Math.Clamp(severity, Min, Max);

    /// <summary>The style class a severity takes on a pill, a row edge or a KPI value: <c>s0</c>..<c>s4</c>.</summary>
    public static string SeverityClass(int severity) => "s" + Clamp(severity);

    /// <summary>The style class a host criticality takes: <c>c1</c>..<c>c5</c>, or <c>unset</c> when it has none.</summary>
    public static string CriticalityClass(int? criticality) =>
        criticality is null or < 1 ? "unset" : "c" + Math.Min(criticality.Value, Max + 1);

    /// <summary>
    /// The severity of a register score (0..10). The four bands the methodology approves (<see cref="RiskBand"/>:
    /// Low, Medium, High, Very High) land on <c>s1</c>..<c>s4</c>, so a score never reads as "none"; no score at all is
    /// <c>s0</c>. This is the only place a risk score becomes a severity.
    /// </summary>
    public static int FromRiskScore(double? score)
    {
        if (score is null) return Min;
        var band = RiskBand.Faixa(score.Value, RiskBand.DefaultRegisterLimits);
        return band < 0 ? Min : band + 1;
    }

    /// <summary>
    /// The severity of one risk's scoring: its residual score when treatment has produced one, otherwise its
    /// inherent score — the figure the reader should act on. A risk with no scoring row is <c>s0</c>.
    /// </summary>
    public static int FromRiskScorePair(RiskScorePair? pair) =>
        pair is null ? Min : FromRiskScore(pair.Residual ?? pair.Inherent);
}
