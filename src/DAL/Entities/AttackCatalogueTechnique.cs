using DAL.Enums;

namespace DAL.Entities;

/// <summary>
/// One technique of the synchronized MITRE ATT&amp;CK catalogue (S62 §4.1, T466), table <c>attack_techniques</c>. Public
/// and global, not entity-scoped. Rows are never deleted (D3): one that leaves a bundle gets <see cref="MissingSince"/>.
/// No foreign key ties the association tables to it (D4), so a link survives a catalogue that is absent or older.
/// </summary>
public class AttackCatalogueTechnique
{
    public int Id { get; set; }

    public AttackDomain Domain { get; set; }

    /// <summary><c>T1234</c> or <c>T1234.567</c>, upper case.</summary>
    public string TechniqueId { get; set; } = null!;

    /// <summary>The parent of a sub-technique (<c>T1059</c> for <c>T1059.001</c>); null for a technique.</summary>
    public string? ParentTechniqueId { get; set; }

    public string Name { get; set; } = null!;

    /// <summary>The kill-chain phase short names, comma-separated.</summary>
    public string Tactics { get; set; } = string.Empty;

    public bool IsSubtechnique { get; set; }

    public bool Revoked { get; set; }

    public bool Deprecated { get; set; }

    /// <summary>The replacement named by a <c>revoked-by</c> relationship, when the bundle carried one.</summary>
    public string? RevokedByTechniqueId { get; set; }

    /// <summary><c>attack-pattern--&lt;uuid&gt;</c>.</summary>
    public string StixId { get; set; } = null!;

    public DateTime StixModifiedAt { get; set; }

    /// <summary>The <c>x_mitre_version</c> of the bundle that last wrote the row.</summary>
    public string AttackVersion { get; set; } = null!;

    /// <summary>Set when a later bundle no longer carries the row; cleared when it returns.</summary>
    public DateTime? MissingSince { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime? UpdatedAt { get; set; }
}
