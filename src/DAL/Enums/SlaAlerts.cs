namespace DAL.Enums;

/// <summary>
/// The lowest finding severity the remediation-deadline alert fires for (T666, S7 §3.4.3). From <see cref="Low"/> up
/// the values are the <c>NormalizedSeverity</c> numbers, so "this level and above" is a plain comparison.
/// It gates the alert only: deadlines, the compliance widget and the CI gate are unaffected.
/// </summary>
public enum SlaAlertThreshold
{
    /// <summary>No deadline alert at all: no digest, no event, nothing recorded as notified.</summary>
    Off = -1,

    /// <summary>Every finding with a deadline, informational and unrecognised severities included. The default.</summary>
    All = 0,

    Low = 1,
    Medium = 2,
    High = 3,

    /// <summary>Critical findings only.</summary>
    Critical = 4
}

/// <summary>
/// The <c>settings</c> row behind <see cref="SlaAlertThreshold"/>, declared beside the audit allowlist so the key read
/// and the key audited cannot drift. A missing row reads as <see cref="SlaAlertThreshold.All"/>: upgrades keep alerting.
/// </summary>
public static class SlaAlertSettingKeys
{
    /// <summary>One of <c>off</c>, <c>all</c>, <c>low</c>, <c>medium</c>, <c>high</c>, <c>critical</c>.</summary>
    public const string MinimumSeverity = "sla_alert_minimum_severity";
}
