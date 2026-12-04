namespace Model.Exceptions;

/// <summary>
/// A technique id refused against the loaded ATT&amp;CK catalogue, or past the per-risk cap (S62 §8, T466). A 400 with
/// <see cref="Code"/> as the error. An <see cref="InvalidParameterException"/>, so a caller that knows only that still
/// answers 400.
/// </summary>
public class AttackTechniqueRejectedException : InvalidParameterException
{
    public const string UnknownTechnique = "unknown_technique";
    public const string RevokedTechnique = "revoked_technique";
    public const string TooManyTechniques = "too_many_techniques";

    public string Code { get; }

    public string TechniqueId { get; }

    /// <summary>The replacement MITRE named for a revoked technique, when it named one.</summary>
    public string? ReplacementTechniqueId { get; }

    public AttackTechniqueRejectedException(string code, string techniqueId, string message,
        string? replacementTechniqueId = null)
        : base("TechniqueId", message)
    {
        Code = code;
        TechniqueId = techniqueId;
        ReplacementTechniqueId = replacementTechniqueId;
    }
}
