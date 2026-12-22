namespace DAL.Entities;

/// <summary>
/// M110, T681 (S82 D1) — the identity an external register (a CMDB) gives this entity, so a daily synchronisation through
/// <c>PUT /Systemic/v1/Entities/by-external/{provider}/{id}</c> finds the same entity instead of creating a second one.
/// Both null, or both set; once set the pair does not change through the systemic API. One entity per pair
/// (<c>uq_entities_external_provider_external_id</c>), compared byte for byte (<c>utf8mb4_bin</c>), so the database and
/// the service agree on what "the same id" means.
/// </summary>
public partial class Entity
{
    /// <summary>Who issued <see cref="ExternalId"/> — <c>^[A-Za-z0-9._-]{1,32}$</c>; never a provider an importer owns.</summary>
    public string? ExternalProvider { get; set; }

    /// <summary>The register's own id for this entity, 1 to 128 printable characters.</summary>
    public string? ExternalId { get; set; }
}
