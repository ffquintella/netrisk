namespace DAL.Enums;

/// <summary>What a network segment is, for grouping and for the legend of the topology map (S83). Stored as an int.</summary>
public enum NetworkSegmentKind
{
    /// <summary>An internal network of workstations and servers.</summary>
    Lan = 0,

    /// <summary>A perimeter network between the internet and the inside.</summary>
    Dmz = 1,

    /// <summary>A cloud network or virtual private cloud.</summary>
    Cloud = 2,

    /// <summary>An operational-technology network.</summary>
    Ot = 3,

    /// <summary>Anything else the user declares.</summary>
    Other = 9,
}
