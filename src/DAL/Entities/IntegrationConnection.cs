using DAL.Enums;

namespace DAL.Entities;

/// <summary>
/// A connection of a plugin-supplied connector (<c>integration_connections</c>, connector spec S6 §2). Ids are unique
/// across every kind and start clear of the built-in Tenable ids (D16). Global configuration: no scope filter.
/// </summary>
public class IntegrationConnection
{
    public int Id { get; set; }

    /// <summary>The connector kind (<c>ConnectorKind</c>, e.g. <c>tenable-vm</c>). Never renamed.</summary>
    public string Kind { get; set; } = null!;

    public string PluginName { get; set; } = null!;

    /// <summary>Unique within its <see cref="Kind"/>.</summary>
    public string Name { get; set; } = null!;

    public int? EntityId { get; set; }

    public bool Enabled { get; set; } = true;

    /// <summary>1–168 h, default 24; the cadence is anchored on <see cref="NextDueAt"/>.</summary>
    public int SyncIntervalHours { get; set; } = 24;

    /// <summary>JSON object of string → string, the declared non-secret fields (S6 §3). Never a secret: it is audited.</summary>
    public string SettingsJson { get; set; } = "{}";

    /// <summary>JSON object of string → string (S6 §4). Written only by the sync; not audited.</summary>
    public string CursorsJson { get; set; } = "{}";

    /// <summary>Starts at 1; bumped by every operator write of settings or a secret. Guards the cursor commit (S6 §4).</summary>
    public int ConfigVersion { get; set; } = 1;

    /// <summary>The built-in <c>tenable_connections</c> id this row was adopted from (S6 §5, §8).</summary>
    public int? AdoptedFromId { get; set; }

    public DateTime? NextDueAt { get; set; }

    public DateTime? LastSyncAt { get; set; }

    public IntegrationSyncStatus? LastSyncStatus { get; set; }

    /// <summary>Redacted before it is stored.</summary>
    public string? LastSyncError { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime? UpdatedAt { get; set; }

    public virtual Entity? Entity { get; set; }

    public virtual ICollection<IntegrationConnectionSecret> Secrets { get; set; } = new List<IntegrationConnectionSecret>();
}
