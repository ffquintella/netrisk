using DAL.Entities;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Model.Exceptions;
using Model.Topology;
using ServerServices.Interfaces;
using ServerServices.Services;
using Tools.Network;
using ILogger = Serilog.ILogger;

namespace ServerServices.Topology;

/// <inheritdoc cref="INetworkTopologyService"/>
public class NetworkTopologyService(ILogger logger, IDalService dalService)
    : ServiceBase(logger, dalService), INetworkTopologyService
{
    public const int NameMaxLength = 128;
    public const int DescriptionMaxLength = 512;

    public async Task<TopologyGraph> GetGraphAsync(CancellationToken ct = default)
    {
        await using var db = DalService.GetContext();

        // Hosts are read through the caller's scope (the query filter); the findings are counted per host and only for
        // the hosts that came back, so a finding on a host outside the scope never reaches the map.
        var hosts = await db.Hosts.AsNoTracking()
            .Select(h => new { h.Id, h.HostName, h.Fqdn, h.Ip, h.Criticality, h.InternetFacing })
            .ToListAsync(ct);

        var openFindings = await db.Vulnerabilities.AsNoTracking()
            .Where(v => v.HostId != null
                        && (v.LifecycleStatus == FindingStatus.Active || v.LifecycleStatus == FindingStatus.Verified))
            .GroupBy(v => v.HostId!.Value)
            .Select(g => new
            {
                HostId = g.Key,
                Count = g.Count(),
                Worst = g.Max(v => v.Severity == "4" ? 4 : v.Severity == "3" ? 3 : v.Severity == "2" ? 2 : v.Severity == "1" ? 1 : 0)
            })
            .ToListAsync(ct);
        var byHost = openFindings.ToDictionary(f => f.HostId);

        var inputs = hosts.ConvertAll(h => new TopologyHostInput(h.Id, h.HostName, h.Fqdn, h.Ip, h.Criticality,
            h.InternetFacing == true, byHost.TryGetValue(h.Id, out var f) ? f.Worst : 0, byHost.TryGetValue(h.Id, out var g) ? g.Count : 0));

        var segments = (await db.NetworkSegments.AsNoTracking().ToListAsync(ct))
            .ConvertAll(s => new TopologySegmentInput(s.Id, s.Name, s.Cidr, s.LocationId, s.Kind, s.ParentId));
        var locations = (await db.NetworkLocations.AsNoTracking().ToListAsync(ct)).ConvertAll(ToDto);

        // Only the routes of hosts in the caller's scope: the inner Hosts query carries the scope filter.
        var hops = await db.HostRouteHops.AsNoTracking()
            .Where(r => db.Hosts.Any(h => h.Id == r.HostId))
            .OrderBy(r => r.HostId).ThenBy(r => r.Source).ThenBy(r => r.HopIndex)
            .Select(r => new { r.HostId, r.Source, r.HopIp })
            .ToListAsync(ct);
        var routes = hops.GroupBy(r => (r.HostId, r.Source))
            .Select(g => new TopologyRouteInput(g.Key.HostId, g.Key.Source, g.Select(r => r.HopIp).ToList()))
            .ToList();

        var links = (await db.NetworkSegmentLinks.AsNoTracking().ToListAsync(ct))
            .ConvertAll(l => new TopologyLinkInput(l.FromSegmentId, l.ToSegmentId));

        return TopologyGraphBuilder.Build(inputs, segments, locations, routes, links);
    }

    public async Task<List<NetworkLocationDto>> GetLocationsAsync(CancellationToken ct = default)
    {
        await using var db = DalService.GetContext();
        return (await db.NetworkLocations.AsNoTracking().OrderBy(l => l.Name).ThenBy(l => l.Id).ToListAsync(ct)).ConvertAll(ToDto);
    }

    public async Task<List<NetworkSegmentDto>> GetSegmentsAsync(CancellationToken ct = default)
    {
        await using var db = DalService.GetContext();
        return (await db.NetworkSegments.AsNoTracking().OrderBy(s => s.Name).ThenBy(s => s.Id).ToListAsync(ct)).ConvertAll(ToDto);
    }

    public async Task<NetworkLocationDto> CreateLocationAsync(NetworkLocationRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var name = RequireName(request.Name);

        await using var db = DalService.GetContext();
        await RequireLocationAsync(db, request.ParentId, "parentId", ct);

        var row = new NetworkLocation
        {
            Name = name, Description = Clean(request.Description, DescriptionMaxLength, "description"),
            ParentId = request.ParentId, EntityId = request.EntityId, CreatedAt = DateTime.UtcNow
        };
        db.NetworkLocations.Add(row);
        await db.SaveChangesAsync(ct);

        Logger.Information("Declared network location {Location}", row.Id);
        return ToDto(row);
    }

    public async Task<NetworkLocationDto> UpdateLocationAsync(int id, NetworkLocationRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var name = RequireName(request.Name);

        await using var db = DalService.GetContext();
        var row = await db.NetworkLocations.FirstOrDefaultAsync(l => l.Id == id, ct)
                  ?? throw new DataNotFoundException(nameof(NetworkLocation), id.ToString());

        if (request.ParentId is { } parentId)
        {
            if (parentId == id) throw new InvalidParameterException("parentId", "A location cannot be its own parent.");
            await RequireLocationAsync(db, parentId, "parentId", ct);

            // Walk up from the proposed parent: meeting this location again means the parent lies inside it.
            var parents = await db.NetworkLocations.AsNoTracking().ToDictionaryAsync(l => l.Id, l => l.ParentId, ct);
            var seen = new HashSet<int>();
            for (int? at = parentId; at is not null && seen.Add(at.Value); at = parents.GetValueOrDefault(at.Value))
                if (at == id) throw new InvalidParameterException("parentId", "That parent lies inside this location.");
        }

        row.Name = name;
        row.Description = Clean(request.Description, DescriptionMaxLength, "description");
        row.ParentId = request.ParentId;
        row.EntityId = request.EntityId;
        row.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        Logger.Information("Changed network location {Location}", id);
        return ToDto(row);
    }

    public async Task DeleteLocationAsync(int id, CancellationToken ct = default)
    {
        await using var db = DalService.GetContext();
        var row = await db.NetworkLocations.FirstOrDefaultAsync(l => l.Id == id, ct)
                  ?? throw new DataNotFoundException(nameof(NetworkLocation), id.ToString());

        if (await db.NetworkLocations.AnyAsync(l => l.ParentId == id, ct))
            throw new InvalidParameterException("id", "Another location sits inside this one; move or delete it first.");

        // Its subnets are kept and fall back to no location (the key sets them null); no host is touched.
        db.NetworkLocations.Remove(row);
        await db.SaveChangesAsync(ct);
        Logger.Information("Deleted network location {Location}", id);
    }

    public async Task<NetworkSegmentDto> CreateSegmentAsync(NetworkSegmentRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (name, cidr, kind) = ValidateSegment(request);

        await using var db = DalService.GetContext();
        await RequireLocationAsync(db, request.LocationId, "locationId", ct);
        await EnsureNotDeclaredAsync(db, request.EntityId, cidr, null, ct);
        await EnsureParentAsync(db, null, cidr, request.ParentId, ct);

        var row = new NetworkSegment
        {
            Name = name, Cidr = cidr, LocationId = request.LocationId, Kind = kind, ParentId = request.ParentId,
            EntityId = request.EntityId, CreatedAt = DateTime.UtcNow
        };
        db.NetworkSegments.Add(row);
        await db.SaveChangesAsync(ct);

        Logger.Information("Declared network segment {Segment}", row.Id);
        return ToDto(row);
    }

    public async Task<NetworkSegmentDto> UpdateSegmentAsync(int id, NetworkSegmentRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (name, cidr, kind) = ValidateSegment(request);

        await using var db = DalService.GetContext();
        var row = await db.NetworkSegments.FirstOrDefaultAsync(s => s.Id == id, ct)
                  ?? throw new DataNotFoundException(nameof(NetworkSegment), id.ToString());

        await RequireLocationAsync(db, request.LocationId, "locationId", ct);
        await EnsureNotDeclaredAsync(db, request.EntityId, cidr, id, ct);
        await EnsureParentAsync(db, id, cidr, request.ParentId, ct);

        // A subnet that already holds others must keep holding them when its network changes.
        var children = await db.NetworkSegments.AsNoTracking().Where(s => s.ParentId == id).ToListAsync(ct);
        if (children.Find(c => !NetworkSegmentLocator.Contains(cidr, c.Cidr)) is { } outside)
            throw new InvalidParameterException("cidr", $"{cidr} no longer contains the subnet {outside.Cidr} declared inside it.");

        row.Name = name;
        row.Cidr = cidr;
        row.Kind = kind;
        row.LocationId = request.LocationId;
        row.ParentId = request.ParentId;
        row.EntityId = request.EntityId;
        row.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        Logger.Information("Changed network segment {Segment}", id);
        return ToDto(row);
    }

    public async Task DeleteSegmentAsync(int id, CancellationToken ct = default)
    {
        await using var db = DalService.GetContext();
        var row = await db.NetworkSegments.FirstOrDefaultAsync(s => s.Id == id, ct)
                  ?? throw new DataNotFoundException(nameof(NetworkSegment), id.ToString());

        if (await db.NetworkSegments.AnyAsync(s => s.ParentId == id, ct))
            throw new InvalidParameterException("id", "Another subnet is declared inside this one; move or delete it first.");

        // The links go with the subnet; removed here too so a store that does not cascade leaves none behind.
        db.NetworkSegmentLinks.RemoveRange(await db.NetworkSegmentLinks.Where(l => l.FromSegmentId == id || l.ToSegmentId == id).ToListAsync(ct));

        // No host is deleted: a host is placed by its address, so it falls back to the enclosing subnet or an automatic group.
        db.NetworkSegments.Remove(row);
        await db.SaveChangesAsync(ct);
        Logger.Information("Deleted network segment {Segment}", id);
    }

    public async Task<List<NetworkLinkDto>> GetLinksAsync(CancellationToken ct = default)
    {
        await using var db = DalService.GetContext();
        return (await db.NetworkSegmentLinks.AsNoTracking().OrderBy(l => l.Id).ToListAsync(ct))
            .ConvertAll(l => new NetworkLinkDto { Id = l.Id, FromSegmentId = l.FromSegmentId, ToSegmentId = l.ToSegmentId });
    }

    public async Task<NetworkLinkDto> CreateLinkAsync(NetworkLinkRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.FromSegmentId == request.ToSegmentId)
            throw new InvalidParameterException("toSegmentId", "A subnet cannot be linked to itself.");

        await using var db = DalService.GetContext();
        // Read through the caller's scope: a subnet outside it is "unknown", whether or not it exists.
        var found = await db.NetworkSegments.AsNoTracking()
            .Where(s => s.Id == request.FromSegmentId || s.Id == request.ToSegmentId).Select(s => s.Id).ToListAsync(ct);
        if (!found.Contains(request.FromSegmentId)) throw new InvalidParameterException("fromSegmentId", "Unknown subnet.");
        if (!found.Contains(request.ToSegmentId)) throw new InvalidParameterException("toSegmentId", "Unknown subnet.");

        // One row per pair, whichever way round it was entered.
        var (a, b) = request.FromSegmentId < request.ToSegmentId
            ? (request.FromSegmentId, request.ToSegmentId) : (request.ToSegmentId, request.FromSegmentId);
        if (await db.NetworkSegmentLinks.AnyAsync(l => (l.FromSegmentId == a && l.ToSegmentId == b) || (l.FromSegmentId == b && l.ToSegmentId == a), ct))
            throw new DataAlreadyExistsException("netrisk", "network_segment_links", $"{a}-{b}", "These subnets are already linked.");

        var row = new NetworkSegmentLink { FromSegmentId = a, ToSegmentId = b, CreatedAt = DateTime.UtcNow };
        db.NetworkSegmentLinks.Add(row);
        await db.SaveChangesAsync(ct);
        Logger.Information("Linked network segments {From} and {To}", a, b);
        return new NetworkLinkDto { Id = row.Id, FromSegmentId = a, ToSegmentId = b };
    }

    public async Task DeleteLinkAsync(int id, CancellationToken ct = default)
    {
        await using var db = DalService.GetContext();
        var row = await db.NetworkSegmentLinks.FirstOrDefaultAsync(l => l.Id == id, ct)
                  ?? throw new DataNotFoundException(nameof(NetworkSegmentLink), id.ToString());
        db.NetworkSegmentLinks.Remove(row);
        await db.SaveChangesAsync(ct);
    }

    public async Task<int> CountHostsInAsync(string cidr, CancellationToken ct = default)
    {
        if (!NetworkSegmentLocator.TryNormalize(cidr, out var canonical, out var problem))
            throw new InvalidParameterException("cidr", problem ?? "Not a network address.");

        await using var db = DalService.GetContext();
        var ips = await db.Hosts.AsNoTracking().Where(h => h.Ip != null).Select(h => h.Ip!).ToListAsync(ct);

        var only = new NetworkSegmentLocator([new SegmentRef(1, canonical)]);
        return ips.Count(ip => only.Locate(ip) is not null);
    }

    private static (string Name, string Cidr, NetworkSegmentKind Kind) ValidateSegment(NetworkSegmentRequest request)
    {
        var name = RequireName(request.Name);
        if (!NetworkSegmentLocator.TryNormalize(request.Cidr, out var cidr, out var problem))
            throw new InvalidParameterException("cidr", problem ?? "Not a network address.");
        if (!Enum.IsDefined(typeof(NetworkSegmentKind), request.Kind))
            throw new InvalidParameterException("kind", "Not a known kind of network.");
        return (name, cidr, (NetworkSegmentKind)request.Kind);
    }

    private static async Task EnsureNotDeclaredAsync(DAL.Context.NRDbContext db, int? entityId, string cidr, int? exceptId, CancellationToken ct)
    {
        // The unique index does not cover a NULL entity, so the service says it for both.
        if (await db.NetworkSegments.AnyAsync(s => s.EntityId == entityId && s.Cidr == cidr && s.Id != exceptId, ct))
            throw new DataAlreadyExistsException("netrisk", "network_segments", cidr, $"The network {cidr} is already declared.");
    }

    private static async Task EnsureParentAsync(DAL.Context.NRDbContext db, int? childId, string childCidr, int? parentId, CancellationToken ct)
    {
        if (parentId is not { } pid) return;

        var parent = await db.NetworkSegments.AsNoTracking().FirstOrDefaultAsync(s => s.Id == pid, ct)
                     ?? throw new InvalidParameterException("parentId", "That parent subnet does not exist.");
        var parents = await db.NetworkSegments.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.ParentId, ct);

        var problem = NetworkSegmentLocator.ParentProblem(childId ?? 0, childCidr, pid, parent.Cidr, id => parents.GetValueOrDefault(id));
        if (problem is not null) throw new InvalidParameterException("parentId", problem);
    }

    private static async Task RequireLocationAsync(DAL.Context.NRDbContext db, int? id, string parameter, CancellationToken ct)
    {
        if (id is { } value && !await db.NetworkLocations.AnyAsync(l => l.Id == value, ct))
            throw new InvalidParameterException(parameter, "That location does not exist.");
    }

    private static string RequireName(string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed)) throw new InvalidParameterException("name", "A name is required.");
        if (trimmed.Length > NameMaxLength) throw new InvalidParameterException("name", $"A name is at most {NameMaxLength} characters.");
        return trimmed;
    }

    private static string? Clean(string? text, int max, string parameter)
    {
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;
        if (trimmed.Length > max) throw new InvalidParameterException(parameter, $"At most {max} characters.");
        return trimmed;
    }

    private static NetworkLocationDto ToDto(NetworkLocation l) => new()
        { Id = l.Id, Name = l.Name, Description = l.Description, ParentId = l.ParentId, EntityId = l.EntityId };

    private static NetworkSegmentDto ToDto(NetworkSegment s) => new()
    {
        Id = s.Id, Name = s.Name, Cidr = s.Cidr, LocationId = s.LocationId, Kind = (int)s.Kind, ParentId = s.ParentId,
        EntityId = s.EntityId
    };
}
