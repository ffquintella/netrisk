using System;

namespace DAL.Entities;

/// <summary>
/// The organisation's default layout of one dashboard (M71, T460, S61 §6.5, §7.1.1, decision P-4) —
/// <c>dashboard_default_layouts</c>. Read by every user who has no layout of their own; written and removed only by a
/// holder of <c>configuration</c>. Configuration, not a preference: every write is in the field-level audit trail. Its own
/// table rather than a <c>user_dashboard_layouts</c> row with no user, because MariaDB lets a unique index hold many
/// nulls, and so only this table's unique key on <see cref="DashboardKey"/> keeps the default to one.
/// </summary>
public class DashboardDefaultLayout
{
    public int Id { get; set; }

    /// <summary><c>main</c> in this release; unique.</summary>
    public string DashboardKey { get; set; } = null!;

    /// <summary>The layout format version (1).</summary>
    public int SchemaVersion { get; set; }

    /// <summary>
    /// The layout as JSON, as the server re-wrote it after validation. Never names a unit: every node is <c>org</c>.
    /// </summary>
    public string Layout { get; set; } = null!;

    /// <summary>Incremented by every save; the concurrency token a save must name (S61 §8.1).</summary>
    public int Revision { get; set; }

    /// <summary>Who last set it; null once that user is deleted (the audit trail keeps the history).</summary>
    public int? UpdatedById { get; set; }

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>UTC; null until the first replacement.</summary>
    public DateTime? UpdatedAt { get; set; }

    public virtual User? UpdatedBy { get; set; }
}
