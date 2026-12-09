using DAL.Entities;
using DAL.Enums;
using Model.Governance;

namespace ServerServices.Governance;

/// <summary>
/// T496 (S66): the durable record of a governance override, as <c>audit_logs</c> rows on the risk — one per rule lifted,
/// naming the user, the rule, the refusal it would have given and the justification. Added to the same context as the
/// status change, so both commit in one save or neither does (<c>RisksService.SaveRiskAsync</c>).
/// </summary>
public static class GovernanceOverrideAudit
{
    /// <summary>The entity type of the rows: the risk, as the field-level trail names it.</summary>
    public const string EntityType = nameof(Risk);

    /// <summary>The field prefix; the rule's code follows the colon.</summary>
    public const string FieldPrefix = "GovernanceOverride:";

    public static string FieldOf(string rule) => FieldPrefix + rule;

    public static List<AuditLog> Rows(int riskId, GovernanceOverride governanceOverride,
        IReadOnlyList<GovernanceRuleHeld> rules, string actor, string correlationId, DateTime occurredAt)
    {
        ArgumentNullException.ThrowIfNull(governanceOverride);
        ArgumentNullException.ThrowIfNull(rules);

        return rules.Select(rule => new AuditLog
        {
            EntityType = EntityType,
            EntityId = riskId,
            Field = FieldOf(rule.Rule),
            OldValue = rule.Conditions.Count > 0 ? $"{rule.Reason} [{string.Join("; ", rule.Conditions)}]" : rule.Reason,
            NewValue = governanceOverride.Justification,
            Action = AuditLogAction.Update,
            UserId = governanceOverride.ActingUserId,
            Actor = actor.Length <= 64 ? actor : actor[..64],
            OccurredAt = occurredAt,
            CorrelationId = correlationId
        }).ToList();
    }
}
