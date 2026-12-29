using System;

namespace DAL.Entities;

/// <summary>
/// One address on the path a scanner's traceroute took to a host (S83, M112, T716). Hops are numbered from the scanner
/// outward; the last one is normally the host itself. Rows are replaced as a set per host and <see cref="Source"/> (the tool
/// that reported them), so importing the same scan twice leaves the same rows.
/// </summary>
public class HostRouteHop
{
    public int Id { get; set; }

    public int HostId { get; set; }

    /// <summary>The tool that reported the route, as the finding's tool name spells it (<c>nessus</c>, <c>openvas</c>).</summary>
    public string Source { get; set; } = null!;

    /// <summary>1 for the first hop.</summary>
    public int HopIndex { get; set; }

    public string HopIp { get; set; } = null!;

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }

    public virtual Host? Host { get; set; }
}
