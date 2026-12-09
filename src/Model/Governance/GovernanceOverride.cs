namespace Model.Governance;

/// <summary>
/// A close that opted into the governance override (T496, S66): who asked, from the server's identity (never the request
/// body), and the written justification, trimmed. Built by <c>RisksController.CloseRisk</c> only after the request passed
/// its guards; <c>RisksService.SaveRiskAsync</c> checks the permission and the justification again before using it.
/// </summary>
public sealed record GovernanceOverride(int ActingUserId, string Justification);

/// <summary>
/// The governance rules a <see cref="GovernanceOverride"/> may lift when a risk is closed, by the code recorded in the
/// audit trail. These four and nothing else: every other check of the close (the close permission, entity scope, the
/// third-line exclusion, the superseding risk, the risk's own validation) still applies.
/// </summary>
public static class GovernanceOverrideRules
{
    /// <summary>Gate A (S46 §4.7): a non-discretionary condition holds. The same code Gate A refuses with.</summary>
    public const string GateA = "gate_a_non_discretionary";

    /// <summary>No management review on record and no live risk acceptance (8.3.1).</summary>
    public const string NoReviewOrAcceptance = "no_review_or_acceptance";

    /// <summary>The latest management review is waiting for a counter-signature (8.3.1).</summary>
    public const string CountersignaturePending = "countersignature_pending";

    /// <summary>The latest management review asked for another review (8.3.1, T277).</summary>
    public const string ReviewRequested = "review_requested";

    /// <summary>The four codes, in the order they are evaluated and recorded.</summary>
    public static readonly IReadOnlyList<string> All = [GateA, NoReviewOrAcceptance, CountersignaturePending, ReviewRequested];
}

/// <summary>
/// One governance rule that held when an overridden close was evaluated: its <see cref="GovernanceOverrideRules"/> code,
/// the refusal it would have given, and — for Gate A only — the conditions that held, by label.
/// </summary>
public sealed record GovernanceRuleHeld(string Rule, string Reason, IReadOnlyList<string> Conditions);
