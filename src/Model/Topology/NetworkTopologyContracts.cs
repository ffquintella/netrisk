using System.Collections.Generic;

namespace Model.Topology;

/// <summary>A named place hosts live in: a site, a building, a data centre, a cloud region (S83, M112).</summary>
public class NetworkLocationDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public int? ParentId { get; set; }
    public int? EntityId { get; set; }
}

/// <summary>What a client sends to create or change a location. The id is the route's.</summary>
public class NetworkLocationRequest
{
    public string? Name { get; set; }
    public string? Description { get; set; }
    public int? ParentId { get; set; }
    public int? EntityId { get; set; }
}

/// <summary>A link between two declared subnets, drawn by hand.</summary>
public class NetworkLinkDto
{
    public int Id { get; set; }
    public int FromSegmentId { get; set; }
    public int ToSegmentId { get; set; }
}

/// <summary>What a client sends to draw a link between two subnets.</summary>
public class NetworkLinkRequest
{
    public int FromSegmentId { get; set; }
    public int ToSegmentId { get; set; }
}

/// <summary>A subnet the user declared. <see cref="Kind"/> is the <c>NetworkSegmentKind</c> number.</summary>
public class NetworkSegmentDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Cidr { get; set; } = string.Empty;
    public int? LocationId { get; set; }
    public int Kind { get; set; }
    public int? ParentId { get; set; }
    public int? EntityId { get; set; }
}

/// <summary>What a client sends to create or change a subnet; the CIDR may be typed loosely and is stored canonical.</summary>
public class NetworkSegmentRequest
{
    public string? Name { get; set; }
    public string? Cidr { get; set; }
    public int? LocationId { get; set; }
    public int Kind { get; set; }
    public int? ParentId { get; set; }
    public int? EntityId { get; set; }
}

/// <summary>One host on the map. <see cref="Severity"/> is 0 (none) to 4 (critical), the worst open finding on it.</summary>
public class TopologyHostNode
{
    public int HostId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Ip { get; set; }
    public string ContainerKey { get; set; } = string.Empty;
    public int Severity { get; set; }
    public int OpenFindings { get; set; }
    public int? Criticality { get; set; }
    public bool InternetFacing { get; set; }

    /// <summary>
    /// True for a router that only appears as a hop of a route: no host record, no findings, never coloured by risk.
    /// Its <see cref="HostId"/> is a negative number made up for the map and means nothing elsewhere.
    /// </summary>
    public bool InferredRouter { get; set; }
}

/// <summary>
/// A box hosts sit in: a declared subnet (<c>seg:{id}</c>) or an automatic group of unplaced hosts (<c>auto:{cidr}</c>), or
/// the one <c>unplaced</c> box for hosts with no readable address.
/// </summary>
public class TopologyContainer
{
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Cidr { get; set; }
    public int Kind { get; set; }
    public int? SegmentId { get; set; }
    public int? LocationId { get; set; }
    public string? ParentKey { get; set; }
    public bool Automatic { get; set; }
    public int HostCount { get; set; }

    /// <summary>The worst severity of any host in this box or inside it.</summary>
    public int WorstSeverity { get; set; }
}

/// <summary>A link between two boxes or two hosts. <see cref="Kind"/> is <c>route</c> or <c>manual</c>.</summary>
public class TopologyEdge
{
    public string From { get; set; } = string.Empty;
    public string To { get; set; } = string.Empty;
    public string Kind { get; set; } = "route";
}

/// <summary>The graph the map draws.</summary>
public class TopologyGraph
{
    public List<NetworkLocationDto> Locations { get; set; } = [];
    public List<TopologyContainer> Containers { get; set; } = [];
    public List<TopologyHostNode> Hosts { get; set; } = [];
    public List<TopologyEdge> Edges { get; set; } = [];

    /// <summary>False when no route has been collected, so the client says so instead of showing an unconnected map as final.</summary>
    public bool RoutesCollected { get; set; }
}
