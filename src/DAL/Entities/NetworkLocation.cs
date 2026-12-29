using System;
using System.Collections.Generic;

namespace DAL.Entities;

/// <summary>
/// A named place hosts live in: a site, a building, a data centre, a cloud region (S83, M112). Locations nest through
/// <see cref="ParentId"/>, and a location holds <see cref="NetworkSegment"/>s. Scoped to an entity like a host; a location
/// with no entity is the organization's and every reader sees it, as a third party with none is (writing one is refused to
/// a scoped caller by the write guard, because this type is <see cref="DAL.Interfaces.IEntityScoped"/>).
/// </summary>
public class NetworkLocation : DAL.Interfaces.IEntityScoped
{
    public int Id { get; set; }

    public string Name { get; set; } = null!;

    public string? Description { get; set; }

    /// <summary>The enclosing location, or null for a top-level one.</summary>
    public int? ParentId { get; set; }

    public int? EntityId { get; set; }

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>UTC.</summary>
    public DateTime? UpdatedAt { get; set; }

    public virtual NetworkLocation? Parent { get; set; }

    public virtual Entity? Entity { get; set; }

    public virtual ICollection<NetworkLocation> Children { get; set; } = new List<NetworkLocation>();

    public virtual ICollection<NetworkSegment> Segments { get; set; } = new List<NetworkSegment>();
}
