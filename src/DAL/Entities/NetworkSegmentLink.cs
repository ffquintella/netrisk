using System;

namespace DAL.Entities;

/// <summary>
/// A link between two declared subnets that the user drew by hand (S83, M112, T718), for a path no scan saw. Undirected: the
/// service keeps one row per pair whichever way round it was entered. Visible when both subnets are (see the query filter).
/// </summary>
public class NetworkSegmentLink
{
    public int Id { get; set; }

    public int FromSegmentId { get; set; }

    public int ToSegmentId { get; set; }

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }

    public virtual NetworkSegment? FromSegment { get; set; }

    public virtual NetworkSegment? ToSegment { get; set; }
}
