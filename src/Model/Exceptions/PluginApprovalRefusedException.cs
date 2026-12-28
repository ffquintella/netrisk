namespace Model.Exceptions;

/// <summary>
/// A plugin approval request the service refuses (S79 D2.4–D2.6). <see cref="Code"/> is stable and machine-readable;
/// the message is the host's own text and never repeats a plugin-supplied string.
/// </summary>
public class PluginApprovalRefusedException(string code, string message) : Exception(message)
{
    public const string NotFound = "not_found";
    public const string NotPending = "not_pending";
    public const string NotActive = "not_active";
    public const string NotBroken = "not_broken";
    public const string ManifestDigestMismatch = "manifest_digest_mismatch";
    public const string BindingMismatch = "binding_mismatch";
    public const string MissingDecision = "missing_decision";
    public const string DuplicateDecision = "duplicate_decision";
    public const string UnrequestedCapability = "unrequested_capability";
    public const string UnsupportedCapability = "unsupported_capability";
    public const string Widens = "widens";
    public const string NotGranted = "not_granted";
    public const string CannotBeApproved = "cannot_be_approved";
    public const string UnsignedAcknowledgementRequired = "unsigned_acknowledgement_required";
    public const string HighRiskAcknowledgementRequired = "high_risk_acknowledgement_required";
    public const string AnotherVersionActive = "another_version_active";
    public const string ChangedConcurrently = "changed_concurrently";

    /// <summary>The administrator has no confirmed security key, so they cannot approve anything (T620).</summary>
    public const string SecurityKeyRequired = "security_key_required";

    /// <summary>An approval sent without a security-key proof (T620).</summary>
    public const string SecurityKeyProofRequired = "security_key_proof_required";

    /// <summary>
    /// The proof is stale, already used, issued to another account, session or decision, or the key's answer does not
    /// verify (T620). One code for all of them: which it was is in <c>security_key_events</c>, not in the answer.
    /// </summary>
    public const string SecurityKeyProofRefused = "security_key_proof_refused";

    public string Code { get; } = code;

    /// <summary>The refusals that describe the installation's current state rather than the request (HTTP 409).</summary>
    public bool IsConflict => Code is NotPending or NotActive or NotBroken or ManifestDigestMismatch or BindingMismatch
        or AnotherVersionActive or ChangedConcurrently;

    /// <summary>The refusals of the security-key step (HTTP 403): the request may be right, the person is not proven.</summary>
    public bool IsStepUp => Code is SecurityKeyRequired or SecurityKeyProofRequired or SecurityKeyProofRefused;
}
