using System;
using DAL.Enums;

namespace DAL.Entities;

/// <summary>
/// A subnet the user has declared (S83, M112). A host belongs to a segment by <b>containment</b>: the most specific segment
/// whose <see cref="Cidr"/> contains <c>Host.Ip</c>. That is computed, never stored, so editing a CIDR re-places hosts
/// without a data migration. A segment may sit inside another one (<see cref="ParentId"/>). Scoped like <see cref="NetworkLocation"/>.
/// </summary>
public class NetworkSegment : DAL.Interfaces.IEntityScoped
{
    public int Id { get; set; }

    public string Name { get; set; } = null!;

    /// <summary>The network in canonical form, IPv4 or IPv6 (<c>10.0.0.0/24</c>): the host bits are zero. Validated by the service.</summary>
    public string Cidr { get; set; } = null!;

    public int? LocationId { get; set; }

    public NetworkSegmentKind Kind { get; set; }

    /// <summary>The enclosing segment, or null.</summary>
    public int? ParentId { get; set; }

    public int? EntityId { get; set; }

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>UTC.</summary>
    public DateTime? UpdatedAt { get; set; }

    public virtual NetworkLocation? Location { get; set; }

    public virtual NetworkSegment? Parent { get; set; }

    public virtual Entity? Entity { get; set; }
}
