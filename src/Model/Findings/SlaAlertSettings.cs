using DAL.Enums;

namespace Model.Findings;

/// <summary>
/// The remediation-deadline alert setting as <c>/SlaConfigurations/alerts</c> reads and writes it (T666). A class
/// rather than the bare enum so a later field (the approaching thresholds, say) does not change the route's shape.
/// </summary>
public class SlaAlertSettings
{
    /// <summary>The lowest severity alerted, or <see cref="SlaAlertThreshold.Off"/>. Defaults to every severity.</summary>
    public SlaAlertThreshold MinimumSeverity { get; set; } = SlaAlertThreshold.All;
}
