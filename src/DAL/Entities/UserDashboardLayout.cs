using System;

namespace DAL.Entities;

/// <summary>
/// One user's layout of one dashboard (M71, T452, S61 §7.1) — <c>user_dashboard_layouts</c>. A presentation preference,
/// read and written only by its owner, and deleted with them (LGPD: no retention of its own). Not entity-scoped: it is a
/// user's preference, not a record of the register.
/// </summary>
public class UserDashboardLayout
{
    public int Id { get; set; }

    public int UserId { get; set; }

    /// <summary><c>main</c> in this release; the column exists for other dashboards later.</summary>
    public string DashboardKey { get; set; } = null!;

    /// <summary>The layout format version (1).</summary>
    public int SchemaVersion { get; set; }

    /// <summary>The layout as JSON, as the server re-wrote it after validation — never the text it received.</summary>
    public string Layout { get; set; } = null!;

    /// <summary>Incremented by every save; the concurrency token a save must name (S61 §8.1).</summary>
    public int Revision { get; set; }

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>UTC; null until the first replacement.</summary>
    public DateTime? UpdatedAt { get; set; }

    public virtual User User { get; set; } = null!;
}
